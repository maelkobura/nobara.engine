// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Runtime.InteropServices;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Memory;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network.Entities;
using Nobara.Voxel;

namespace Nobara.Network.Voxel;

/// <summary>
/// The changes of the chunks a client holds. The notifications of nVoxel mark
/// the cells that changed in each chunk during the tick; the system reads their
/// final state, and sends each client that holds the chunk one difference: the
/// more compact of a list of cells and the whole chunk, with the display
/// events of the causes.
/// </summary>
/// <remarks>
/// A difference is built once for a chunk and shared by its clients, whose
/// states are the indices of the server (the session table of a client
/// translates them); only its header, which holds the version the client has,
/// is written for each. The version of a client moves with every difference
/// it is sent, whatever the version of the chunk does between two of them.
/// </remarks>
internal sealed partial class ChunkStreamer
{
    private readonly Dictionary<DirtyKey, ChunkDirty> _dirty = [];
    private readonly ObjectPool<DiffEvent> _eventPool = new(() => new DiffEvent(), capacity: 1024);
    private readonly ObjectPool<ChunkDirty> _dirtyPool;
    private readonly ObjectPool<DiffPlan> _plans = new(() => new DiffPlan(), plan => plan.Reset(), capacity: 256);
    private readonly List<DiffPlan> _diffPlans = [];
    private readonly List<InterestArea> _areaScratch = [];
    private readonly DiffBuffer _cells = new(1024);
    private readonly DiffBuffer _table = new(256);
    private readonly DiffBuffer _header = new(64);
    private readonly DiffBuffer _record = new(4096);
    private readonly ChunkBuffer _value = new(64);
    private readonly byte[] _diffFragment = new byte[1 + ChunkWire.FragmentSize];
    private readonly ChunkRecordWriter _innerWriter = new();
    private readonly int _compressionThreshold;
    private readonly List<IBlockDataType> _replicatedData = [];
    private readonly List<DenseChannelDefinition> _replicatedChannels = [];

    /// <summary>The names that the values of each replicated channel use in the list being written; <see langword="null"/> for a channel without names.</summary>
    private readonly List<ChannelIdentityTable?> _identityTables = [];
    private readonly INetworkEntities _networkEntities;
    private readonly IPlayerEntities _playerEntities;
    private bool _replicatedKnown;

    private ObjectPool<ChunkDirty> CreateDirtyPool() => new(() => new ChunkDirty(_eventPool), dirty => dirty.Reset(), capacity: 256);

    /// <summary>Gets the number of chunks that wait to be sent as differences; internal for the tests.</summary>
    internal int DirtyChunks => _dirty.Count;

    /// <summary>Marks the cells of a notification, and keeps what its cause tells of the effects.</summary>
    [HotPath]
    private void OnBatch(VoxelBatchNotification notification)
    {
        if (_ordered.Count == 0 || (!notification.Grid.IsTerrain && !_gridHolders.ContainsKey(notification.Grid)))
        {
            return;
        }

        bool eventful = !notification.Cause.Equals(BlockCause.Generation);
        if (!eventful && notification.Grid.IsTerrain && !IsHeld(notification.Grid, notification.Chunk))
        {
            // A chunk that loads and that no client holds: those that wait for it receive it whole.
            return;
        }

        var key = new DirtyKey(notification.Grid, notification.Chunk);
        ref ChunkDirty? slot = ref CollectionsMarshal.GetValueRefOrAddDefault(_dirty, key, out bool exists);
        if (!exists)
        {
            slot = _dirtyPool.Rent();
        }

        ChunkDirty dirty = slot!;
        DiffEvent? chunkEvent = null;
        IReadOnlyList<VoxelBlockChange> changes = notification.Changes;
        for (int i = 0; i < changes.Count; i++)
        {
            VoxelBlockChange change = changes[i];
            dirty.Mark(change.LocalIndex);
            if (eventful && change.OldState != change.NewState)
            {
                chunkEvent ??= dirty.EventFor(notification.Cause, notification.Actor);
                chunkEvent?.Add(change.LocalIndex, change.OldState, change.NewState);
            }
        }
    }

    /// <summary>Tells whether a client was sent a chunk of the terrain and still follows it, such as in the margin of its area.</summary>
    [HotPath]
    internal bool IsHeld(Grid terrain, ChunkCoordinate chunk)
    {
        var cell = new AreaCell(chunk.X, chunk.Y, chunk.Z);
        for (int i = 0; i < _ordered.Count; i++)
        {
            if (ReferenceEquals(_ordered[i].Terrain, terrain) && _ordered[i].Sent.ContainsKey(cell))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Translates the entities of the actors of the events of a chunk to their
    /// network identifiers. It runs in the system of the streamer, which
    /// declares that it reads the marker of the replicated entities; the
    /// notifications of nVoxel come from a system that does not.
    /// </summary>
    /// <param name="dimension">The dimension of the grid of the chunk.</param>
    /// <param name="dirty">The events of the chunk.</param>
    [HotPath]
    private void ResolveActors(DimensionId dimension, ChunkDirty dirty)
    {
        for (int i = 0; i < dirty.EventCount; i++)
        {
            DiffEvent chunkEvent = dirty.Events[i];
            if (chunkEvent.Actor.Kind == BlockActorKind.Entity)
            {
                chunkEvent.ActorId = NetworkIdOfPlayer(dimension, chunkEvent.Actor.Entity);
            }
        }
    }

    /// <summary>
    /// Gets the network identifier of the entity of an actor when it is the
    /// entity of a player, replicated; the default value otherwise. Only the
    /// entities of players are looked up: those of the other actors are not
    /// translated.
    /// </summary>
    /// <param name="dimension">The dimension of the grid the actor changed.</param>
    /// <param name="actor">The entity of the actor: its index, then its generation in the high bits.</param>
    [HotPath]
    private NetworkEntityId NetworkIdOfPlayer(DimensionId dimension, ulong actor)
    {
        IReadOnlyList<NetworkPlayer> players = _network.Players.Players;
        for (int i = 0; i < players.Count; i++)
        {
            if (_playerEntities.TryGetEntity(players[i], out DimensionId entityDimension, out EntityId entity)
                && entityDimension == dimension
                && (((ulong)(uint)entity.Generation << 32) | (uint)entity.Index) == actor)
            {
                return _networkEntities.TryGetNetworkId(entityDimension, entity, out NetworkEntityId id) ? id : default;
            }
        }

        return default;
    }

    private void OnResendRequested(NetworkConnection sender, in ChunkResendMessage message)
    {
        if (!_streams.TryGetValue(sender, out ClientStream? stream))
        {
            return;
        }

        if (message.Grid != 0)
        {
            ResendGrid(stream, message);
            return;
        }

        var cell = new AreaCell(message.X, message.Y, message.Z);
        if (stream.Sent.ContainsKey(cell))
        {
            _logger.Warning($"A client asks for the chunk ({cell.X}, {cell.Y}, {cell.Z}) again, whole: it could not apply a difference.");
            stream.DiffStatistics = stream.DiffStatistics with { Resends = stream.DiffStatistics.Resends + 1 };
            Requeue(stream, cell);
        }
    }

    /// <summary>Makes a client that holds a chunk wait for it again: it is sent whole, as a chunk that entered its area.</summary>
    [HotPath]
    private void Requeue(ClientStream stream, AreaCell cell)
    {
        if (!stream.Sent.Remove(cell))
        {
            return;
        }

        ForgetColumn(stream, cell, heights: false);
        if (stream.Area.Contains(cell) && !stream.IsRemoved)
        {
            stream.Pending.Add(cell);
            stream.Reorder = true;
        }
    }

    /// <summary>Turns the cells marked during the tick into differences for the clients that hold their chunks.</summary>
    [HotPath]
    private void PlanDiffs()
    {
        if (_dirty.Count == 0)
        {
            return;
        }

        if (!_replicatedKnown)
        {
            ListReplicated();
        }

        _diffPlans.Clear();
        if (_ordered.Count != 0)
        {
            foreach (KeyValuePair<DirtyKey, ChunkDirty> pair in _dirty)
            {
                PlanChunk(pair.Key, pair.Value);
            }
        }

        foreach (ChunkDirty dirty in _dirty.Values)
        {
            _dirtyPool.Return(dirty);
        }

        _dirty.Clear();
    }

    [HotPath]
    private void PlanChunk(DirtyKey key, ChunkDirty dirty)
    {
        Grid grid = key.Grid;
        if (grid.IsDestroyed || !grid.Storage.TryGetChunk(key.Chunk, out Chunk? chunk) || chunk is null)
        {
            return;
        }

        if (!grid.IsTerrain)
        {
            PlanGridChunk(grid, chunk, dirty);
            return;
        }

        var cell = new AreaCell(key.Chunk.X, key.Chunk.Y, key.Chunk.Z);
        _areaScratch.Clear();
        _areas.GetAreas(grid.Dimension, cell, _areaScratch);
        DiffPlan? plan = null;
        for (int i = 0; i < _areaScratch.Count; i++)
        {
            if (!_streams.TryGetValue(_areaScratch[i].Connection, out ClientStream? stream)
                || !ReferenceEquals(stream.Terrain, grid)
                || !stream.Sent.TryGetValue(cell, out uint before))
            {
                continue;
            }

            plan ??= BuildPlan(grid, chunk, cell, dirty, allowFull: true);
            plan.Recipients.Add(new Recipient(stream, before));
            stream.Sent[cell] = plan.After;
            stream.SimulationDirty = true;
        }
    }

    /// <summary>Chooses the encoding of the difference of a chunk and writes what its clients share; a chunk of a grid is never sent as a whole chunk record, which only a terrain loads.</summary>
    [HotPath]
    private DiffPlan BuildPlan(Grid grid, Chunk chunk, AreaCell cell, ChunkDirty dirty, bool allowFull)
    {
        DiffPlan plan = _plans.Rent();
        _diffPlans.Add(plan);
        plan.Chunk = chunk.Coordinate;
        plan.Cell = cell;
        plan.After = chunk.Version;
        ResolveActors(grid.Dimension, dirty);
        WriteEvents(plan.Payload, dirty);
        plan.EventsLength = plan.Payload.Length;

        // The more compact: the list while it is smaller than the chunk, with no threshold to tune.
        int whole = EstimateWhole(grid, chunk);
        bool full = allowFull && dirty.Count * 4 > whole;
        if (!full)
        {
            WriteList(plan, chunk, dirty);
            full = allowFull && plan.Payload.Length - plan.EventsLength >= whole;
            if (full)
            {
                plan.Payload.Truncate(plan.EventsLength);
                plan.HasMetadata = false;
            }
        }

        if (full)
        {
            plan.IsFull = true;
            plan.Entry = Acquire(grid, chunk);
        }

        return plan;
    }

    /// <summary>Estimates the size of the whole chunk: the compressed record when it is cached at this version, an upper bound of it otherwise.</summary>
    [HotPath]
    private int EstimateWhole(Grid grid, Chunk chunk) =>
        _cache.TryGetValue(new CacheKey(grid, chunk.Coordinate), out CacheEntry? entry) && entry.IsReady && entry.Version == chunk.Version && entry.ChannelVersion == chunk.ChannelVersion
            ? ChunkWire.MaxHeaderSize + entry.Length
            : Estimate(chunk);

    /// <summary>Writes the display events of a chunk.</summary>
    [HotPath]
    private static void WriteEvents(DiffBuffer destination, ChunkDirty dirty)
    {
        destination.WriteVarUInt((uint)dirty.EventCount);
        for (int i = 0; i < dirty.EventCount; i++)
        {
            DiffEvent chunkEvent = dirty.Events[i];
            destination.WriteString(chunkEvent.Cause!.Name);
            ChunkDiffWire.WriteActor(destination, chunkEvent.Actor, chunkEvent.ActorId);
            destination.WriteVarUInt((uint)chunkEvent.Total);
            destination.WriteVarUInt((uint)chunkEvent.Listed);
            for (int cell = 0; cell < chunkEvent.Listed; cell++)
            {
                ref readonly EventCell listed = ref chunkEvent.Cells[cell];
                destination.WriteUInt16((ushort)listed.Index);
                destination.WriteVarUInt(listed.OldState);
                destination.WriteVarUInt(listed.NewState);
            }
        }
    }

    /// <summary>Appends the list of the marked cells of a chunk, in their final state, with the replicated metadata they hold.</summary>
    [HotPath]
    private void WriteList(DiffPlan plan, Chunk chunk, ChunkDirty dirty)
    {
        _cells.Clear();
        for (int i = 0; i < _identityTables.Count; i++)
        {
            _identityTables[i]?.Clear();
        }

        bool metadata = false;
        ulong[] mask = dirty.Mask;
        for (int word = 0; word < mask.Length; word++)
        {
            ulong bits = mask[word];
            while (bits != 0)
            {
                int index = (word << 6) + BitOperations.TrailingZeroCount(bits);
                bits &= bits - 1;
                bool has = HasMetadata(chunk, index);
                _cells.WriteUInt16((ushort)(index | (has ? 0x8000 : 0)));
                _cells.WriteVarUInt(chunk.GetState(index));
                if (has)
                {
                    WriteMetadata(chunk, index);
                    metadata = true;
                }
            }
        }

        DiffBuffer payload = plan.Payload;
        if (metadata)
        {
            plan.HasMetadata = true;
            payload.WriteVarUInt((uint)_replicatedData.Count);
            for (int i = 0; i < _replicatedData.Count; i++)
            {
                payload.WriteString(_replicatedData[i].Name);
            }

            payload.WriteVarUInt((uint)_replicatedChannels.Count);
            for (int i = 0; i < _replicatedChannels.Count; i++)
            {
                payload.WriteString(_replicatedChannels[i].Name);
                if (_identityTables[i] is not { } names)
                {
                    continue;
                }

                payload.WriteVarUInt((uint)names.Count);
                for (int name = 0; name < names.Count; name++)
                {
                    payload.WriteVarUInt((uint)names.GetName(name).Length);
                    payload.WriteBytes(names.GetName(name));
                }
            }
        }

        payload.WriteVarUInt((uint)dirty.Count);
        payload.WriteBytes(_cells.Span);
    }

    /// <summary>Tells whether a cell holds a replicated block data or a replicated channel at a value other than its default.</summary>
    [HotPath]
    private bool HasMetadata(Chunk chunk, int index)
    {
        for (int i = 0; i < _replicatedData.Count; i++)
        {
            if (chunk.TryGetBlockDataValue(_replicatedData[i], index, out _))
            {
                return true;
            }
        }

        for (int i = 0; i < _replicatedChannels.Count; i++)
        {
            if (chunk.GetChannel(_replicatedChannels[i], index) != _replicatedChannels[i].DefaultValue)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Writes the replicated block data and channels of a cell, by their place in the table of names.</summary>
    [HotPath]
    private void WriteMetadata(Chunk chunk, int index)
    {
        int data = 0;
        for (int i = 0; i < _replicatedData.Count; i++)
        {
            if (chunk.TryGetBlockDataValue(_replicatedData[i], index, out _))
            {
                data++;
            }
        }

        _cells.WriteVarUInt((uint)data);
        for (int i = 0; i < _replicatedData.Count; i++)
        {
            if (!chunk.TryGetBlockDataValue(_replicatedData[i], index, out object? value))
            {
                continue;
            }

            _value.Clear();
            _replicatedData[i].Serialize(value, _value);
            _cells.WriteVarUInt((uint)i);
            _cells.WriteVarUInt((uint)_value.WrittenCount);
            _cells.WriteBytes(_value.WrittenSpan);
        }

        int channels = 0;
        for (int i = 0; i < _replicatedChannels.Count; i++)
        {
            if (chunk.GetChannel(_replicatedChannels[i], index) != _replicatedChannels[i].DefaultValue)
            {
                channels++;
            }
        }

        _cells.WriteVarUInt((uint)channels);
        for (int i = 0; i < _replicatedChannels.Count; i++)
        {
            uint value = chunk.GetChannel(_replicatedChannels[i], index);
            if (value != _replicatedChannels[i].DefaultValue)
            {
                _cells.WriteVarUInt((uint)i);
                _cells.WriteVarUInt(_identityTables[i]?.ToStored(value) ?? value);
            }
        }
    }

    /// <summary>Lists the replicated block data types and channels, once the modules declared them.</summary>
    [HotPath]
    private void ListReplicated()
    {
        _replicatedKnown = true;
        IReadOnlyList<IBlockDataType> types = _serialization.BlockDataTypes;
        for (int i = 0; i < types.Count; i++)
        {
            if (types[i].IsReplicated)
            {
                _replicatedData.Add(types[i]);
            }
        }

        IReadOnlyList<DenseChannelDefinition> channels = _serialization.Channels;
        for (int i = 0; i < channels.Count; i++)
        {
            if (channels[i].IsReplicated)
            {
                _replicatedChannels.Add(channels[i]);
                _identityTables.Add(CreateIdentityTable(channels[i]));
            }
        }
    }

    [AllocatingWork("One table per replicated channel with names, made once.")]
    private static ChannelIdentityTable? CreateIdentityTable(DenseChannelDefinition channel) =>
        channel.Identities is { } identities ? new ChannelIdentityTable(identities) : null;

    /// <summary>Completes the differences of the tick, once the chunks they send whole are encoded, and sends them.</summary>
    [HotPath]
    private void SendDiffs()
    {
        for (int i = 0; i < _diffPlans.Count; i++)
        {
            DiffPlan plan = _diffPlans[i];
            if (Finish(plan, out DiffFlags flags, out ReadOnlySpan<byte> wire))
            {
                for (int recipient = 0; recipient < plan.Recipients.Count; recipient++)
                {
                    SendDiff(plan, plan.Recipients[recipient], flags, wire);
                }
            }
            else
            {
                // Without a difference that fits, the clients get the chunk again, whole.
                for (int recipient = 0; recipient < plan.Recipients.Count; recipient++)
                {
                    if (plan.Grid is { } grid)
                    {
                        RequeueGrid(plan.Recipients[recipient].Stream, grid, plan.Chunk);
                    }
                    else
                    {
                        Requeue(plan.Recipients[recipient].Stream, plan.Cell);
                    }
                }
            }

            _plans.Return(plan);
        }

        _diffPlans.Clear();
    }

    /// <summary>Completes the payload of a plan: appends the chunk record to a whole chunk, or compresses a list above the threshold.</summary>
    [HotPath]
    private bool Finish(DiffPlan plan, out DiffFlags flags, out ReadOnlySpan<byte> wire)
    {
        flags = plan.HasMetadata ? DiffFlags.HasMetadata : 0;
        wire = default;
        DiffBuffer payload = plan.Payload;
        if (plan.IsFull)
        {
            CacheEntry entry = plan.Entry!;
            if (!entry.IsReady || !_innerWriter.TryWriteCompressed(plan.Chunk, plan.After, entry.Data.AsSpan(0, entry.Length), entry.RawLength, default, out _, entry.AttachmentsLength))
            {
                return false;
            }

            payload.WriteBytes(_innerWriter.Record);
            flags |= DiffFlags.Full;
        }

        if (payload.Length > ChunkWire.MaxDiffSize)
        {
            return false;
        }

        wire = payload.Span;
        if (!plan.IsFull && payload.Length > _compressionThreshold)
        {
            int room = ChunkWire.MaxCompressedLength(payload.Length);
            if (plan.Compressed.Length < room)
            {
                Array.Resize(ref plan.Compressed, RoundUp(room));
            }

            int length = ChunkWire.Compress(payload.Span, plan.Compressed);
            if (length < payload.Length)
            {
                wire = plan.Compressed.AsSpan(0, length);
                flags |= DiffFlags.Compressed;
            }
        }

        return true;
    }

    /// <summary>Writes the record of a difference for one client and sends its fragments.</summary>
    [HotPath]
    private void SendDiff(DiffPlan plan, in Recipient recipient, DiffFlags flags, ReadOnlySpan<byte> wire)
    {
        ClientStream stream = recipient.Stream;
        if (stream.IsRemoved)
        {
            return;
        }

        if (plan.Grid is not null)
        {
            flags |= plan.IsFresh ? DiffFlags.OnGrid | DiffFlags.Fresh : DiffFlags.OnGrid;
        }

        int rawLength = plan.Payload.Length;
        _header.Clear();
        ChunkDiffWire.WriteHeader(_header, new ChunkDiffHeader(plan.Chunk, recipient.Before, plan.After, flags, rawLength, 0, wire.Length, plan.GridKey));
        _record.Clear();
        _record.WriteBytes(_header.Span);
        _record.WriteBytes(wire);

        ReadOnlySpan<byte> record = _record.Span;
        int fragments = ChunkWire.FragmentCount(record.Length);
        long bytes = 0;
        for (int i = 0; i < fragments; i++)
        {
            int offset = i * ChunkWire.FragmentSize;
            int length = Math.Min(ChunkWire.FragmentSize, record.Length - offset);
            _diffFragment[0] = i < fragments - 1 ? (byte)1 : (byte)0;
            record.Slice(offset, length).CopyTo(_diffFragment.AsSpan(1));
            ReadOnlySpan<byte> message = _diffFragment.AsSpan(0, 1 + length);
            _network.Send(stream.Area.Connection, _wire.Diff, message);
            bytes += message.Length;
        }

        stream.Tokens -= bytes;
        DiffStreamStatistics statistics = stream.DiffStatistics;
        stream.DiffStatistics = statistics with
        {
            ListDiffs = statistics.ListDiffs + (plan.IsFull ? 0 : 1),
            FullDiffs = statistics.FullDiffs + (plan.IsFull ? 1 : 0),
            CompressedDiffs = statistics.CompressedDiffs + ((flags & DiffFlags.Compressed) != 0 ? 1 : 0),
            BytesSent = statistics.BytesSent + bytes,
            RawBytes = statistics.RawBytes + _header.Length + rawLength,
        };
    }

    /// <summary>Forgets the cells marked and the differences planned, as the world session ends.</summary>
    private void ClearDiffs()
    {
        foreach (ChunkDirty dirty in _dirty.Values)
        {
            _dirtyPool.Return(dirty);
        }

        _dirty.Clear();
        foreach (DiffPlan plan in _diffPlans)
        {
            _plans.Return(plan);
        }

        _diffPlans.Clear();
    }

    /// <summary>The key of a chunk in the table of the cells marked: its grid and its coordinate.</summary>
    [HotPath]
    private readonly record struct DirtyKey(Grid Grid, ChunkCoordinate Chunk);

    /// <summary>A client that gets a difference, with the version it has.</summary>
    [HotPath]
    private readonly record struct Recipient(ClientStream Stream, uint Before);

    /// <summary>One cell an event lists, with the states of the server.</summary>
    private struct EventCell
    {
        public int Index;
        public uint OldState;
        public uint NewState;
    }

    /// <summary>What one cause, with one actor, changed in a chunk during the tick.</summary>
    private sealed class DiffEvent
    {
        public readonly EventCell[] Cells = new EventCell[ChunkDiffWire.MaxEventCells];
        public BlockCause? Cause;
        public BlockActor Actor;

        /// <summary>The network identifier of the entity of <see cref="Actor"/> when it is the entity of a player, replicated; the default value otherwise.</summary>
        public NetworkEntityId ActorId;
        public int Total;
        public int Listed;

        [HotPath]
        public void Add(int index, uint oldState, uint newState)
        {
            Total++;
            if (Listed < Cells.Length)
            {
                Cells[Listed++] = new EventCell { Index = index, OldState = oldState, NewState = newState };
            }
        }
    }

    /// <summary>The cells of a chunk that changed during the tick, and the events of their causes.</summary>
    private sealed class ChunkDirty(ObjectPool<DiffEvent> eventPool)
    {
        public readonly ulong[] Mask = new ulong[Chunk.Volume / 64];
        public readonly List<DiffEvent> Events = [];
        public int Count;
        public int EventCount;

        [HotPath]
        public void Mark(int index)
        {
            ref ulong word = ref Mask[index >> 6];
            ulong bit = 1UL << (index & 63);
            if ((word & bit) == 0)
            {
                word |= bit;
                Count++;
            }
        }

        /// <summary>Gets the event of a cause and an actor, started if the chunk has none yet; <see langword="null"/> past the most events a difference carries.</summary>
        [HotPath]
        public DiffEvent? EventFor(BlockCause cause, BlockActor actor)
        {
            for (int i = 0; i < EventCount; i++)
            {
                DiffEvent existing = Events[i];
                if (existing.Actor.Equals(actor) && cause.Equals(existing.Cause))
                {
                    return existing;
                }
            }

            if (EventCount >= ChunkDiffWire.MaxEvents)
            {
                return null;
            }

            DiffEvent started = eventPool.Rent();
            Events.Add(started);
            EventCount++;
            started.Cause = cause;
            started.Actor = actor;
            started.ActorId = default;
            started.Total = 0;
            started.Listed = 0;
            return started;
        }

        [HotPath]
        public void Reset()
        {
            Array.Clear(Mask);
            Count = 0;
            EventCount = 0;
            foreach (DiffEvent chunkEvent in Events)
            {
                eventPool.Return(chunkEvent);
            }

            Events.Clear();
        }
    }

    /// <summary>The difference of one chunk in one tick: what its clients share, and who they are.</summary>
    private sealed class DiffPlan
    {
        public readonly DiffBuffer Payload = new(256);
        public readonly List<Recipient> Recipients = [];
        public byte[] Compressed = [];
        public ChunkCoordinate Chunk;
        public AreaCell Cell;
        public uint After;
        public int EventsLength;
        public bool IsFull;
        public bool HasMetadata;
        public CacheEntry? Entry;

        /// <summary>The replicated grid of the chunk, or <see langword="null"/> for the terrain.</summary>
        public Grid? Grid;

        /// <summary>The key of the network identifier of <see cref="Grid"/>.</summary>
        public ulong GridKey;

        /// <summary>Whether the list holds the whole chunk of a grid, from nothing.</summary>
        public bool IsFresh;

        public void Reset()
        {
            Payload.Clear();
            Recipients.Clear();
            Grid = null;
            GridKey = 0;
            IsFresh = false;
            IsFull = false;
            HasMetadata = false;
            Entry = null;
            EventsLength = 0;
        }
    }
}
