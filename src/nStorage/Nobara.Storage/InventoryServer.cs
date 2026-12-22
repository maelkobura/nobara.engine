// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Network;

namespace Nobara.Storage;

/// <summary>
/// The replication of the inventories of a server: it sends those that are
/// open to a connection, slot by slot, and applies the transactions that
/// their clients ask for, in the order they arrive.
/// </summary>
internal sealed class InventoryServer : IDisposable
{
    private readonly ModuleContext _context;
    private readonly INetwork _network;
    private readonly InventoryWire _wire;
    private readonly Inventories _inventories;
    private readonly Logger _logger;
    private readonly InventoryTransaction _transaction;
    private readonly byte[] _buffer = new byte[InventoryWire.MaxChangeSize];
    private readonly Dictionary<ReplicatedObjectId, InventoryViews> _views = [];
    private readonly HashSet<string> _reduced = new(StringComparer.Ordinal);
    private readonly List<IDisposable> _subscriptions = [];
    private readonly InventoryTransaction.InventoryOf _inventoryOf;
    private NetworkConnection? _sender;

    public InventoryServer(ModuleContext context, INetwork network, InventoryWire wire, Inventories inventories)
    {
        _context = context;
        _network = network;
        _wire = wire;
        _inventories = inventories;
        _logger = context.Logger;
        _transaction = inventories.CreateTransaction();
        _inventoryOf = Find;
        _subscriptions.Add(network.Objects.HandleIntents(context, wire.Request, OnRequest));
        _subscriptions.Add(network.SubscribeConnections(context, OnConnection));
    }

    /// <summary>Gets the number of replicated objects; internal for the tests.</summary>
    internal int ObjectCount => _views.Count;

    public InventoryView Open(Inventory inventory, NetworkConnection connection, InventoryAccess access)
    {
        RequireIdle();
        InventoryViews views = inventory.Views ??= new InventoryViews(inventory);
        views.Viewers.RemoveAll(static v => v.IsRevoked);
        InventoryViews.Viewer? viewer = views.Viewers.Find(v => v.Connection == connection);
        bool added = viewer is null;
        viewer ??= new InventoryViews.Viewer(connection) { Others = inventory.Version };
        viewer.Add(access, 1);
        try
        {
            Refresh(views, viewer);
        }
        catch
        {
            viewer.Add(access, -1);
            Sweep(views);
            throw;
        }

        if (added)
        {
            views.Viewers.Add(viewer);
        }

        return new InventoryView(this, inventory, viewer, access);
    }

    public void Close(Inventory inventory, InventoryViews.Viewer viewer, InventoryAccess access)
    {
        RequireIdle();
        InventoryViews views = inventory.Views!;
        viewer.Add(access, -1);
        if (viewer.HasViews)
        {
            Refresh(views, viewer);
            return;
        }

        viewer.Subscription!.Dispose();
        views.Viewers.Remove(viewer);
        Sweep(views);
    }

    /// <summary>Ends every view of an inventory.</summary>
    public void CloseViews(Inventory inventory)
    {
        if (inventory.Views is not { } views)
        {
            return;
        }

        RequireIdle();
        foreach (InventoryViews.Viewer viewer in views.Viewers)
        {
            viewer.Subscription?.Dispose();
        }

        views.Viewers.Clear();
        Sweep(views);
    }

    /// <summary>Sends the changes of an applied transaction to those who receive the inventory.</summary>
    public void Publish(in InventoryChanges changes, InventoryTransaction transaction)
    {
        if (changes.Inventory.Views is not { } views)
        {
            return;
        }

        foreach (InventoryViews.Viewer viewer in views.Viewers)
        {
            if (transaction != _transaction || viewer.Connection != _sender)
            {
                viewer.Others = changes.Version;
            }
        }

        Publish(changes, views.Whole, whole: true);
        Publish(changes, views.Partial, whole: false);
    }

    public void Dispose()
    {
        foreach (IDisposable subscription in _subscriptions)
        {
            subscription.Dispose();
        }

        _subscriptions.Clear();
    }

    /// <summary>Subscribes a viewer to the object of its widest access; when it changes, the client receives the other one before the end of the first.</summary>
    private void Refresh(InventoryViews views, InventoryViews.Viewer viewer)
    {
        bool whole = viewer.IsOwner || !views.Hides;
        ReplicatedByteObject target = ObjectOf(views, whole);
        if (viewer.Subscription is { IsRevoked: false } current && current.Object == target)
        {
            return;
        }

        ObjectSubscription? old = viewer.Subscription;
        viewer.Subscription = target.Subscribe(viewer.Connection);
        old?.Dispose();
        Sweep(views);
    }

    private ReplicatedByteObject ObjectOf(InventoryViews views, bool whole)
    {
        if ((whole ? views.Whole : views.Partial) is { IsDisposed: false } alive)
        {
            return alive;
        }

        // A new session disposed the objects of the last one.
        foreach ((ReplicatedObjectId id, InventoryViews other) in _views)
        {
            if (other.Whole is not { IsDisposed: false } && other.Partial is not { IsDisposed: false })
            {
                _views.Remove(id);
            }
        }

        ReplicatedByteObject created = _network.Objects.Create(_context, _wire.Inventory, (_, initial) => WriteState(views.Inventory, whole, initial));
        _views[created.Id] = views;
        if (whole)
        {
            views.Whole = created;
        }
        else
        {
            views.Partial = created;
        }

        return created;
    }

    /// <summary>Disposes the objects of an inventory that nobody receives any more, so that nNetwork holds nothing of it.</summary>
    private void Sweep(InventoryViews views)
    {
        if (views.Whole is { Subscribers.Count: 0 } whole)
        {
            Forget(whole.Id, views);
            whole.Dispose();
            views.Whole = null;
        }

        if (views.Partial is { Subscribers.Count: 0 } partial)
        {
            Forget(partial.Id, views);
            partial.Dispose();
            views.Partial = null;
        }
    }

    // The identifiers start again with each session: that of an object disposed with the last one may name another inventory.
    private void Forget(ReplicatedObjectId id, InventoryViews views)
    {
        if (_views.TryGetValue(id, out InventoryViews? current) && current == views)
        {
            _views.Remove(id);
        }
    }

    private void OnConnection(NetworkConnection connection)
    {
        if (connection.State != ConnectionState.Disconnected)
        {
            return;
        }

        foreach (InventoryViews views in _views.Values.Distinct().ToArray())
        {
            if (views.Viewers.RemoveAll(static v => v.IsRevoked) > 0)
            {
                Sweep(views);
            }
        }
    }

    private void RequireIdle()
    {
        if (_inventories.Evaluating)
        {
            throw new InvalidOperationException("A transaction is being evaluated; a predicate or an acceptance rule neither opens nor closes an inventory.");
        }
    }

    private void WriteState(Inventory inventory, bool whole, InitialBytes initial)
    {
        var writer = new BitWriter(_buffer);
        writer.WriteVarUInt64(inventory.Id);
        writer.WriteVarUInt64(inventory.Version);
        writer.WriteBool(whole);
        writer.WriteVarUInt32((uint)inventory.Sections.Count);
        writer.WriteString(inventory.Layout.ObjectId, InventoryWire.MaxNameBytes);
        initial.SetState(Written(ref writer, inventory));
        foreach (InventorySection section in inventory.Sections)
        {
            SectionLayout layout = section.Layout;
            writer = Start(InventoryWireRecord.Section);
            writer.WriteBool(layout.Kind == SectionKind.Grid);
            writer.WriteBool(layout.OwnerOnly);
            writer.WriteVarUInt32((uint)layout.Width);
            writer.WriteVarUInt32((uint)layout.Height);
            writer.WriteString(layout.Name, InventoryWire.MaxNameBytes);
            initial.Add(Written(ref writer, inventory));
        }

        foreach (InventorySection section in inventory.Sections)
        {
            if (!whole && section.Layout.OwnerOnly)
            {
                continue;
            }

            foreach (PlacedStack placed in section.Stacks)
            {
                initial.Add(WritePut(section, placed));
            }
        }
    }

    private void Publish(in InventoryChanges changes, ReplicatedByteObject? target, bool whole)
    {
        if (target is null or { IsDisposed: true } or { Subscribers.Count: 0 })
        {
            return;
        }

        // In a grid, a stack may take the cells that another one leaves: all leave first.
        foreach (SlotChange change in changes.Slots)
        {
            if ((whole || !change.Section.Layout.OwnerOnly) && !change.Before.IsEmpty
                && (change.After.IsEmpty || change.Section.Layout.Kind == SectionKind.Grid))
            {
                BitWriter writer = Start(InventoryWireRecord.Clear);
                writer.WriteVarUInt32((uint)change.Section.Index);
                writer.WriteVarUInt32((uint)change.Slot);
                target.Publish(writer.WrittenSpan);
            }
        }

        foreach (SlotChange change in changes.Slots)
        {
            if ((whole || !change.Section.Layout.OwnerOnly) && !change.After.IsEmpty)
            {
                (int width, int height) = change.Section.Footprint(change.Slot);
                target.Publish(WritePut(change.Section, new PlacedStack(change.Slot, change.After, change.IsRotated, width, height)));
            }
        }

        BitWriter version = Start(InventoryWireRecord.Version);
        version.WriteVarUInt64(changes.Version);
        target.Publish(version.WrittenSpan);
    }

    private ReadOnlySpan<byte> WritePut(InventorySection section, scoped in PlacedStack placed)
    {
        if (ItemStacks.IsSerializable(placed.Stack) && TryWritePut(section, placed, placed.Stack, out ReadOnlySpan<byte> bytes))
        {
            return bytes;
        }

        if (_reduced.Add(placed.Stack.Item.ObjectId))
        {
            _logger.Warning($"A stack of '{placed.Stack.Item.ObjectId}' in {section.Inventory} is sent to the clients with the default components of its item: one of its components has no protobuf message or cannot be written, or they take more than {InventoryWire.MaxChangeSize} bytes.");
        }

        ItemStack reduced = _inventories.Stacks.WithoutDifferences(placed.Stack);
        return TryWritePut(section, placed, reduced, out bytes)
            ? bytes
            : throw new InvalidOperationException($"The stack {placed.Stack} cannot be sent.");
    }

    // The converter of a component is code of a module: the transaction is applied already, so its failure only loses the differences.
    private bool TryWritePut(InventorySection section, scoped in PlacedStack placed, scoped in ItemStack stack, out ReadOnlySpan<byte> bytes)
    {
        BitWriter writer = Start(InventoryWireRecord.Put);
        writer.WriteVarUInt32((uint)section.Index);
        writer.WriteVarUInt32((uint)placed.Slot);
        if (section.Layout.Kind == SectionKind.Grid)
        {
            writer.WriteBool(placed.IsRotated);
            writer.WriteVarUInt32((uint)placed.Width);
            writer.WriteVarUInt32((uint)placed.Height);
        }

        try
        {
            _inventories.Stacks.WriteToClients(ref writer, stack);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException && !stack.Differences.IsDefault)
        {
            _logger.Error($"The components of {stack} cannot be written: {exception}");
            bytes = default;
            return false;
        }

        bytes = writer.HasError ? default : _buffer.AsSpan(0, writer.BytesWritten);
        return !writer.HasError;
    }

    private BitWriter Start(InventoryWireRecord kind)
    {
        var writer = new BitWriter(_buffer);
        writer.WriteBits((ulong)kind, 2);
        return writer;
    }

    private ReadOnlySpan<byte> Written(ref BitWriter writer, Inventory inventory) =>
        !writer.HasError ? _buffer.AsSpan(0, writer.BytesWritten)
            : throw new InvalidOperationException($"The layout of {inventory} cannot be sent: a name has more than {InventoryWire.MaxNameBytes} bytes.");

    private IntentOutcome OnRequest(NetworkConnection sender, ReplicatedObject target, ReadOnlySpan<byte> request)
    {
        _transaction.Clear();
        _sender = sender;
        try
        {
            var reader = new BitReader(request);
            IntentOutcome outcome = _transaction.Read(ref reader, _inventoryOf);
            if (outcome != IntentOutcome.Accepted)
            {
                return outcome;
            }

            return _transaction.Apply(new InventoryCause(InventoryCause.Request, sender)).IsAccepted ? IntentOutcome.Accepted : IntentOutcome.Refused;
        }
        finally
        {
            _sender = null;
            _transaction.Clear();
        }
    }

    // The inventories that the sender receives, and nothing else.
    private Inventory? Find(ReplicatedObjectId id, out bool whole, out ulong others)
    {
        whole = false;
        others = 0;
        if (!_views.TryGetValue(id, out InventoryViews? views))
        {
            return null;
        }

        whole = views.Whole is { IsDisposed: false } all && all.Id == id;
        ReplicatedByteObject? target = whole ? views.Whole : views.Partial;
        if (target is not { IsDisposed: false } || target.Id != id || !target.IsSubscribed(_sender!))
        {
            return null;
        }

        foreach (InventoryViews.Viewer viewer in views.Viewers)
        {
            if (viewer.Connection == _sender)
            {
                others = viewer.Others;
            }
        }

        return views.Inventory;
    }
}
