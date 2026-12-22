// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Network;

namespace Nobara.Storage;

/// <summary>
/// The inventories that a client receives, and its predictions on them.
/// </summary>
/// <remarks>
/// <para>
/// A prediction is written in the inventories, like any transaction, and
/// what it replaced is kept: the provisional layer. What the server sends in
/// one of its frames is applied as a whole: the layer is taken off, the
/// changes are written, the requests settled leave the list, and those that
/// still wait run again on the new content. One that no longer passes shows
/// nothing, and stays until the server answers. The subscribers hear the net
/// difference between what was shown and what is, so nothing at all when the
/// server did what was predicted.
/// </para>
/// </remarks>
internal sealed class InventoryClient : IReplicatedByteObjectReceiver, IDisposable
{
    /// <summary>The most requests that wait for an answer; past it, a transaction is refused.</summary>
    public const int MaxPending = 64;

    /// <summary>How long a request waits for its answer before the content of the server is shown.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private readonly INetwork _network;
    private readonly InventoryWire _wire;
    private readonly Inventories _inventories;
    private readonly Logger _logger;
    private readonly NetworkSubscription _subscription;
    private readonly byte[] _buffer = new byte[InventoryWire.MaxRequestSize];
    private readonly InventoryTransaction.ObjectOf _objectOf;

    // What nNetwork received, decoded; the first _complete entries are whole frames.
    private readonly List<Entry> _entries = [];
    private readonly Dictionary<ReplicatedObjectId, Opening> _opening = [];
    private readonly Dictionary<ReplicatedObjectId, InventoryLayout> _layouts = [];
    private int _complete;

    private readonly Dictionary<ReplicatedObjectId, Inventory> _byObject = [];
    private readonly Dictionary<ulong, Held> _byId = [];
    private readonly Dictionary<ulong, Inventory> _received = [];

    // The requests in the order they were made, and the writes of their predictions.
    private readonly List<Pending> _pending = [];
    private readonly Stack<Pending> _free = new();
    private readonly List<SlotWrite> _layer = [];
    private double _now;
    private double _allowed = MaxPending;

    // What the slots showed before the frame under way, each once.
    private readonly List<SlotWrite> _shown = [];
    private readonly HashSet<(InventorySection Section, int Slot)> _seen = [];
    private readonly List<Inventory> _touched = [];
    private readonly HashSet<Inventory> _fresh = [];
    private readonly List<SlotChange> _changes = [];

    private readonly Queue<ReceiverEvent> _events = new();
    private readonly Queue<ReceiverEvent> _settled = new();
    private InventoryRegistration[] _receivers = [];
    private bool _telling;

    public InventoryClient(ModuleContext context, INetwork network, InventoryWire wire, Inventories inventories)
    {
        _network = network;
        _wire = wire;
        _inventories = inventories;
        _logger = context.Logger;
        _objectOf = inventory => _byId[inventory.Id].Object;
        _subscription = network.Objects.Receive(context, wire.Inventory, this);
    }

    /// <summary>What an entry says.</summary>
    private enum EntryKind
    {
        Opened,
        Closed,
        Clear,
        Put,
        Version,
        Settled,
    }

    public IReadOnlyCollection<Inventory> Received => _received.Values;

    /// <summary>Gets the types on the wire; internal for the tests.</summary>
    internal InventoryWire Wire => _wire;

    /// <summary>Gets the number of requests that wait for an answer; internal for the tests.</summary>
    internal int PendingCount => _pending.Count;

    public bool TryGet(ulong id, [NotNullWhen(true)] out Inventory? inventory) => _received.TryGetValue(id, out inventory);

    public InventoryRegistration AddReceiver(ModuleContext module, IInventoryReceiver receiver)
    {
        var registration = new InventoryRegistration(module, receiver, r => _receivers = [.. _receivers.Where(other => other != r)]);
        _receivers = [.. _receivers, registration];
        return registration;
    }

    public void Dispose() => _subscription.Dispose();

    /// <summary>Sends a transaction that the client just evaluated, and keeps it with what its writes replaced.</summary>
    /// <returns>The number of the request, or 0 when it cannot be sent.</returns>
    public uint Predict(InventoryTransaction transaction, List<SlotWrite> writes, InventoryCause cause)
    {
        if (_pending.Count >= MaxPending || _allowed < 1)
        {
            return 0;
        }

        var writer = new BitWriter(_buffer);
        ReplicatedObjectId target = transaction.Write(ref writer, _objectOf);
        if (writer.HasError)
        {
            throw new InvalidOperationException("The transaction does not fit in a request.");
        }

        uint request = _network.Objects.SendIntent(_wire.Request, target, _buffer.AsSpan(0, writer.BytesWritten));
        if (request == 0)
        {
            return 0;
        }

        _allowed--;
        Pending pending = _free.TryPop(out Pending? pooled) ? pooled : new Pending(_inventories.CreateTransaction());
        pending.Request = request;
        pending.Deadline = _now + Timeout.TotalSeconds;
        pending.Cause = cause;
        pending.Transaction.CopyFrom(transaction);
        _pending.Add(pending);
        _layer.AddRange(writes);
        return request;
    }

    /// <summary>Drops the requests that waited too long; runs once a frame, after the receipt.</summary>
    public void Update(TimeSpan delta)
    {
        _now += delta.TotalSeconds;
        _allowed = Math.Min(MaxPending, _allowed + (delta.TotalSeconds * InventoryWire.RequestsPerSecond));

        // They wait in the order they were made, so the oldest come first.
        int expired = 0;
        while (expired < _pending.Count && _pending[expired].Deadline <= _now)
        {
            _logger.Debug($"Inventory request {_pending[expired].Request} was not answered in {Timeout.TotalSeconds} seconds: the content of the server is shown.");
            _settled.Enqueue(new ReceiverEvent(ReceiverEventKind.Settled, null, _pending[expired].Request));
            Recycle(_pending[expired]);
            expired++;
        }

        _pending.RemoveRange(0, expired);
        if (expired > 0 || _complete > 0 || (_pending.Count > 0 && !IsConnected))
        {
            Apply();
        }
    }

    public void OnSubscribed(ReplicatedObjectId id, ReadOnlySpan<byte> state)
    {
        var reader = new BitReader(state);
        ulong inventory = reader.ReadVarUInt64();
        ulong version = reader.ReadVarUInt64();
        bool whole = reader.ReadBool();
        uint sections = reader.ReadVarUInt32();
        string layout = reader.ReadString(InventoryWire.MaxNameBytes);
        if (reader.HasError || inventory == 0 || sections is 0 or > InventoryLayout.MaxSlots)
        {
            _logger.Error($"The server sent an inventory that cannot be read ({id}); it is ignored.");
            return;
        }

        _opening[id] = new Opening(inventory, version, whole, layout, (int)sections);
    }

    public void OnChanged(ReplicatedObjectId id, ReadOnlySpan<byte> change) => Decode(id, change);

    [AllocatingWork("Reading the components of a stack, or a layout, creates them; a stack without differences allocates nothing.")]
    private void Decode(ReplicatedObjectId id, ReadOnlySpan<byte> change)
    {
        var reader = new BitReader(change);
        var kind = (InventoryWireRecord)reader.ReadBits(2);
        if (kind == InventoryWireRecord.Section)
        {
            ReadSection(id, ref reader);
            return;
        }

        var entry = new Entry { Kind = EntryKind.Version, Object = id };
        if (kind == InventoryWireRecord.Version)
        {
            entry.Version = reader.ReadVarUInt64();
        }
        else
        {
            entry.Kind = kind == InventoryWireRecord.Put ? EntryKind.Put : EntryKind.Clear;
            entry.Section = (int)Math.Min(reader.ReadVarUInt32(), int.MaxValue);
            entry.Slot = (int)Math.Min(reader.ReadVarUInt32(), int.MaxValue);
            if (kind == InventoryWireRecord.Put && !ReadStack(ref reader, ref entry))
            {
                reader.Fail();
            }
        }

        if (reader.HasError)
        {
            _logger.Error($"The server sent a change of an inventory that cannot be read ({id}); it is ignored.");
            return;
        }

        _entries.Add(entry);
    }

    public void OnUnsubscribed(ReplicatedObjectId id)
    {
        _opening.Remove(id);
        _layouts.Remove(id);
        _entries.Add(new Entry { Kind = EntryKind.Closed, Object = id });
    }

    public void OnIntentSettled(ReplicatedObjectId id, uint request, bool accepted) =>
        _entries.Add(new Entry { Kind = EntryKind.Settled, Object = id, Version = request, Flag = accepted });

    public void OnFrameReceived()
    {
        _complete = _entries.Count;
        if (_complete > 0)
        {
            Apply();
        }
    }

    private void ReadSection(ReplicatedObjectId id, ref BitReader reader)
    {
        if (!_opening.TryGetValue(id, out Opening? opening))
        {
            return;
        }

        bool grid = reader.ReadBool();
        bool ownerOnly = reader.ReadBool();
        int width = (int)Math.Min(reader.ReadVarUInt32(), int.MaxValue);
        int height = (int)Math.Min(reader.ReadVarUInt32(), int.MaxValue);
        string name = reader.ReadString(InventoryWire.MaxNameBytes);
        try
        {
            opening.Sections.Add(grid ? SectionLayout.Grid(name, width, height, ownerOnly: ownerOnly) : SectionLayout.List(name, width, ownerOnly: ownerOnly));
            if (opening.Sections.Count == opening.Count)
            {
                _opening.Remove(id);
                opening.Layout = LayoutOf(opening);
                _layouts[id] = opening.Layout;
                _entries.Add(new Entry { Kind = EntryKind.Opened, Object = id, Opening = opening });
            }
        }
        catch (ArgumentException exception)
        {
            _opening.Remove(id);
            _logger.Error($"The server sent the layout of an inventory that is not valid ({id}); it is ignored: {exception.Message}");
        }
    }

    // The layout of the resource of this client, with its rules, when it has the shape that the server sent. A reload
    // may have changed it on one side, and a layout from code has no name: the client then predicts without rules.
    private InventoryLayout LayoutOf(Opening opening)
    {
        if (opening.LayoutId.Length > 0 && _inventories.TryGetLayout(opening.LayoutId, out InventoryLayout? known) && SameShape(known.Sections, opening.Sections))
        {
            return known;
        }

        return new InventoryLayout(opening.Sections);
    }

    private static bool SameShape(IReadOnlyList<SectionLayout> left, IReadOnlyList<SectionLayout> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (int i = 0; i < left.Count; i++)
        {
            if (left[i].Name != right[i].Name || left[i].Kind != right[i].Kind || left[i].Width != right[i].Width || left[i].Height != right[i].Height || left[i].OwnerOnly != right[i].OwnerOnly)
            {
                return false;
            }
        }

        return true;
    }

    private bool ReadStack(ref BitReader reader, ref Entry entry)
    {
        (entry.Width, entry.Height) = (1, 1);

        // The shape of the section says whether the placement follows; the inventory may still be opening.
        if (!_layouts.TryGetValue(entry.Object, out InventoryLayout? layout) || entry.Section >= layout.Sections.Count)
        {
            return false;
        }

        if (layout.Sections[entry.Section].Kind == SectionKind.Grid)
        {
            entry.Flag = reader.ReadBool();
            entry.Width = (int)Math.Min(reader.ReadVarUInt32(), InventoryLayout.MaxSlots);
            entry.Height = (int)Math.Min(reader.ReadVarUInt32(), InventoryLayout.MaxSlots);
        }

        return _inventories.Stacks.TryRead(ref reader, _network.Connections[0], anyCount: true, out entry.Stack) && !entry.Stack.IsEmpty && entry.Width > 0 && entry.Height > 0;
    }

    /// <summary>Applies the whole frames received, under the predictions, then tells what changed.</summary>
    [AllocatingWork("A list grows until it holds the changes of the largest frame, and an opened inventory is created.")]
    private void Apply()
    {
        if (_inventories.Evaluating)
        {
            // A rule closed the connection: the next update applies it.
            return;
        }

        _inventories.Evaluating = true;
        try
        {
            RollBack();
            for (int i = 0; i < _complete; i++)
            {
                Apply(_entries[i]);
            }

            _entries.RemoveRange(0, _complete);
            _complete = 0;
            if (!IsConnected)
            {
                // Without a server, no answer comes.
                _pending.ForEach(Recycle);
                _pending.Clear();
            }

            Replay();
        }
        finally
        {
            _inventories.Evaluating = false;
        }

        Tell();
    }

    private void RollBack()
    {
        for (int i = _layer.Count - 1; i >= 0; i--)
        {
            Note(_layer[i].Section, _layer[i].Slot);
            _layer[i].Undo();
            _layer[i].Section.Inventory.Version = _layer[i].Section.Inventory.ReceivedVersion;
        }

        _layer.Clear();
    }

    private void Replay()
    {
        foreach (Pending pending in _pending)
        {
            int start = _layer.Count;
            try
            {
                pending.Transaction.Replay(pending.Cause, _layer);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // A rule or a predicate of the game failed: the prediction shows nothing, and the server decides.
                _logger.Error($"Inventory request {pending.Request} cannot be predicted again: {exception}");
            }

            for (int i = start; i < _layer.Count; i++)
            {
                Note(_layer[i]);
            }
        }
    }

    private void Apply(in Entry entry)
    {
        switch (entry.Kind)
        {
            case EntryKind.Opened:
                Open(entry.Object, entry.Opening!);
                return;
            case EntryKind.Settled:
                Settle((uint)entry.Version, entry.Flag);
                return;
        }

        if (!_byObject.TryGetValue(entry.Object, out Inventory? inventory))
        {
            return;
        }

        switch (entry.Kind)
        {
            case EntryKind.Closed:
                _byObject.Remove(entry.Object);
                Close(inventory);
                return;
            case EntryKind.Version:
                inventory.ReceivedVersion = entry.Version;
                inventory.Version = entry.Version;
                return;
        }

        InventorySection? section = entry.Section < inventory.Sections.Count ? inventory.Sections[entry.Section] : null;
        if (section is null || entry.Slot >= section.Size || !section.IsInside(entry.Slot, entry.Width, entry.Height))
        {
            _logger.Error($"The server sent a slot that {inventory} does not have; it is ignored.");
            return;
        }

        Note(section, entry.Slot);
        if (!section.At(entry.Slot).IsEmpty)
        {
            section.Take(entry.Slot);
        }

        if (entry.Kind != EntryKind.Put)
        {
            return;
        }

        if (!section.IsFree(entry.Slot, entry.Width, entry.Height))
        {
            _logger.Error($"The server placed a stack over another one in {inventory}; it is ignored.");
            return;
        }

        section.Put(entry.Slot, entry.Stack, entry.Width, entry.Height, entry.Flag);
    }

    private void Open(ReplicatedObjectId id, Opening opening)
    {
        InventoryLayout layout = opening.Layout!;
        if (_byId.TryGetValue(opening.Inventory, out Held held) && SameShape(held.Inventory.Layout.Sections, layout.Sections))
        {
            // The access of this client changed: the same inventory comes through another object, whose end is not that of the inventory.
            _byObject.Remove(held.Object);
            foreach (InventorySection section in held.Inventory.Sections)
            {
                for (int slot = 0; slot < section.Size; slot++)
                {
                    if (!section.At(slot).IsEmpty)
                    {
                        Note(section, slot);
                        section.Take(slot);
                    }
                }
            }
        }
        else
        {
            if (held.Inventory is not null)
            {
                _byObject.Remove(held.Object);
                Close(held.Inventory);
            }

            held = new Held(id, new Inventory(_inventories, opening.Inventory, layout) { IsReceived = true });
            _received.Add(opening.Inventory, held.Inventory);
            _fresh.Add(held.Inventory);
            _events.Enqueue(new ReceiverEvent(ReceiverEventKind.Opened, held.Inventory));
        }

        Inventory inventory = held.Inventory;
        _byObject[id] = inventory;
        _byId[opening.Inventory] = new Held(id, inventory);
        inventory.ReceivedVersion = opening.Version;
        inventory.Version = opening.Version;
        foreach (InventorySection section in inventory.Sections)
        {
            section.IsHidden = section.Layout.OwnerOnly && !opening.Whole;
        }
    }

    private void Close(Inventory inventory)
    {
        inventory.IsClosed = true;
        _byId.Remove(inventory.Id);
        _received.Remove(inventory.Id);
        _events.Enqueue(new ReceiverEvent(ReceiverEventKind.Closed, inventory));
    }

    private bool IsConnected => _network.Connections.Count > 0 && _network.Connections[0].State == ConnectionState.Connected;

    private void Settle(uint request, bool accepted)
    {
        int index = 0;
        while (index < _pending.Count && _pending[index].Request != request)
        {
            index++;
        }

        if (index == _pending.Count)
        {
            // Already dropped, as it expired.
            return;
        }

        Recycle(_pending[index]);
        _pending.RemoveAt(index);
        _settled.Enqueue(new ReceiverEvent(ReceiverEventKind.Settled, null, request, accepted));
    }

    private void Recycle(Pending pending)
    {
        pending.Transaction.Clear();
        pending.Cause = default;
        _free.Push(pending);
    }

    // Keeps what a slot shows, before the first write of the frame.
    private void Note(InventorySection section, int slot) => Note(SlotWrite.Of(section, slot));

    private void Note(in SlotWrite shown)
    {
        Inventory inventory = shown.Section.Inventory;
        if (_fresh.Contains(inventory) || !_seen.Add((shown.Section, shown.Slot)))
        {
            return;
        }

        _shown.Add(shown);
        if (!_touched.Contains(inventory))
        {
            _touched.Add(inventory);
        }
    }

    /// <summary>Calls the receivers and the subscribers, once the inventories are up to date.</summary>
    private void Tell()
    {
        foreach (Inventory inventory in _touched)
        {
            _changes.Clear();
            foreach (SlotWrite shown in _shown)
            {
                if (shown.Section.Inventory != inventory)
                {
                    continue;
                }

                SlotWrite now = SlotWrite.Of(shown.Section, shown.Slot);
                if (now != shown)
                {
                    _changes.Add(new SlotChange(shown.Section, shown.Slot, shown.Stack, now.Stack, now.IsRotated));
                }
            }

            if (_changes.Count > 0)
            {
                _inventories.Enqueue(new InventoryChanges(inventory, inventory.Version, new InventoryCause(InventoryCause.Received), CollectionsMarshal.AsSpan(_changes)));
            }
        }

        _changes.Clear();
        _shown.Clear();
        _seen.Clear();
        _touched.Clear();
        _fresh.Clear();

        // A receiver may close the connection, which queues other events: the first call tells them.
        if (_telling)
        {
            return;
        }

        _telling = true;
        try
        {
            do
            {
                Tell(_events);
                _inventories.Deliver();
                Tell(_settled);
            }
            while (_events.Count > 0);
        }
        finally
        {
            _telling = false;
        }
    }

    private void Tell(Queue<ReceiverEvent> events)
    {
        while (events.TryDequeue(out ReceiverEvent told))
        {
            foreach (InventoryRegistration receiver in _receivers)
            {
                receiver.Notify(told);
            }
        }
    }

    /// <summary>One thing that the server sent, decoded and not applied yet.</summary>
    private record struct Entry
    {
        public EntryKind Kind;
        public ReplicatedObjectId Object;
        public int Section;
        public int Slot;
        public int Width;
        public int Height;

        // Whether a stack is rotated, or a request accepted.
        public bool Flag;

        // The version, or the number of a request.
        public ulong Version;
        public ItemStack Stack;
        public Opening? Opening;
    }

    /// <summary>An inventory received, and the object that carries it.</summary>
    private readonly record struct Held(ReplicatedObjectId Object, Inventory Inventory);

    /// <summary>An inventory whose layout is being received.</summary>
    private sealed class Opening(ulong inventory, ulong version, bool whole, string layoutId, int count)
    {
        public ulong Inventory { get; } = inventory;

        public ulong Version { get; } = version;

        public bool Whole { get; } = whole;

        public string LayoutId { get; } = layoutId;

        public int Count { get; } = count;

        public List<SectionLayout> Sections { get; } = [];

        public InventoryLayout? Layout { get; set; }
    }

    /// <summary>A request that waits for its answer, and the transaction to predict again.</summary>
    private sealed class Pending(InventoryTransaction transaction)
    {
        public InventoryTransaction Transaction { get; } = transaction;

        public uint Request { get; set; }

        public double Deadline { get; set; }

        public InventoryCause Cause { get; set; }
    }
}
