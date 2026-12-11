// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.Numerics;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Core.Mathematics;
using Nobara.Core.Memory;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network.Entities;
using Nobara.Voxel;

namespace Nobara.Network.Voxel;

/// <summary>
/// The grids other than the terrains, replicated as entities: the factory
/// that creates them on a client, and on a server the system that replicates
/// every grid, places it in the areas by its box, and tells the streamer
/// which client holds which grid.
/// </summary>
/// <remarks>
/// <para>
/// Each tick, in the system <see cref="SystemName"/>, a server replicates the
/// grids created since the previous tick through the factory
/// <see cref="FactoryName"/>, whose data are the bounds of the grid, and sets
/// the box of each grid whose transform, or whose chunks for a grid without
/// bounds, changed: the world box of its bounds, or of its chunks. Its
/// transform travels in the precise form, since a small error of rotation
/// moves the far blocks of a large grid.
/// </para>
/// <para>
/// A client creates an empty grid with the same bounds, kept in memory, and
/// destroys it with its entity; its chunks come from the streamer.
/// </para>
/// </remarks>
internal sealed class GridReplication : IReplicatedEntityFactory, ITickSystem, IDisposable
{
    /// <summary>The qualified name of the tick system of a server.</summary>
    public const string SystemName = NetworkVoxelModule.ModuleId + ".grids";

    /// <summary>The name of the factory of the grids.</summary>
    public const string FactoryName = NetworkVoxelModule.ModuleId + ".grid";

    /// <summary>The length of the data of a grid: a byte that tells whether it has bounds, then the six coordinates of its bounds.</summary>
    public const int DataLength = 1 + (6 * sizeof(int));

    /// <summary>The system of nNetwork.Entities that sends the snapshots.</summary>
    private const string SnapshotsSystem = "nobara.network.entities.snapshots";

    /// <summary>The system that computes the world transforms of the entities.</summary>
    private const string TransformsSystem = "nobara.entity.transforms";

    private readonly ModuleContext _context;
    private readonly IVoxelWorlds _worlds;
    private readonly INetworkEntities _entities;
    private readonly Logger _logger;
    private readonly List<IDisposable> _subscriptions = [];
    private readonly Dictionary<Grid, TrackedGrid> _tracked = [];
    private readonly ObjectPool<TrackedGrid> _trackedPool = new(() => new TrackedGrid(), tracked => tracked.Reset(), capacity: 1024);
    private readonly Dictionary<GridEntity, Grid> _byEntity = [];
    private readonly Dictionary<EntityId, Grid> _created = [];
    private readonly List<Grid> _gone = [];
    private readonly List<Chunk> _chunks = [];
    private readonly byte[] _data = new byte[DataLength];
    private ulong _tick;

    /// <summary>Registers the factory and marks the transform of the grids as precise; on a server, also adds the tick system and subscribes to the holdings.</summary>
    /// <param name="context">The module context of the extension.</param>
    /// <param name="entities">The replicated entities.</param>
    public GridReplication(ModuleContext context, INetworkEntities entities)
    {
        _context = context;
        _entities = entities;
        _worlds = context.Resolve<IVoxelWorlds>();
        _logger = context.Logger;
        Factory = entities.AddFactory(context, FactoryName, this);
        entities.MarkPreciseTransform(context, _worlds.GridComponent);
        if (context.Side != Side.Server)
        {
            _subscriptions.Add(context.Resolve<IWorldSessions>().SubscribeEnding(context, _ => DestroyCreated()));
            return;
        }

        IEntityWorlds worlds = context.Resolve<IEntityWorlds>();
        _subscriptions.Add(entities.SubscribeHoldings(context, OnHolding));
        _subscriptions.Add(context.Resolve<IWorldSessions>().SubscribeEnding(context, _ => Clear()));
        _subscriptions.Add(context.Resolve<ITickSchedule>().AddSystem(context, SystemName, TickStages.Late, this, new TickSystemOptions
        {
            // The boxes are those of the transforms of this tick, before the snapshots of this tick.
            After = [TransformsSystem],
            Before = [SnapshotsSystem],
            Reads = [_worlds.ChunkAccess, worlds.GetComponent(worlds.WorldTransform).Data],
            Writes = [worlds.Structure, worlds.GetComponent(entities.Replicated).Data],
            Side = Side.Server,
        }));
    }

    /// <summary>Gets the factory of the grids.</summary>
    public EntityFactory Factory { get; }

    /// <summary>Gets or sets the streamer told of the holdings, on a server.</summary>
    public ChunkStreamer? Streamer { get; set; }

    /// <summary>Gets or sets the receiver told of the grids destroyed, on a client.</summary>
    public ChunkReceiver? Receiver { get; set; }

    /// <summary>Gets the number of grids a server replicates; internal for the tests.</summary>
    internal int TrackedGrids => _tracked.Count;

    /// <summary>Gets the key of the network identifier of a grid on the wire: its index shifted by 16 bits, then its generation.</summary>
    /// <param name="id">The identifier.</param>
    /// <returns>The key, never zero for a valid identifier.</returns>
    [HotPath]
    public static ulong KeyOf(NetworkEntityId id) => ((ulong)(uint)id.Index << 16) | id.Generation;

    /// <summary>Gets the grid of a client named by the key of its network identifier.</summary>
    /// <param name="key">The key, as <see cref="KeyOf"/> gives it.</param>
    /// <param name="grid">Receives the grid.</param>
    /// <returns><see langword="false"/> when the client holds no such grid.</returns>
    [HotPath]
    public bool TryResolve(ulong key, out Grid? grid)
    {
        grid = null;
        ulong index = key >> 16;
        if (index is 0 or > int.MaxValue || !_entities.TryGetEntity(new NetworkEntityId((int)index, (ushort)key), out EntityId entity))
        {
            return false;
        }

        return _created.TryGetValue(entity, out grid) && !grid.IsDestroyed;
    }

    /// <summary>Gets the key of the network identifier of a grid a client holds, which its requests name.</summary>
    /// <param name="grid">The grid.</param>
    /// <param name="key">Receives the key.</param>
    /// <returns><see langword="false"/> when the grid is not one the server replicates to the client.</returns>
    [HotPath]
    public bool TryGetKey(Grid grid, out ulong key)
    {
        key = 0;
        if (grid.IsDestroyed
            || !_created.TryGetValue(grid.Entity, out Grid? created)
            || !ReferenceEquals(created, grid)
            || !_entities.TryGetNetworkId(grid.Dimension, grid.Entity, out NetworkEntityId id))
        {
            return false;
        }

        key = KeyOf(id);
        return true;
    }

    /// <inheritdoc/>
    public bool TryCreate(DimensionId dimension, EntityWorld world, ReadOnlySpan<byte> data, out EntityId entity)
    {
        entity = default;
        if (data.Length != DataLength || data[0] > 1 || !Contains(_worlds.Dimensions, dimension))
        {
            return false;
        }

        GridBounds? bounds = null;
        if (data[0] == 1)
        {
            var minimum = new BlockCoordinate(Read(data, 0), Read(data, 1), Read(data, 2));
            var maximum = new BlockCoordinate(Read(data, 3), Read(data, 4), Read(data, 5));
            if (minimum.X > maximum.X || minimum.Y > maximum.Y || minimum.Z > maximum.Z)
            {
                return false;
            }

            bounds = new GridBounds(minimum, maximum);
        }

        Grid grid = _worlds.CreateGrid(_context, dimension, new GridOptions { Bounds = bounds, Residency = GridResidency.Kept });
        entity = grid.Entity;
        _created[entity] = grid;
        return true;
    }

    /// <inheritdoc/>
    public void Destroy(DimensionId dimension, EntityWorld world, EntityId entity)
    {
        if (!_created.Remove(entity, out Grid? grid) || grid.IsDestroyed)
        {
            return;
        }

        Receiver?.ForgetGrid(grid);
        _worlds.Destroy(_context, grid);
    }

    /// <inheritdoc/>
    [HotPath]
    public void Run(in TickTime time)
    {
        _tick = time.Tick;
        IReadOnlyList<Grid> grids = _worlds.Grids;
        int seen = 0;
        for (int i = 0; i < grids.Count; i++)
        {
            Grid grid = grids[i];
            if (grid.IsTerrain || grid.IsDestroyed)
            {
                continue;
            }

            if (!_tracked.TryGetValue(grid, out TrackedGrid? tracked))
            {
                tracked = Track(grid);
            }

            tracked.Seen = _tick;
            seen++;
            if (tracked.Id.IsValid)
            {
                UpdateBox(grid, tracked);
            }
        }

        if (seen != _tracked.Count)
        {
            Purge();
        }
    }

    /// <summary>Removes the tick system and the subscriptions.</summary>
    public void Dispose()
    {
        foreach (IDisposable subscription in _subscriptions)
        {
            subscription.Dispose();
        }

        _subscriptions.Clear();
        Clear();
    }

    [HotPath]
    private static int Read(ReadOnlySpan<byte> data, int index) => BinaryPrimitives.ReadInt32LittleEndian(data.Slice(1 + (index * sizeof(int))));

    [HotPath]
    private static bool Contains(IReadOnlyList<DimensionId> dimensions, DimensionId dimension)
    {
        for (int i = 0; i < dimensions.Count; i++)
        {
            if (dimensions[i] == dimension)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Replicates a grid seen for the first time; a grid a module replicated already stays as it is.</summary>
    [HotPath]
    private TrackedGrid Track(Grid grid)
    {
        TrackedGrid tracked = _trackedPool.Rent();
        _tracked.Add(grid, tracked);
        if (_entities.TryGetNetworkId(grid.Dimension, grid.Entity, out _))
        {
            _logger.Warning($"The grid {grid.Identifier} was replicated by another module: its blocks are not sent.");
            return tracked;
        }

        Span<byte> data = _data;
        data.Clear();
        if (grid.Bounds is { } bounds)
        {
            data[0] = 1;
            Write(data, 0, bounds.Minimum.X);
            Write(data, 1, bounds.Minimum.Y);
            Write(data, 2, bounds.Minimum.Z);
            Write(data, 3, bounds.Maximum.X);
            Write(data, 4, bounds.Maximum.Y);
            Write(data, 5, bounds.Maximum.Z);
        }

        tracked.Id = _entities.Replicate(grid.Dimension, grid.Entity, Factory, data);
        _byEntity[new GridEntity(grid.Dimension, grid.Entity)] = grid;
        return tracked;

        static void Write(Span<byte> data, int index, int value) => BinaryPrimitives.WriteInt32LittleEndian(data.Slice(1 + (index * sizeof(int))), value);
    }

    /// <summary>Sets the box of a grid when its transform, or the chunks of a grid without bounds, changed.</summary>
    [HotPath]
    private void UpdateBox(Grid grid, TrackedGrid tracked)
    {
        WorldTransform transform = grid.Transform;
        int chunks = grid.Bounds is null ? grid.Storage.ChunkCount : 0;
        if (tracked.HasBox && transform == tracked.Transform && chunks == tracked.Chunks)
        {
            return;
        }

        tracked.HasBox = true;
        tracked.Transform = transform;
        tracked.Chunks = chunks;
        Vector3 low;
        Vector3 high;
        if (grid.Bounds is { } bounds)
        {
            low = new Vector3(bounds.Minimum.X, bounds.Minimum.Y, bounds.Minimum.Z);
            high = new Vector3(bounds.Maximum.X + 1f, bounds.Maximum.Y + 1f, bounds.Maximum.Z + 1f);
        }
        else if (!TryGetChunkBox(grid, out low, out high))
        {
            // Nothing written yet: the grid is placed by its position.
            _entities.ClearBounds(grid.Dimension, grid.Entity);
            return;
        }

        // A block of the grid is at its position scaled, then rotated, from the origin of the grid.
        Quaternion rotation = Quaternion.Normalize(transform.Rotation);
        var minimum = new Vector3(float.MaxValue);
        var maximum = new Vector3(float.MinValue);
        for (int corner = 0; corner < 8; corner++)
        {
            var local = new Vector3((corner & 1) == 0 ? low.X : high.X, (corner & 2) == 0 ? low.Y : high.Y, (corner & 4) == 0 ? low.Z : high.Z);
            Vector3 point = Vector3.Transform(local * transform.Scale, rotation);
            minimum = Vector3.Min(minimum, point);
            maximum = Vector3.Max(maximum, point);
        }

        _entities.SetBounds(grid.Dimension, grid.Entity, transform.Position.Offset(minimum), transform.Position.Offset(maximum));
    }

    /// <summary>Gets the local box of the chunks of a grid without bounds.</summary>
    [HotPath]
    private bool TryGetChunkBox(Grid grid, out Vector3 low, out Vector3 high)
    {
        _chunks.Clear();
        grid.Storage.GetResidentChunks(_chunks);
        low = default;
        high = default;
        if (_chunks.Count == 0)
        {
            return false;
        }

        var minimum = new Vector3(float.MaxValue);
        var maximum = new Vector3(float.MinValue);
        for (int i = 0; i < _chunks.Count; i++)
        {
            ChunkCoordinate chunk = _chunks[i].Coordinate;
            var origin = new Vector3(chunk.X, chunk.Y, chunk.Z) * VoxelCoordinates.ChunkSize;
            minimum = Vector3.Min(minimum, origin);
            maximum = Vector3.Max(maximum, origin + new Vector3(VoxelCoordinates.ChunkSize));
        }

        _chunks.Clear();
        low = minimum;
        high = maximum;
        return true;
    }

    /// <summary>Forgets the grids destroyed since the previous tick; their entities left the replication with them.</summary>
    [HotPath]
    private void Purge()
    {
        _gone.Clear();
        foreach (KeyValuePair<Grid, TrackedGrid> pair in _tracked)
        {
            if (pair.Value.Seen != _tick)
            {
                _gone.Add(pair.Key);
            }
        }

        for (int i = 0; i < _gone.Count; i++)
        {
            Grid grid = _gone[i];
            if (_tracked.Remove(grid, out TrackedGrid? tracked))
            {
                _trackedPool.Return(tracked);
            }

            _byEntity.Remove(new GridEntity(grid.Dimension, grid.Entity));
            Streamer?.ForgetGrid(grid);
        }

        _gone.Clear();
    }

    private void OnHolding(in EntityHolding holding)
    {
        if (Streamer is null || !_byEntity.TryGetValue(new GridEntity(holding.Dimension, holding.Entity), out Grid? grid) || grid.IsDestroyed)
        {
            return;
        }

        if (holding.Held)
        {
            Streamer.HoldGrid(holding.Client, grid, KeyOf(holding.Id));
        }
        else
        {
            Streamer.ReleaseGrid(holding.Client, grid);
        }
    }

    /// <summary>
    /// Destroys the grids the client made for the entities of the server, when its world session
    /// ends: the grid and its entity go together, whether or not the connection closes first.
    /// </summary>
    private void DestroyCreated()
    {
        foreach (Grid grid in _created.Values)
        {
            if (!grid.IsDestroyed)
            {
                Receiver?.ForgetGrid(grid);
                _worlds.Destroy(_context, grid);
            }
        }

        _created.Clear();
    }

    private void Clear()
    {
        foreach (TrackedGrid tracked in _tracked.Values)
        {
            _trackedPool.Return(tracked);
        }

        _tracked.Clear();
        _byEntity.Clear();
        _created.Clear();
    }

    /// <summary>The entity of a grid in its dimension.</summary>
    [HotPath]
    private readonly record struct GridEntity(DimensionId Dimension, EntityId Entity);

    /// <summary>What a server knows of a grid it replicates.</summary>
    private sealed class TrackedGrid
    {
        public NetworkEntityId Id;
        public ulong Seen;
        public bool HasBox;
        public WorldTransform Transform;
        public int Chunks;

        public void Reset()
        {
            Id = default;
            Seen = 0;
            HasBox = false;
            Transform = default;
            Chunks = 0;
        }
    }
}
