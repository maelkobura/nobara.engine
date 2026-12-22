// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Items;

namespace Nobara.Storage;

/// <summary>
/// How an access reaches an inventory: from which side, and on behalf of
/// what. No rule reads it yet: every face gives the same access. Give what
/// you know, so that rules by face apply later without changing the calls.
/// </summary>
/// <param name="Face">The face of the block that the items go through, or <see cref="BlockFace.None"/>.</param>
/// <param name="Source">What moves the items, such as the block or the entity of a machine; the rules and the subscribers get it as <see cref="InventoryCause.Source"/>.</param>
public readonly record struct AccessContext(BlockFace Face = BlockFace.None, object? Source = null);

/// <summary>Whether an access takes effect.</summary>
public enum AccessMode
{
    /// <summary>Nothing changes: the result is the one that <see cref="Apply"/> would give now.</summary>
    Simulate,

    /// <summary>The items move.</summary>
    Apply,
}

/// <summary>
/// The access API: simple insertions and extractions over a whole inventory,
/// for machines, hoppers, and pipes that know neither its sections nor its
/// slots. Resolve it with <c>context.Resolve&lt;IItemTransfers&gt;()</c>, on
/// a server only.
/// </summary>
/// <remarks>
/// <para>
/// Each call is one <see cref="InventoryTransaction"/>, with the cause
/// <see cref="Cause"/>: it respects the directions, the filters, the limits,
/// and the acceptance rules, and the subscribers and the clients see it. It
/// moves as many items as it can, possibly none, and is never refused; when
/// an acceptance rule refuses the changes, nothing moves.
/// </para>
/// <para>
/// A call allocates nothing once the service has run a few. Use it on the
/// loop thread of its context, and not from a predicate or a rule.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// ItemStack fuel = transfers.Extract(chest, IsFuel, 1, new AccessContext(BlockFace.Down, this), AccessMode.Apply);
/// </code>
/// </example>
public interface IItemTransfers
{
    /// <summary>The name of the cause of the transactions of the service (<see cref="InventoryCause.Name"/>).</summary>
    const string Cause = "nobara.storage.transfer";

    /// <summary>Inserts items: in each section in turn, into the stacks they merge with, then into free slots.</summary>
    /// <param name="to">The inventory.</param>
    /// <param name="stack">The items, whose number is the number to insert.</param>
    /// <param name="context">How the access reaches the inventory.</param>
    /// <param name="mode">Whether the items move.</param>
    /// <returns>The number of items inserted; the caller keeps the others.</returns>
    /// <exception cref="ArgumentException">The stack is empty, or the inventory belongs to another context.</exception>
    int Insert(Inventory to, in ItemStack stack, in AccessContext context, AccessMode mode);

    /// <summary>Extracts items of any kind: those of the first stack that can leave, and of the others that stack with it.</summary>
    /// <param name="from">The inventory.</param>
    /// <param name="count">The largest number of items, at least 1. It may exceed what one stack holds.</param>
    /// <param name="context">How the access reaches the inventory.</param>
    /// <param name="mode">Whether the items move.</param>
    /// <returns>The items, which the caller holds after <see cref="AccessMode.Apply"/>; or the empty stack.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The number is below 1.</exception>
    ItemStack Extract(Inventory from, int count, in AccessContext context, AccessMode mode);

    /// <summary>Extracts some of an item: the first stack that can leave, whatever its components, and the others that stack with it.</summary>
    /// <param name="from">The inventory.</param>
    /// <param name="item">The item.</param>
    /// <param name="count">The largest number of items, at least 1. It may exceed what one stack holds.</param>
    /// <param name="context">How the access reaches the inventory.</param>
    /// <param name="mode">Whether the items move.</param>
    /// <returns>The items, which the caller holds after <see cref="AccessMode.Apply"/>; or the empty stack.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The number is below 1.</exception>
    ItemStack Extract(Inventory from, ItemType item, int count, in AccessContext context, AccessMode mode);

    /// <summary>Extracts items that a filter accepts: the first stack that can leave, and the others that stack with it.</summary>
    /// <param name="from">The inventory.</param>
    /// <param name="filter">The filter, which runs no transaction. Keep the delegate: one made at each call allocates.</param>
    /// <param name="count">The largest number of items, at least 1. It may exceed what one stack holds.</param>
    /// <param name="context">How the access reaches the inventory.</param>
    /// <param name="mode">Whether the items move.</param>
    /// <returns>The items, which the caller holds after <see cref="AccessMode.Apply"/>; or the empty stack.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The number is below 1.</exception>
    ItemStack Extract(Inventory from, SlotPredicate filter, int count, in AccessContext context, AccessMode mode);

    /// <summary>Moves items from an inventory to another one, of several kinds when needed: what does not fit stays where it was.</summary>
    /// <param name="from">The inventory that gives.</param>
    /// <param name="to">The inventory that receives.</param>
    /// <param name="count">The largest number of items, at least 1.</param>
    /// <param name="context">How the access reaches the inventories: the face is that of <paramref name="from"/>.</param>
    /// <param name="mode">Whether the items move.</param>
    /// <param name="filter">Which stacks to take, or <see langword="null"/> for all of them.</param>
    /// <returns>The number of items moved.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The number is below 1.</exception>
    /// <exception cref="ArgumentException">The two inventories are the same.</exception>
    int Move(Inventory from, Inventory to, int count, in AccessContext context, AccessMode mode, SlotPredicate? filter = null);
}

/// <summary>The access API of a server.</summary>
internal sealed class ItemTransfers(Inventories inventories) : IItemTransfers
{
    // Several at once when a subscriber accesses another inventory.
    private readonly Stack<InventoryTransaction> _free = new();

    public int Insert(Inventory to, in ItemStack stack, in AccessContext context, AccessMode mode)
    {
        ArgumentNullException.ThrowIfNull(to);
        if (stack.IsEmpty)
        {
            throw new ArgumentException("The empty stack has nothing to insert.", nameof(stack));
        }

        InventoryTransaction transaction = Rent();
        try
        {
            transaction.InsertAll(to, stack, stack.Count);
            Run(transaction, context, mode);
            return transaction.GetTransferred(0);
        }
        finally
        {
            Return(transaction);
        }
    }

    public ItemStack Extract(Inventory from, int count, in AccessContext context, AccessMode mode) => Extract(from, default(ItemFilter), count, context, mode);

    public ItemStack Extract(Inventory from, ItemType item, int count, in AccessContext context, AccessMode mode)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Extract(from, new ItemFilter(item, null), count, context, mode);
    }

    public ItemStack Extract(Inventory from, SlotPredicate filter, int count, in AccessContext context, AccessMode mode)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return Extract(from, new ItemFilter(null, filter), count, context, mode);
    }

    public int Move(Inventory from, Inventory to, int count, in AccessContext context, AccessMode mode, SlotPredicate? filter = null)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        if (from == to)
        {
            throw new ArgumentException($"The items of '{from}' would go into the inventory that gives them.", nameof(to));
        }

        InventoryTransaction transaction = Rent();
        try
        {
            transaction.MoveAll(from, to, new ItemFilter(null, filter), count);
            Run(transaction, context, mode);
            return transaction.GetTransferred(0);
        }
        finally
        {
            Return(transaction);
        }
    }

    private static void Run(InventoryTransaction transaction, in AccessContext context, AccessMode mode)
    {
        var cause = new InventoryCause(IItemTransfers.Cause, context.Source);
        _ = mode == AccessMode.Apply ? transaction.Apply(cause) : transaction.Simulate(cause);
    }

    private ItemStack Extract(Inventory from, ItemFilter filter, int count, in AccessContext context, AccessMode mode)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        InventoryTransaction transaction = Rent();
        try
        {
            transaction.ExtractAll(from, filter, count);
            Run(transaction, context, mode);
            return transaction.GetExtracted(0);
        }
        finally
        {
            Return(transaction);
        }
    }

    private InventoryTransaction Rent() => _free.TryPop(out InventoryTransaction? transaction) ? transaction : inventories.CreateTransaction();

    private void Return(InventoryTransaction transaction)
    {
        transaction.Clear();
        _free.Push(transaction);
    }
}
