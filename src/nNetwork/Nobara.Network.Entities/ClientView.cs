// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;

namespace Nobara.Network.Entities;

/// <summary>
/// What a server knows of one client: the entities it sees and in which state
/// it holds each, the snapshots sent to it that it may still acknowledge, and
/// the priorities of the entities that wait. The loop thread prepares a tick;
/// a job then writes the snapshots of the client, touching only this object
/// and the states of the entities.
/// </summary>
internal sealed unsafe class ClientView
{
    private readonly ReplicationServer _server;
    private readonly SentSnapshot[] _history = new SentSnapshot[SnapshotWire.HistorySize];
    private readonly List<int> _visible = [];
    private readonly List<int> _previous = [];
    private readonly List<Destroy> _destroys = [];
    private readonly OutgoingSnapshot[] _outgoing = new OutgoingSnapshot[SnapshotWire.MaxSnapshotsPerTick];
    private Link[] _links = new Link[64];
    private float[] _keys = new float[64];
    private int[] _candidates = new int[64];
    private int _candidateCount;
    private ushort _nextSequence;
    private double _tokens;
    private readonly byte[] _record = new byte[NetworkChannels.MaxUnreliableMessageSize];
    private readonly byte[] _body = new byte[NetworkChannels.MaxUnreliableMessageSize];
    private int _outgoingCount;

    public ClientView(ReplicationServer server, NetworkConnection connection)
    {
        _server = server;
        Connection = connection;
        for (int i = 0; i < _history.Length; i++)
        {
            _history[i] = new SentSnapshot();
        }

        for (int i = 0; i < _outgoing.Length; i++)
        {
            _outgoing[i] = new OutgoingSnapshot();
        }
    }

    public NetworkConnection Connection { get; }

    /// <summary>Gets or sets the area of the client, found at each tick.</summary>
    public InterestArea? Area { get; set; }

    /// <summary>Gets or sets the largest snapshot the connection carries this tick.</summary>
    public int MaxMessageSize { get; set; }

    /// <summary>Gets the statistics of the client.</summary>
    public EntityReplicationStatistics Statistics { get; private set; }

    /// <summary>Gets the snapshots the job wrote this tick.</summary>
    public ReadOnlySpan<OutgoingSnapshot> Outgoing
    {
        [HotPath]
        get => _outgoing.AsSpan(0, _outgoingCount);
    }

    /// <summary>Gets or sets the entity that the job found too large for a snapshot, to log on the loop thread.</summary>
    public ServerEntity? TooLarge { get; set; }

    /// <summary>Makes room for the links of entities up to an index.</summary>
    public void Grow(int capacity)
    {
        if (capacity > _links.Length)
        {
            Array.Resize(ref _links, Math.Max(capacity, _links.Length * 2));
        }
    }

    /// <summary>Starts the visibility of a tick: the visible entities of the last tick become the previous ones.</summary>
    [HotPath]
    public void BeginVisibility()
    {
        _previous.Clear();
        for (int i = 0; i < _visible.Count; i++)
        {
            _previous.Add(_visible[i]);
        }

        _visible.Clear();
    }

    /// <summary>Tells whether the client holds an entity: it acknowledged its creation, and not since its destruction.</summary>
    /// <param name="id">The identifier of the entity.</param>
    /// <returns><see langword="true"/> when the client holds that life of the entity.</returns>
    [HotPath]
    public bool Holds(NetworkEntityId id) =>
        (uint)id.Index < (uint)_links.Length && _links[id.Index].Held && _links[id.Index].Generation == id.Generation;

    /// <summary>Tells whether the client was found to see an entity this tick already.</summary>
    [HotPath]
    public bool HasSeen(ServerEntity entity, ulong tick) => _links[entity.Id.Index].SeenTick == tick;

    /// <summary>Records that the client sees an entity this tick.</summary>
    [HotPath]
    public void See(ServerEntity entity, ulong tick)
    {
        ref Link link = ref _links[entity.Id.Index];
        if (link.SeenTick == tick)
        {
            return;
        }

        link.SeenTick = tick;
        _visible.Add(entity.Id.Index);
        if (link.State == LinkState.None)
        {
            // A new life of the link: what was sent in an earlier one no longer counts when acknowledged.
            ushort epoch = (ushort)(link.Epoch + 1);
            link = default;
            link.Epoch = epoch;
            link.SeenTick = tick;
            link.State = LinkState.Creating;
            link.Generation = entity.Id.Generation;
            entity.Holders++;
        }
        else if (link.PendingDestroy)
        {
            // Back before the client acknowledged that it forgot the entity: it is created again,
            // and a creation is welcome whether the client applied the destruction or not.
            if (link.Held)
            {
                // The client may have forgotten it: it holds the entity again once the creation is acknowledged.
                link.Held = false;
                _server.QueueHolding(Connection, entity, held: false);
            }

            link.PendingDestroy = false;
            link.State = LinkState.Creating;
            link.HasBase = false;
            link.Epoch++;
            RemoveDestroy(entity.Id.Index);
        }
    }

    /// <summary>Ends the visibility of a tick: an entity seen at the last tick and not at this one leaves the client.</summary>
    [HotPath]
    public void EndVisibility(ulong tick)
    {
        for (int i = 0; i < _previous.Count; i++)
        {
            int index = _previous[i];
            ref Link link = ref _links[index];
            if (link.SeenTick == tick || link.State == LinkState.None || link.PendingDestroy)
            {
                continue;
            }

            link.PendingDestroy = true;
            _destroys.Add(new Destroy(index, link.Generation, link.Epoch));
        }
    }

    /// <summary>Chooses the entities to send this tick, by priority, and adds the tokens of the budget.</summary>
    [HotPath]
    public void Prepare(ulong tick, double budget)
    {
        // Up to two ticks of budget, or one full snapshot when the budget is smaller: an entity that fills a snapshot is sent in time.
        _tokens = Math.Min(_tokens + budget, Math.Max(budget * 2, MaxMessageSize));
        _candidateCount = 0;
        if (_keys.Length < _visible.Count)
        {
            Array.Resize(ref _keys, _visible.Count * 2);
            Array.Resize(ref _candidates, _visible.Count * 2);
        }

        WorldPosition center = Area?.Position ?? default;
        long ackAge = 0;
        int acknowledged = 0;
        for (int i = 0; i < _visible.Count; i++)
        {
            int index = _visible[i];
            ServerEntity entity = _server.Get(index);
            ref Link link = ref _links[index];
            bool owner = entity.Owner == Connection;
            if (link.State == LinkState.Created && (link.LayoutId != entity.Layout!.Id || link.AsOwner != owner))
            {
                // The marked components the client holds change: the entity is sent as a creation again.
                link.State = LinkState.Creating;
                link.HasBase = false;
                link.Epoch++;
            }

            if (link.HasBase && !link.BaseStale && !IsBaseValid(link))
            {
                // The snapshot of the base left the history: the client still holds that state, but no delta can
                // start from it, and its sequence number will come round again.
                link.BaseStale = true;
            }

            if (link.HasBase)
            {
                // How far behind the client is: nothing when the state it acknowledged is still the current one.
                ackAge += link.BaseTick >= entity.ChangeTick ? 0 : (long)(tick - link.BaseTick);
                acknowledged++;
            }

            // The client holds the state it acknowledged, even once that snapshot left the history: an entity
            // that has not changed since sends nothing. When it changes, it goes in full if its base is gone.
            bool upToDate = link.State == LinkState.Created && link.HasBase && link.BaseTick >= entity.ChangeTick;
            if (upToDate)
            {
                link.Priority = 0;
                continue;
            }

            float distance = entity.DistanceTo(center);
            float gain = entity.Importance / (1f + (distance / WorldPosition.ChunkSize));
            if (owner)
            {
                gain *= OwnerBoost;
            }

            if (link.State == LinkState.Creating)
            {
                gain *= CreationBoost;
            }

            link.Priority += gain;
            _keys[_candidateCount] = -link.Priority;
            _candidates[_candidateCount] = index;
            _candidateCount++;
        }

        // Ascending keys: the highest priority first.
        Array.Sort(_keys, _candidates, 0, _candidateCount);
        Statistics = Statistics with
        {
            VisibleEntities = _visible.Count,
            AverageAcknowledgedAge = acknowledged == 0 ? 0 : (double)ackAge / acknowledged,
        };
    }

    /// <summary>Sends nothing this tick: the client has no area.</summary>
    [HotPath]
    public void Skip()
    {
        _outgoingCount = 0;
        TooLarge = null;
    }

    /// <summary>Writes the snapshots of this tick, in a job: at least one, as long as the budget lasts.</summary>
    [HotPath]
    public void Write(ulong tick, DimensionId dimension)
    {
        _outgoingCount = 0;
        TooLarge = null;
        int cursor = 0;
        int destroyCursor = 0;
        long sent = 0;
        long bytes = 0;
        int maxSize = Math.Min(MaxMessageSize, NetworkChannels.MaxUnreliableMessageSize);
        if (maxSize < MinMessageSize)
        {
            // The path carries no snapshot yet: the entities wait.
            Statistics = Statistics with { EntitiesDeferred = Statistics.EntitiesDeferred + _candidateCount };
            return;
        }

        while (_outgoingCount < SnapshotWire.MaxSnapshotsPerTick)
        {
            OutgoingSnapshot message = NextOutgoing(maxSize);
            ushort sequence = _nextSequence++;
            SentSnapshot slot = _history[sequence % SnapshotWire.HistorySize];
            slot.Reset(sequence, tick);

            var writer = new BitWriter(message.Buffer.AsSpan(0, maxSize));
            writer.WriteUInt16(sequence);
            writer.WriteVarUInt64(tick);
            writer.WriteVarUInt32(dimension.Value);

            // Destructions first: an index destroyed and created again in the same snapshot is created afresh.
            int destroyCount = Math.Min(_destroys.Count - destroyCursor, MaxDestroysPerSnapshot);
            writer.WriteVarUInt32((uint)destroyCount);
            for (int i = 0; i < destroyCount; i++)
            {
                Destroy destroy = _destroys[destroyCursor + i];
                writer.WriteVarUInt32((uint)destroy.Index);
                writer.WriteUInt16(destroy.Generation);
                slot.Destroys.Add(destroy);
            }

            destroyCursor += destroyCount;

            // The body is written apart, since its count of entities comes first. The budget left bounds it;
            // a snapshot with no entity still goes, so that the client acknowledges and learns the tick.
            int limit = (int)Math.Clamp(_tokens, 0, maxSize);
            int full = (maxSize * 8) - writer.BitPosition - (MaxCountBytes * 8);
            int room = Math.Max(0, (limit * 8) - writer.BitPosition - (MaxCountBytes * 8));
            var body = new BitWriter(_body.AsSpan(0, (room + 7) >> 3));
            int count = 0;
            bool spent = false;
            while (cursor < _candidateCount)
            {
                int index = _candidates[cursor];
                int bits = WriteRecord(_server.Get(index), slot, sequence, out bool tooLarge);
                if (tooLarge)
                {
                    // Never sent: it would not fit in any snapshot.
                    TooLarge = _server.Get(index);
                    cursor++;
                    continue;
                }

                if (bits > room - body.BitPosition)
                {
                    slot.Records.RemoveAt(slot.Records.Count - 1);
                    if (count == 0 && bits > full)
                    {
                        // Larger than what the path carries now: it waits for a larger one.
                        cursor++;
                        continue;
                    }

                    // The snapshot is full, or the budget spent; the entity keeps its priority and goes first once the budget allows.
                    spent = room < full;
                    break;
                }

                AppendBits(ref body, _record, bits);
                _links[index].Priority = 0;
                count++;
                cursor++;
            }

            writer.WriteVarUInt32((uint)count);
            AppendBits(ref writer, _body, body.BitPosition);
            message.Length = writer.BytesWritten;
            _outgoingCount++;
            sent += count;
            bytes += message.Length;
            _tokens -= message.Length;
            if ((cursor >= _candidateCount && destroyCursor >= _destroys.Count) || _tokens <= 0 || spent)
            {
                break;
            }
        }

        Statistics = Statistics with
        {
            Snapshots = Statistics.Snapshots + _outgoingCount,
            SnapshotBytes = Statistics.SnapshotBytes + bytes,
            EntitiesSent = Statistics.EntitiesSent + sent,
            EntitiesDeferred = Statistics.EntitiesDeferred + (_candidateCount - cursor),
        };
    }

    /// <summary>Takes an acknowledgment of the client: the newest snapshot it received, and the 64 before it.</summary>
    [HotPath]
    public void Acknowledge(in SnapshotAck ack)
    {
        Acknowledge(ack.Latest);
        ulong bits = ack.Previous;
        for (int i = 0; bits != 0; i++, bits >>= 1)
        {
            if ((bits & 1) != 0)
            {
                Acknowledge((ushort)(ack.Latest - 1 - i));
            }
        }
    }

    /// <summary>Forgets every entity the client held: it left.</summary>
    public void Release()
    {
        for (int index = 1; index < _links.Length; index++)
        {
            if (_links[index].State != LinkState.None && _server.TryGet(index, out ServerEntity? entity) && entity.Id.Generation == _links[index].Generation)
            {
                entity.Holders--;
            }
        }

        foreach (OutgoingSnapshot message in _outgoing)
        {
            message.Dispose();
        }
    }

    [HotPath]
    private void Acknowledge(ushort sequence)
    {
        SentSnapshot slot = _history[sequence % SnapshotWire.HistorySize];
        if (!slot.Valid || slot.Sequence != sequence || slot.Acknowledged)
        {
            return;
        }

        slot.Acknowledged = true;
        long creations = 0;
        long destructions = 0;
        for (int i = 0; i < slot.Records.Count; i++)
        {
            SentRecord record = slot.Records[i];
            ref Link link = ref _links[record.Index];
            if (link.State == LinkState.None || link.Generation != record.Generation || link.PendingDestroy || link.Epoch != record.Epoch)
            {
                // Sent in an earlier life of the link: the client may have forgotten it since.
                continue;
            }

            if (record.LayoutId != link.LayoutId || record.AsOwner != link.AsOwner)
            {
                continue;
            }

            if (record.Creation && link.State == LinkState.Creating)
            {
                link.State = LinkState.Created;
                creations++;
                if (!link.Held && _server.TryGet(record.Index, out ServerEntity? created) && created.Id.Generation == record.Generation)
                {
                    link.Held = true;
                    _server.QueueHolding(Connection, created, held: true);
                }
            }

            if (!link.HasBase || link.BaseStale || SnapshotWire.IsNewer(sequence, link.BaseSequence))
            {
                link.HasBase = true;
                link.BaseStale = false;
                link.BaseSequence = sequence;
                link.BaseTick = slot.Tick;
                link.BaseOffset = record.Offset;
            }
        }

        for (int i = 0; i < slot.Destroys.Count; i++)
        {
            Destroy destroy = slot.Destroys[i];
            ref Link link = ref _links[destroy.Index];
            if (!link.PendingDestroy || link.Generation != destroy.Generation || link.Epoch != destroy.Epoch)
            {
                continue;
            }

            bool held = link.Held;
            ushort epoch = link.Epoch;
            link = default;
            link.Epoch = epoch;
            RemoveDestroy(destroy.Index);
            if (_server.TryGet(destroy.Index, out ServerEntity? entity) && entity.Id.Generation == destroy.Generation)
            {
                if (held)
                {
                    _server.QueueHolding(Connection, entity, held: false);
                }

                entity.Holders--;
            }

            destructions++;
        }

        if (creations != 0 || destructions != 0)
        {
            Statistics = Statistics with
            {
                Creations = Statistics.Creations + creations,
                Destructions = Statistics.Destructions + destructions,
            };
        }
    }

    /// <summary>Writes the record of an entity into the scratch buffer, and keeps its state in the snapshot.</summary>
    /// <returns>The number of bits written.</returns>
    [HotPath]
    private int WriteRecord(ServerEntity entity, SentSnapshot slot, ushort sequence, out bool tooLarge)
    {
        ref Link link = ref _links[entity.Id.Index];
        EntityLayout layout = entity.Layout!;
        bool owner = entity.Owner == Connection;
        bool creation = link.State == LinkState.Creating;
        IReadOnlyList<ComponentReplicator> replicators = _server.Registry.Replicators;
        var writer = new BitWriter(_record);
        writer.WriteVarUInt32((uint)entity.Id.Index);
        writer.WriteBool(creation);
        fixed (byte* state = entity.State)
        {
            if (creation)
            {
                link.LayoutId = layout.Id;
                link.AsOwner = owner;
                writer.WriteUInt16(entity.Id.Generation);
                writer.WriteBool(entity.Factory is not null);
                if (entity.Factory is { } factory)
                {
                    // Byte by byte rather than aligned: the record is appended to the snapshot at any bit.
                    writer.WriteVarUInt32((uint)factory.Index);
                    writer.WriteVarUInt32((uint)entity.FactoryData.Length);
                    for (int i = 0; i < entity.FactoryData.Length; i++)
                    {
                        writer.WriteByte(entity.FactoryData[i]);
                    }
                }
                else
                {
                    writer.WriteVarUInt32((uint)entity.Definition);
                }

                writer.WriteBool(owner);
                int received = 0;
                for (int i = 0; i < layout.Components.Length; i++)
                {
                    received += EntityLayout.Receives(replicators[layout.Components[i]], owner) ? 1 : 0;
                }

                writer.WriteVarUInt32((uint)received);
                for (int i = 0; i < layout.Components.Length; i++)
                {
                    if (EntityLayout.Receives(replicators[layout.Components[i]], owner))
                    {
                        writer.WriteVarUInt32((uint)layout.Components[i]);
                    }
                }

                for (int i = 0; i < layout.Components.Length; i++)
                {
                    ComponentReplicator replicator = replicators[layout.Components[i]];
                    if (EntityLayout.Receives(replicator, owner))
                    {
                        replicator.Write(ref writer, state + layout.Offsets[i]);
                    }
                }
            }
            else
            {
                bool hasBase = link.HasBase && IsBaseValid(link);
                writer.WriteVarUInt32(hasBase ? (uint)SnapshotWire.Distance(link.BaseSequence, sequence) : 0u);
                SentSnapshot? baseSlot = hasBase ? _history[link.BaseSequence % SnapshotWire.HistorySize] : null;
                fixed (byte* baseState = baseSlot?.Arena)
                {
                    byte* baseline = hasBase ? baseState + link.BaseOffset : null;
                    for (int i = 0; i < layout.Components.Length; i++)
                    {
                        ComponentReplicator replicator = replicators[layout.Components[i]];
                        if (!EntityLayout.Receives(replicator, owner))
                        {
                            continue;
                        }

                        byte* value = state + layout.Offsets[i];
                        bool changed = !hasBase || replicator.HasChanges(baseline + layout.Offsets[i], value);
                        writer.WriteBool(changed);
                        if (!changed)
                        {
                            continue;
                        }

                        if (hasBase && replicator.Marked.Mode == ReplicationMode.Delta)
                        {
                            replicator.WriteDelta(ref writer, baseline + layout.Offsets[i], value);
                        }
                        else
                        {
                            replicator.Write(ref writer, value);
                        }
                    }
                }
            }
        }

        tooLarge = writer.HasError;
        if (tooLarge)
        {
            return 0;
        }

        int offset = slot.Keep(entity.State.AsSpan(0, layout.Size));
        slot.Records.Add(new SentRecord(entity.Id.Index, entity.Id.Generation, link.Epoch, creation, offset, link.LayoutId, link.AsOwner));
        return writer.BitPosition;
    }

    /// <summary>Skips sequence numbers, for the tests of a long rest: fewer than half the range at once.</summary>
    internal void SkipSequences(int count) => _nextSequence = (ushort)(_nextSequence + count);

    [HotPath]
    private bool IsBaseValid(in Link link)
    {
        if (!link.HasBase || link.BaseStale || SnapshotWire.Distance(link.BaseSequence, _nextSequence) >= SnapshotWire.HistorySize)
        {
            return false;
        }

        SentSnapshot slot = _history[link.BaseSequence % SnapshotWire.HistorySize];
        return slot.Valid && slot.Sequence == link.BaseSequence;
    }

    [HotPath]
    private void RemoveDestroy(int index)
    {
        for (int i = 0; i < _destroys.Count; i++)
        {
            if (_destroys[i].Index == index)
            {
                _destroys.RemoveAt(i);
                return;
            }
        }
    }

    [HotPath]
    private OutgoingSnapshot NextOutgoing(int size)
    {
        OutgoingSnapshot message = _outgoing[_outgoingCount];
        if (message.Buffer.Length < size)
        {
            byte[] buffer = message.Buffer;
            Array.Resize(ref buffer, NetworkChannels.MaxUnreliableMessageSize);
            message.Buffer = buffer;
        }

        return message;
    }

    /// <summary>Appends the first bits of a buffer to a writer.</summary>
    [HotPath]
    private static void AppendBits(ref BitWriter writer, byte[] source, int bits)
    {
        int offset = 0;
        while (bits >= 64)
        {
            writer.WriteBits(BinaryPrimitives.ReadUInt64LittleEndian(source.AsSpan(offset, 8)), 64);
            offset += 8;
            bits -= 64;
        }

        while (bits > 0)
        {
            int count = Math.Min(bits, 8);
            writer.WriteBits(source[offset], count);
            offset++;
            bits -= count;
        }
    }

    /// <summary>How much faster the entity of the client itself gains priority.</summary>
    private const float OwnerBoost = 8;

    /// <summary>How much faster an entity that the client does not hold yet gains priority.</summary>
    private const float CreationBoost = 2;

    /// <summary>The most destructions in one snapshot.</summary>
    private const int MaxDestroysPerSnapshot = 64;

    /// <summary>Room kept for the count of entities, a varint.</summary>
    private const int MaxCountBytes = 3;

    /// <summary>A snapshot smaller than this would hold nothing useful.</summary>
    private const int MinMessageSize = 64;

    private enum LinkState : byte
    {
        None,
        Creating,
        Created,
    }

    /// <summary>What the client holds of one entity.</summary>
    private struct Link
    {
        public LinkState State;
        public bool PendingDestroy;
        public bool HasBase;

        // Whether the snapshot of the base left the history: its sequence number no longer orders it.
        public bool BaseStale;

        // Whether the client holds the entity, as its holders heard it.
        public bool Held;
        public bool AsOwner;
        public ushort Generation;

        // Counts the lives of the link: each creation sent again starts a new one.
        public ushort Epoch;
        public ushort BaseSequence;
        public int LayoutId;
        public int BaseOffset;
        public ulong BaseTick;
        public ulong SeenTick;
        public float Priority;
    }
}

/// <summary>An entity the client must forget.</summary>
[HotPath]
internal readonly record struct Destroy(int Index, ushort Generation, ushort Epoch);

/// <summary>One entity in a snapshot sent, and where its state is kept.</summary>
[HotPath]
internal readonly record struct SentRecord(int Index, ushort Generation, ushort Epoch, bool Creation, int Offset, int LayoutId, bool AsOwner);

/// <summary>A snapshot sent to a client, kept until the history wraps: its records and their states.</summary>
internal sealed class SentSnapshot
{
    public ushort Sequence { get; private set; }

    public ulong Tick { get; private set; }

    public bool Valid { get; private set; }

    public bool Acknowledged { get; set; }

    public List<SentRecord> Records { get; } = [];

    public List<Destroy> Destroys { get; } = [];

    /// <summary>Gets the states of the entities of the snapshot, one after the other.</summary>
    public byte[] Arena { get; private set; } = new byte[1024];

    public int Length { get; private set; }

    [HotPath]
    public void Reset(ushort sequence, ulong tick)
    {
        Sequence = sequence;
        Tick = tick;
        Valid = true;
        Acknowledged = false;
        Records.Clear();
        Destroys.Clear();
        Length = 0;
    }

    /// <summary>Keeps a state, and gives its offset in the arena.</summary>
    [HotPath]
    public int Keep(ReadOnlySpan<byte> state)
    {
        if (Length + state.Length > Arena.Length)
        {
            byte[] arena = Arena;
            Array.Resize(ref arena, Math.Max(Arena.Length * 2, Length + state.Length));
            Arena = arena;
        }

        int offset = Length;
        state.CopyTo(Arena.AsSpan(offset));
        Length += state.Length;
        return offset;
    }
}

/// <summary>A snapshot written for a client, waiting to be sent.</summary>
internal sealed class OutgoingSnapshot : IDisposable
{
    public byte[] Buffer { get; set; } = [];

    public int Length { get; set; }

    public void Dispose() => Buffer = [];
}
