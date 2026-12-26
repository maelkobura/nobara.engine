// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Runtime.InteropServices;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Logging;
using Nobara.Core.Memory;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network.Entities;
using Nobara.Voxel;

namespace Nobara.Network.Voxel;

/// <summary>
/// The server side of the streaming of chunks: it holds the chunks of the
/// area of interest of each client loaded, and sends them, the nearest first,
/// within the rate of each client.
/// </summary>
/// <remarks>
/// <para>
/// For each area, the streamer places two tickets on the terrain of its
/// dimension: the simulation extent at <see cref="TicketLevel.Active"/>, the
/// view at <see cref="TicketLevel.Loaded"/>. A cell that enters the area waits
/// until its chunk is in memory; a cell that leaves after it was sent makes
/// the client forget its chunk.
/// </para>
/// <para>
/// A chunk in memory that leaves the view as the client moves, but stays in
/// the area by its margin, is held by a ticket of its own until the view
/// takes it back or its cell leaves: a client that goes back and forth over
/// the edge of a chunk makes the server unload and produce none of the chunks
/// it has in memory. A view that shrinks holds nothing more, since it shrinks
/// to free chunks.
/// </para>
/// <para>
/// Each tick, in the system <see cref="SystemName"/>, each client receives
/// tokens at its rate, up to a quarter of a second of it, and at least
/// <see cref="MinimumBurst"/>. A client with tokens left takes its waiting
/// cells in order (the simulation extent first, then by distance, a step
/// along Y counting twice), at most <see cref="MaxChunksPerTick"/>, until the
/// estimated size of their records spends its tokens. The chunks that no
/// client sent at their current version are serialized and compressed in a
/// job, once for every client that takes them; the records are then written,
/// cut into fragments, and sent, and their actual size is taken from the
/// tokens, which may go below zero.
/// </para>
/// <para>
/// The system counts the ticks of the <see cref="ViewReducer"/>, which caps
/// the view of the areas when the chunks in memory approach the limit of
/// nVoxel; the view ticket of an area follows its
/// <see cref="InterestArea.EffectiveView"/>.
/// </para>
/// </remarks>
internal sealed partial class ChunkStreamer : ITickSystem, IDisposable
{
    /// <summary>The qualified name of the tick system.</summary>
    public const string SystemName = NetworkVoxelModule.ModuleId + ".stream";

    /// <summary>The most chunks sent to one client in one tick.</summary>
    public const int MaxChunksPerTick = 64;

    /// <summary>The most waiting cells whose chunk is not loaded yet that the selection of one client passes in one tick.</summary>
    public const int MaxUnloadedPerTick = 256;

    /// <summary>The fewest bytes a client may receive in a burst, whatever its rate.</summary>
    public const int MinimumBurst = 64 * 1024;

    /// <summary>The ticks a compressed chunk stays in the cache without being sent.</summary>
    public const int CacheLifetime = 60;

    /// <summary>The system of nNetwork.Entities that moves the areas with the entities of their players.</summary>
    private const string AreasSystem = "nobara.network.entities.areas";

    /// <summary>The interval, in ticks, between two passes over the cache.</summary>
    private const int PurgeInterval = 30;

    /// <summary>What sorts a cell outside the simulation extent after every cell inside it.</summary>
    private const long OutsideSimulation = 1L << 40;

    private readonly ModuleContext _context;
    private readonly INetwork _network;
    private readonly ChunkWire _wire;
    private readonly IInterestAreas _areas;
    private readonly IVoxelWorlds _worlds;
    private readonly IChunkLoading _loading;
    private readonly IWorldSessions _sessions;
    private readonly IChunkSerialization _serialization;
    private readonly IHeightMaps _heightMaps;
    private readonly Logger _logger;
    private readonly ChunkWriteOptions _writeOptions = new(ChunkSections.Channels | ChunkSections.BlockData, ReplicatedOnly: true);
    private readonly List<IDisposable> _subscriptions = [];
    private readonly Dictionary<NetworkConnection, ClientStream> _streams = [];
    private readonly List<ClientStream> _ordered = [];
    private readonly Dictionary<CacheKey, CacheEntry> _cache = [];
    private readonly List<CacheKey> _stale = [];
    private readonly ObjectPool<CacheEntry> _entries;
    private readonly BufferPool _buffers = new();
    private readonly ObjectPool<EncodeSlot> _slotPool = new(() => new EncodeSlot(), capacity: 256);
    private readonly List<EncodeSlot> _slots = [];
    private readonly List<CacheEntry> _encodes = [];
    private readonly List<Selection> _selections = [];
    private readonly ChunkRecordWriter _writer = new();
    private readonly int[] _heights = new int[ChunkWire.HeightCount];
    private readonly double _rate;
    private readonly double _burst;
    private ulong _tick;

    /// <summary>Starts streaming on a server: sets the default extents of the areas, subscribes to them, and registers the tick system.</summary>
    /// <param name="context">The module context of the extension.</param>
    /// <param name="network">The network of the context.</param>
    /// <param name="wire">The message types of the extension.</param>
    /// <param name="attachments">What modules add to the chunks.</param>
    /// <param name="updates">The kinds of updates that modules send, which come later.</param>
    public ChunkStreamer(ModuleContext context, INetwork network, ChunkWire wire, ChunkAttachmentRegistry attachments, List<ChunkUpdates> updates)
    {
        _updates = updates;
        _attachments = attachments;
        _context = context;
        _network = network;
        _wire = wire;
        _areas = network.Areas;
        _worlds = context.Resolve<IVoxelWorlds>();
        _loading = context.Resolve<IChunkLoading>();
        _serialization = context.Resolve<IChunkSerialization>();
        _heightMaps = context.Resolve<IHeightMaps>();
        _networkEntities = context.Resolve<INetworkEntities>();
        _playerEntities = context.Resolve<IPlayerEntities>();
        _logger = context.Logger;
        _dirtyPool = CreateDirtyPool();
        _fresh = new ChunkDirty(_eventPool);
        _entries = new ObjectPool<CacheEntry>(() => new CacheEntry(), ReleaseEntry, capacity: 4096);
        _rate = context.Settings.GetInt(NetworkVoxelSettings.Rate) * 1024.0;
        _compressionThreshold = context.Settings.GetInt(NetworkVoxelSettings.DiffCompressionThreshold);
        _burst = Math.Max(_rate / 4, MinimumBurst);
        Reducer = new ViewReducer(_areas, _loading, _logger);

        // The areas of the players follow the configuration of nVoxel of the server.
        ChunkArea view = _loading.ViewArea;
        ChunkArea simulation = _loading.SimulationArea;
        _areas.DefaultView = new AreaExtent(view.Radius, view.Height);
        _areas.DefaultSimulation = new AreaExtent(simulation.Radius, simulation.Height);

        _subscriptions.Add(_areas.SubscribeAreas(context, OnAreaChanged));
        _subscriptions.Add(_areas.SubscribeCells(context, OnCellChanged));
        _subscriptions.Add(network.Subscribe(context, wire.View, OnViewRequested));
        _subscriptions.Add(network.Subscribe(context, wire.Resend, OnResendRequested));
        _subscriptions.Add(context.Resolve<IVoxelBatches>().Subscribe(context, OnBatch));
        _subscriptions.Add(_loading.SubscribeResidency(context, OnResidency));
        _sessions = context.Resolve<IWorldSessions>();
        _subscriptions.Add(_sessions.SubscribeEnding(context, _ => Clear()));
        IEntityWorlds entityWorlds = context.Resolve<IEntityWorlds>();
        _subscriptions.Add(context.Resolve<ITickSchedule>().AddSystem(context, SystemName, TickStages.Late, this, new TickSystemOptions
        {
            // The areas are where the players are at the end of this tick.
            After = [AreasSystem],

            // The marker of the replicated entities gives the network identifiers of the actors of the display events.
            Reads = [_worlds.ChunkAccess, entityWorlds.GetComponent(_networkEntities.Replicated).Data],
            Side = Side.Server,
        }));
    }

    /// <summary>Gets or sets what sends the settlements of the block requests, after the changes of the tick.</summary>
    public Action? Settled { get; set; }

    /// <summary>Gets what caps the views of the areas when the chunks in memory approach the limit; the module runs its update once a frame, out of the tick systems.</summary>
    public ViewReducer Reducer { get; }

    /// <summary>Gets the number of chunks serialized and compressed so far; internal for the tests.</summary>
    internal long EncodedChunks { get; private set; }

    /// <summary>Gets the number of compressed chunks in the cache; internal for the tests.</summary>
    internal int CachedChunks => _cache.Count;

    /// <summary>Gets what the server sent to a client.</summary>
    /// <param name="connection">The connection of the client.</param>
    /// <param name="statistics">Receives the measurements.</param>
    /// <returns><see langword="false"/> when the connection has no area.</returns>
    public bool TryGetStatistics(NetworkConnection connection, out ChunkStreamStatistics statistics)
    {
        if (!_streams.TryGetValue(connection, out ClientStream? stream))
        {
            statistics = default;
            return false;
        }

        statistics = new ChunkStreamStatistics(stream.ChunksSent, stream.BytesSent, stream.RawBytes, stream.Pending.Count, stream.SimulationTime, stream.Area.ViewLimit, stream.DiffStatistics, stream.AttachmentsSent, stream.AttachmentBytes);
        return true;
    }

    /// <inheritdoc/>
    [HotPath]
    public void Run(in TickTime time)
    {
        _tick = time.Tick;
        if (_tick % PurgeInterval == 0)
        {
            Purge();
        }

        Reducer.Tick(_tick);
        _selections.Clear();
        _encodes.Clear();
        PlanDiffs();
        if (_ordered.Count == 0)
        {
            _changedAttachments.Clear();
            SendUpdates(time);
            return;
        }

        double refill = _rate * time.Delta.TotalSeconds;
        for (int i = 0; i < _ordered.Count; i++)
        {
            ClientStream stream = _ordered[i];
            stream.Tokens = Math.Min(stream.Tokens + refill, _burst);
            if (stream.AreaDirty)
            {
                SendArea(stream);
            }

            if (stream.Tokens > 0 && stream.Terrain is not null && stream.Pending.Count != 0)
            {
                Select(stream, stream.Terrain);
            }
        }

        if (_encodes.Count != 0)
        {
            Encode();
        }

        SendDiffs();

        // To the clients that hold their chunk: the records of this tick carry them already.
        SendAttachments();
        for (int i = 0; i < _selections.Count; i++)
        {
            Send(_selections[i]);
        }

        SendGrids();
        SendUpdates(time);

        // After every change of the tick: a client settles a request once the changes it caused are applied.
        Settled?.Invoke();

        for (int i = 0; i < _ordered.Count; i++)
        {
            ClientStream stream = _ordered[i];
            if (stream.SimulationSent)
            {
                continue;
            }

            stream.Elapsed += time.Delta;
            if (stream.SimulationDirty)
            {
                stream.SimulationDirty = false;
                if (IsSimulationSent(stream))
                {
                    stream.SimulationSent = true;
                    stream.SimulationTime = stream.Elapsed;
                    SendArea(stream);
                }
            }
        }
    }

    /// <summary>Serializes and compresses one chunk of the tick; runs in the job of <see cref="Encode()"/>.</summary>
    /// <param name="index">The index of the chunk in the chunks to encode.</param>
    [HotPath]
    internal void Encode(int index)
    {
        CacheEntry entry = _encodes[index];
        EncodeSlot slot = _slots[index];
        slot.Buffer.Clear();
        _serialization.Write(entry.Grid!, entry.Chunk!, slot.Buffer, _writeOptions);
        slot.AttachmentsLength = _attachments.Write(entry.Grid!, entry.Chunk!.Coordinate, slot.Buffer, slot.Faults);
        ReadOnlySpan<byte> serialized = slot.Buffer.WrittenSpan;
        int room = ChunkWire.MaxCompressedLength(serialized.Length);
        if (slot.Compressed.Length < room)
        {
            Array.Resize(ref slot.Compressed, RoundUp(room));
        }

        slot.RawLength = serialized.Length;
        slot.Length = ChunkWire.Compress(serialized, slot.Compressed);
    }

    /// <summary>Releases the tickets and the subscriptions.</summary>
    public void Dispose()
    {
        Clear();
        foreach (IDisposable subscription in _subscriptions)
        {
            subscription.Dispose();
        }

        _subscriptions.Clear();
        _writer.Dispose();
        _innerWriter.Dispose();
    }

    /// <summary>Rounds a length up to a power of two, so that reused buffers soon hold any chunk.</summary>
    [HotPath]
    internal static int RoundUp(int length) => length <= 1024 ? 1024 : (int)Math.Min(BitOperations.RoundUpToPowerOf2((uint)length), int.MaxValue);

    /// <summary>The key of a column of chunks in the table of the heights sent to a client.</summary>
    [HotPath]
    private static long ColumnKey(int x, int z) => ((long)x << 32) | (uint)z;

    /// <summary>Hashes the heights of a column, to tell whether a client has them already.</summary>
    [HotPath]
    private static ulong Hash(ReadOnlySpan<int> heights)
    {
        ulong hash = 14695981039346656037UL;
        for (int i = 0; i < heights.Length; i++)
        {
            hash = (hash ^ (uint)heights[i]) * 1099511628211UL;
        }

        return hash;
    }

    /// <summary>Estimates the size of the record of a chunk that is not compressed yet, from its palette.</summary>
    [HotPath]
    private static int Estimate(Chunk chunk)
    {
        int count = chunk.Palette.Count;
        int bits = count <= 1 ? 0 : 32 - BitOperations.LeadingZeroCount((uint)(count - 1));
        return ChunkWire.MaxHeaderSize + (count * sizeof(uint)) + (bits * (Chunk.Volume / 8));
    }

    /// <summary>Takes the waiting cells of a client whose chunks are in memory, in order, within its tokens.</summary>
    [HotPath]
    private void Select(ClientStream stream, Grid terrain)
    {
        if (stream.Reorder)
        {
            Reorder(stream);
        }

        List<AreaCell> order = stream.Order;
        double budget = stream.Tokens;
        int taken = 0;
        int scanned = 0;
        int unloaded = 0;

        // The nearest cells first: past a few hundred cells that wait for their chunk, the farther ones wait for a later tick.
        for (; scanned < order.Count && taken < MaxChunksPerTick && budget > 0 && unloaded < MaxUnloadedPerTick; scanned++)
        {
            AreaCell cell = order[scanned];
            if (!stream.Pending.Contains(cell))
            {
                continue;
            }

            var coordinate = new ChunkCoordinate(cell.X, cell.Y, cell.Z);
            if (!terrain.Storage.Overlaps(coordinate))
            {
                // Beyond the bounds of the terrain, a chunk never exists: nothing to send.
                stream.Pending.Remove(cell);
                continue;
            }

            if (!terrain.Storage.TryGetChunk(coordinate, out Chunk? chunk) || !_loading.GetStatus(terrain, coordinate).IsLoaded)
            {
                unloaded++;
                continue;
            }

            CacheEntry entry = Acquire(terrain, chunk!);
            bool heights = PlanHeights(stream, terrain, cell);
            budget -= (entry.IsReady ? ChunkWire.MaxHeaderSize + entry.Length : Estimate(chunk!)) + (heights ? ChunkWire.HeightBytes : 0);
            stream.Pending.Remove(cell);
            _selections.Add(new Selection(stream, cell, entry, heights));
            taken++;
        }

        // Keep the order of the cells still waiting, without those taken or gone; the cells past the scan are left as they are.
        int kept = 0;
        for (int i = 0; i < scanned; i++)
        {
            AreaCell cell = order[i];
            if (stream.Pending.Contains(cell))
            {
                order[kept++] = cell;
            }
        }

        order.RemoveRange(kept, scanned - kept);
    }

    /// <summary>Sorts the waiting cells of a client again, after its center moved or cells entered.</summary>
    [HotPath]
    private void Reorder(ClientStream stream)
    {
        stream.Reorder = false;
        stream.OrderCenter = stream.Area.Center;
        stream.OrderSimulation = stream.Area.Simulation;
        List<AreaCell> order = stream.Order;
        order.Clear();
        foreach (AreaCell cell in stream.Pending)
        {
            order.Add(cell);
        }

        order.Sort(stream.Comparison);
    }

    /// <summary>Gets the cache entry of a chunk at its current version, queuing its encoding when it has none.</summary>
    [HotPath]
    private CacheEntry Acquire(Grid terrain, Chunk chunk)
    {
        var key = new CacheKey(terrain, chunk.Coordinate);
        if (!_cache.TryGetValue(key, out CacheEntry? entry))
        {
            entry = _entries.Rent();
            _cache.Add(key, entry);
            entry.Version = chunk.Version;
            entry.ChannelVersion = chunk.ChannelVersion;
            entry.QueuedTick = 0;
            entry.IsReady = false;
        }

        entry.LastUsed = _tick;
        bool fresh = entry.Version == chunk.Version && entry.ChannelVersion == chunk.ChannelVersion && (entry.IsReady || entry.QueuedTick == _tick);
        if (!fresh)
        {
            entry.Version = chunk.Version;
            entry.ChannelVersion = chunk.ChannelVersion;
            entry.IsReady = false;
        }

        if (!entry.IsReady && entry.QueuedTick != _tick)
        {
            entry.QueuedTick = _tick;
            entry.Grid = terrain;
            entry.Chunk = chunk;
            _encodes.Add(entry);
        }

        return entry;
    }

    /// <summary>Serializes and compresses the chunks of the tick in a job that reads the chunks, then keeps the results in the cache.</summary>
    [HotPath]
    private void Encode()
    {
        while (_slots.Count < _encodes.Count)
        {
            _slots.Add(_slotPool.Rent());
        }

        _context.Jobs.ScheduleFor(new EncodeJob(this), _encodes.Count, 1, new JobAccess([_worlds.ChunkAccess], [])).Complete();
        for (int i = 0; i < _encodes.Count; i++)
        {
            CacheEntry entry = _encodes[i];
            EncodeSlot slot = _slots[i];
            if (entry.Data.Length == 0 || BufferPool.Class(entry.Data.Length) != BufferPool.Class(slot.Length))
            {
                // A buffer of the size of the chunk, so that buffers of each size come back for chunks of that size.
                _buffers.Return(entry.Data);
                entry.Data = _buffers.Rent(slot.Length);
            }

            slot.Compressed.AsSpan(0, slot.Length).CopyTo(entry.Data);
            entry.Length = slot.Length;
            entry.RawLength = slot.RawLength;
            entry.AttachmentsLength = slot.AttachmentsLength;
            entry.IsReady = true;
            entry.Grid = null;
            entry.Chunk = null;
        }

        EncodedChunks += _encodes.Count;
        for (int i = 0; i < _encodes.Count; i++)
        {
            if (_slots[i].Faults.Count != 0) Report(_slots[i].Faults);
        }
    }

    /// <summary>Writes the record of a chosen chunk, with the heights of its column when the client lacks them, and sends its fragments.</summary>
    [HotPath]
    private void Send(in Selection selection)
    {
        ClientStream stream = selection.Stream;
        AreaCell cell = selection.Cell;
        CacheEntry entry = selection.Entry;
        Grid? terrain = stream.Terrain;
        if (terrain is null || !entry.IsReady)
        {
            // The dimension changed during the tick, or the encoding failed: the cell waits again if it is still in the area.
            ForgetColumn(stream, cell, selection.Heights);
            if (stream.Area.Contains(cell) && !stream.IsRemoved)
            {
                stream.Pending.Add(cell);
                stream.Reorder = true;
            }

            return;
        }

        ReadOnlySpan<int> heights = selection.Heights && _heightMaps.CopyColumn(terrain, cell.X, cell.Z, _heights) ? _heights : default;
        var coordinate = new ChunkCoordinate(cell.X, cell.Y, cell.Z);
        stream.Sent[cell] = entry.Version;
        stream.SimulationDirty = true;
        if (!_writer.TryWriteCompressed(coordinate, entry.Version, entry.Data.AsSpan(0, entry.Length), entry.RawLength, heights, out string? reason, entry.AttachmentsLength))
        {
            // No client would accept it: it is given up, so that the area does not wait for it.
            _logger.Warning(reason!);
            return;
        }

        long bytes = 0;
        int fragments = _writer.FragmentCount;
        for (int i = 0; i < fragments; i++)
        {
            ReadOnlySpan<byte> message = _writer.GetFragment(i);
            _network.Send(stream.Area.Connection, _wire.Chunk, message);
            bytes += message.Length;
        }

        stream.Tokens -= bytes;
        stream.ChunksSent++;
        stream.BytesSent += bytes;
        stream.RawBytes += entry.RawLength + (heights.IsEmpty ? 0 : ChunkWire.HeightBytes);
    }

    /// <summary>
    /// Counts a chunk chosen for a client in its column, and tells whether its
    /// record carries the heights of the column: when the client was never
    /// sent them, or they changed since.
    /// </summary>
    [HotPath]
    private bool PlanHeights(ClientStream stream, Grid terrain, AreaCell cell)
    {
        ref ColumnState state = ref CollectionsMarshal.GetValueRefOrAddDefault(stream.Columns, ColumnKey(cell.X, cell.Z), out _);
        state.Chunks++;
        if (!_heightMaps.CopyColumn(terrain, cell.X, cell.Z, _heights))
        {
            return false;
        }

        ulong hash = Hash(_heights);
        if (state.HasHash && state.Hash == hash)
        {
            return false;
        }

        state.Hash = hash;
        state.HasHash = true;
        return true;
    }

    /// <summary>Uncounts a chunk of a client in its column: one it no longer holds, or one it was not sent after all.</summary>
    /// <param name="stream">The client.</param>
    /// <param name="cell">The cell of the chunk.</param>
    /// <param name="heights">Whether the heights were planned with it, and are then not sent either.</param>
    [HotPath]
    private static void ForgetColumn(ClientStream stream, AreaCell cell, bool heights)
    {
        long column = ColumnKey(cell.X, cell.Z);
        ref ColumnState state = ref CollectionsMarshal.GetValueRefOrNullRef(stream.Columns, column);
        if (System.Runtime.CompilerServices.Unsafe.IsNullRef(ref state))
        {
            return;
        }

        if (heights)
        {
            state.HasHash = false;
        }

        if (--state.Chunks <= 0)
        {
            stream.Columns.Remove(column);
        }
    }

    /// <summary>Tells whether every cell of the simulation extent around the center of a client, in its area, was sent.</summary>
    [HotPath]
    private static bool IsSimulationSent(ClientStream stream)
    {
        Grid? terrain = stream.Terrain;
        if (terrain is null)
        {
            return false;
        }

        InterestArea area = stream.Area;
        AreaExtent extent = area.Simulation;
        AreaCell center = area.Center;
        for (int dx = -extent.Radius; dx <= extent.Radius; dx++)
        {
            for (int dz = -extent.Radius; dz <= extent.Radius; dz++)
            {
                if (!extent.Contains(dx, 0, dz))
                {
                    continue;
                }

                for (int dy = -extent.Height; dy <= extent.Height; dy++)
                {
                    long x = (long)center.X + dx;
                    long y = (long)center.Y + dy;
                    long z = (long)center.Z + dz;
                    if (x is < int.MinValue or > int.MaxValue || y is < int.MinValue or > int.MaxValue || z is < int.MinValue or > int.MaxValue)
                    {
                        continue;
                    }

                    var cell = new AreaCell((int)x, (int)y, (int)z);
                    if (area.Contains(cell) && !stream.Sent.ContainsKey(cell) && terrain.Storage.Overlaps(new ChunkCoordinate(cell.X, cell.Y, cell.Z)))
                    {
                        return false;
                    }
                }
            }
        }

        return true;
    }

    /// <summary>Queues the area of a client for it.</summary>
    [HotPath]
    private void SendArea(ClientStream stream)
    {
        stream.AreaDirty = false;
        InterestArea area = stream.Area;
        AreaExtent view = area.EffectiveView;
        AreaExtent simulation = area.Simulation;
        var message = new AreaMessage
        {
            Dimension = area.Dimension.Value,
            CenterX = area.Center.X,
            CenterY = area.Center.Y,
            CenterZ = area.Center.Z,
            ViewRadius = view.Radius,
            ViewHeight = view.Height,
            SimulationRadius = simulation.Radius,
            SimulationHeight = simulation.Height,
            SimulationSent = stream.SimulationSent,
        };
        _network.Send(area.Connection, _wire.Area, message);
    }

    /// <summary>Drops the compressed chunks that no client sent for a while.</summary>
    [HotPath]
    private void Purge()
    {
        _stale.Clear();
        foreach (KeyValuePair<CacheKey, CacheEntry> pair in _cache)
        {
            if (_tick - pair.Value.LastUsed > CacheLifetime)
            {
                _stale.Add(pair.Key);
            }
        }

        for (int i = 0; i < _stale.Count; i++)
        {
            if (_cache.Remove(_stale[i], out CacheEntry? entry))
            {
                _entries.Return(entry);
            }
        }
    }

    private void OnAreaChanged(InterestArea area, AreaChange change)
    {
        switch (change)
        {
            case AreaChange.Created:
            {
                var stream = new ClientStream(area) { Tokens = _burst };
                _streams[area.Connection] = stream;
                _ordered.Add(stream);
                PlaceTickets(stream);
                break;
            }

            case AreaChange.Moved when _streams.TryGetValue(area.Connection, out ClientStream? stream):
                if (area.Dimension != stream.Dimension)
                {
                    // Every cell of the old dimension left already: start again as at the creation.
                    DisposeTickets(stream);
                    stream.Columns.Clear();
                    stream.SimulationSent = false;
                    stream.SimulationTime = null;
                    stream.Elapsed = TimeSpan.Zero;
                    stream.AreaDirty = true;
                    PlaceTickets(stream);
                }
                else
                {
                    stream.Simulation?.Move(area.Position);
                    KeepMargin(stream);
                    stream.View?.Move(area.Position);
                    ReleaseViewed(stream);
                }

                stream.Reorder = true;
                stream.SimulationDirty = true;
                break;

            case AreaChange.Resized when _streams.TryGetValue(area.Connection, out ClientStream? stream):
                // Only the tickets whose extent changed are placed again.
                if (stream.Simulation?.Area != Area(area.Simulation))
                {
                    stream.Simulation?.Dispose();
                    stream.Simulation = null;
                }

                if (stream.View?.Area != Area(area.EffectiveView))
                {
                    stream.View?.Dispose();
                    stream.View = null;
                }

                PlaceTickets(stream);
                ReleaseViewed(stream);
                stream.AreaDirty = true;
                stream.Reorder = true;
                stream.SimulationDirty = true;
                break;

            case AreaChange.Removed when _streams.Remove(area.Connection, out ClientStream? stream):
                DisposeTickets(stream);
                ReleaseGrids(stream);
                stream.IsRemoved = true;
                _ordered.Remove(stream);
                break;
        }
    }

    private void OnCellChanged(InterestArea area, AreaCell cell, bool entered)
    {
        if (!_streams.TryGetValue(area.Connection, out ClientStream? stream))
        {
            return;
        }

        if (entered)
        {
            if (!stream.Sent.ContainsKey(cell) && stream.Pending.Add(cell))
            {
                stream.Reorder = true;
            }

            return;
        }

        if (stream.Margin.Remove(cell, out ChunkTicket? ticket))
        {
            ticket.Dispose();
        }

        if (!stream.Sent.Remove(cell))
        {
            stream.Pending.Remove(cell);
            return;
        }

        _network.Send(area.Connection, _wire.Unload, new ChunkUnloadMessage { X = cell.X, Y = cell.Y, Z = cell.Z });
        ForgetColumn(stream, cell, heights: false);
    }

    private void OnViewRequested(NetworkConnection sender, in ViewRequestMessage message)
    {
        if (!_areas.TryGet(sender, out InterestArea? area))
        {
            return;
        }

        // A client never gets more than the view of the server.
        AreaExtent most = _areas.DefaultView;
        area.SetView(new AreaExtent(Math.Min(message.Radius, most.Radius), Math.Min(message.Height, most.Height)));
    }

    private void OnResidency(ChunkResidencyChange change)
    {
        if (change.Kind == ChunkResidencyKind.Unloading && change.Grid.IsTerrain) ForgetAttachments(change.Grid, change.Chunk);
        if (change.Kind == ChunkResidencyKind.Unloading && _cache.Remove(new CacheKey(change.Grid, change.Chunk), out CacheEntry? entry))
        {
            _entries.Return(entry);
        }
    }

    /// <summary>Places the tickets of a client that it lacks, on the terrain of its dimension.</summary>
    private void PlaceTickets(ClientStream stream)
    {
        InterestArea area = stream.Area;
        stream.Dimension = area.Dimension;
        if (!_worlds.TryGetTerrain(area.Dimension, out Grid? terrain) || terrain is null)
        {
            stream.Terrain = null;
            _logger.Warning($"The dimension {area.Dimension} has no terrain: no chunk is sent to the {area}.");
            return;
        }

        stream.Terrain = terrain;
        stream.Simulation ??= _loading.AddAreaTicket(_context, terrain, area.Position, Area(area.Simulation), TicketLevel.Active);
        stream.View ??= _loading.AddAreaTicket(_context, terrain, area.Position, Area(area.EffectiveView), TicketLevel.Loaded);
    }

    /// <summary>
    /// Holds the chunks in memory that the view ticket of a client is about to
    /// leave but that stay in its area by the margin. Call it once the area
    /// moved, before the view ticket does.
    /// </summary>
    private void KeepMargin(ClientStream stream)
    {
        // While the session ends, a module may still move an area, but no ticket can be placed.
        if (stream.View is not { IsActive: true } ticket || _sessions.State == SessionState.Ending)
        {
            return;
        }

        InterestArea area = stream.Area;
        AreaExtent view = area.EffectiveView;
        AreaCell center = area.Center;
        ChunkCoordinate from = ticket.Center;
        ChunkArea held = ticket.Area;
        for (int dx = -held.Radius; dx <= held.Radius; dx++)
        {
            for (int dz = -held.Radius; dz <= held.Radius; dz++)
            {
                if (!held.Contains(dx, 0, dz))
                {
                    continue;
                }

                for (int dy = -held.Height; dy <= held.Height; dy++)
                {
                    // Near the ends of the coordinates, a cell that wraps around is not in the area.
                    var cell = new AreaCell(unchecked(from.X + dx), unchecked(from.Y + dy), unchecked(from.Z + dz));
                    if (view.Contains((long)cell.X - center.X, (long)cell.Y - center.Y, (long)cell.Z - center.Z)
                        || !area.Contains(cell)
                        || stream.Margin.ContainsKey(cell))
                    {
                        continue;
                    }

                    // A chunk still to load is left to the view: the margin asks for no chunk.
                    var chunk = new ChunkCoordinate(cell.X, cell.Y, cell.Z);
                    if (_loading.GetStatus(ticket.Grid, chunk).IsLoaded)
                    {
                        stream.Margin.Add(cell, _loading.AddTicket(_context, ticket.Grid, chunk, TicketLevel.Loaded));
                    }
                }
            }
        }
    }

    /// <summary>Releases the tickets of the margin of a client whose chunks its view ticket holds again.</summary>
    private static void ReleaseViewed(ClientStream stream)
    {
        AreaExtent view = stream.Area.EffectiveView;
        AreaCell center = stream.Area.Center;
        foreach ((AreaCell cell, ChunkTicket ticket) in stream.Margin)
        {
            if (view.Contains((long)cell.X - center.X, (long)cell.Y - center.Y, (long)cell.Z - center.Z))
            {
                // Removing an entry does not disturb the enumeration of a dictionary.
                stream.Margin.Remove(cell);
                ticket.Dispose();
            }
        }
    }

    private static void DisposeTickets(ClientStream stream)
    {
        foreach (ChunkTicket ticket in stream.Margin.Values)
        {
            ticket.Dispose();
        }

        stream.Margin.Clear();
        stream.Simulation?.Dispose();
        stream.View?.Dispose();
        stream.Simulation = null;
        stream.View = null;
        stream.Terrain = null;
    }

    private static ChunkArea Area(AreaExtent extent) => new(extent.Radius, extent.Height);

    /// <summary>Resets a cache entry returned to its pool, and gives its buffer back.</summary>
    private void ReleaseEntry(CacheEntry entry)
    {
        _buffers.Return(entry.Data);
        entry.Data = [];
        entry.Reset();
    }

    /// <summary>Forgets every client and every compressed chunk, as the world session ends.</summary>
    private void Clear()
    {
        foreach (ClientStream stream in _ordered)
        {
            DisposeTickets(stream);
            stream.IsRemoved = true;
        }

        _ordered.Clear();
        _streams.Clear();
        _gridHolders.Clear();
        foreach (CacheEntry entry in _cache.Values)
        {
            _entries.Return(entry);
        }

        _cache.Clear();
        ClearDiffs();
        ClearAttachments();
    }

    /// <summary>The key of a chunk in the cache: its grid and its coordinate.</summary>
    [HotPath]
    private readonly record struct CacheKey(Grid Grid, ChunkCoordinate Chunk);

    /// <summary>A chunk chosen for a client in a tick, and whether its record carries the heights of its column.</summary>
    [HotPath]
    private readonly record struct Selection(ClientStream Stream, AreaCell Cell, CacheEntry Entry, bool Heights);

    /// <summary>What a client was sent of a column of chunks: how many of its chunks it holds, and the hash of the last heights it received.</summary>
    private struct ColumnState
    {
        public int Chunks;
        public bool HasHash;
        public ulong Hash;
    }

    /// <summary>A chunk compressed at one version, shared by every client that takes it.</summary>
    private sealed class CacheEntry
    {
        public byte[] Data = [];
        public int Length;
        public int RawLength;
        public int AttachmentsLength;
        public uint Version;

        /// <summary>The version of the channels written in place, which no difference follows: the record is encoded again when it moves, and nobody is sent the chunk again for it.</summary>
        public uint ChannelVersion;
        public bool IsReady;
        public ulong QueuedTick;
        public ulong LastUsed;
        public Grid? Grid;
        public Chunk? Chunk;

        public void Reset()
        {
            Length = 0;
            RawLength = 0;
            AttachmentsLength = 0;
            Version = 0;
            ChannelVersion = 0;
            IsReady = false;
            QueuedTick = 0;
            LastUsed = 0;
            Grid = null;
            Chunk = null;
        }
    }

    /// <summary>
    /// The buffers of the compressed chunks of the cache, by power of two: a
    /// chunk takes a buffer of its size, and gives it back when it leaves the
    /// cache, so that once the cache has grown to the traffic, chunks of any
    /// size find a buffer.
    /// </summary>
    private sealed class BufferPool
    {
        private const int Smallest = 10;
        private readonly List<byte[]>[] _sizes;

        public BufferPool()
        {
            _sizes = new List<byte[]>[32];
            for (int i = 0; i < _sizes.Length; i++)
            {
                _sizes[i] = [];
            }
        }

        /// <summary>Gets the power of two of the buffers that hold a length.</summary>
        [HotPath]
        public static int Class(int length) => length <= 1 << Smallest ? Smallest : 32 - BitOperations.LeadingZeroCount((uint)(length - 1));

        /// <summary>Takes a buffer of the class of a length, or allocates one when none is left.</summary>
        [HotPath]
        public byte[] Rent(int length)
        {
            int size = Class(length);
            List<byte[]> buffers = _sizes[size];
            if (buffers.Count == 0)
            {
                return GC.AllocateUninitializedArray<byte>(1 << size);
            }

            byte[] buffer = buffers[^1];
            buffers.RemoveAt(buffers.Count - 1);
            return buffer;
        }

        /// <summary>Keeps a buffer for a later chunk of its size.</summary>
        [HotPath]
        public void Return(byte[] buffer)
        {
            if (buffer.Length != 0)
            {
                _sizes[Class(buffer.Length)].Add(buffer);
            }
        }
    }

    /// <summary>The buffers of one chunk encoded in the job, reused from tick to tick.</summary>
    private sealed class EncodeSlot
    {
        public readonly ChunkBuffer Buffer = new();
        public byte[] Compressed = [];
        public int Length;
        public int RawLength;
        public int AttachmentsLength;

        /// <summary>The attachments the job left out, reported on the loop thread.</summary>
        public readonly List<(ChunkAttachment Attachment, Exception Exception)> Faults = [];
    }

    /// <summary>What the server knows of one client: its area, its tickets, its cells, its tokens, and its measurements.</summary>
    private sealed class ClientStream
    {
        public ClientStream(InterestArea area)
        {
            Area = area;
            Dimension = area.Dimension;
            Comparison = Compare;
        }

        public InterestArea Area { get; }

        public Comparison<AreaCell> Comparison { get; }

        /// <summary>The cells the client holds, with the version of the chunk it has: the one of its record, then the one of each difference sent.</summary>
        public Dictionary<AreaCell, uint> Sent { get; } = [];

        public HashSet<AreaCell> Pending { get; } = [];

        public List<AreaCell> Order { get; } = [];

        public Dictionary<long, ColumnState> Columns { get; } = [];

        public DimensionId Dimension { get; set; }

        public Grid? Terrain { get; set; }

        public AreaTicket? Simulation { get; set; }

        public AreaTicket? View { get; set; }

        /// <summary>The tickets of the chunks that left the view as the client moved, but that the margin keeps in the area.</summary>
        public Dictionary<AreaCell, ChunkTicket> Margin { get; } = [];

        public AreaCell OrderCenter { get; set; }

        public AreaExtent OrderSimulation { get; set; }

        public double Tokens { get; set; }

        public bool Reorder { get; set; } = true;

        public bool AreaDirty { get; set; } = true;

        public bool SimulationDirty { get; set; } = true;

        public bool SimulationSent { get; set; }

        public bool IsRemoved { get; set; }

        public TimeSpan Elapsed { get; set; }

        public TimeSpan? SimulationTime { get; set; }

        public long ChunksSent { get; set; }

        public long BytesSent { get; set; }

        public long RawBytes { get; set; }

        public DiffStreamStatistics DiffStatistics { get; set; }

        public long AttachmentsSent { get; set; }

        public long AttachmentBytes { get; set; }

        /// <summary>What the client was sent of each kind of updates, by its index.</summary>
        public List<ChunkUpdateStatistics> Updates { get; } = [];

        /// <summary>The replicated grids the client holds.</summary>
        public Dictionary<Grid, HeldGrid> Grids { get; } = [];

        /// <summary>The chunks of grids that wait to be sent fresh, in order.</summary>
        public Queue<GridChunk> GridPending { get; } = new();


        /// <summary>Orders the cells: those of the simulation extent first, then by distance, a step along Y counting twice.</summary>
        [HotPath]
        private int Compare(AreaCell left, AreaCell right) => Key(left).CompareTo(Key(right));

        [HotPath]
        private long Key(AreaCell cell)
        {
            long dx = (long)cell.X - OrderCenter.X;
            long dy = (long)cell.Y - OrderCenter.Y;
            long dz = (long)cell.Z - OrderCenter.Z;
            long distance = (dx * dx) + (dz * dz) + (4 * dy * dy);
            return OrderSimulation.Contains(dx, dy, dz) ? distance : distance + OutsideSimulation;
        }
    }

    /// <summary>Encodes the chunks of the tick, one index per chunk.</summary>
    [HotPath]
    private readonly struct EncodeJob : IJobFor
    {
        private readonly ChunkStreamer _owner;

        public EncodeJob(ChunkStreamer owner) => _owner = owner;

        [HotPath]
        public void Execute(int index) => _owner.Encode(index);
    }
}
