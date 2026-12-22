// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Nobara.Core;
using Nobara.Core.Resources;
using Nobara.Items;
using Nobara.Network;

namespace Nobara.Storage;

/// <summary>The inventories of one context.</summary>
internal sealed class Inventories(ItemStacks stacks) : IInventories
{
    private readonly Dictionary<string, SlotPredicate> _predicates = new(StringComparer.Ordinal);
    private readonly Queue<Batch> _pending = new();
    private readonly Stack<Batch> _free = new();
    private IItemRegistry _items = null!;
    private INetwork _network = null!;
    private SortedDictionary<string, InventoryLayout>? _layouts;
    private IReadOnlyList<InventoryLayout> _layoutsView = [];
    private InventoryRegistration[] _subscribers = [];
    private ulong _nextId = 1;
    private bool _delivering;

    /// <summary>Gets the replication of a server; <see langword="null"/> on a client.</summary>
    public InventoryServer? Server { get; private set; }

    /// <summary>Gets the inventories received by a client; <see langword="null"/> on a server.</summary>
    public InventoryClient? Client { get; private set; }

    public IReadOnlyCollection<Inventory> Received => Client?.Received ?? [];

    /// <summary>Gets the stacks of the context.</summary>
    public ItemStacks Stacks { get; } = stacks;

    /// <summary>Gets or sets whether a transaction is evaluated: the inventories then read as it leaves them, and may go back.</summary>
    public bool Evaluating { get; set; }

    public IReadOnlyList<InventoryLayout> Layouts
    {
        get
        {
            _ = Loaded;
            return _layoutsView;
        }
    }

    private SortedDictionary<string, InventoryLayout> Loaded =>
        _layouts ?? throw new InvalidOperationException("The layouts of the inventories are read once nobara.storage has started, after every module has initialized.");

    public void Initialize(ModuleContext context, IItemRegistry items, INetwork network)
    {
        _items = items;
        _network = network;
        var wire = new InventoryWire(network);
        if (context.Side == Side.Server)
        {
            Server = new InventoryServer(context, network, wire, this);
        }
        else
        {
            Client = new InventoryClient(context, network, wire, this);
        }
    }

    /// <summary>Removes what the service subscribed.</summary>
    public void Release()
    {
        Server?.Dispose();
        Client?.Dispose();
    }

    public InventoryView Open(Inventory inventory, NetworkConnection connection, InventoryAccess access)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(connection);
        if (Server is null)
        {
            throw new InvalidOperationException("Only a server opens an inventory to a connection; a client receives it.");
        }

        if (inventory.Owner != this)
        {
            throw new ArgumentException($"The inventory '{inventory}' belongs to another context.", nameof(inventory));
        }

        if (inventory.IsClosed)
        {
            throw new InvalidOperationException($"The inventory '{inventory}' is closed: what it belongs to is not in memory any more.");
        }

        return Server.Open(inventory, connection, access);
    }

    public bool TryGetReceived(ulong id, [NotNullWhen(true)] out Inventory? inventory)
    {
        inventory = null;
        return Client?.TryGet(id, out inventory) ?? false;
    }

    public InventoryRegistration Receive(ModuleContext module, IInventoryReceiver receiver)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(receiver);
        return Client?.AddReceiver(module, receiver) ?? throw new InvalidOperationException("Only a client receives inventories; a server opens them.");
    }

    public InventoryLayout GetLayout(string objectId) =>
        TryGetLayout(objectId, out InventoryLayout? layout) ? layout : throw new KeyNotFoundException($"No inventory layout has the identifier '{objectId}'.");

    public bool TryGetLayout(string objectId, [NotNullWhen(true)] out InventoryLayout? layout)
    {
        ArgumentNullException.ThrowIfNull(objectId);
        return Loaded.TryGetValue(objectId, out layout);
    }

    public void RegisterPredicate(ModuleContext module, string name, SlotPredicate predicate)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(predicate);
        if (_layouts is not null)
        {
            throw new InvalidOperationException($"Module '{module.Module.Id}' registers the predicate '{name}' after the layouts were read; register predicates while modules initialize.");
        }

        string prefix = module.Module.Id + ".";
        if (!name.StartsWith(prefix, StringComparison.Ordinal) || !name[prefix.Length..].Split('.').All(LayoutCheck.IsSectionName))
        {
            throw new ArgumentException($"The predicate '{name}' of module '{module.Module.Id}' must be named '{prefix}' followed by lowercase letters, digits, and underscores.", nameof(name));
        }

        if (!_predicates.TryAdd(name, predicate))
        {
            throw new ArgumentException($"The predicate '{name}' is already registered.", nameof(name));
        }
    }

    public Inventory Create(InventoryLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (_network.Role == NetworkRole.Client)
        {
            throw new InvalidOperationException("A client connected to a server receives its inventories from it.");
        }

        return new Inventory(this, TakeId(), layout);
    }

    /// <summary>Takes the identifier of the next inventory.</summary>
    public ulong TakeId() => _nextId++;

    /// <summary>Ends an inventory whose owner leaves, for its subscribers and for the clients.</summary>
    public void Close(Inventory inventory)
    {
        inventory.Close();
        Server?.CloseViews(inventory);
    }

    public InventoryTransaction CreateTransaction() => new(this);

    public InventoryRegistration Subscribe(ModuleContext module, InventoryHandler handler)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(handler);
        var registration = new InventoryRegistration(module, handler, r => _subscribers = [.. _subscribers.Where(other => other != r)]);
        _subscribers = [.. _subscribers, registration];
        return registration;
    }

    /// <summary>Reads the layouts of the resources, once every module has registered its predicates.</summary>
    /// <exception cref="InventoryLoadException">A layout cannot be loaded.</exception>
    public void Load(IReadOnlyList<InventoryDefinition> definitions)
    {
        var layouts = new SortedDictionary<string, InventoryLayout>(StringComparer.Ordinal);
        var problems = new List<InventoryProblem>();
        foreach (InventoryDefinition definition in definitions)
        {
            if (definition.Build(_items, _predicates, problems) is { } layout)
            {
                layouts.Add(definition.Data.ObjectId, layout);
            }
        }

        if (problems.Count > 0)
        {
            throw new InventoryLoadException(problems);
        }

        SetLayouts(layouts);
    }

    /// <summary>Applies reloaded layouts to the inventories created from now on; the others keep the one they have.</summary>
    public void Reload(ResourceReload reload, IReadOnlyList<InventoryDefinition> definitions)
    {
        var layouts = new SortedDictionary<string, InventoryLayout>(Loaded, StringComparer.Ordinal);
        foreach (string removed in reload.Removed)
        {
            reload.Refuse(removed, "a removed inventory layout needs a restart of the context");
        }

        foreach (ResourceData changed in reload.Added.Concat(reload.Changed))
        {
            var problems = new List<InventoryProblem>();
            InventoryDefinition definition = definitions.First(d => d.Data.ObjectId == changed.ObjectId);
            if (definition.Build(_items, _predicates, problems) is { } layout)
            {
                layouts[changed.ObjectId] = layout;
            }
            else
            {
                reload.Refuse(changed.ObjectId, string.Join("; ", problems));
            }
        }

        SetLayouts(layouts);
    }

    /// <summary>Queues the changes of one inventory for its subscribers, when there are any.</summary>
    public void Enqueue(in InventoryChanges changes)
    {
        if (_subscribers.Length == 0 && changes.Inventory.Subscribers.Length == 0)
        {
            return;
        }

        Batch batch = _free.TryPop(out Batch? pooled) ? pooled : new Batch();
        batch.Inventory = changes.Inventory;
        batch.Version = changes.Version;
        batch.Cause = changes.Cause;
        batch.Slots.AddRange(changes.Slots);
        _pending.Enqueue(batch);
    }

    /// <summary>
    /// Delivers the queued changes, in order. Called by a handler that applied
    /// a transaction, it leaves them to the delivery under way.
    /// </summary>
    public void Deliver()
    {
        if (_delivering)
        {
            return;
        }

        _delivering = true;
        try
        {
            while (_pending.TryDequeue(out Batch? batch))
            {
                var changes = new InventoryChanges(batch.Inventory!, batch.Version, batch.Cause, CollectionsMarshal.AsSpan(batch.Slots));
                foreach (InventoryRegistration subscriber in batch.Inventory!.Subscribers)
                {
                    subscriber.Notify(changes);
                }

                foreach (InventoryRegistration subscriber in _subscribers)
                {
                    subscriber.Notify(changes);
                }

                batch.Reset();
                _free.Push(batch);
            }
        }
        finally
        {
            // Only the stop of the context leaves changes behind.
            _pending.Clear();
            _delivering = false;
        }
    }

    private void SetLayouts(SortedDictionary<string, InventoryLayout> layouts)
    {
        _layouts = layouts;
        _layoutsView = [.. layouts.Values];
    }

    private sealed class Batch
    {
        public Inventory? Inventory { get; set; }

        public ulong Version { get; set; }

        public InventoryCause Cause { get; set; }

        public List<SlotChange> Slots { get; } = [];

        public void Reset()
        {
            Inventory = null;
            Cause = default;
            Slots.Clear();
        }
    }
}
