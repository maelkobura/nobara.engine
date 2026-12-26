// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Numerics;
using Google.Protobuf;
using Nobara.Blocks;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Core.Jobs;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Lighting.Schemas;
using Nobara.Voxel;

namespace Nobara.Lighting;

/// <summary>The light of one grid: its chunks, the heights of its columns, and the light of the terrain around it.</summary>
internal sealed class GridLight
{
    public Dictionary<ChunkCoordinate, LightChunk> Chunks { get; } = [];

    public Dictionary<(int X, int Z), SkyColumn> Columns { get; } = [];

    public TerrainLightSample Sample;

    public bool HasSample;

    public WorldTransform SampleTransform;
}

/// <summary>
/// The heights of one column of chunks of a grid, as nLighting last read them
/// from nVoxel, or raised to the highest cell where a light layer takes light
/// from the sky: a cell above the height of its column is exposed to the sky.
/// </summary>
/// <remarks>Written on the loop thread between rounds; read by the propagation jobs.</remarks>
internal sealed class SkyColumn
{
    /// <summary>The height of a column whose height is unknown: every cell is exposed.</summary>
    public const int Unknown = int.MinValue;

    public SkyColumn() => Array.Fill(Heights, Unknown);

    /// <summary>The height of each column of blocks, by <c>x + 32 z</c>: the highest of its opaque blocks and of <see cref="Covers"/>.</summary>
    public int[] Heights { get; } = new int[32 * 32];

    /// <summary>The highest cell of each column of blocks where a light layer takes light from the sky, in the chunks that have light; <see langword="null"/> when none ever did.</summary>
    public int[]? Covers { get; private set; }

    /// <summary>The chunks of the column that have light.</summary>
    public List<LightChunk> Chunks { get; } = [];

    /// <summary>Raises a height of nVoxel to the highest cell that a light layer covers.</summary>
    public int Cover(int at, int height) => Covers is null ? height : Math.Max(height, Covers[at]);

    /// <summary>Finds again the highest cell that a light layer covers in a column of blocks.</summary>
    public void FindCover(int at)
    {
        int cover = Unknown;
        foreach (LightChunk chunk in Chunks)
        {
            if (chunk.BaseY + 31 > cover && LayerCells.AnyCoversSky(chunk.Layers) && LayerCells.GetTop(chunk.Layers, at) is >= 0 and int top) cover = Math.Max(cover, chunk.BaseY + top);
        }

        if (Covers is null && cover == Unknown) return;
        GetCovers()[at] = cover;
    }

    /// <summary>Raises the covers to those of a chunk that is about to join the column.</summary>
    public void AddCovers(LayerCells? cells, int baseY)
    {
        if (!LayerCells.AnyCoversSky(cells)) return;
        int[] covers = GetCovers();
        for (int at = 0; at < covers.Length; at++)
        {
            int top = LayerCells.GetTop(cells, at);
            if (top >= 0) covers[at] = Math.Max(covers[at], baseY + top);
        }
    }

    private int[] GetCovers()
    {
        if (Covers is not null) return Covers;
        Covers = new int[32 * 32];
        Array.Fill(Covers, Unknown);
        return Covers;
    }
}

/// <summary>The light of one context: storage by grid and chunk, the tick system, the events of nVoxel, and the queries.</summary>
internal sealed class Lighting : ILighting, ITickSystem, IDisposable
{
    public const string SystemName = "nobara.lighting.propagation";

    private readonly ModuleContext _context;
    private readonly LightSourceRegistry _sources;
    private readonly JobData _access;
    private readonly Dictionary<Grid, GridLight> _grids = [];
    private readonly List<LightChangeSubscription> _subscriptions = [];
    private readonly List<LightChunkChange> _changes = [];
    private readonly List<LightFocus> _focuses = [];
    private readonly List<LightLayer> _layers = [];
    private readonly List<(DimensionId Dimension, WorldPosition Position)> _points = [];
    private readonly Dictionary<EntityWorld, EntityQuery> _dynamicQueries = [];
    private readonly ulong[] _touched = new ulong[16];
    private readonly int[] _columnHeights = new int[32 * 32];
    private readonly Action _stepCallback;
    private IReadOnlyList<DimensionId> _dimensions = [];
    private Propagator _propagator = null!;
    private LoopAccess _eventAccess = null!;
    private IVoxelWorlds _worlds = null!;
    private IHeightMaps _heights = null!;
    private IChunkLoading _loading = null!;
    private IEntityWorlds _entities = null!;
    private VoxelNotificationHandle? _notifications;
    private ChunkResidencySubscription? _residency;
    private Func<int, int, int, LightChunk?>? _snapshotNeighbor;
    private LightChunk? _snapshotCenter;
    private Dictionary<ChunkCoordinate, LightChunk>? _snapshotChunks;
    private bool _live;
    private bool _terrainChanged;
    private bool _terrainRestored;
    private Grid? _savedGrid;
    private SavedLight? _saved;
    private int _chunkCount;
    private int _lastPassChunks;
    private int _lastPassRounds;
    private TimeSpan _lastPassDuration;
    private long _budget = long.MaxValue;
    private long _lastTickOperations;
    private TimeSpan _lastTickDuration;
    private long _tick;

    public Lighting(ModuleContext context, LightSourceRegistry sources)
    {
        _context = context;
        _sources = sources;
        _access = context.Jobs.CreateData("light storage");
        _stepCallback = () => Step(_budget);
    }

    public bool IsColored => _sources.IsColored;

    public JobData LightAccess => _access;

    public LightingStatistics Statistics
    {
        get
        {
            int arrays = 0;
            long bytes = 0;
            foreach (GridLight grid in _grids.Values)
            {
                foreach (LightChunk chunk in grid.Chunks.Values)
                {
                    if (chunk.IsUniform) continue;
                    arrays++;
                    bytes += chunk.StorageBytes;
                }
            }

            return new LightingStatistics(_chunkCount, arrays, bytes, _lastPassChunks, _lastPassRounds, _lastPassDuration);
        }
    }

    public LightingBacklog Backlog
    {
        get
        {
            int chunks = 0;
            long cells = 0;
            long oldest = 0;
            foreach (LightChunk chunk in _propagator.Active)
            {
                if (chunk.Work is not { } work || !(work.HasRemovalWork || work.HasAdditionWork)) continue;
                chunks++;
                cells += work.Seeds.Count + work.RemovalQueue.Count + (work.HasIncomingAdd || work.HasIncomingRemoval ? Faces.Cells : 0);
                foreach (ulong bits in work.Pending) cells += BitOperations.PopCount(bits);
                oldest = Math.Max(oldest, _tick - work.Since);
            }

            return new LightingBacklog(chunks, cells, oldest, _budget, _lastTickOperations, _lastTickDuration);
        }
    }

    /// <summary>Gets the focuses that are not disposed, for the debug window.</summary>
    internal List<LightFocus> Focuses => _focuses;

    /// <summary>Gets or sets whether the end of a session keeps the light, to test the world state counter.</summary>
    internal bool KeepChunksAtSessionEnd { get; set; }

    /// <summary>Gets the number of chunks that took the light of a save instead of computing it.</summary>
    internal int RestoredChunks { get; private set; }

    public void Initialize(IVoxelWorlds worlds, IVoxelBatches batches, IChunkLoading loading, IWorldSessions sessions, ITickSchedule schedule, IHeightMaps heights, IEntityWorlds entities)
    {
        _worlds = worlds;
        _heights = heights;
        _loading = loading;
        _entities = entities;
        _sources.Initialize(_context, entities);
        _eventAccess = _context.Jobs.DeclareLoopAccess("voxel events of nLighting", [worlds.ChunkAccess], [_access]);
        schedule.AddSystem(_context, SystemName, TickStages.Late, this, new TickSystemOptions
        {
            // The positions of the dynamic lights are those of this tick, children included.
            After = ["nobara.entity.transforms"],
            Reads = [worlds.ChunkAccess, entities.Structure, entities.GetComponent(_sources.DynamicLight).Data, entities.GetComponent(entities.WorldTransform).Data],
            Writes = [_access],
        });
        _notifications = batches.Subscribe(_context, OnBatch);
        _residency = loading.SubscribeResidency(_context, OnResidency);
        sessions.SubscribeStarting(_context, _ =>
        {
            // Dimensions are declared outside sessions: read them once, as their list is a copy.
            _dimensions = _worlds.Dimensions;
            _live = true;
        });
        sessions.SubscribeEnded(_context, _ => Clear(KeepChunksAtSessionEnd));
        sessions.RegisterWorldStateCounter(_context, "light chunks", () => _chunkCount);
    }

    public void Start(IShapeRegistry shapes, long budget)
    {
        _propagator = new Propagator(_context, _sources, shapes, _worlds.ChunkAccess, _access);
        foreach (LightLayer layer in _layers) layer.Start(_sources);
        _snapshotNeighbor = SnapshotNeighbor;
        _budget = budget;
    }

    // The pass is not hot path code as a whole (it sorts and notifies), but allocates nothing once warm, which a test checks.
    public void Run(in TickTime time) => _stepCallback();

    public bool CopyFrozen(Grid grid, ChunkCoordinate chunk, LightSnapshot destination)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(destination);
        if (!_grids.TryGetValue(grid, out GridLight? light) || !light.Chunks.TryGetValue(chunk, out LightChunk? center)) return false;
        _access.CheckRead();
        _snapshotCenter = center;
        _snapshotChunks = light.Chunks;
        destination.Fill(center, _snapshotNeighbor!, _sources.IsColored);
        _snapshotCenter = null;
        _snapshotChunks = null;
        return true;
    }

    public LightChangeSubscription SubscribeChanges(ModuleContext module, Action<LightChunkChange> handler)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(handler);
        var subscription = new LightChangeSubscription(handler);
        _subscriptions.Add(subscription);
        return subscription;
    }

    public LightLayer AddLayer(ModuleContext module, ILightLayerSource source, IReadOnlyList<LightEffect> effects)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(effects);
        if (effects.Count is 0 or > LightLayer.MaxKinds || !effects[0].IsNone) throw new ArgumentException($"A light layer has from 1 to {LightLayer.MaxKinds} effects, the first of which is none.", nameof(effects));
        if (_propagator is not null) throw new InvalidOperationException("A light layer is added while modules initialize, before nLighting starts.");
        var layer = new LightLayer(this, source, [.. effects]);
        _layers.Add(layer);
        return layer;
    }

    [HotPath]
    public bool TryGetBrightness(Grid grid, BlockCoordinate block, out Brightness brightness)
    {
        brightness = default;
        if (grid is null || !TryGetChunk(grid, VoxelCoordinates.ToChunk(block), out LightChunk? chunk)) return false;
        _access.CheckRead();
        ushort value = chunk!.Get(VoxelCoordinates.ToIndex(block));
        int red = (value >> 8) & 15;
        int green = (value >> 4) & 15;
        int blue = value & 15;
        if (!_sources.IsColored) red = green = blue;

        int dynamicRed = 0;
        int dynamicGreen = 0;
        int dynamicBlue = 0;
        ReadOnlySpan<DynamicLightSource> dynamic = _sources.GetDynamicSources(grid.Dimension);
        if (!dynamic.IsEmpty)
        {
            WorldPosition center = BlockCenter(grid, block);
            for (int i = 0; i < dynamic.Length; i++)
            {
                ref readonly DynamicLightSource source = ref dynamic[i];
                float distance = source.Position.RelativeTo(center).Length();
                if (!(distance < source.Radius)) continue;
                dynamicRed = Math.Max(dynamicRed, DynamicLight.LevelAt(source.Color.Red, distance, source.Radius));
                dynamicGreen = Math.Max(dynamicGreen, DynamicLight.LevelAt(source.Color.Green, distance, source.Radius));
                dynamicBlue = Math.Max(dynamicBlue, DynamicLight.LevelAt(source.Color.Blue, distance, source.Radius));
            }
        }

        brightness = new Brightness(value >> 12, new LightColor(red, green, blue), new LightColor(dynamicRed, dynamicGreen, dynamicBlue));
        return true;
    }

    public bool TryGetTerrainSample(Grid grid, out TerrainLightSample sample)
    {
        ArgumentNullException.ThrowIfNull(grid);
        sample = default;
        if (grid.IsTerrain || !_grids.TryGetValue(grid, out GridLight? light) || !light.HasSample) return false;
        sample = light.Sample;
        return true;
    }

    public LightFocus AddFocus(ModuleContext module, DimensionId dimension, in WorldPosition position, Vector3 direction = default)
    {
        ArgumentNullException.ThrowIfNull(module);
        if (!_live) throw new InvalidOperationException("A light focus belongs to a world session.");
        var focus = new LightFocus(dimension, position, direction);
        _focuses.Add(focus);
        return focus;
    }

    /// <summary>Reads the light of a block, for tests and diagnostics.</summary>
    internal bool TryGetLight(Grid grid, BlockCoordinate block, out LightLevel light)
    {
        light = default;
        if (!TryGetChunk(grid, VoxelCoordinates.ToChunk(block), out LightChunk? chunk)) return false;
        ushort value = chunk!.Get(VoxelCoordinates.ToIndex(block));
        if (!_sources.IsColored)
        {
            int level = value & 15;
            value = (ushort)((value & 0xF000) | (level << 8) | (level << 4) | level);
        }

        light = new LightLevel(value);
        return true;
    }

    [HotPath]
    internal bool TryGetChunk(Grid grid, ChunkCoordinate coordinate, out LightChunk? chunk)
    {
        chunk = null;
        return _grids.TryGetValue(grid, out GridLight? light) && light.Chunks.TryGetValue(coordinate, out chunk);
    }

    /// <summary>Starts the propagation from a block as if it changed, for tests.</summary>
    internal void Reseed(Grid grid, BlockCoordinate block)
    {
        if (!TryGetChunk(grid, VoxelCoordinates.ToChunk(block), out LightChunk? chunk)) return;
        Seed(chunk!, VoxelCoordinates.ToIndex(block), whole: true);
    }

    /// <summary>Runs the propagation until no work remains, outside the tick, for tests.</summary>
    internal void RunPass() => Step(long.MaxValue);

    public void Dispose()
    {
        Clear(keep: false);
        _notifications?.Dispose();
        _residency?.Dispose();
    }

    // One tick of the light: rounds within the budget, nearest chunks first, then the changes, the dynamic lights, and the samples.
    private void Step(long budget)
    {
        _propagator.Tick = ++_tick;
        long start = Stopwatch.GetTimestamp();
        _terrainChanged = _terrainRestored;
        _terrainRestored = false;
        if (_propagator.Active.Count > 0)
        {
            UpdatePriorities();
            _lastTickOperations = _propagator.Run(budget);
            _lastPassChunks = _propagator.Active.Count;
            foreach (LightChunk chunk in _propagator.Active)
            {
                if (!chunk.Changed) continue;
                chunk.Version++;
                chunk.Compact();
                _changes.Add(new LightChunkChange(chunk.Grid, chunk.Coordinate, chunk.BorderChanged, chunk.Version));
                if (chunk.Grid.IsTerrain) _terrainChanged = true;
                chunk.Changed = false;
                chunk.BorderChanged = false;
            }

            _propagator.Release();
            _lastPassRounds = _propagator.LastRounds;
            _lastPassDuration = Stopwatch.GetElapsedTime(start);
            _lastTickDuration = _lastPassDuration;
            for (int i = 0; i < _changes.Count; i++)
            {
                for (int s = 0; s < _subscriptions.Count; s++)
                {
                    if (!_subscriptions[s].IsRevoked) _subscriptions[s].Handler(_changes[i]);
                }
            }

            _changes.Clear();
            _subscriptions.RemoveAll(static subscription => subscription.IsRevoked);
        }
        else
        {
            _lastTickOperations = 0;
            _lastTickDuration = TimeSpan.Zero;
        }

        if (_live)
        {
            ReadDynamicLights();
            UpdateSamples();
        }
    }

    // The squared distance of each chunk with work to the nearest point of interest of its dimension.
    private void UpdatePriorities()
    {
        _points.Clear();
        for (int i = _focuses.Count - 1; i >= 0; i--)
        {
            if (_focuses[i].IsRevoked) _focuses.RemoveAt(i);
        }

        foreach (LightFocus focus in _focuses) _points.Add((focus.Dimension, focus.Position));
        IReadOnlyList<AreaTicketView> areas = _loading.AreaTickets;
        for (int i = 0; i < areas.Count; i++)
        {
            AreaTicketView area = areas[i];
            if (area.Level == TicketLevel.Loaded || area.Grid.IsDestroyed) continue;
            _points.Add((area.Grid.Dimension, ChunkCenter(area.Grid, area.Center)));
        }

        foreach (LightChunk chunk in _propagator.Active)
        {
            float nearest = float.MaxValue;
            if (_points.Count > 0)
            {
                DimensionId dimension = chunk.Grid.Dimension;
                WorldPosition center = ChunkCenter(chunk.Grid, chunk.Coordinate);
                foreach ((DimensionId pointDimension, WorldPosition position) in _points)
                {
                    if (pointDimension == dimension) nearest = Math.Min(nearest, center.RelativeTo(position).LengthSquared());
                }
            }

            chunk.Priority = nearest;
        }
    }

    // Reads the entities that carry a dynamic light, in every world of the context.
    private void ReadDynamicLights()
    {
        _sources.ClearDynamic();
        IReadOnlyList<DimensionId> dimensions = _dimensions;
        ComponentType<DynamicLight> light = _sources.DynamicLight;
        ComponentType<WorldTransform> transform = _entities.WorldTransform;
        for (int d = 0; d < dimensions.Count; d++)
        {
            if (!_entities.TryGet(dimensions[d], out EntityWorld? world)) continue;
            if (!_dynamicQueries.TryGetValue(world, out EntityQuery? query))
            {
                query = world.Query(new QueryDescription { All = [light, transform] });
                _dynamicQueries.Add(world, query);
            }

            foreach (ChunkView block in query)
            {
                ReadOnlySpan<DynamicLight> lights = block.Read(light);
                ReadOnlySpan<WorldTransform> transforms = block.Read(transform);
                ReadOnlySpan<EntityId> entities = block.Entities;
                for (int i = 0; i < block.Count; i++)
                {
                    if (!(lights[i].Radius > 0)) continue;
                    _sources.AddDynamic(dimensions[d], new DynamicLightSource(entities[i], transforms[i].Position, _sources.Normalize(lights[i].Color), lights[i].Radius));
                }
            }
        }
    }

    // Takes again the light of the terrain around each other grid that moved, or when the light of the terrain changed.
    private void UpdateSamples()
    {
        IReadOnlyList<Grid> grids = _worlds.Grids;
        for (int i = 0; i < grids.Count; i++)
        {
            Grid grid = grids[i];
            if (grid.IsTerrain || grid.IsDestroyed || !_grids.TryGetValue(grid, out GridLight? light)) continue;
            WorldTransform transform = grid.Transform;
            if (light.HasSample && !_terrainChanged && light.SampleTransform == transform) continue;
            light.SampleTransform = transform;
            Sample(grid, light, transform);
        }
    }

    private void Sample(Grid grid, GridLight light, in WorldTransform transform)
    {
        TerrainLightSample previous = light.HasSample ? light.Sample : new TerrainLightSample(15, 0, 0, 0, 0, 0);
        int points = 0;
        int sky = 0;
        int red = 0;
        int green = 0;
        int blue = 0;
        if (_worlds.TryGetTerrain(grid.Dimension, out Grid? terrain) && terrain is not null && _grids.TryGetValue(terrain, out GridLight? ground))
        {
            Vector3 minimum;
            Vector3 maximum;
            if (grid.Bounds is { } bounds)
            {
                minimum = new Vector3(bounds.Minimum.X, bounds.Minimum.Y, bounds.Minimum.Z);
                maximum = new Vector3(bounds.Maximum.X + 1f, bounds.Maximum.Y + 1f, bounds.Maximum.Z + 1f);
            }
            else
            {
                minimum = maximum = Vector3.Zero;
            }

            // The center, then the eight corners of the box of the grid.
            for (int corner = -1; corner < 8; corner++)
            {
                Vector3 local = corner < 0
                    ? (minimum + maximum) * 0.5f
                    : new Vector3((corner & 1) == 0 ? minimum.X : maximum.X, (corner & 2) == 0 ? minimum.Y : maximum.Y, (corner & 4) == 0 ? minimum.Z : maximum.Z);
                if (!TryGetTerrainBlock(terrain, transform.TransformPoint(local), out BlockCoordinate block)) continue;
                if (!ground.Chunks.TryGetValue(VoxelCoordinates.ToChunk(block), out LightChunk? chunk)) continue;
                int index = VoxelCoordinates.ToIndex(block);
                if (_propagator.ClosedFaces(chunk, index) == 0x3F) continue;
                ushort value = chunk.Get(index);
                int level = value & 15;
                points++;
                sky += value >> 12;
                red += _sources.IsColored ? (value >> 8) & 15 : level;
                green += _sources.IsColored ? (value >> 4) & 15 : level;
                blue += level;
            }
        }

        TerrainLightSample next = points == 0
            ? previous with { Points = 0 }
            : new TerrainLightSample(sky / (float)points, red / (float)points, green / (float)points, blue / (float)points, points, previous.Version);
        if (!light.HasSample || next != previous) next = next with { Version = previous.Version + 1 };
        light.Sample = next;
        light.HasSample = true;
    }

    private void OnBatch(VoxelBatchNotification notification)
    {
        if (!_live || !_grids.TryGetValue(notification.Grid, out GridLight? light) || !light.Chunks.TryGetValue(notification.Chunk, out LightChunk? chunk)) return;
        using LoopAccessScope scope = _eventAccess.Enter();
        _access.CheckWrite();

        // A chunk in memory got a new content at once, layers included.
        if (_layers.Count > 0 && notification.Cause.Equals(BlockCause.Generation))
        {
            foreach (LightLayer layer in _layers) FollowLayer(layer, chunk, []);
        }

        bool touched = false;
        foreach (VoxelBlockChange change in notification.Changes)
        {
            if (change.OldState == change.NewState && !change.DataChanged) continue;
            if (!_sources.Differs(change.OldState, change.NewState)) continue;
            Seed(chunk, change.LocalIndex, _sources.FacesDiffer(change.OldState, change.NewState));
            Touch(change.LocalIndex);
            touched = true;
        }

        // A block that becomes or stops being opaque may move the height of its column, which moves the sky of the cells between.
        if (touched) MoveHeights(chunk, findCovers: false);
    }

    /// <summary>Follows the cells of a layer that may have changed in a chunk.</summary>
    internal void UpdateLayer(LightLayer layer, Grid grid, Chunk blocks, ReadOnlySpan<ulong> cells)
    {
        // A chunk that loads reads its layers then.
        if (!_live || layer.IsRevoked || !TryGetChunk(grid, blocks.Coordinate, out LightChunk? chunk) || !ReferenceEquals(chunk!.Blocks, blocks)) return;
        using LoopAccessScope scope = _eventAccess.Enter();
        _access.CheckWrite();
        FollowLayer(layer, chunk, cells);
    }

    /// <summary>Takes away what a layer does to light.</summary>
    internal void RemoveLayer(LightLayer layer)
    {
        if (layer.IsRevoked) return;
        layer.IsRevoked = true;
        _layers.Remove(layer);
        if (!_live) return;
        using LoopAccessScope scope = _eventAccess.Enter();
        _access.CheckWrite();
        foreach (GridLight light in _grids.Values)
        {
            foreach (LightChunk chunk in light.Chunks.Values)
            {
                LayerCells? held = chunk.Layers;
                while (held is not null && held.Layer != layer) held = held.Next;
                if (held is not null) FollowLayer(layer, chunk, []);
            }
        }
    }

    // Compares the cells marked, or every cell without marks, with the kinds kept, and starts from those whose effect differs.
    private void FollowLayer(LightLayer layer, LightChunk chunk, ReadOnlySpan<ulong> cells)
    {
        LayerCells? held = chunk.Layers;
        while (held is not null && held.Layer != layer) held = held.Next;
        bool isCovered = false;
        for (int word = 0; word < LightChunk.Volume / 64; word++)
        {
            ulong bits = cells.IsEmpty ? ulong.MaxValue : cells[word];
            while (bits != 0)
            {
                int index = (word << 6) + BitOperations.TrailingZeroCount(bits);
                bits &= bits - 1;
                byte kind = layer.GetKind(chunk.Blocks, index);
                byte previous = held?.Kinds[index] ?? 0;
                if (kind == previous) continue;
                if (held is null) chunk.Layers = held = AddCells(layer, chunk.Layers);
                held.Kinds[index] = kind;
                held.Count += (kind != 0 ? 1 : 0) - (previous != 0 ? 1 : 0);
                ushort filter = layer.Filters[kind];
                ushort filtered = layer.Filters[previous];
                if (filter == filtered && layer.Emissions[kind] == layer.Emissions[previous]) continue;
                Seed(chunk, index, whole: false);
                if ((filter >> 12 != 0) == (filtered >> 12 != 0)) continue;
                Touch(index);
                isCovered = true;
            }
        }

        if (isCovered) MoveHeights(chunk, findCovers: true);
        if (held is { Count: 0 }) RemoveCells(chunk, held);
    }

    private static LayerCells AddCells(LightLayer layer, LayerCells? next)
    {
        LayerCells cells = layer.Create();
        cells.Next = next;
        return cells;
    }

    private static void RemoveCells(LightChunk chunk, LayerCells cells)
    {
        if (chunk.Layers == cells)
        {
            chunk.Layers = cells.Next;
        }
        else
        {
            LayerCells before = chunk.Layers!;
            while (before.Next != cells) before = before.Next!;
            before.Next = cells.Next;
        }

        cells.Layer.Return(cells);
    }

    // Notes that the height of the column of a cell may have moved.
    private void Touch(int index)
    {
        int column = index & 1023;
        _touched[column >> 6] |= 1UL << (column & 63);
    }

    // Reads again the heights of the columns of a chunk that were touched.
    private void MoveHeights(LightChunk chunk, bool findCovers)
    {
        for (int word = 0; word < _touched.Length; word++)
        {
            ulong bits = _touched[word];
            _touched[word] = 0;
            while (bits != 0)
            {
                int column = (word << 6) + BitOperations.TrailingZeroCount(bits);
                bits &= bits - 1;
                int x = (chunk.Coordinate.X * VoxelCoordinates.ChunkSize) + (column & 31);
                int z = (chunk.Coordinate.Z * VoxelCoordinates.ChunkSize) + (column >> 5);
                if (findCovers) chunk.Column.FindCover(column);
                ChangeHeight(chunk.Column, column, chunk.Column.Cover(column, ReadHeight(chunk.Grid, x, z)));
            }
        }
    }

    // A cell whose sources or faces changed: its light becomes its sources, a lost component leaves the blocks it reached, and its neighbors spread again.
    private void Seed(LightChunk chunk, int index, bool whole)
    {
        WorkState work = _propagator.Work(chunk);
        ushort light = chunk.Get(index);
        ushort source = _propagator.SourceOf(chunk, index);

        // When its faces change, light that crossed it may no longer: all of it goes. Otherwise only the components that its sources no longer give.
        ushort removed = whole ? light : Faces.Above(light, source);
        chunk.Set(index, source);
        if (removed != 0) work.Seeds.Add((uint)index | ((uint)removed << 16));
        if (source != 0) work.MarkPending(index);
        for (int face = 0; face < 6; face++)
        {
            if (Faces.Step(index, face, out int neighbor)) work.MarkPending(neighbor);
            else if (chunk.Neighbors[face] is { } next) _propagator.Work(next).MarkPending(Faces.Cell(Faces.Opposite(face), Faces.Slot(face, index)));
        }
    }

    // The height of a column moved: the cells between the two heights change exposure, in every chunk of the column that has light.
    private void ChangeHeight(SkyColumn column, int at, int height)
    {
        int previous = column.Heights[at];
        if (previous == height) return;
        column.Heights[at] = height;
        long low = (long)Math.Min(previous, height) + 1;
        long high = Math.Max(previous, height);
        int x = at & 31;
        int z = at >> 5;
        foreach (LightChunk chunk in column.Chunks)
        {
            long from = Math.Max(low, chunk.BaseY);
            long to = Math.Min(high, chunk.BaseY + 31L);
            for (long y = from; y <= to; y++) Seed(chunk, x + (32 * (z + (32 * (int)(y - chunk.BaseY)))), whole: false);
        }
    }

    private int ReadHeight(Grid grid, int x, int z) => _heights.TryGetHeight(grid, x, z, out int height) ? height : SkyColumn.Unknown;

    // The heights of a column of chunks: at once from the map that nVoxel keeps, or block by block in a grid with bounds.
    private void ReadHeights(Grid grid, ChunkCoordinate chunk, SkyColumn column, int[] heights)
    {
        if (!_heights.CopyColumn(grid, chunk.X, chunk.Z, heights))
        {
            int baseX = chunk.X * VoxelCoordinates.ChunkSize;
            int baseZ = chunk.Z * VoxelCoordinates.ChunkSize;
            for (int at = 0; at < heights.Length; at++) heights[at] = ReadHeight(grid, baseX + (at & 31), baseZ + (at >> 5));
        }

        if (column.Covers is null) return;
        for (int at = 0; at < heights.Length; at++) heights[at] = column.Cover(at, heights[at]);
    }

    // The height of a column of blocks of a grid, from the columns of nLighting, or from nVoxel for a column without light.
    private int HeightAt(Grid grid, GridLight light, int x, int z) =>
        light.Columns.TryGetValue((x >> 5, z >> 5), out SkyColumn? column) ? column.Heights[(x & 31) + ((z & 31) * 32)] : ReadHeight(grid, x, z);

    private void OnResidency(ChunkResidencyChange change)
    {
        if (!_live) return;
        using LoopAccessScope scope = _eventAccess.Enter();
        _access.CheckWrite();
        if (change.Kind == ChunkResidencyKind.Loaded)
        {
            if (change.Grid.Storage.TryGetChunk(change.Chunk, out Chunk? blocks)) Load(change.Grid, change.Chunk, blocks!);
        }
        else
        {
            Unload(change.Grid, change.Chunk);
        }
    }

    private void Load(Grid grid, ChunkCoordinate coordinate, Chunk blocks)
    {
        if (!_grids.TryGetValue(grid, out GridLight? light))
        {
            light = new GridLight();
            _grids.Add(grid, light);
        }

        if (light.Chunks.ContainsKey(coordinate)) return;
        int baseY = coordinate.Y * VoxelCoordinates.ChunkSize;
        LayerCells? layers = null;
        foreach (LightLayer layer in _layers)
        {
            if (layer.Read(blocks) is not { } cells) continue;
            cells.Next = layers;
            layers = cells;
        }

        // The heights of the column, which this chunk may raise for the chunks below it.
        if (!light.Columns.TryGetValue((coordinate.X, coordinate.Z), out SkyColumn? column))
        {
            column = new SkyColumn();
            column.AddCovers(layers, baseY);
            ReadHeights(grid, coordinate, column, column.Heights);
            light.Columns.Add((coordinate.X, coordinate.Z), column);
        }
        else
        {
            column.AddCovers(layers, baseY);
            ReadHeights(grid, coordinate, column, _columnHeights);
            for (int at = column.Heights.AsSpan().CommonPrefixLength(_columnHeights); at < 1024; at++) ChangeHeight(column, at, _columnHeights[at]);
        }

        bool anyExposed = false;
        bool allExposed = true;
        foreach (int height in column.Heights)
        {
            if (height < baseY + 31) anyExposed = true;
            if (height >= baseY) allExposed = false;
        }

        // The light of a save was computed for what the layers held then.
        SavedLight? saved = TakeSaved(grid, coordinate);
        if (saved is not null && saved.Layers != LayerCells.GetDigest(layers)) saved = null;
        var chunk = new LightChunk(grid, coordinate, blocks, _sources.IsColored, column, allExposed ? LightChunk.DefaultValue : (ushort)0) { Layers = layers };
        if (saved is not null) chunk.Restore(saved.Values.Span, saved.Faces);
        light.Chunks.Add(coordinate, chunk);
        column.Chunks.Add(chunk);
        _chunkCount++;
        for (int face = 0; face < 6; face++)
        {
            if (!light.Chunks.TryGetValue(Offset(coordinate, face), out LightChunk? neighbor)) continue;
            chunk.Neighbors[face] = neighbor;
            neighbor.Neighbors[Faces.Opposite(face)] = chunk;
        }

        if (saved is not null)
        {
            RestoredChunks++;
            FollowHeights(chunk, saved);
        }
        else
        {
            Light(grid, light, chunk, anyExposed, allExposed);
        }

        for (int face = 0; face < 6; face++)
        {
            if (chunk.Neighbors[face] is not { } neighbor) continue;
            int side = Faces.Opposite(face);

            // The fronts that waited on the faces of its neighbors enter it, where they make it brighter. Saved light leaves it the same way.
            Spread(neighbor, side, chunk);
            if (saved is not null) Spread(chunk, face, neighbor);

            // Light that a save kept, and that came from the other side, is compared with what is there now.
            Confirm(chunk, face);
            Confirm(neighbor, side);
        }
    }

    // The light of a chunk that no save gave: its sky and its sources, which then spread.
    private void Light(Grid grid, GridLight light, LightChunk chunk, bool anyExposed, bool allExposed)
    {
        int baseY = chunk.BaseY;
        SkyColumn column = chunk.Column;
        Chunk blocks = chunk.Blocks;

        // The sky above the height of each column.
        if (anyExposed && !allExposed)
        {
            for (int at = 0; at < 1024; at++)
            {
                for (int y = Floor(column.Heights[at], baseY); y < 32; y++) chunk.Set(at + (1024 * y), LightChunk.DefaultValue);
            }
        }

        // Its sources shine, read only when the palette of the chunk holds one.
        StateLight[] states = _sources.States;
        Palette palette = blocks.Palette;
        bool emits = LayerCells.AnyEmits(chunk.Layers);
        for (int entry = 0; entry < palette.Count && !emits; entry++) emits = states[palette.GetEntry(entry)].Emission != 0;
        WorkState? work = null;
        if (emits)
        {
            for (int index = 0; index < LightChunk.Volume; index++)
            {
                if (_propagator.EmissionOf(chunk, index) == 0) continue;
                chunk.Set(index, _propagator.SourceOf(chunk, index));
                (work ??= _propagator.Work(chunk)).MarkPending(index);
            }
        }

        // The sky enters the cells below the height of their column from the exposed cells beside them.
        if (anyExposed) MarkSkyEdges(grid, light, chunk, ref work);
    }

    // Marks the cells on a face of a chunk whose light makes the chunk across it brighter.
    private void Spread(LightChunk from, int face, LightChunk to)
    {
        if (from.IsUniform)
        {
            // Dark, or no brighter than a chunk that is uniform too, such as two chunks of open sky.
            ushort most = Faces.Subtract(from.UniformValue, 0, 1);
            if (most == 0 || (to.IsUniform && !Faces.Raises(most, to.UniformValue))) return;
        }

        int side = Faces.Opposite(face);
        WorkState? work = null;
        for (int slot = 0; slot < Faces.Cells; slot++)
        {
            int cell = Faces.Cell(face, slot);
            ushort leaving = Faces.Subtract(from.Get(cell), 0, 1);
            if (leaving == 0) continue;
            int entered = Faces.Cell(side, slot);

            // What enters is at most what leaves: the block is only read where that could make it brighter.
            ushort there = to.Get(entered);
            if (Faces.Raises(leaving, there) && Faces.Raises(_propagator.Entering(to, entered, side, leaving), there)) (work ??= _propagator.Work(from)).MarkPending(cell);
        }
    }

    // The blocks of a chunk are the ones its saved light was computed for, but the chunks above it may have changed since: the cells whose exposure to the sky differs are computed again.
    private void FollowHeights(LightChunk chunk, SavedLight saved)
    {
        ReadOnlySpan<byte> floors = saved.Floors.Span;
        for (int at = 0; at < floors.Length; at++)
        {
            int now = Floor(chunk.Column.Heights[at], chunk.BaseY);
            int then = floors[at];
            for (int y = Math.Min(now, then); y < Math.Max(now, then); y++) Seed(chunk, at + (1024 * y), whole: false);
        }

        if (chunk.Grid.IsTerrain) _terrainRestored = true;
    }

    // Removes the saved light of a face that nothing gives any more, now that the chunk across it is loaded.
    // In the light of a chunk, each cell is dimmer than the one it takes its light from: what is wrong always starts on a face.
    private void Confirm(LightChunk chunk, int face)
    {
        if ((chunk.UnconfirmedFaces & (1 << face)) == 0) return;
        chunk.UnconfirmedFaces &= ~(1 << face);
        for (int slot = 0; slot < Faces.Cells; slot++)
        {
            int cell = Faces.Cell(face, slot);
            if (chunk.Get(cell) != 0 && !_propagator.IsExplained(chunk, cell)) Seed(chunk, cell, whole: false);
        }
    }

    /// <summary>Copies the light of a chunk for a save, in a job that reads the light. The simulation waits meanwhile.</summary>
    /// <returns><see langword="null"/> when the chunk has no light, or has light still to spread inside it: it is then computed when the chunk loads.</returns>
    internal LightRecord? Capture(Grid grid, Chunk blocks)
    {
        if (!TryGetChunk(grid, blocks.Coordinate, out LightChunk? chunk)) return null;
        _access.CheckRead();

        // What waits on a face concerns the light of its neighbors, which a chunk that loads compares with its own.
        if (chunk!.Work is { } work && (work.HasPending || work.Seeds.Count > 0 || work.RemovalQueue.Count > 0)) return null;
        byte[] floors = new byte[1024];
        for (int at = 0; at < floors.Length; at++) floors[at] = (byte)Floor(chunk.Column.Heights[at], chunk.BaseY);
        int faces = chunk.UnconfirmedFaces;
        for (int face = 0; face < 6; face++)
        {
            // Or from one that just left memory, and whose light is still to be removed.
            bool leaving = chunk.Work is { HasIncomingRemoval: true } waiting && waiting.IncomingRemoval.AsSpan(face * Faces.Cells, Faces.Cells).ContainsAnyExcept((ushort)0);
            if (chunk.Neighbors[face] is not null || leaving) faces |= 1 << face;
        }

        var record = new LightRecord
        {
            ChunkVersion = blocks.Version,
            Colored = _sources.IsColored,
            Floors = UnsafeByteOperations.UnsafeWrap(floors),
            Light = ByteString.CopyFrom(chunk.AsBytes()),
            Faces = (uint)faces,
            Layers = LayerCells.GetDigest(chunk.Layers),
        };
        Palette palette = blocks.Palette;
        for (int entry = 0; entry < palette.Count; entry++) record.States.Add(_sources.GetKey(palette.GetEntry(entry)));
        return record;
    }

    /// <summary>Tells whether the light of a record fits the blocks of a chunk and what they do to light here, in a job.</summary>
    internal SavedLight? Read(LightRecord record, ChunkContent content)
    {
        int length = record.Light.Length;
        bool fits = record.ChunkVersion == content.Version
            && record.Colored == _sources.IsColored
            && record.Floors.Length == 1024
            && record.Faces <= 0x3F
            && (length == sizeof(ushort) || length == (record.Colored ? LightChunk.Volume * sizeof(ushort) : LightChunk.Volume));
        if (!fits) return null;
        foreach (byte floor in record.Floors.Span)
        {
            if (floor > 32) return null;
        }

        var known = new HashSet<ulong>(record.States);
        var seen = new HashSet<uint>();
        uint last = uint.MaxValue;
        foreach (uint state in content.States)
        {
            if (state == last) continue;
            last = state;
            if (seen.Add(state) && !known.Contains(_sources.GetKey(state))) return null;
        }

        return new SavedLight(record.Floors.Memory, record.Light.Memory, (int)record.Faces, record.Layers);
    }

    /// <summary>Takes the saved light of the chunk that nVoxel is about to announce.</summary>
    internal void Restore(Grid grid, ChunkCoordinate chunk, SavedLight saved)
    {
        saved.Chunk = chunk;
        (_savedGrid, _saved) = (grid, saved);
    }

    private SavedLight? TakeSaved(Grid grid, ChunkCoordinate chunk)
    {
        SavedLight? saved = ReferenceEquals(_savedGrid, grid) && _saved?.Chunk == chunk ? _saved : null;
        (_savedGrid, _saved) = (null, null);
        return saved;
    }

    // Marks the exposed cells of a new chunk that touch a cell below the height of its column: the lowest exposed cell of each column, and the cells beside a higher column.
    private void MarkSkyEdges(Grid grid, GridLight light, LightChunk chunk, ref WorkState? work)
    {
        int[] heights = chunk.Column.Heights;
        int baseY = chunk.BaseY;
        int baseX = chunk.Coordinate.X * VoxelCoordinates.ChunkSize;
        int baseZ = chunk.Coordinate.Z * VoxelCoordinates.ChunkSize;
        for (int at = 0; at < 1024; at++)
        {
            int floor = Floor(heights[at], baseY);
            if (floor == 32) continue;
            int x = at & 31;
            int z = at >> 5;

            // Below: the opaque block, or the cell of a layer, that gives the height of the column, in this chunk or just under it.
            if (floor > 0 || (long)heights[at] == baseY - 1L) (work ??= _propagator.Work(chunk)).MarkPending(at + (1024 * floor));

            for (int side = 0; side < 4; side++)
            {
                int nx = x + (side == 0 ? 1 : side == 1 ? -1 : 0);
                int nz = z + (side == 2 ? 1 : side == 3 ? -1 : 0);
                int height = (nx & ~31) == 0 && (nz & ~31) == 0 ? heights[nx + (32 * nz)] : HeightAt(grid, light, baseX + nx, baseZ + nz);
                int beside = Floor(height, baseY);
                for (int y = floor; y < beside; y++) (work ??= _propagator.Work(chunk)).MarkPending(at + (1024 * y));
            }
        }
    }

    // The lowest layer of a chunk exposed to the sky in a column, from 0 (every layer) to 32 (none).
    private static int Floor(int height, int baseY) => (int)Math.Clamp((long)height - baseY + 1, 0, 32);

    private void Unload(Grid grid, ChunkCoordinate coordinate)
    {
        if (!_grids.TryGetValue(grid, out GridLight? light) || !light.Chunks.Remove(coordinate, out LightChunk? chunk)) return;
        SkyColumn column = chunk.Column;
        column.Chunks.Remove(chunk);
        if (column.Chunks.Count == 0) light.Columns.Remove((coordinate.X, coordinate.Z));

        // A removal that this chunk had not finished may have lowered its faces already: the light beside them is then removed whole.
        bool unfinished = chunk.Work is { HasRemovalWork: true };
        bool dark = chunk.IsUniform && chunk.UniformValue == 0;
        for (int face = 0; face < 6; face++)
        {
            if (chunk.Neighbors[face] is not { } neighbor) continue;
            int side = Faces.Opposite(face);
            neighbor.Neighbors[side] = null;

            // The light that waits on that face came from this chunk, and goes with it.
            if (neighbor.Work is { HasIncomingAdd: true } waiting) waiting.IncomingAdd.AsSpan(side * Faces.Cells, Faces.Cells).Clear();
            if (dark && !unfinished) continue;

            // The light that came from this chunk leaves its neighbors: it may come back different.
            WorkState? work = null;
            for (int slot = 0; slot < Faces.Cells; slot++)
            {
                ushort beside = neighbor.Get(Faces.Cell(side, slot));
                if (beside == 0) continue;
                ushort removed;
                if (unfinished)
                {
                    removed = 0xFFFF;
                }
                else
                {
                    int from = Faces.Cell(face, slot);
                    removed = chunk.Get(from);
                    if (removed == 0) continue;
                    int closed = _propagator.ClosedFaces(chunk, from);
                    if (closed != 0x3F && (closed & (1 << face)) != 0) continue;
                    if (!IsDimmer(beside, removed)) continue;
                }

                work ??= _propagator.Work(neighbor);
                ref ushort entering = ref work.IncomingRemoval[(side * Faces.Cells) + slot];
                entering = Faces.Max(entering, removed);
                work.HasIncomingRemoval = true;
            }
        }

        _propagator.Forget(chunk);
        chunk.Dispose();
        _chunkCount--;

        // The columns that its layers covered may open to the sky in the chunks below.
        if (column.Chunks.Count > 0 && column.Covers is { } covers && LayerCells.AnyCoversSky(chunk.Layers))
        {
            for (int at = 0; at < 1024; at++)
            {
                if (covers[at] >> 5 == coordinate.Y) Touch(at);
            }

            MoveHeights(chunk, findCovers: true);
        }

        LayerCells.Return(chunk.Layers);
        chunk.Layers = null;
        if (light.Chunks.Count == 0) _grids.Remove(grid);
    }

    // Whether a component of a block is lit and dimmer than the light beside it, so that it may have come from there.
    private static bool IsDimmer(ushort value, ushort than)
    {
        for (int shift = 0; shift < 16; shift += 4)
        {
            int here = (value >> shift) & 15;
            if (here != 0 && here < ((than >> shift) & 15)) return true;
        }

        return false;
    }

    private void Clear(bool keep)
    {
        _live = false;
        if (keep) return;
        _propagator?.Clear();
        foreach (GridLight light in _grids.Values)
        {
            foreach (LightChunk chunk in light.Chunks.Values)
            {
                LayerCells.Return(chunk.Layers);
                chunk.Layers = null;
                chunk.Dispose();
            }
        }

        _grids.Clear();
        foreach (LightFocus focus in _focuses) focus.Dispose();
        _focuses.Clear();
        _dynamicQueries.Clear();
        _sources.ClearDynamic();
        _chunkCount = 0;
    }

    private LightChunk? SnapshotNeighbor(int dx, int dy, int dz)
    {
        ChunkCoordinate center = _snapshotCenter!.Coordinate;
        return _snapshotChunks!.TryGetValue(new ChunkCoordinate(center.X + dx, center.Y + dy, center.Z + dz), out LightChunk? chunk) ? chunk : null;
    }

    // The world position of the center of a chunk of a grid; exact far from the origin for a grid without rotation or scale, such as the terrain.
    [HotPath]
    private static WorldPosition ChunkCenter(Grid grid, ChunkCoordinate chunk)
    {
        WorldTransform transform = grid.Transform;
        if (IsTranslation(transform))
        {
            WorldPosition origin = transform.Position;
            return new WorldPosition(origin.ChunkX + chunk.X, origin.ChunkY + chunk.Y, origin.ChunkZ + chunk.Z, origin.Local + new Vector3(16));
        }

        return transform.TransformPoint(new Vector3((chunk.X * 32f) + 16, (chunk.Y * 32f) + 16, (chunk.Z * 32f) + 16));
    }

    // The world position of the center of a block of a grid, exact in the same way.
    [HotPath]
    private static WorldPosition BlockCenter(Grid grid, BlockCoordinate block)
    {
        WorldTransform transform = grid.Transform;
        if (IsTranslation(transform))
        {
            WorldPosition origin = transform.Position;
            var local = new Vector3((block.X & 31) + 0.5f, (block.Y & 31) + 0.5f, (block.Z & 31) + 0.5f);
            return new WorldPosition(origin.ChunkX + (block.X >> 5), origin.ChunkY + (block.Y >> 5), origin.ChunkZ + (block.Z >> 5), origin.Local + local);
        }

        return transform.TransformPoint(new Vector3(block.X + 0.5f, block.Y + 0.5f, block.Z + 0.5f));
    }

    // The block of the terrain that holds a world position.
    private static bool TryGetTerrainBlock(Grid terrain, in WorldPosition position, out BlockCoordinate block)
    {
        WorldTransform transform = terrain.Transform;
        double x;
        double y;
        double z;
        if (IsTranslation(transform))
        {
            WorldPosition origin = transform.Position;
            x = ((position.ChunkX - (long)origin.ChunkX) * 32.0) + ((double)position.Local.X - origin.Local.X);
            y = ((position.ChunkY - (long)origin.ChunkY) * 32.0) + ((double)position.Local.Y - origin.Local.Y);
            z = ((position.ChunkZ - (long)origin.ChunkZ) * 32.0) + ((double)position.Local.Z - origin.Local.Z);
        }
        else
        {
            Vector3 local = transform.InverseTransformPoint(position);
            (x, y, z) = (local.X, local.Y, local.Z);
        }

        x = Math.Floor(x);
        y = Math.Floor(y);
        z = Math.Floor(z);
        block = default;
        if (x < int.MinValue || x > int.MaxValue || y < int.MinValue || y > int.MaxValue || z < int.MinValue || z > int.MaxValue) return false;
        block = new BlockCoordinate((int)x, (int)y, (int)z);
        return true;
    }

    [HotPath]
    private static bool IsTranslation(in WorldTransform transform) => transform.Rotation == Quaternion.Identity && transform.Scale == Vector3.One;

    private static ChunkCoordinate Offset(ChunkCoordinate coordinate, int face) => face switch
    {
        0 => new ChunkCoordinate(coordinate.X, coordinate.Y, coordinate.Z - 1),
        1 => new ChunkCoordinate(coordinate.X + 1, coordinate.Y, coordinate.Z),
        2 => new ChunkCoordinate(coordinate.X, coordinate.Y, coordinate.Z + 1),
        3 => new ChunkCoordinate(coordinate.X - 1, coordinate.Y, coordinate.Z),
        4 => new ChunkCoordinate(coordinate.X, coordinate.Y + 1, coordinate.Z),
        _ => new ChunkCoordinate(coordinate.X, coordinate.Y - 1, coordinate.Z),
    };
}
