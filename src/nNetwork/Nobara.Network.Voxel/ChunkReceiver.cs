// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Core.Memory;
using Nobara.Game;
using Nobara.Network.Entities;
using Nobara.Voxel;

namespace Nobara.Network.Voxel;

/// <summary>
/// The client side of the streaming of chunks: it keeps the records the
/// server sends until nVoxel asks for their chunks, and is the only provider
/// of the terrains while the client is connected or connecting.
/// </summary>
/// <remarks>
/// <para>
/// A record that arrives holds its chunk with a ticket at
/// <see cref="TicketLevel.Loaded"/>, so the blocks of the client never tick,
/// or asks nVoxel to produce the chunk again when it is in memory. The
/// content provider then decompresses and reads the record in the job of
/// nVoxel, the states translated by the session table of the block states. A
/// record that does not read leaves its chunk empty; it is counted and
/// logged, and the client stays connected.
/// </para>
/// <para>
/// A chunk the server tells the client to forget loses its ticket; a move to
/// another dimension forgets every chunk. During a session that starts while
/// the client connects, the loading task <see cref="LoadingTaskName"/> ends
/// once the server sent the simulation extent and every chunk of it that
/// arrived is loaded, and meshed when nVoxel.Renderer is present; at once
/// when the client has no terrain in the dimension of the area.
/// </para>
/// </remarks>
internal sealed partial class ChunkReceiver : IChunkContentProvider, IDisposable
{
    /// <summary>The name of the loading task of the chunks of the simulation extent.</summary>
    public const string LoadingTaskName = "network.chunks";

    /// <summary>The priority of the content provider: above every other, since the server is the only source of the terrain of a client.</summary>
    public const int ProviderPriority = int.MaxValue;

    /// <summary>The session index table of the block states, registered by nBlocks.</summary>
    private const string StatesTable = "blocks.states";

    /// <summary>The optional module whose meshing ends the loading.</summary>
    private const string RendererId = "nobara.voxel.renderer";

    private readonly ModuleContext _context;
    private readonly INetwork _network;
    private readonly ChunkWire _wire;
    private readonly IVoxelWorlds _worlds;
    private readonly IChunkLoading _loading;
    private readonly IChunkSerialization _serialization;
    private readonly IWorldSessions _sessions;
    private readonly Logger _logger;
    private readonly ChunkProviderHandle _provider;
    private readonly Func<Grid, ChunkCoordinate, bool>? _isMeshed;
    private readonly List<IDisposable> _subscriptions = [];
    private readonly ChunkFragmentAssembler _assembler = new();
    private readonly Dictionary<ChunkCoordinate, RecordSlot> _records = [];
    private readonly Dictionary<ChunkCoordinate, ChunkTicket> _tickets = [];
    private readonly List<ChunkCoordinate> _reloads = [];
    private readonly ObjectPool<RecordSlot> _slots = new(() => new RecordSlot(), slot => slot.Error = null, capacity: 1024);
    private readonly ObjectPool<Landing> _landings;
    private readonly Lock _gate = new();

    // Guarded by _gate: the records nVoxel took and is reading in its jobs, then those it read.
    private readonly Dictionary<SlotKey, RecordSlot> _inFlight = [];
    private List<RecordSlot> _done = [];
    private List<RecordSlot> _drained = [];

    private NetworkConnection? _connection;
    private SessionStateMap? _states;

    /// <summary>Gets the translation of the states of the client to those of its server, on a connection; <see langword="null"/> when both are the same.</summary>
    internal IChunkStateMap? States => _states;

    /// <summary>Gets the terrain the server streams to the client, once its area arrived.</summary>
    internal Grid? Terrain
    {
        [HotPath]
        get => _terrain;
    }
    private LoadingTask? _task;
    private Grid? _terrain;
    private bool _hasArea;
    private DimensionId _dimension;
    private AreaCell _center;
    private AreaExtent _simulation;
    private bool _simulationSent;
    private bool _wake;
    private bool _measured;
    private long _chunksReceived;
    private long _bytesReceived;
    private long _rejectedRecords;
    private TimeSpan _elapsed;
    private TimeSpan? _loadTime;

    /// <summary>Starts receiving on a client: adds the content provider, and subscribes to the messages, the connections, the residency of chunks, and the session.</summary>
    /// <param name="context">The module context of the extension.</param>
    /// <param name="network">The network of the context.</param>
    /// <param name="wire">The message types of the extension.</param>
    /// <param name="attachments">What modules add to the chunks.</param>
    /// <param name="updates">The kinds of updates that modules send, which come later (<see cref="Attach"/>).</param>
    /// <param name="raise">Hands a display event to the subscribers.</param>
    public ChunkReceiver(ModuleContext context, INetwork network, ChunkWire wire, ChunkAttachmentRegistry attachments, List<ChunkUpdates> updates, Action<ChunkDisplayEvent> raise)
    {
        _updates = updates;
        _attachments = attachments;
        _raise = raise;
        _context = context;
        _network = network;
        _wire = wire;
        _worlds = context.Resolve<IVoxelWorlds>();
        _loading = context.Resolve<IChunkLoading>();
        _serialization = context.Resolve<IChunkSerialization>();
        _sessions = context.Resolve<IWorldSessions>();
        _batches = context.Resolve<IVoxelBatches>();
        _networkEntities = context.Resolve<INetworkEntities>();
        _landings = new ObjectPool<Landing>(() => new Landing(this), capacity: 1024);
        _logger = context.Logger;
        _isMeshed = context.IsModuleActive(RendererId) ? VoxelMeshingProbe.Create(context) : null;

        _provider = _loading.AddProvider(context, this, ProviderPriority);
        _subscriptions.Add(_provider);
        _subscriptions.Add(network.Subscribe(context, wire.Chunk, OnChunk));
        _subscriptions.Add(network.Subscribe(context, wire.Diff, OnDiff));
        _subscriptions.Add(network.Subscribe(context, wire.Attachment, OnAttachment));
        _subscriptions.Add(network.Subscribe(context, wire.Unload, OnUnload));
        _subscriptions.Add(network.Subscribe(context, wire.Area, OnArea));
        _subscriptions.Add(network.SubscribeConnections(context, OnConnection));
        _subscriptions.Add(_loading.SubscribeResidency(context, OnResidency));
        _subscriptions.Add(_sessions.SubscribeStarting(context, OnStarting));
        _subscriptions.Add(_sessions.SubscribeEnding(context, _ => Forget()));
        _subscriptions.Add(context.Resolve<ITickSchedule>().AddSystem(context, UpdatesSystemName, TickStages.World, this, new TickSystemOptions
        {
            // The batches write the differences that came before the updates.
            After = ["nobara.voxel.batches"],
            Writes = [_worlds.ChunkAccess],
            Side = Side.Client,
        }));
    }

    /// <summary>Gets the number of chunks whose ticket the receiver holds; internal for the tests.</summary>
    internal int HeldChunks => _tickets.Count;

    /// <summary>Gets what the client received from its server.</summary>
    /// <param name="statistics">Receives the measurements.</param>
    /// <returns><see langword="false"/> before the first connection entered the world.</returns>
    public bool TryGetStatistics(out ChunkReceiveStatistics statistics)
    {
        if (!_measured)
        {
            statistics = default;
            return false;
        }

        statistics = new ChunkReceiveStatistics(_chunksReceived, _bytesReceived, _rejectedRecords, _loadTime, new DiffReceiveStatistics(_diffsReceived, _diffBytes, _diffsApplied, _versionMismatches, _diffsRejected, _resends), _attachmentsReceived, _attachmentsRejected);
        return true;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// While the context is the client of a connection, from the moment it
    /// starts connecting, the server is the only source of the terrain: a
    /// chunk of a terrain that has no record yet is kept for later, in any
    /// dimension, and never asked of the providers below, such as a local
    /// generator. The grids other than the terrains are declined, and so is
    /// every chunk while the context is not connected or connecting.
    /// </remarks>
    public ChunkOffer Offer(in ChunkRequest request)
    {
        if (!request.IsTerrain || !IsClientOfConnection())
        {
            // A grid of the client, or no connection: the client loads it as it would without the network.
            return ChunkOffer.Declined;
        }

        if (!_hasArea)
        {
            // The area comes first on the channel of the chunks: the server tells the dimension soon.
            return ChunkOffer.Later;
        }

        if (_terrain is null && _worlds.TryGetTerrain(_dimension, out Grid? terrain))
        {
            // The terrain of the dimension of the area was created after the area arrived.
            _terrain = terrain;
        }

        if (request.Dimension != _dimension || _terrain is null || request.Grid != _terrain.Identifier)
        {
            // A terrain the server does not stream now: it waits for the server, never for a local generator.
            return ChunkOffer.Later;
        }

        if (!_records.Remove(request.Chunk, out RecordSlot? slot))
        {
            return ChunkOffer.Later;
        }

        slot.States = _states;
        slot.Attachments = _attachmentTable;
        bool taken;
        lock (_gate)
        {
            taken = _inFlight.TryAdd(new SlotKey(request.Grid, request.Chunk), slot);
        }

        if (!taken)
        {
            // An earlier record of the same chunk is still in a job: ask again at the next frame.
            _records.Add(request.Chunk, slot);
            _wake = true;
            return ChunkOffer.Later;
        }

        return ChunkOffer.Accepted;
    }

    /// <inheritdoc/>
    [HotPath]
    public void Produce(in ChunkRequest request, ChunkContent content)
    {
        RecordSlot? slot;
        lock (_gate)
        {
            _inFlight.Remove(new SlotKey(request.Grid, request.Chunk), out slot);
        }

        if (slot is null)
        {
            return;
        }

        try
        {
            if (!Read(slot, content, out string? error))
            {
                // The values read so far are dropped: the chunk is air.
                content.Clear();
                slot.Error = error ?? "the record does not read";
            }
            else
            {
                // The differences that follow this record wait for the chunk to hold it.
                content.Applied = slot.Landing?.Callback;
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            content.Clear();
            slot.Error = exception.Message;
        }
        finally
        {
            lock (_gate)
            {
                _done.Add(slot);
            }
        }
    }

    /// <summary>
    /// Runs once a frame, after the messages of the frame were handled: gives
    /// back the records nVoxel read, asks again for the chunks that a newer
    /// record waits for, wakes the provider once for the records that arrived,
    /// and follows the loading of the simulation extent.
    /// </summary>
    /// <param name="delta">The time since the previous frame.</param>
    public void Update(TimeSpan delta)
    {
        Drain();
        if (_reloads.Count != 0)
        {
            if (_terrain is not null)
            {
                for (int i = 0; i < _reloads.Count; i++)
                {
                    if (_records.ContainsKey(_reloads[i]))
                    {
                        _loading.Reload(_terrain, _reloads[i]);
                        _wake = true;
                    }
                }
            }

            _reloads.Clear();
        }

        if (_wake)
        {
            _wake = false;
            _provider.Wake();
        }

        FlushLanded();
        Follow(delta);
    }

    /// <summary>Removes the provider and the subscriptions, and releases the tickets and the buffers.</summary>
    public void Dispose()
    {
        Forget();
        foreach (IDisposable subscription in _subscriptions)
        {
            subscription.Dispose();
        }

        _subscriptions.Clear();
        _assembler.Dispose();
        _diffAssembler.Dispose();
    }

    /// <summary>Tells whether the context is connected or connecting to a server.</summary>
    private bool IsClientOfConnection()
    {
        IReadOnlyList<NetworkConnection> connections = _network.Connections;
        for (int i = 0; i < connections.Count; i++)
        {
            if (connections[i].State != ConnectionState.Disconnected)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Decompresses and reads a record into the content of its chunk.</summary>
    [HotPath]
    private bool Read(RecordSlot slot, ChunkContent content, out string? error)
    {
        ReadOnlySpan<byte> record = slot.Record.AsSpan(0, slot.Length);
        ChunkRecordHeader header = slot.Header;
        if (slot.Raw.Length < header.RawLength)
        {
            if (slot.Raw.Length != 0)
            {
                ArrayPool<byte>.Shared.Return(slot.Raw);
            }

            slot.Raw = ArrayPool<byte>.Shared.Rent(header.RawLength);
        }

        if (!ChunkWire.TryDecompressChunk(record, header, slot.Raw, out error))
        {
            return false;
        }

        var options = new ChunkReadOptions(ReplicatedOnly: true, States: slot.States);
        int chunkLength = header.RawLength - header.AttachmentsLength;
        if (!_serialization.TryRead(slot.Raw.AsSpan(0, chunkLength), content, options, out error))
        {
            return false;
        }

        if (header.HasHeights)
        {
            if (!ChunkWire.TryDecompressHeights(record, header, slot.Heights, out error))
            {
                return false;
            }

            content.SetColumnHeights(slot.Heights);
        }

        if (slot.Landing is { } landing && !_attachments.TryRead(slot.Raw.AsSpan(chunkLength, header.AttachmentsLength), slot.Attachments, landing.Prepare(_attachments.Attachments.Count), ref slot.MalformedAttachments))
        {
            error = "the attachments of the chunk are malformed";
            return false;
        }

        return true;
    }

    /// <summary>Gives back the records that the jobs of nVoxel read, counting and logging those that did not read.</summary>
    private void Drain()
    {
        lock (_gate)
        {
            (_done, _drained) = (_drained, _done);
        }

        for (int i = 0; i < _drained.Count; i++)
        {
            RecordSlot slot = _drained[i];
            if (slot.Error is not null)
            {
                _rejectedRecords++;
                _logger.Warning("A chunk record from the server does not read, and its chunk stays empty: " + slot.Error);
                Break(slot.Header.Chunk);
            }

            if (slot.MalformedAttachments > 0)
            {
                RejectAttachments(slot.Header.Chunk, slot.MalformedAttachments);
                slot.MalformedAttachments = 0;
            }

            if (slot.Error is not null)
            {
                // Nothing will call it: the slot never gave it to nVoxel.
                ReturnLanding(slot);
            }

            // Otherwise nVoxel owns it now, and gives it back as the chunk lands.
            slot.Landing = null;
            _slots.Return(slot);
        }

        _drained.Clear();
    }

    /// <summary>Follows the loading of the simulation extent: its time, and the loading task of the session.</summary>
    [HotPath]
    private void Follow(TimeSpan delta)
    {
        if (!_hasArea || (_loadTime is not null && _task is null))
        {
            return;
        }

        if (_loadTime is null)
        {
            _elapsed += delta;
        }

        if (!_simulationSent || !IsSimulationLoaded())
        {
            return;
        }

        _loadTime ??= _elapsed;
        if (_task is { State: LoadingTaskState.Running } task)
        {
            task.Complete();
        }

        _task = null;
    }

    /// <summary>Tells whether every chunk received in the simulation extent around the center is loaded, and meshed when nVoxel.Renderer is present; always, when the client has no terrain in the dimension of the area.</summary>
    [HotPath]
    private bool IsSimulationLoaded()
    {
        Grid? terrain = _terrain;
        if (terrain is null)
        {
            // The client does not hold the dimension of the area: the loading cannot wait for it, its chunks are dropped.
            return true;
        }

        foreach (KeyValuePair<ChunkCoordinate, ChunkTicket> pair in _tickets)
        {
            ChunkCoordinate chunk = pair.Key;
            if (!_simulation.Contains((long)chunk.X - _center.X, (long)chunk.Y - _center.Y, (long)chunk.Z - _center.Z))
            {
                continue;
            }

            if (_records.ContainsKey(chunk) || !_loading.GetStatus(terrain, chunk).IsLoaded)
            {
                return false;
            }

            if (_isMeshed is not null && !_isMeshed(terrain, chunk))
            {
                return false;
            }
        }

        return true;
    }

    private void OnChunk(NetworkConnection sender, ReadOnlySpan<byte> payload)
    {
        _bytesReceived += payload.Length;
        FragmentResult result = _assembler.Add(payload, out ReadOnlySpan<byte> record, out string? reason);
        if (result == FragmentResult.Rejected)
        {
            Reject(reason!);
            return;
        }

        if (result == FragmentResult.Incomplete)
        {
            return;
        }

        if (!ChunkWire.TryReadHeader(record, out ChunkRecordHeader header, out reason))
        {
            Reject(reason!);
            return;
        }

        _chunksReceived++;
        Keep(record, header);
    }

    /// <summary>Keeps a record until nVoxel asks for its chunk, and holds the chunk, or asks for it again when it is in memory.</summary>
    private void Keep(ReadOnlySpan<byte> record, in ChunkRecordHeader header)
    {
        Grid? terrain = _terrain;
        ChunkCoordinate chunk = header.Chunk;
        if (terrain is null || terrain.IsDestroyed || _sessions.State is not (SessionState.Starting or SessionState.Active) || !terrain.Storage.Overlaps(chunk))
        {
            // Nowhere to load it: no session, no terrain in the dimension of the area, or beyond its bounds.
            return;
        }

        if (!_records.TryGetValue(chunk, out RecordSlot? slot))
        {
            slot = _slots.Rent();
            _records.Add(chunk, slot);
        }

        slot.Store(record, header);
        ulong stamp = Hold(chunk, header.Version);
        ReturnLanding(slot);
        slot.Landing = _landings.Rent().Set(terrain, chunk, stamp);
        if (!_tickets.ContainsKey(chunk))
        {
            _tickets.Add(chunk, _loading.AddTicket(_context, terrain, chunk, TicketLevel.Loaded));
        }

        if (_loading.GetStatus(terrain, chunk).IsLoaded)
        {
            _loading.Reload(terrain, chunk);
        }

        _wake = true;
    }

    private void Reject(string reason)
    {
        _rejectedRecords++;
        _logger.Warning($"A chunk record from the server is refused: {reason}.");
    }

    private void OnUnload(NetworkConnection sender, in ChunkUnloadMessage message)
    {
        var chunk = new ChunkCoordinate(message.X, message.Y, message.Z);
        if (_tickets.Remove(chunk, out ChunkTicket? ticket))
        {
            ticket.Dispose();
        }

        if (_records.Remove(chunk, out RecordSlot? slot))
        {
            ReturnLanding(slot);
            _slots.Return(slot);
        }

        Release(chunk);
    }

    private void OnArea(NetworkConnection sender, in AreaMessage message)
    {
        var dimension = new DimensionId(message.Dimension);
        if (!_hasArea || dimension != _dimension)
        {
            // Another dimension: nothing of the previous one stays, and its loading starts again.
            ForgetChunks();
            _hasArea = true;
            _dimension = dimension;
            _elapsed = TimeSpan.Zero;
            _loadTime = null;
            _terrain = _worlds.TryGetTerrain(dimension, out Grid? terrain) ? terrain : null;
            if (_terrain is null && _sessions.State is SessionState.Starting or SessionState.Active)
            {
                _logger.Warning($"The {dimension} of the area has no terrain on this client: the chunks of the server are dropped.");
            }
        }

        _center = new AreaCell(message.CenterX, message.CenterY, message.CenterZ);
        _simulation = new AreaExtent(message.SimulationRadius, message.SimulationHeight);
        _simulationSent = message.SimulationSent;

        // The chunks kept for later may now be declined, or come.
        _wake = true;
    }

    private void OnConnection(NetworkConnection connection)
    {
        if (connection.State == ConnectionState.Connected)
        {
            // The loading task of the session that waits for this connection stays.
            ForgetChunks();
            _assembler.Reset();
            _diffAssembler.Reset();
            _hasArea = false;
            _terrain = null;
            _connection = connection;
            _diffsReceived = 0;
            _diffBytes = 0;
            _diffsApplied = 0;
            _versionMismatches = 0;
            _diffsRejected = 0;
            _resends = 0;
            _states = FindStates(connection);
            _attachmentTable = _attachments.GetTable(connection);
            _attachmentsReceived = 0;
            _attachmentsRejected = 0;
            ClearUpdateStatistics();
            _measured = true;
            _chunksReceived = 0;
            _bytesReceived = 0;
            _rejectedRecords = 0;

            // The server grants this view at most its own.
            ChunkArea view = _loading.ViewArea;
            _network.Send(connection, _wire.View, new ViewRequestMessage
            {
                Radius = Math.Clamp(view.Radius, 0, AreaExtent.Max),
                Height = Math.Clamp(view.Height, 0, AreaExtent.Max),
            });
            return;
        }

        if (ReferenceEquals(connection, _connection))
        {
            Forget();
            _connection = null;
            _states = null;
            _attachmentTable = null;
        }

        // The chunks kept for later, even while connecting, are asked again: without a connection, the other providers produce them.
        _wake = true;
    }

    private void OnResidency(ChunkResidencyChange change)
    {
        // A record that arrived while the chunk was produced from an earlier one replaces it.
        if (change.Kind == ChunkResidencyKind.Loaded && ReferenceEquals(change.Grid, _terrain) && _records.ContainsKey(change.Chunk))
        {
            _reloads.Add(change.Chunk);
        }
    }

    private void OnStarting(WorldSession session)
    {
        NetworkConnection? connection = _network.Connections.Count > 0 ? _network.Connections[0] : null;
        if (connection is null || connection.State is ConnectionState.Connected or ConnectionState.Disconnected)
        {
            // Not connecting: the session loads without the network.
            return;
        }

        _task = session.Loading.Add(LoadingTaskName);
    }

    /// <summary>Finds the session table of the block states of a connection, to translate the states the server writes.</summary>
    private SessionStateMap? FindStates(NetworkConnection connection)
    {
        IReadOnlyList<SessionTableRegistration> registrations = _network.SessionTables.Registrations;
        for (int i = 0; i < registrations.Count; i++)
        {
            if (registrations[i].Name == StatesTable && registrations[i].GetTable(connection) is { } table)
            {
                return new SessionStateMap(table);
            }
        }

        return null;
    }

    /// <summary>Forgets the area, the chunks, the records, the loading task, and the fragments held, as the connection or the session ends.</summary>
    private void Forget()
    {
        ForgetChunks();
        _gridChunks.Clear();
        _assembler.Reset();
        _diffAssembler.Reset();
        _hasArea = false;
        _terrain = null;
        _simulationSent = false;
        _task = null;
    }

    /// <summary>Releases the tickets of the chunks and the records waiting for nVoxel.</summary>
    private void ForgetChunks()
    {
        foreach (ChunkTicket ticket in _tickets.Values)
        {
            ticket.Dispose();
        }

        _tickets.Clear();
        foreach (RecordSlot slot in _records.Values)
        {
            ReturnLanding(slot);
            _slots.Return(slot);
        }

        _records.Clear();
        _reloads.Clear();
        ReleaseAll();
        _simulationSent = false;
    }

    /// <summary>The key of a record in a job of nVoxel: its grid and its chunk.</summary>
    [HotPath]
    private readonly record struct SlotKey(ulong Grid, ChunkCoordinate Chunk);

    /// <summary>
    /// One record, from its receipt until nVoxel read it, with the buffers
    /// that reading takes; the buffers grow to the largest record and stay
    /// with the slot as it returns to its pool.
    /// </summary>
    private sealed class RecordSlot
    {
        public byte[] Record = [];
        public byte[] Raw = [];
        public readonly int[] Heights = new int[ChunkWire.HeightCount];
        public int Length;
        public ChunkRecordHeader Header;
        public SessionStateMap? States;
        public SessionTable? Attachments;
        public int MalformedAttachments;
        public string? Error;

        /// <summary>What nVoxel calls once the chunk holds the record: made when the record is kept, so that a slot that returns to its pool before then does not mislead it.</summary>
        public Landing? Landing;

        /// <summary>Copies a record, growing the buffer when it is too short.</summary>
        [HotPath]
        public void Store(ReadOnlySpan<byte> record, in ChunkRecordHeader header)
        {
            if (Record.Length < record.Length)
            {
                if (Record.Length != 0)
                {
                    ArrayPool<byte>.Shared.Return(Record);
                }

                Record = ArrayPool<byte>.Shared.Rent(record.Length);
            }

            record.CopyTo(Record);
            Length = record.Length;
            Header = header;
        }
    }

    /// <summary>The states a server writes, its indices in the session table of the block states, translated to those of the client.</summary>
    private sealed class SessionStateMap(SessionTable table) : IChunkStateMap
    {
        /// <inheritdoc/>
        [HotPath]
        public uint ToStored(uint state) => (uint)table.ToServer((int)state);

        /// <inheritdoc/>
        public bool TryToLocal(uint stored, out uint state)
        {
            int local = stored > int.MaxValue ? -1 : table.ToLocal((int)stored);
            state = local < 0 ? 0 : (uint)local;
            return local >= 0;
        }
    }
}

/// <summary>
/// The only place where nNetwork.Voxel uses nVoxel.Renderer, its optional
/// dependency: on a client, the loading waits until the chunks of the
/// simulation extent are meshed.
/// </summary>
[UsesOptionalDependency("nobara.voxel.renderer")]
internal static class VoxelMeshingProbe
{
    /// <summary>Gets the test of the meshing of a chunk. Call it only when nVoxel.Renderer is active.</summary>
    /// <param name="context">The module context of the extension.</param>
    /// <returns>The test, or <see langword="null"/> when the meshing is absent.</returns>
    public static Func<Grid, ChunkCoordinate, bool>? Create(ModuleContext context) =>
        context.TryResolve(out Nobara.Voxel.Renderer.IVoxelMeshing? meshing) ? meshing.IsMeshed : null;
}
