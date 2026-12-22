// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Storage;

/// <summary>Why a transaction runs, for the rules and the modules notified.</summary>
/// <param name="Name">A name that the game chooses, such as <c>example.arms.loot</c>, or <see langword="null"/> when it gives none.</param>
/// <param name="Source">Who or what acts, such as a player of the game, or <see langword="null"/>.</param>
public readonly record struct InventoryCause(string? Name, object? Source = null)
{
    /// <summary>The name of the cause, on a server, of a transaction that a client asked for. <see cref="Source"/> is its <see cref="Network.NetworkConnection"/>.</summary>
    public const string Request = "nobara.storage.request";

    /// <summary>The name of the cause, on a client, of what the server sent: the changes of others, and the return to its content after a refusal.</summary>
    public const string Received = "nobara.storage.received";
}

/// <summary>One slot that a transaction changes. A slot that ends as it started is not listed.</summary>
/// <param name="Section">The section.</param>
/// <param name="Slot">The slot, the top-left cell of the stack in a grid.</param>
/// <param name="Before">The stack placed there before, or the empty stack.</param>
/// <param name="After">The stack placed there after, or the empty stack.</param>
/// <param name="IsRotated">Whether the stack placed after is turned by 90°.</param>
public readonly record struct SlotChange(InventorySection Section, int Slot, ItemStack Before, ItemStack After, bool IsRotated);

/// <summary>What one transaction changes in one inventory. Read it during the call that receives it only.</summary>
public readonly ref struct InventoryChanges
{
    internal InventoryChanges(Inventory inventory, ulong version, InventoryCause cause, ReadOnlySpan<SlotChange> slots)
    {
        Inventory = inventory;
        Version = version;
        Cause = cause;
        Slots = slots;
    }

    /// <summary>Gets the inventory.</summary>
    public Inventory Inventory { get; }

    /// <summary>Gets the version of the inventory with these changes.</summary>
    public ulong Version { get; }

    /// <summary>Gets why the transaction runs.</summary>
    public InventoryCause Cause { get; }

    /// <summary>Gets the changed slots, at least one, in the order the transaction first changed them.</summary>
    public ReadOnlySpan<SlotChange> Slots { get; }
}

/// <summary>Accepts or refuses what a transaction makes of an inventory.</summary>
/// <param name="changes">The changes. The inventory reads as it is with them, so that a rule on its whole content, such as a weight, adds up what it holds.</param>
/// <returns><see langword="true"/> to accept; <see langword="false"/> to refuse the whole transaction.</returns>
/// <remarks>
/// It runs on the loop thread for each transaction that would change the
/// inventory, simulated or applied. It changes nothing: running a
/// transaction in it throws. An exception it throws cancels the transaction
/// and reaches the code that ran it.
/// </remarks>
public delegate bool InventoryRule(in InventoryChanges changes);

/// <summary>Receives what an applied transaction changed in one inventory.</summary>
/// <param name="changes">The changes.</param>
/// <remarks>
/// It runs on the loop thread once the whole transaction is applied. It may
/// apply other transactions: their changes are delivered after those under
/// way, in order. The inventory may then be ahead of
/// <see cref="InventoryChanges.Version"/>.
/// </remarks>
public delegate void InventoryHandler(in InventoryChanges changes);

/// <summary>An acceptance rule, a subscription, or a receiver; dispose it to remove it.</summary>
public sealed class InventoryRegistration : IDisposable
{
    private readonly ModuleContext? _module;
    private Action<InventoryRegistration>? _remove;

    internal InventoryRegistration(string name, InventoryRule rule, Action<InventoryRegistration> remove) => (Name, Rule, _remove) = (name, rule, remove);

    internal InventoryRegistration(ModuleContext module, InventoryHandler handler, Action<InventoryRegistration> remove) => (_module, Handler, _remove) = (module, handler, remove);

    internal InventoryRegistration(ModuleContext module, IInventoryReceiver receiver, Action<InventoryRegistration> remove) => (_module, Receiver, _remove) = (module, receiver, remove);

    internal InventoryRegistration(ModuleContext module, Action<InventoryRemains> destroyed, Action<InventoryRegistration> remove) => (_module, Destroyed, _remove) = (module, destroyed, remove);

    /// <summary>Gets whether the registration was removed.</summary>
    public bool IsRevoked => _remove is null;

    /// <summary>Gets the name of an acceptance rule.</summary>
    internal string? Name { get; }

    /// <summary>Gets the acceptance rule.</summary>
    internal InventoryRule? Rule { get; }

    /// <summary>Gets the handler of a subscription.</summary>
    internal InventoryHandler? Handler { get; }

    /// <summary>Gets the receiver of a client.</summary>
    internal IInventoryReceiver? Receiver { get; }

    /// <summary>Gets the handler of the inventories whose owner is destroyed.</summary>
    internal Action<InventoryRemains>? Destroyed { get; }

    /// <summary>Removes the rule or the subscription: it is not called any more.</summary>
    public void Dispose()
    {
        Action<InventoryRegistration>? remove = _remove;
        _remove = null;
        remove?.Invoke(this);
    }

    /// <summary>Calls the handler; what it throws follows the error policy of its module.</summary>
    internal void Notify(in InventoryChanges changes)
    {
        if (!IsCallable)
        {
            return;
        }

        try
        {
            Handler!(changes);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _module!.ReportFault(exception);
        }
    }

    /// <summary>Gives the handler what is left of an inventory; what it throws follows the error policy of its module.</summary>
    internal void Notify(InventoryRemains remains)
    {
        if (!IsCallable)
        {
            return;
        }

        try
        {
            Destroyed!(remains);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _module!.ReportFault(exception);
        }
    }

    /// <summary>Tells the receiver one thing; what it throws follows the error policy of its module.</summary>
    internal void Notify(in ReceiverEvent told)
    {
        if (!IsCallable)
        {
            return;
        }

        try
        {
            switch (told.Kind)
            {
                case ReceiverEventKind.Opened:
                    Receiver!.OnOpened(told.Inventory!);
                    break;
                case ReceiverEventKind.Closed:
                    Receiver!.OnClosed(told.Inventory!);
                    break;
                default:
                    Receiver!.OnRequestSettled(told.Request, told.Accepted);
                    break;
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _module!.ReportFault(exception);
        }
    }

    private bool IsCallable => !IsRevoked && _module!.IsModuleActive(_module.Module.Id);
}
