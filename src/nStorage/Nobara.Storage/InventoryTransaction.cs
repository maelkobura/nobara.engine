// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.InteropServices;

namespace Nobara.Storage;

/// <summary>
/// A list of operations on one or several inventories, simulated without any
/// effect or applied as a whole: when one operation is refused, nothing
/// changes. Create it with <see cref="IInventories.CreateTransaction"/>.
/// </summary>
/// <remarks>
/// <para>
/// Each operation sees the result of those before it. The methods that add an
/// operation return its number, which gives its outcome once the transaction
/// ran. Running a transaction again runs the same operations again;
/// <see cref="Clear"/> empties it for others, and reuses its memory: a
/// transaction kept by a module allocates nothing once it has run a few times.
/// </para>
/// <para>
/// A slot of a grid names the stack that covers the cell when there is one, and
/// otherwise the top-left cell where a stack goes.
/// </para>
/// <para>
/// On a client connected to a server, a transaction on inventories that it
/// received is a request: <see cref="Apply"/> shows the result at once and
/// sends the operations, and the client goes back to the content of the server
/// when it refuses. Such a transaction only moves items that the inventories
/// hold: it neither inserts nor extracts.
/// </para>
/// <para>Use it on the loop thread of the context.</para>
/// </remarks>
/// <example>
/// <code>
/// InventoryTransaction transaction = inventories.CreateTransaction();
/// int moved = transaction.Move(chest["main"].Slot(0), player["main"], TransferMode.UpTo);
/// if (transaction.Apply(new InventoryCause("example.arms.loot")).IsAccepted)
/// {
///     int count = transaction.GetTransferred(moved);
/// }
/// </code>
/// </example>
public sealed partial class InventoryTransaction
{
    // A count that stands for the whole stack.
    private const int Whole = 0;

    // A slot that stands for any slot of the section.
    private const int Anywhere = -1;

    private readonly Inventories _inventories;
    private readonly List<Operation> _operations = [];
    private readonly List<Outcome> _outcomes = [];
    private readonly List<(Inventory Inventory, ulong Version)> _versions = [];

    // What each write replaced, in order, to go back.
    private readonly List<SlotWrite> _writes = [];
    private readonly List<Inventory> _touched = [];
    private readonly HashSet<(InventorySection Section, int Slot)> _seen = [];
    private readonly List<SlotChange> _changes = [];
    private readonly List<(Inventory Inventory, int Start, int Count)> _changed = [];
    private bool _ignoreDirections;
    private bool _running;

    internal InventoryTransaction(Inventories inventories) => _inventories = inventories;

    private enum Kind
    {
        Insert,
        Extract,
        Move,
        Split,
        Merge,
        Swap,
        Rotate,

        // Of the access service, over every section, and never refused.
        InsertAll,
        ExtractAll,
        MoveAll,
    }

    private enum Target
    {
        Any,
        Empty,
        Stack,
    }

    /// <summary>Gets the number of operations.</summary>
    public int Count => _operations.Count;

    /// <summary>
    /// Gets or sets whether the operations ignore
    /// <see cref="SlotRules.CanInsert"/> and <see cref="SlotRules.CanExtract"/>,
    /// and no other rule: for the owner of the inventory, such as a machine
    /// that fills its own output slot. <see langword="false"/> by default and
    /// after <see cref="Clear"/>.
    /// </summary>
    public bool IgnoreDirections
    {
        get => _ignoreDirections;
        set
        {
            RequireIdle();
            _ignoreDirections = value;
        }
    }

    /// <summary>Requires an inventory to have a version: the transaction is refused when it changed since.</summary>
    /// <remarks>
    /// On a client, the version counts the requests under way: the server
    /// refuses when one of them was refused, or when anyone else changed the
    /// inventory since what the client received.
    /// </remarks>
    /// <param name="inventory">The inventory.</param>
    /// <param name="version">The version, as <see cref="Inventory.Version"/> gave it.</param>
    public void RequireVersion(Inventory inventory, ulong version)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        RequireIdle();
        RequireOwn(inventory);
        _versions.Add((inventory, version));
    }

    /// <summary>
    /// Inserts items anywhere in a section: into the stacks they merge with
    /// first, then into free slots, in the order of the slots. In a grid, each
    /// free place is tried as the item stands, then turned by 90°.
    /// </summary>
    /// <param name="section">The section.</param>
    /// <param name="stack">The items, whose number is the number to insert.</param>
    /// <param name="mode">What happens when they do not all fit.</param>
    /// <returns>The number of the operation.</returns>
    /// <exception cref="ArgumentException">The stack is empty.</exception>
    public int Insert(InventorySection section, in ItemStack stack, TransferMode mode = TransferMode.Exact) =>
        AddInsert(Any(section), stack, stack.Count, mode, rotated: false);

    /// <summary>Inserts any number of items anywhere in a section, as several stacks when needed.</summary>
    /// <param name="section">The section.</param>
    /// <param name="stack">The item and its components; the number it holds is ignored.</param>
    /// <param name="count">The number of items, at least 1.</param>
    /// <param name="mode">What happens when they do not all fit.</param>
    /// <returns>The number of the operation.</returns>
    /// <exception cref="ArgumentException">The stack is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The number is below 1.</exception>
    public int Insert(InventorySection section, in ItemStack stack, int count, TransferMode mode = TransferMode.Exact) =>
        AddInsert(Any(section), stack, count, mode, rotated: false);

    /// <summary>Inserts items into a slot: free, or whose stack they merge with.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="stack">The items, whose number is the number to insert.</param>
    /// <param name="mode">What happens when they do not all fit.</param>
    /// <param name="rotated">Whether they are turned by 90° in a grid.</param>
    /// <returns>The number of the operation.</returns>
    /// <exception cref="ArgumentException">The stack is empty.</exception>
    public int Insert(InventorySlot slot, in ItemStack stack, TransferMode mode = TransferMode.Exact, bool rotated = false) =>
        AddInsert(slot, stack, stack.Count, mode, rotated);

    /// <summary>Extracts the whole stack of a slot; <see cref="GetExtracted"/> gives it.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The number of the operation.</returns>
    public int Extract(InventorySlot slot) => Add(new Operation(Kind.Extract, slot, default, default, Whole, TransferMode.Exact, null));

    /// <summary>Extracts items from a slot; <see cref="GetExtracted"/> gives them.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="count">The number of items, at least 1.</param>
    /// <param name="mode">What happens when the slot holds fewer.</param>
    /// <returns>The number of the operation.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The number is below 1.</exception>
    public int Extract(InventorySlot slot, int count, TransferMode mode = TransferMode.Exact) =>
        Add(new Operation(Kind.Extract, slot, default, default, AtLeastOne(count), mode, null));

    /// <summary>Moves a whole stack to a slot: free, or whose stack it merges with.</summary>
    /// <param name="from">The slot of the stack.</param>
    /// <param name="to">The slot it goes to.</param>
    /// <param name="mode">What happens when it does not all fit; the rest stays where it was.</param>
    /// <param name="rotated">Whether the stack is turned by 90° in the grid it goes to; <see langword="null"/> to keep it as it is.</param>
    /// <returns>The number of the operation.</returns>
    public int Move(InventorySlot from, InventorySlot to, TransferMode mode = TransferMode.Exact, bool? rotated = null) =>
        Add(new Operation(Kind.Move, from, to, default, Whole, mode, rotated));

    /// <summary>Moves items to a slot: free, or whose stack they merge with.</summary>
    /// <param name="from">The slot of the stack.</param>
    /// <param name="to">The slot they go to.</param>
    /// <param name="count">The number of items, at least 1.</param>
    /// <param name="mode">What happens when the stack holds fewer, or when they do not all fit.</param>
    /// <param name="rotated">Whether they are turned by 90° in the grid they go to; <see langword="null"/> to keep them as they are.</param>
    /// <returns>The number of the operation.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The number is below 1.</exception>
    public int Move(InventorySlot from, InventorySlot to, int count, TransferMode mode = TransferMode.Exact, bool? rotated = null) =>
        Add(new Operation(Kind.Move, from, to, default, AtLeastOne(count), mode, rotated));

    /// <summary>Moves a whole stack anywhere in a section, placed as <see cref="Insert(InventorySection, in ItemStack, TransferMode)"/> does.</summary>
    /// <param name="from">The slot of the stack.</param>
    /// <param name="to">The section it goes to.</param>
    /// <param name="mode">What happens when it does not all fit; the rest stays where it was.</param>
    /// <returns>The number of the operation.</returns>
    public int Move(InventorySlot from, InventorySection to, TransferMode mode = TransferMode.Exact) =>
        Add(new Operation(Kind.Move, from, Any(to), default, Whole, mode, null));

    /// <summary>Takes some items of a stack and makes another stack of them in a free slot.</summary>
    /// <param name="from">The slot of the stack, which keeps one item at least.</param>
    /// <param name="to">The free slot.</param>
    /// <param name="count">The number of items to take, at least 1.</param>
    /// <param name="rotated">Whether the new stack is turned by 90° in a grid; <see langword="null"/> to keep it as the first one.</param>
    /// <returns>The number of the operation.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The number is below 1.</exception>
    public int Split(InventorySlot from, InventorySlot to, int count, bool? rotated = null) =>
        Add(new Operation(Kind.Split, from, to, default, AtLeastOne(count), TransferMode.Exact, rotated));

    /// <summary>Merges a stack into another one with the same item and the same components.</summary>
    /// <param name="from">The slot of the stack.</param>
    /// <param name="to">The slot of the stack that receives it.</param>
    /// <param name="mode">What happens when it does not all fit; the rest stays where it was.</param>
    /// <returns>The number of the operation.</returns>
    public int Merge(InventorySlot from, InventorySlot to, TransferMode mode = TransferMode.Exact) =>
        Add(new Operation(Kind.Merge, from, to, default, Whole, mode, null));

    /// <summary>
    /// Exchanges the stacks of two slots, each taking the place of the other,
    /// turned as it was. One of the slots may be free.
    /// </summary>
    /// <param name="first">A slot.</param>
    /// <param name="second">The other slot.</param>
    /// <returns>The number of the operation.</returns>
    public int Swap(InventorySlot first, InventorySlot second) =>
        Add(new Operation(Kind.Swap, first, second, default, Whole, TransferMode.Exact, null));

    /// <summary>Turns a stack by 90° in its grid, around its top-left cell.</summary>
    /// <param name="slot">A cell that the stack covers.</param>
    /// <returns>The number of the operation.</returns>
    /// <exception cref="ArgumentException">The section is a list.</exception>
    public int Rotate(InventorySlot slot)
    {
        if (slot.Section is { Layout.Kind: not SectionKind.Grid })
        {
            throw new ArgumentException($"The section '{slot.Section.Name}' is a list; stacks turn in a grid only.", nameof(slot));
        }

        return Add(new Operation(Kind.Rotate, slot, default, default, Whole, TransferMode.Exact, null));
    }

    /// <summary>Evaluates the transaction with every rule, without any effect.</summary>
    /// <param name="cause">Why it would run, for the acceptance rules.</param>
    /// <returns>Whether <see cref="Apply"/> would accept it now. The outcomes of the operations are those it would have.</returns>
    /// <exception cref="InvalidOperationException">Another transaction is being evaluated: a predicate or an acceptance rule runs no transaction.</exception>
    public TransactionResult Simulate(InventoryCause cause = default) => Run(cause, apply: false);

    /// <summary>
    /// Applies the transaction as a whole, or nothing when it is refused. The
    /// inventories that change get their next <see cref="Inventory.Version"/>,
    /// and their subscribers are called.
    /// </summary>
    /// <param name="cause">Why it runs, for the acceptance rules and the subscribers.</param>
    /// <returns>Whether it is applied, and otherwise why not.</returns>
    /// <exception cref="InvalidOperationException">
    /// Another transaction is being evaluated: a predicate or an acceptance
    /// rule runs no transaction. Or, on a client, the transaction is a request
    /// that the server never accepts: it inserts, extracts, ignores the
    /// directions, mixes the inventories received with others, or has more
    /// than <see cref="MaxRequestOperations"/> operations.
    /// </exception>
    public TransactionResult Apply(InventoryCause cause = default) => Run(cause, apply: true);

    /// <summary>Gets how many items an operation moved when the transaction last ran.</summary>
    /// <param name="operation">The number of the operation.</param>
    /// <returns>The number of items; 0 when the transaction was refused. A swap and a rotation move none.</returns>
    /// <exception cref="ArgumentOutOfRangeException">There is no such operation, or the transaction has not run since it was added.</exception>
    public int GetTransferred(int operation) => OutcomeOf(operation).Transferred;

    /// <summary>Gets the items that an extraction took out when the transaction last ran.</summary>
    /// <remarks>After <see cref="Apply"/>, the caller holds them. After <see cref="Simulate"/>, they are still in their slot.</remarks>
    /// <param name="operation">The number of the operation.</param>
    /// <returns>The items; the empty stack when the transaction was refused, or for another operation.</returns>
    /// <exception cref="ArgumentOutOfRangeException">There is no such operation, or the transaction has not run since it was added.</exception>
    public ItemStack GetExtracted(int operation) => OutcomeOf(operation).Extracted;

    /// <summary>Removes the operations, the versions required, and the outcomes, to use the transaction again.</summary>
    public void Clear()
    {
        RequireIdle();
        _operations.Clear();
        _outcomes.Clear();
        _versions.Clear();
        _ignoreDirections = false;
    }

    private static InventorySlot Any(InventorySection section)
    {
        ArgumentNullException.ThrowIfNull(section);
        return new InventorySlot(section, Anywhere);
    }

    private static int AtLeastOne(int count)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        return count;
    }

    private static ItemStack One(in ItemStack stack) => new(stack.Differences, 1);

    private static int LimitOf(InventorySection section, int slot, in ItemStack stack)
    {
        int max = stack.MaxCount;
        return (section.Layout.RulesOf(slot).MaxStack ?? section.Layout.Rules.MaxStack) is { } limit ? Math.Min(limit, max) : max;
    }

    private int AddInsert(InventorySlot slot, in ItemStack stack, int count, TransferMode mode, bool rotated)
    {
        if (stack.IsEmpty)
        {
            throw new ArgumentException("The empty stack has nothing to insert.", nameof(stack));
        }

        return Add(new Operation(Kind.Insert, default, slot, stack, AtLeastOne(count), mode, rotated));
    }

    private int Add(in Operation operation)
    {
        RequireIdle();
        if (operation.Kind is not (Kind.Insert or Kind.InsertAll))
        {
            RequireSlot(operation.From);
        }

        if (operation.Kind is not (Kind.Extract or Kind.Rotate or Kind.ExtractAll))
        {
            RequireSlot(operation.To);
        }

        _operations.Add(operation);
        return _operations.Count - 1;
    }

    private void RequireSlot(InventorySlot slot)
    {
        if (slot.Section is null)
        {
            throw new ArgumentException("The slot belongs to no section; get it with InventorySection.Slot or InventorySection.Cell.");
        }

        RequireOwn(slot.Section.Inventory);
    }

    private void RequireOwn(Inventory inventory)
    {
        if (inventory.Owner != _inventories)
        {
            throw new ArgumentException($"The inventory '{inventory}' belongs to another context.");
        }
    }

    private void RequireIdle()
    {
        if (_running)
        {
            throw new InvalidOperationException("The transaction is being evaluated; a predicate or an acceptance rule does not change it.");
        }
    }

    private Outcome OutcomeOf(int operation)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(operation);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(operation, _outcomes.Count);
        return _outcomes[operation];
    }

    private TransactionResult Run(InventoryCause cause, bool apply)
    {
        if (_inventories.Evaluating)
        {
            throw new InvalidOperationException("Another transaction is being evaluated; a predicate or an acceptance rule runs no transaction.");
        }

        bool requests = apply && IsRequest();
        _inventories.Evaluating = true;
        _running = true;
        bool commit = false;
        _outcomes.Clear();
        TransactionResult result = new(TransactionRefusal.Rule);
        try
        {
            result = Evaluate(cause);
            bool accepted = apply && result.IsAccepted;
            if (accepted && requests && _changed.Count > 0)
            {
                uint request = _inventories.Client!.Predict(this, _writes, cause);
                accepted = request != 0;
                result = accepted ? result with { Request = request } : new TransactionResult(TransactionRefusal.Unavailable);
            }

            // Last: an exception above takes the writes back.
            commit = accepted;
        }
        finally
        {
            if (!commit)
            {
                GoBack(0);
            }

            // Refused, or stopped by an exception: nothing moved.
            if (!result.IsAccepted)
            {
                CollectionsMarshal.SetCount(_outcomes, _operations.Count);
                CollectionsMarshal.AsSpan(_outcomes).Clear();
            }

            _writes.Clear();
            _touched.Clear();
            _seen.Clear();
            _running = false;
            _inventories.Evaluating = false;
        }

        if (commit)
        {
            foreach ((Inventory inventory, int start, int count) in _changed)
            {
                inventory.Advance();
                var changes = new InventoryChanges(inventory, inventory.Version, cause, CollectionsMarshal.AsSpan(_changes).Slice(start, count));
                _inventories.Server?.Publish(changes, this);
                _inventories.Enqueue(changes);
            }
        }

        _changes.Clear();
        _changed.Clear();
        if (commit)
        {
            _inventories.Deliver();
        }

        return result;
    }

    private TransactionResult Evaluate(InventoryCause cause)
    {
        _changes.Clear();
        _changed.Clear();
        if (CheckAvailable() is { IsAccepted: false } unavailable)
        {
            return unavailable;
        }

        foreach ((Inventory inventory, ulong version) in _versions)
        {
            if (inventory.Version != version)
            {
                return new TransactionResult(TransactionRefusal.Version);
            }
        }

        for (int i = 0; i < _operations.Count; i++)
        {
            Operation operation = _operations[i];
            int mark = _writes.Count;
            TransactionRefusal refusal = Run(operation, out Outcome outcome);
            if (refusal != TransactionRefusal.None)
            {
                if (operation.Mode == TransferMode.Exact)
                {
                    return new TransactionResult(refusal, i);
                }

                GoBack(mark);
                outcome = default;
            }

            _outcomes.Add(outcome);
        }

        CollectChanges();
        foreach ((Inventory inventory, int start, int count) in _changed)
        {
            var changes = new InventoryChanges(inventory, inventory.Version + 1, cause, CollectionsMarshal.AsSpan(_changes).Slice(start, count));
            foreach (InventoryRegistration rule in inventory.Rules)
            {
                if (!rule.Rule!(changes))
                {
                    return new TransactionResult(TransactionRefusal.Rule, Rule: rule.Name);
                }
            }
        }

        return new TransactionResult(TransactionRefusal.None);
    }

    private TransactionRefusal Run(in Operation operation, out Outcome outcome)
    {
        outcome = default;
        TransactionRefusal refusal;
        switch (operation.Kind)
        {
            case Kind.Insert:
                refusal = Place(operation.To, operation.Stack, operation.Count, operation.Rotated ?? false, Target.Any, out int inserted);
                outcome = new Outcome(inserted, ItemStack.Empty);
                return operation.Mode == TransferMode.UpTo && inserted > 0 ? TransactionRefusal.None : refusal;
            case Kind.Extract:
                refusal = TakeOut(operation, out ItemStack taken, out _);
                outcome = new Outcome(taken.Count, taken);
                return refusal;
            case Kind.InsertAll:
                outcome = new Outcome(InsertAll(operation), ItemStack.Empty);
                return TransactionRefusal.None;
            case Kind.ExtractAll:
                taken = ExtractAll(operation);
                outcome = new Outcome(taken.Count, taken);
                return TransactionRefusal.None;
            case Kind.MoveAll:
                outcome = new Outcome(MoveAll(operation), ItemStack.Empty);
                return TransactionRefusal.None;
            case Kind.Swap:
                return Exchange(operation.From, operation.To);
            case Kind.Rotate:
                return Turn(operation.From);
            default:
                refusal = Transfer(operation, out int moved);
                outcome = new Outcome(moved, ItemStack.Empty);
                return refusal;
        }
    }

    // Takes the items of the source of an operation out of their slot.
    private TransactionRefusal TakeOut(in Operation operation, out ItemStack taken, out PlacedStack source)
    {
        taken = ItemStack.Empty;
        InventorySection section = operation.From.Section;
        if (!section.TryGetStack(operation.From.Index, out source))
        {
            return TransactionRefusal.EmptySlot;
        }

        if (!CanExtract(section, source.Slot))
        {
            return TransactionRefusal.ExtractForbidden;
        }

        ItemStack stack = source.Stack;
        int count = operation.Count == Whole ? stack.Count : operation.Count;
        if (count > stack.Count)
        {
            if (operation.Mode == TransferMode.Exact)
            {
                return TransactionRefusal.NotEnough;
            }

            count = stack.Count;
        }

        taken = new ItemStack(stack.Differences, count);
        if (count == stack.Count)
        {
            Remove(section, source.Slot);
        }
        else
        {
            SetCount(section, source.Slot, stack.Count - count);
        }

        return TransactionRefusal.None;
    }

    private TransactionRefusal Transfer(in Operation operation, out int moved)
    {
        moved = 0;
        if (operation.Kind == Kind.Split && operation.From.Stack is { IsEmpty: false } whole && operation.Count >= whole.Count)
        {
            return TransactionRefusal.NotEnough;
        }

        if (TakeOut(operation, out ItemStack taken, out PlacedStack source) is var refusal and not TransactionRefusal.None)
        {
            return refusal;
        }

        Target target = operation.Kind switch
        {
            Kind.Split => Target.Empty,
            Kind.Merge => Target.Stack,
            _ => Target.Any,
        };
        refusal = Place(operation.To, taken, taken.Count, operation.Rotated ?? source.IsRotated, target, out moved);
        if (refusal == TransactionRefusal.None || operation.Mode == TransferMode.Exact || moved == 0)
        {
            return refusal;
        }

        // Some of the items moved: the others go back where they were.
        InventorySection section = operation.From.Section;
        ItemStack left = section.At(source.Slot);
        if (left.CanStackWith(taken))
        {
            SetCount(section, source.Slot, left.Count + taken.Count - moved);
        }
        else if (section.IsFree(source.Slot, source.Width, source.Height))
        {
            Put(section, source.Slot, new ItemStack(taken.Differences, taken.Count - moved), source.Width, source.Height, source.IsRotated);
        }
        else
        {
            return refusal;
        }

        return TransactionRefusal.None;
    }

    private TransactionRefusal Exchange(InventorySlot first, InventorySlot second)
    {
        bool hasFirst = first.Section.TryGetStack(first.Index, out PlacedStack a);
        bool hasSecond = second.Section.TryGetStack(second.Index, out PlacedStack b);
        if (!hasFirst && !hasSecond)
        {
            return TransactionRefusal.EmptySlot;
        }

        if (hasFirst && hasSecond && first.Section == second.Section && a.Slot == b.Slot)
        {
            return TransactionRefusal.None;
        }

        if ((hasFirst && !CanExtract(first.Section, a.Slot)) || (hasSecond && !CanExtract(second.Section, b.Slot)))
        {
            return TransactionRefusal.ExtractForbidden;
        }

        if (hasFirst)
        {
            Remove(first.Section, a.Slot);
            first = new InventorySlot(first.Section, a.Slot);
        }

        if (hasSecond)
        {
            Remove(second.Section, b.Slot);
            second = new InventorySlot(second.Section, b.Slot);
        }

        TransactionRefusal refusal = hasSecond ? Place(first, b.Stack, b.Stack.Count, b.IsRotated, Target.Empty, out _) : TransactionRefusal.None;
        return refusal == TransactionRefusal.None && hasFirst
            ? Place(second, a.Stack, a.Stack.Count, a.IsRotated, Target.Empty, out _)
            : refusal;
    }

    private TransactionRefusal Turn(InventorySlot slot)
    {
        InventorySection section = slot.Section;
        if (!section.TryGetStack(slot.Index, out PlacedStack placed))
        {
            return TransactionRefusal.EmptySlot;
        }

        if (placed.Width == placed.Height)
        {
            return TransactionRefusal.None;
        }

        if (!section.IsInside(placed.Slot, placed.Height, placed.Width))
        {
            return TransactionRefusal.NoSpace;
        }

        Remove(section, placed.Slot);
        if (!section.IsFree(placed.Slot, placed.Height, placed.Width))
        {
            return TransactionRefusal.Occupied;
        }

        Put(section, placed.Slot, placed.Stack, placed.Height, placed.Width, !placed.IsRotated);
        return TransactionRefusal.None;
    }

    // Places as many items as it can; the reason tells why some are left.
    private TransactionRefusal Place(InventorySlot target, in ItemStack stack, int count, bool rotated, Target wanted, out int placed)
    {
        placed = 0;
        InventorySection section = target.Section;
        if (stack.Identity is { } identity && (count > 1 || IsHeld(section.Inventory, identity)))
        {
            return TransactionRefusal.DuplicateIdentity;
        }

        if (!section.Layout.Rules.Takes(One(stack)))
        {
            return TransactionRefusal.Filter;
        }

        return target.Index == Anywhere
            ? PlaceAnywhere(section, stack, count, out placed)
            : PlaceAt(section, target.Index, stack, count, rotated, wanted, out placed);
    }

    private TransactionRefusal PlaceAt(InventorySection section, int slot, in ItemStack stack, int count, bool rotated, Target wanted, out int placed)
    {
        placed = 0;
        int origin = section.OriginOf(slot, out _);
        if (CheckSlot(section, slot, stack) is var refusal and not TransactionRefusal.None)
        {
            return refusal;
        }

        int limit = LimitOf(section, slot, stack);
        if (origin >= 0)
        {
            ItemStack present = section.At(origin);
            if (wanted == Target.Empty || !present.CanStackWith(stack))
            {
                return TransactionRefusal.Occupied;
            }

            placed = Math.Clamp(limit - present.Count, 0, count);
            if (placed > 0)
            {
                SetCount(section, origin, present.Count + placed);
            }
        }
        else
        {
            if (wanted == Target.Stack)
            {
                return TransactionRefusal.EmptySlot;
            }

            (int width, int height) = SizeOf(section, stack, ref rotated);
            if (!section.IsInside(slot, width, height))
            {
                return TransactionRefusal.NoSpace;
            }

            if (!section.IsFree(slot, width, height))
            {
                return TransactionRefusal.Occupied;
            }

            placed = Math.Min(limit, count);
            Put(section, slot, new ItemStack(stack.Differences, placed), width, height, rotated);
        }

        return placed == count ? TransactionRefusal.None : TransactionRefusal.StackLimit;
    }

    private TransactionRefusal PlaceAnywhere(InventorySection section, in ItemStack stack, int count, out int placed)
    {
        placed = 0;

        // A rule is the reason only when no slot takes the item.
        TransactionRefusal forbidden = TransactionRefusal.None;
        bool allowed = false;
        for (int slot = 0; slot < section.Size && placed < count; slot++)
        {
            ItemStack present = section.At(slot);
            if (!present.CanStackWith(stack) || CheckSlot(section, slot, stack) != TransactionRefusal.None)
            {
                continue;
            }

            int added = Math.Clamp(LimitOf(section, slot, stack) - present.Count, 0, count - placed);
            if (added > 0)
            {
                SetCount(section, slot, present.Count + added);
                placed += added;
            }
        }

        bool rotated = false;
        (int width, int height) = SizeOf(section, stack, ref rotated);
        for (int slot = 0; slot < section.Size && placed < count; slot++)
        {
            TransactionRefusal refusal = CheckSlot(section, slot, stack);
            if (refusal != TransactionRefusal.None)
            {
                forbidden = forbidden == TransactionRefusal.None ? refusal : forbidden;
                continue;
            }

            allowed = true;
            bool upright = section.IsInside(slot, width, height) && section.IsFree(slot, width, height);
            if (!upright && (width == height || !section.IsInside(slot, height, width) || !section.IsFree(slot, height, width)))
            {
                continue;
            }

            int added = Math.Min(LimitOf(section, slot, stack), count - placed);
            Put(section, slot, new ItemStack(stack.Differences, added), upright ? width : height, upright ? height : width, !upright);
            placed += added;
        }

        return placed == count ? TransactionRefusal.None
            : allowed || forbidden == TransactionRefusal.None ? TransactionRefusal.NoSpace
            : forbidden;
    }

    // The direction and the filters of one slot; those of the section are checked once per operation.
    private TransactionRefusal CheckSlot(InventorySection section, int slot, in ItemStack stack)
    {
        SlotRules rules = section.Layout.RulesOf(slot);
        if (!_ignoreDirections && !(rules.CanInsert ?? section.Layout.Rules.CanInsert ?? true))
        {
            return TransactionRefusal.InsertForbidden;
        }

        return rules.Takes(One(stack)) ? TransactionRefusal.None : TransactionRefusal.Filter;
    }

    private bool CanExtract(InventorySection section, int slot) =>
        _ignoreDirections || (section.Layout.RulesOf(slot).CanExtract ?? section.Layout.Rules.CanExtract ?? true);

    private (int Width, int Height) SizeOf(InventorySection section, in ItemStack stack, ref bool rotated)
    {
        if (section.Layout.Kind == SectionKind.List)
        {
            rotated = false;
            return (1, 1);
        }

        ItemSize size = _inventories.Stacks.GetSize(stack);
        rotated &= size.Width != size.Height;
        return rotated ? (size.Height, size.Width) : (size.Width, size.Height);
    }

    // Whether an identity is in the inventory that would receive it, or in another one that the transaction has changed.
    private bool IsHeld(Inventory target, UniqueItemId identity)
    {
        foreach (Inventory inventory in _touched)
        {
            if (inventory != target && Holds(inventory, identity))
            {
                return true;
            }
        }

        return Holds(target, identity);
    }

    private static bool Holds(Inventory inventory, UniqueItemId identity)
    {
        for (int i = 0; i < inventory.Sections.Count; i++)
        {
            InventorySection section = inventory.Sections[i];
            for (int slot = 0; slot < section.Size; slot++)
            {
                if (section.At(slot).Identity == identity)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private void Put(InventorySection section, int origin, in ItemStack stack, int width, int height, bool rotated)
    {
        Remember(new SlotWrite(section, origin, ItemStack.Empty, 1, 1, false));
        section.Put(origin, stack, width, height, rotated);
    }

    private void Remove(InventorySection section, int origin)
    {
        RememberPlaced(section, origin);
        section.Take(origin);
    }

    private void SetCount(InventorySection section, int origin, int count)
    {
        RememberPlaced(section, origin);
        section.SetCount(origin, count);
    }

    private void RememberPlaced(InventorySection section, int origin)
    {
        section.OriginOf(origin, out bool rotated);
        (int width, int height) = section.Footprint(origin);
        Remember(new SlotWrite(section, origin, section.At(origin), width, height, rotated));
    }

    private void Remember(in SlotWrite write)
    {
        _writes.Add(write);
        if (!_touched.Contains(write.Section.Inventory))
        {
            _touched.Add(write.Section.Inventory);
        }
    }

    // Undoes the writes down to a mark, the last first: each finds the cells as it left them.
    private void GoBack(int mark)
    {
        for (int i = _writes.Count - 1; i >= mark; i--)
        {
            _writes[i].Undo();
        }

        _writes.RemoveRange(mark, _writes.Count - mark);
    }

    // The net changes, grouped by inventory: the first write of a slot knows what it held before.
    private void CollectChanges()
    {
        foreach (Inventory inventory in _touched)
        {
            int start = _changes.Count;
            foreach (SlotWrite write in _writes)
            {
                if (write.Section.Inventory != inventory || !_seen.Add((write.Section, write.Slot)))
                {
                    continue;
                }

                ItemStack after = write.Section.At(write.Slot);
                bool rotated = false;
                if (!after.IsEmpty)
                {
                    write.Section.OriginOf(write.Slot, out rotated);
                }

                // The same stack may cover other cells, after a reload changed the size of its item.
                bool resized = !after.IsEmpty && write.Section.Footprint(write.Slot) != (write.Width, write.Height);
                if (after != write.Stack || rotated != write.IsRotated || resized)
                {
                    _changes.Add(new SlotChange(write.Section, write.Slot, write.Stack, after, rotated));
                }
            }

            if (_changes.Count > start)
            {
                _changed.Add((inventory, start, _changes.Count - start));
            }
        }
    }

    // For an insertion, only To is set; for an extraction and a rotation, only From.
    private readonly record struct Operation(Kind Kind, InventorySlot From, InventorySlot To, ItemStack Stack, int Count, TransferMode Mode, bool? Rotated, ItemFilter Filter = default);

    private readonly record struct Outcome(int Transferred, ItemStack Extracted);
}
