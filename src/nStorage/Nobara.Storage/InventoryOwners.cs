// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;
using Nobara.Context;
using Nobara.Core;

namespace Nobara.Storage;

/// <summary>
/// The inventories that belong to something, on a server. What a kind of
/// owner needs of another module is in a class of its own, created only when
/// that module is active.
/// </summary>
internal sealed class InventoryOwners(Inventories inventories) : IInventoryOwners
{
    private const string SavedRule = "nobara.storage.saved";

    private static readonly InventoryRule s_savedRule = AcceptSaved;

    private readonly IInventoryOwnerKind?[] _kinds = new IInventoryOwnerKind?[(int)InventoryOwnerKind.Key + 1];
    private readonly HashSet<InventoryHolder> _open = [];
    private readonly List<Action> _marks = [];
    private readonly List<InventoryRemains> _destroyed = [];
    private readonly List<IDisposable> _subscriptions = [];
    private InventoryRegistration[] _handlers = [];
    private ModuleContext _context = null!;
    private IWorldSessions _sessions = null!;
    private bool _posted;

    /// <summary>Gets the inventories of the context.</summary>
    public Inventories Inventories { get; } = inventories;

    /// <summary>Gets or sets whether a save keeps the inventories: a stack that it cannot write is then refused.</summary>
    public bool IsSaved { get; set; }

    public void Initialize(ModuleContext context)
    {
        _context = context;
        _sessions = context.Resolve<IWorldSessions>();

        // Before the last capture of nSave, which hears of the end after the modules that depend on it.
        _subscriptions.Add(_sessions.SubscribeEnding(context, _ => Flush()));
        _subscriptions.Add(_sessions.SubscribeEnded(context, _ => Clear()));
        _subscriptions.Add(_sessions.RegisterWorldStateCounter(context, "inventories in use", () => _open.Count));
    }

    public void Add(InventoryOwnerKind kind, IInventoryOwnerKind owners) => _kinds[(int)kind] = owners;

    public void Release()
    {
        foreach (IDisposable subscription in _subscriptions)
        {
            subscription.Dispose();
        }

        _subscriptions.Clear();
    }

    public bool Supports(InventoryOwnerKind kind) => (uint)kind < (uint)_kinds.Length && _kinds[(int)kind] is not null;

    public InventoryLayout? GetLayout(InventoryOwner owner) => KindOf(owner).LayoutOf(owner);

    public bool TryGet(InventoryOwner owner, [NotNullWhen(true)] out Inventory? inventory)
    {
        IInventoryOwnerKind kind = OpenKindOf(owner);
        InventoryHolder? holder = kind.Find(owner);
        inventory = holder?.Inventory;
        if (holder is null || inventory is not null)
        {
            return inventory is not null;
        }

        if ((kind.LayoutOf(owner) ?? Recorded(holder)) is not { } layout)
        {
            return false;
        }

        inventory = Open(kind, holder, layout);
        return true;
    }

    public Inventory GetOrCreate(InventoryOwner owner, InventoryLayout? layout = null)
    {
        IInventoryOwnerKind kind = OpenKindOf(owner);
        InventoryHolder? holder = kind.Find(owner);
        if (holder?.Inventory is { } inventory)
        {
            return inventory;
        }

        layout ??= kind.LayoutOf(owner) ?? Recorded(holder)
            ?? throw new InvalidOperationException($"Nothing gives the layout of the inventory of {owner}: name it in the definition of the owner, or give it to GetOrCreate.");
        return Open(kind, holder ?? kind.Attach(owner), layout);
    }

    public bool Destroy(InventoryOwner owner)
    {
        IInventoryOwnerKind kind = KindOf(owner);
        if (owner.Kind is not (InventoryOwnerKind.Player or InventoryOwnerKind.Key))
        {
            throw new ArgumentException($"The inventory of {owner} goes with its owner.", nameof(owner));
        }

        _ = OpenKindOf(owner);
        if (kind.Find(owner) is not NamedInventories.Holder holder)
        {
            return false;
        }

        holder.Remove();
        OnDestroyed(holder, owner, place: null);
        return true;
    }

    public InventoryRegistration SubscribeDestroyed(ModuleContext module, Action<InventoryRemains> handler)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(handler);
        var registration = new InventoryRegistration(module, handler, r => _handlers = [.. _handlers.Where(other => other != r)]);
        _handlers = [.. _handlers, registration];
        return registration;
    }

    /// <summary>Closes the inventory of a holder that leaves memory: its owner keeps the content.</summary>
    public void OnUnloaded(InventoryHolder holder)
    {
        if (holder.Inventory is { } inventory && _open.Remove(holder))
        {
            Inventories.Close(inventory);
        }
    }

    /// <summary>Closes the inventory of a holder whose owner is no more, and keeps its content for the subscribers.</summary>
    public void OnDestroyed(InventoryHolder holder, InventoryOwner owner, InventoryPlace? place)
    {
        OnUnloaded(holder);

        // As a session ends, the modules destroy what they made, and the save holds it.
        if (_sessions.State is not (SessionState.Active or SessionState.Starting))
        {
            return;
        }

        List<ItemStack> stacks = _handlers.Length > 0 ? holder.ReadStacks(Inventories.Stacks, _context.Logger) : [];

        // A split asked before the block broke has a copy of the block, with this holder: the items are given once.
        holder.Empty();
        if (stacks.Count > 0)
        {
            _destroyed.Add(new InventoryRemains(owner, place, stacks.AsReadOnly()));
            Post();
        }
    }

    /// <summary>Runs an action at the start of the next frame, outside any tick and before nSave looks at what changed: a write that a tick system may not have declared.</summary>
    public void MarkLater(Action mark)
    {
        _marks.Add(mark);
        Post();
    }

    /// <summary>Gives the contents of the destroyed owners to the subscribers, then runs what was put off. Call it outside any tick.</summary>
    public void Flush()
    {
        _posted = false;

        // By index: a handler may destroy other owners, which come after.
        for (int i = 0; i < _destroyed.Count; i++)
        {
            foreach (InventoryRegistration handler in _handlers)
            {
                handler.Notify(_destroyed[i]);
            }
        }

        _destroyed.Clear();
        foreach (Action mark in _marks)
        {
            mark();
        }

        _marks.Clear();
    }

    private static bool AcceptSaved(in InventoryChanges changes)
    {
        foreach (SlotChange slot in changes.Slots)
        {
            if (!slot.After.IsEmpty && !ItemStacks.IsSerializable(slot.After))
            {
                return false;
            }
        }

        return true;
    }

    private IInventoryOwnerKind KindOf(in InventoryOwner owner) =>
        Supports(owner.Kind) ? _kinds[(int)owner.Kind]! : throw new InvalidOperationException($"No inventory can belong to {owner}: the module that holds it is not in the distribution.");

    // The save gives the inventories of the world as the session loads: one made before would replace them.
    private IInventoryOwnerKind OpenKindOf(in InventoryOwner owner)
    {
        IInventoryOwnerKind kind = KindOf(owner);
        return owner.Kind != InventoryOwnerKind.Key || _sessions.State is SessionState.Active or SessionState.Ending
            ? kind
            : throw new InvalidOperationException($"There is no {owner} yet: the inventories of the world are there once the session started.");
    }

    private InventoryLayout? Recorded(InventoryHolder? holder) =>
        holder is { RecordedLayout: { Length: > 0 } id } && Inventories.TryGetLayout(id, out InventoryLayout? layout) ? layout : null;

    private Inventory Open(IInventoryOwnerKind kind, InventoryHolder holder, InventoryLayout layout)
    {
        Inventory inventory = holder.Open(Inventories, layout, _context.Logger);
        if (IsSaved)
        {
            inventory.AddRule(SavedRule, s_savedRule);
        }

        _open.Add(holder);
        kind.OnOpened(holder);
        return inventory;
    }

    private void Post()
    {
        if (!_posted)
        {
            _posted = true;
            _context.Post(static state => ((InventoryOwners)state!).Flush(), this);
        }
    }

    private void Clear()
    {
        foreach (InventoryHolder holder in _open)
        {
            Inventories.Close(holder.Inventory!);
        }

        _open.Clear();
        _marks.Clear();
        _destroyed.Clear();
        foreach (IInventoryOwnerKind? kind in _kinds)
        {
            kind?.Clear();
        }
    }
}
