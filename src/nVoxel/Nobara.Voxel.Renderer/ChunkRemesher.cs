// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Mathematics;
using Nobara.Renderer;

namespace Nobara.Voxel.Renderer;

/// <summary>The scratch memory of one remesh: the copy, the mesher, and the geometry. Pooled.</summary>
internal sealed class MeshWork
{
    public MeshInput Input { get; } = new();

    public MeshOutput Output { get; } = new();

    public ChunkMesher Mesher { get; } = new();

    /// <summary>Gets or sets the copy of the light of the chunk, taken with the copy of its blocks; created at the first remesh with nLighting.</summary>
    public MeshLightCopy? Light { get; set; }

    /// <summary>Gets or sets what holds the tints by position of the chunk; created at the first remesh with an <see cref="IBlockTintSource"/>.</summary>
    public ChunkTints? Tints { get; set; }

    /// <summary>Gets the layers of the modules, in the order of their registrations; created at the first remesh that meets one.</summary>
    public List<LayerWork> Layers { [HotPath] get; } = [];

    public LayerMeshWriter LayerWriter { [HotPath] get; } = new();

    /// <summary>Gets or sets whether the chunk has no block: only its layers are meshed.</summary>
    public bool IsAir { [HotPath] get; set; }

    public BlockVisuals Visuals { get; set; } = null!;

    public ChunkEntry? Entry { get; set; }

    public int Generation { get; set; }

    public uint Version { get; set; }

    public JobHandle Handle { get; set; }

    /// <summary>Gets or sets whether the result is applied at the next frame, waiting for the job if needed: a block changed by a player shows at once.</summary>
    public bool Urgent { get; set; }

    [HotPath]
    public void Run()
    {
        if (Input.HasLight)
        {
            Light!.Expand(Input.Light);
        }

        if (IsAir)
        {
            Output.Reset();
        }
        else
        {
            Mesher.Mesh(Input, Visuals, Output);
        }

        foreach (LayerWork layer in Layers)
        {
            if (!layer.IsActive) continue;
            LayerWriter.Begin(Output);
            layer.Mesher.Mesh(new LayerMeshContext(Input, Visuals, layer.Channels), LayerWriter);
        }
    }
}

/// <summary>The background job of a remesh.</summary>
internal readonly struct MeshJob(MeshWork work) : IJob
{
    [HotPath]
    public void Execute() => work.Run();
}

/// <summary>A grid with meshed chunks: its group of chunk geometry.</summary>
internal sealed class GridEntry(Grid grid)
{
    public Grid Grid { get; } = grid;

    public Dictionary<ChunkCoordinate, ChunkEntry> Chunks { get; } = [];

    public ChunkGroupId Group { get; set; }

    public WorldTransform Transform { get; set; }

    /// <summary>Gets or sets the version of the light of the terrain given to the group, or -1 when none was given.</summary>
    public long LightVersion { get; set; } = -1;
}

/// <summary>A loaded chunk that the meshing follows.</summary>
internal sealed class ChunkEntry(GridEntry grid, ChunkCoordinate coordinate)
{
    public GridEntry Grid { get; } = grid;

    public ChunkCoordinate Coordinate { get; } = coordinate;

    /// <summary>Gets or sets the number of times the chunk was marked to remesh; a result of an older mark is stale.</summary>
    public int Generation { get; set; }

    /// <summary>Gets or sets the generation of the geometry applied last, or -1.</summary>
    public int Meshed { get; set; } = -1;

    public bool Dirty { get; set; }

    public bool Urgent { get; set; }

    public bool Removed { get; set; }

    public MeshWork? Running { get; set; }

    public ChunkSectionId Section { get; set; }

    public double Distance { get; set; }

    public bool IsMeshed => !Removed && !Dirty && Running is null && Meshed == Generation;
}

/// <summary>
/// Follows the chunks of nVoxel and keeps their geometry in the chunk geometry
/// of nRenderer: chunks marked by the notifications of batches, by their
/// loading, and by the changes of their light, remeshed in background jobs
/// nearest the camera first, at most once per frame each, and their results
/// applied during the extraction of the renderer, unless the chunk changed
/// meanwhile.
/// </summary>
internal sealed class ChunkRemesher : IRenderExtractor, IVoxelMeshing
{
    private readonly ModuleContext _context;
    private readonly Dictionary<Grid, GridEntry> _grids = [];
    private readonly List<ChunkEntry> _dirty = [];
    private readonly List<MeshWork> _running = [];
    private readonly Stack<MeshWork> _pool = new();
    private readonly List<ChunkGroupId> _destroyGroups = [];
    private readonly List<ChunkSectionId> _removeSections = [];
    private readonly List<GridEntry> _gridScratch = [];
    private readonly DistanceOrder _order = new();
    private readonly Dictionary<string, IBlockMesher> _meshers = new(StringComparer.Ordinal);
    private readonly List<LayerMesherRegistration> _layers = [];
    private IChunkLoading _loading = null!;
    private IShapeRegistry _shapes = null!;
    private Nobara.Blocks.IBlockRegistry _blocks = null!;
    private IMultiBlockRegistry _multiBlocks = null!;
    private BlockVisuals? _visuals;
    private LoadingTask? _task;
    private LoadingTask? _voxelTask;
    private bool _started;
    private int _maxRunning;
    private int _chunkCount;
    private int _sectionCount;
    private long _startedCount;
    private long _applied;
    private long _discarded;

    public ChunkRemesher(ModuleContext context)
    {
        _context = context;
        Tints = new TintUsers(context);
        _maxRunning = Math.Max(1, context.Jobs.WorkerCount * 2);
    }

    public VoxelMeshingStatistics Statistics => new()
    {
        Chunks = _chunkCount,
        Dirty = _dirty.Count,
        Running = _running.Count,
        Sections = _sectionCount,
        Started = _startedCount,
        Applied = _applied,
        Discarded = _discarded,
    };

    public int MaxRunning
    {
        get => _maxRunning;
        set => _maxRunning = Math.Max(1, value);
    }

    /// <summary>Gets the number of chunks and remeshes tied to the world session, for the leak counter.</summary>
    public long WorldState => _chunkCount + _running.Count;

    internal BlockVisuals Visuals => _visuals ?? throw new InvalidOperationException("The visual of blocks exists once nVoxel.Renderer started.");

    public IDisposable RegisterMesher(ModuleContext owner, string shapeId, IBlockMesher mesher)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentException.ThrowIfNullOrEmpty(shapeId);
        ArgumentNullException.ThrowIfNull(mesher);
        if (_started)
        {
            throw new InvalidOperationException("Meshers are registered before nVoxel.Renderer starts, while modules register or initialize.");
        }

        if (shapeId is ShapeIds.Cube or ShapeIds.Model)
        {
            throw new ArgumentException($"The shape '{shapeId}' is meshed by nVoxel.Renderer itself.", nameof(shapeId));
        }

        if (!_meshers.TryAdd(shapeId, mesher))
        {
            throw new ArgumentException($"The shape '{shapeId}' has a mesher already.", nameof(shapeId));
        }

        return new MesherRegistration(this, shapeId, mesher);
    }

    public TintRegistration RegisterTints(ModuleContext owner, ITintUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (user is IBlockTintSource) throw new ArgumentException($"What gives the tints of blocks by position is registered with {nameof(RegisterBlockTints)}.", nameof(user));
        return AddTints(owner, user);
    }

    public TintRegistration RegisterBlockTints(ModuleContext owner, IBlockTintSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return AddTints(owner, source);
    }

    private TintRegistration AddTints(ModuleContext owner, ITintUser user)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (_started)
        {
            throw new InvalidOperationException("Tints are registered before nVoxel.Renderer starts, while modules register or initialize.");
        }

        var registration = new TintRegistration(this, owner, user);
        Tints.Add(registration);
        return registration;
    }

    public LayerMesherRegistration RegisterLayerMesher(ModuleContext owner, ILayerMesher mesher)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(mesher);
        if (_started)
        {
            throw new InvalidOperationException("Meshers are registered before nVoxel.Renderer starts, while modules register or initialize.");
        }

        var registration = new LayerMesherRegistration(this, owner, mesher);
        if (registration.Channels.Length == 0) throw new ArgumentException("A mesher of a layer reads one channel or more.", nameof(mesher));
        _layers.Add(registration);
        return registration;
    }

    /// <summary>Marks a chunk whose layer changed, and the neighbors that show the cells that changed.</summary>
    internal void OnLayerChanged(LayerMesherRegistration layer, Grid grid, ChunkCoordinate chunk, LocalBlockCoordinate from, LocalBlockCoordinate to)
    {
        if (_visuals is null || !_grids.TryGetValue(grid, out GridEntry? entry) || !entry.Chunks.TryGetValue(chunk, out ChunkEntry? chunkEntry))
        {
            return;
        }

        Mark(chunkEntry, urgent: false);
        const int Last = VoxelCoordinates.ChunkSize - 1;
        MarkNeighbors(entry, chunk, from.X == 0 ? -1 : 0, from.Y == 0 ? -1 : 0, from.Z == 0 ? -1 : 0, to.X == Last ? 1 : 0, to.Y == Last ? 1 : 0, to.Z == Last ? 1 : 0, layer: layer);
    }

    /// <summary>Marks every chunk that holds something of a layer.</summary>
    internal void OnLayerChanged(LayerMesherRegistration layer)
    {
        foreach (GridEntry grid in _grids.Values)
        {
            foreach (ChunkEntry entry in grid.Chunks.Values)
            {
                if (HasContent(entry, layer)) Mark(entry, urgent: false);
            }
        }
    }

    /// <summary>Forgets a mesher that was disposed.</summary>
    internal void Remove(LayerMesherRegistration layer) => _layers.Remove(layer);

    private static bool HasContent(ChunkEntry entry, LayerMesherRegistration layer) =>
        !entry.Grid.Grid.IsDestroyed && entry.Grid.Grid.Storage.TryGetChunk(entry.Coordinate, out Chunk? chunk) && layer.HasContent(chunk!);

    /// <summary>Gets the meshers of layers.</summary>
    internal IReadOnlyList<LayerMesherRegistration> Layers => _layers;

    /// <summary>Gets the modules that share the palette of tints.</summary>
    internal TintUsers Tints { get; }

    /// <summary>Makes the palette of tints again at the next frame.</summary>
    internal void RefreshTints() => Tints.NeedsRefresh = true;

    /// <summary>Marks a chunk whose blocks have other tints. Its neighbors do not show them.</summary>
    internal void OnTintsChanged(Grid grid, ChunkCoordinate chunk)
    {
        if (_visuals is not null && _grids.TryGetValue(grid, out GridEntry? entry) && entry.Chunks.TryGetValue(chunk, out ChunkEntry? chunkEntry))
        {
            Mark(chunkEntry, urgent: false);
        }
    }

    /// <summary>Forgets a module that no longer needs tints.</summary>
    internal void Remove(TintRegistration registration)
    {
        Tints.Remove(registration);
        if (registration.User is IBlockTintSource) MarkAll();
    }

    public BlockVisual GetVisual(uint state) => Visuals.Get(state);

    public int VisualVersion { get; private set; }

    public IReadOnlyList<BlockGeometryPart> MeshBlock(uint state)
    {
        BlockVisuals visuals = Visuals;
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(state, (uint)visuals.StateCount);
        MeshWork work = _pool.Count > 0 ? _pool.Pop() : new MeshWork();
        try
        {
            return SingleBlockMesher.Mesh(work, visuals, _blocks, _multiBlocks, state);
        }
        finally
        {
            Recycle(work);
        }
    }

    public bool IsMeshed(Grid grid, ChunkCoordinate chunk) =>
        _grids.TryGetValue(grid, out GridEntry? entry) && entry.Chunks.TryGetValue(chunk, out ChunkEntry? chunkEntry) && chunkEntry.IsMeshed;

    public void Initialize(Nobara.Blocks.IBlockRegistry blocks, IVoxelWorlds worlds, IChunkLoading loading, IVoxelBatches batches, IWorldSessions sessions, IShapeRegistry shapes, IMultiBlockRegistry multiBlocks)
    {
        _blocks = blocks;
        _loading = loading;
        _shapes = shapes;
        _multiBlocks = multiBlocks;
        loading.SubscribeResidency(_context, OnResidency);
        batches.Subscribe(_context, OnBatch);
        sessions.SubscribeStarting(_context, OnSessionStarting);
        sessions.SubscribeEnded(_context, OnSessionEnded);
        sessions.RegisterWorldStateCounter(_context, "meshed chunks", () => WorldState);
    }

    public void Start(BlockVisuals visuals)
    {
        _visuals = visuals;
        _started = true;
    }

    /// <summary>Replaces the visual of blocks after a hot reload, and marks every chunk to remesh.</summary>
    internal void Replace(BlockVisuals visuals)
    {
        _visuals = visuals;
        VisualVersion++;
        MarkAll();
    }

    private void MarkAll()
    {
        foreach (GridEntry grid in _grids.Values)
        {
            foreach (ChunkEntry entry in grid.Chunks.Values)
            {
                Mark(entry, urgent: false);
            }
        }
    }

    /// <summary>Gets or sets the light of nLighting, when it is active; without it, chunks are meshed at full light.</summary>
    internal MeshLighting? Lighting { get; set; }

    /// <summary>
    /// Marks a chunk whose light changed, and its neighbors when a block on its
    /// border changed. These remeshes come after those of the changes made by
    /// an action: they are not waited for at the next frame.
    /// </summary>
    internal void OnLightChanged(Grid grid, ChunkCoordinate chunk, bool touchesBorder)
    {
        if (_visuals is null || !_grids.TryGetValue(grid, out GridEntry? entry) || !entry.Chunks.TryGetValue(chunk, out ChunkEntry? chunkEntry))
        {
            return;
        }

        Mark(chunkEntry, urgent: false);
        if (touchesBorder)
        {
            MarkNeighbors(entry, chunk, -1, -1, -1, 1, 1, 1);
        }
    }

    internal IReadOnlyDictionary<string, IBlockMesher> Meshers => _meshers;

    /// <summary>Gets the group of chunk geometry of a grid, for tests.</summary>
    internal bool TryGetGroup(Grid grid, out ChunkGroupId group)
    {
        group = _grids.TryGetValue(grid, out GridEntry? entry) ? entry.Group : default;
        return group.IsValid;
    }

    /// <summary>Gets or sets a function that sees the geometry of each remesh as it is applied, for tests.</summary>
    internal Action<Grid, ChunkCoordinate, MeshOutput>? Applied { get; set; }

    public void Extract(RenderExtraction extraction)
    {
        if (_visuals is null)
        {
            return;
        }

        ChunkGeometry chunks = extraction.Chunks;
        RemoveRetired(chunks);
        UpdateGroups(chunks);
        Collect(chunks);
        Schedule(extraction.MainView.Camera.Position);
        TrackLoading();
    }

    private void OnResidency(ChunkResidencyChange change)
    {
        if (_visuals is null)
        {
            return;
        }

        if (change.Kind == ChunkResidencyKind.Loaded)
        {
            if (!_grids.TryGetValue(change.Grid, out GridEntry? grid))
            {
                // The transform is read during extraction: this runs inside the systems of nVoxel, which do not declare it.
                grid = new GridEntry(change.Grid);
                _grids.Add(change.Grid, grid);
            }

            if (!grid.Chunks.TryGetValue(change.Chunk, out ChunkEntry? entry))
            {
                entry = new ChunkEntry(grid, change.Chunk);
                grid.Chunks.Add(change.Chunk, entry);
                _chunkCount++;
            }

            Mark(entry, urgent: false);
            MarkNeighbors(grid, change.Chunk, -1, -1, -1, 1, 1, 1);
        }
        else if (_grids.TryGetValue(change.Grid, out GridEntry? grid) && grid.Chunks.Remove(change.Chunk, out ChunkEntry? entry))
        {
            Retire(entry);
        }
    }

    private void OnBatch(VoxelBatchNotification notification)
    {
        if (!_grids.TryGetValue(notification.Grid, out GridEntry? grid) || !grid.Chunks.TryGetValue(notification.Chunk, out ChunkEntry? entry))
        {
            return;
        }

        bool urgent = !notification.IsTechnical;
        Mark(entry, urgent);

        // A change on the border of the chunk changes the faces and the shadows of its neighbors.
        int minX = 0, minY = 0, minZ = 0, maxX = 0, maxY = 0, maxZ = 0;
        foreach (VoxelBlockChange change in notification.Changes)
        {
            int index = change.LocalIndex;
            int x = index & 31;
            int z = (index >> 5) & 31;
            int y = index >> 10;
            if (x == 0) minX = -1;
            if (x == 31) maxX = 1;
            if (y == 0) minY = -1;
            if (y == 31) maxY = 1;
            if (z == 0) minZ = -1;
            if (z == 31) maxZ = 1;
        }

        if (minX < 0 || minY < 0 || minZ < 0 || maxX > 0 || maxY > 0 || maxZ > 0)
        {
            MarkNeighbors(grid, notification.Chunk, minX, minY, minZ, maxX, maxY, maxZ, urgent);
        }
    }

    private void MarkNeighbors(GridEntry grid, ChunkCoordinate chunk, int minX, int minY, int minZ, int maxX, int maxY, int maxZ, bool urgent = false, LayerMesherRegistration? layer = null)
    {
        for (int dy = minY; dy <= maxY; dy++)
        {
            for (int dz = minZ; dz <= maxZ; dz++)
            {
                for (int dx = minX; dx <= maxX; dx++)
                {
                    if ((dx | dy | dz) == 0)
                    {
                        continue;
                    }

                    var neighbor = new ChunkCoordinate(chunk.X + dx, chunk.Y + dy, chunk.Z + dz);
                    if (grid.Chunks.TryGetValue(neighbor, out ChunkEntry? entry) && (entry.Meshed >= 0 || entry.Running is not null) && (layer is null || HasContent(entry, layer)))
                    {
                        Mark(entry, urgent);
                    }
                }
            }
        }
    }

    private void Mark(ChunkEntry entry, bool urgent)
    {
        entry.Generation++;
        entry.Urgent |= urgent;
        if (!entry.Dirty)
        {
            entry.Dirty = true;
            _dirty.Add(entry);
        }
    }

    private void Retire(ChunkEntry entry)
    {
        entry.Removed = true;
        _chunkCount--;
        if (entry.Section.IsValid)
        {
            _removeSections.Add(entry.Section);
            entry.Section = default;
            _sectionCount--;
        }
    }

    private void RemoveRetired(ChunkGeometry chunks)
    {
        foreach (ChunkSectionId section in _removeSections)
        {
            if (chunks.Contains(section))
            {
                chunks.RemoveSection(section);
            }
        }

        _removeSections.Clear();
        foreach (ChunkGroupId group in _destroyGroups)
        {
            if (chunks.Contains(group))
            {
                chunks.DestroyGroup(group);
            }
        }

        _destroyGroups.Clear();
    }

    private void UpdateGroups(ChunkGeometry chunks)
    {
        _gridScratch.Clear();
        foreach (GridEntry grid in _grids.Values)
        {
            if (grid.Grid.IsDestroyed || (grid.Chunks.Count == 0 && !grid.Group.IsValid))
            {
                _gridScratch.Add(grid);
                continue;
            }

            WorldTransform transform = grid.Grid.Transform;
            if (grid.Group.IsValid && transform != grid.Transform)
            {
                chunks.MoveGroup(grid.Group, transform);
            }

            grid.Transform = transform;
            if (grid.Group.IsValid)
            {
                UpdateLight(chunks, grid);
            }
        }

        foreach (GridEntry grid in _gridScratch)
        {
            if (grid.Group.IsValid && chunks.Contains(grid.Group))
            {
                chunks.DestroyGroup(grid.Group);
            }

            foreach (ChunkEntry entry in grid.Chunks.Values)
            {
                // Destroying the group removed its sections.
                if (entry.Section.IsValid)
                {
                    entry.Section = default;
                    _sectionCount--;
                }

                Retire(entry);
            }

            grid.Chunks.Clear();
            _grids.Remove(grid.Grid);
        }
    }

    // A grid that is not the terrain receives the light of the terrain where it is, from nLighting.
    private void UpdateLight(ChunkGeometry chunks, GridEntry grid)
    {
        if (Lighting is not null && Lighting.TryGetTerrainSample(grid.Grid, out ChunkLight light, out uint version) && version != grid.LightVersion)
        {
            chunks.SetGroupLight(grid.Group, light);
            grid.LightVersion = version;
        }
    }

    // Applies the remeshes that finished, and those of changed blocks, which do not wait more than a frame.
    private void Collect(ChunkGeometry chunks)
    {
        for (int i = _running.Count - 1; i >= 0; i--)
        {
            MeshWork work = _running[i];
            if (!work.Handle.IsCompleted)
            {
                if (!work.Urgent)
                {
                    continue;
                }

                work.Handle.Complete();
            }

            _running.RemoveAt(i);
            ChunkEntry entry = work.Entry!;
            entry.Running = null;
            if (entry.Removed || entry.Generation != work.Generation || IsChanged(entry, work.Version))
            {
                _discarded++;
                if (!entry.Removed && !entry.Dirty)
                {
                    Mark(entry, work.Urgent);
                }

                // A change of light or of a layer may have marked the chunk since: the block that a player changed still comes first.
                entry.Urgent |= work.Urgent;
            }
            else
            {
                Apply(chunks, entry, work.Output);
                entry.Meshed = work.Generation;
                _applied++;
            }

            Recycle(work);
        }
    }

    private bool IsChanged(ChunkEntry entry, uint version) =>
        !entry.Grid.Grid.IsDestroyed && entry.Grid.Grid.Storage.TryGetChunk(entry.Coordinate, out Chunk? chunk) && chunk!.Version != version;

    private void Apply(ChunkGeometry chunks, ChunkEntry entry, MeshOutput output)
    {
        Applied?.Invoke(entry.Grid.Grid, entry.Coordinate, output);
        bool empty = output.TriangleCount == 0 && output.Connectivity == SectionConnectivity.All;
        if (empty)
        {
            if (entry.Section.IsValid)
            {
                chunks.RemoveSection(entry.Section);
                entry.Section = default;
                _sectionCount--;
            }

            return;
        }

        var geometry = new ChunkSectionGeometry(output.Vertices, output.Indices(ChunkCategory.Opaque), output.Indices(ChunkCategory.Cutout), output.Indices(ChunkCategory.Transparent))
        {
            Visibility = output.Connectivity,
        };
        if (entry.Section.IsValid && chunks.Contains(entry.Section))
        {
            chunks.ReplaceSection(entry.Section, geometry);
            return;
        }

        GridEntry grid = entry.Grid;
        if (!grid.Group.IsValid || !chunks.Contains(grid.Group))
        {
            grid.Group = chunks.CreateGroup(grid.Grid.Transform);
            grid.Transform = grid.Grid.Transform;
            grid.LightVersion = -1;
            UpdateLight(chunks, grid);
        }

        entry.Section = chunks.AddSection(grid.Group, new SectionOrigin(entry.Coordinate.X, entry.Coordinate.Y, entry.Coordinate.Z), geometry);
        _sectionCount++;
    }

    // Starts the remeshes of the dirty chunks, changed blocks first, then the nearest the camera.
    private void Schedule(in WorldPosition camera)
    {
        if (_dirty.Count == 0 || _running.Count >= _maxRunning)
        {
            return;
        }

        foreach (ChunkEntry entry in _dirty)
        {
            entry.Distance = DistanceSquared(entry, camera);
        }

        _dirty.Sort(_order);
        int kept = 0;
        for (int i = 0; i < _dirty.Count; i++)
        {
            ChunkEntry entry = _dirty[i];
            if (entry.Removed)
            {
                entry.Dirty = false;
                continue;
            }

            if (entry.Running is not null || _running.Count >= _maxRunning)
            {
                _dirty[kept++] = entry;
                continue;
            }

            entry.Dirty = false;
            Start(entry);
        }

        _dirty.RemoveRange(kept, _dirty.Count - kept);
    }

    private static double DistanceSquared(ChunkEntry entry, in WorldPosition camera)
    {
        Vector3 local = entry.Grid.Transform.InverseTransformPoint(camera);
        double dx = (entry.Coordinate.X * 32.0) + 16 - local.X;
        double dy = (entry.Coordinate.Y * 32.0) + 16 - local.Y;
        double dz = (entry.Coordinate.Z * 32.0) + 16 - local.Z;
        return (dx * dx) + (dy * dy) + (dz * dz);
    }

    private void Start(ChunkEntry entry)
    {
        Grid grid = entry.Grid.Grid;
        if (!grid.Storage.TryGetChunk(entry.Coordinate, out Chunk? chunk))
        {
            return;
        }

        bool urgent = entry.Urgent;
        entry.Urgent = false;
        _startedCount++;

        // A chunk of air without a layer has no geometry, whatever its neighbors: no job.
        bool isAir = chunk!.Palette.IsUniform && chunk.Palette.GetEntry(0) == 0;
        if (isAir && !HasLayer(chunk))
        {
            if (entry.Section.IsValid)
            {
                _removeSections.Add(entry.Section);
                entry.Section = default;
                _sectionCount--;
            }

            entry.Meshed = entry.Generation;
            _applied++;
            return;
        }

        MeshWork work = _pool.Count > 0 ? _pool.Pop() : new MeshWork();
        work.Visuals = _visuals!;
        work.Entry = entry;
        work.Generation = entry.Generation;
        work.Version = chunk.Version;
        work.Urgent = urgent;
        work.IsAir = isAir;
        Copy(grid, entry.Coordinate, chunk, work.Input);

        // The light is copied with the blocks: a change of either marks the chunk again, which discards the result.
        if (Lighting is not null)
        {
            work.Light ??= Lighting.CreateCopy();
            work.Input.HasLight = Lighting.TryCopy(grid, entry.Coordinate, work.Light);
        }
        else
        {
            work.Input.HasLight = false;
        }

        work.Input.Tints = null;
        if (Tints.Source is { } source)
        {
            work.Tints ??= source.CreateChunkTints();
            if (source.TryFreeze(grid, entry.Coordinate, work.Tints)) work.Input.Tints = work.Tints;
        }

        FreezeLayers(grid, entry.Coordinate, chunk, work);
        entry.Running = work;
        work.Handle = _context.Jobs.Schedule(new MeshJob(work), priority: JobPriority.Background);
        _running.Add(work);
    }

    private bool HasLayer(Chunk chunk)
    {
        foreach (LayerMesherRegistration layer in _layers)
        {
            if (layer.HasContent(chunk) && IsActive(layer)) return true;
        }

        return false;
    }

    private bool IsActive(LayerMesherRegistration layer) => _context.IsModuleActive(layer.Module.Module.Id);

    // Copies the layers that hold something in the chunk.
    private void FreezeLayers(Grid grid, ChunkCoordinate coordinate, Chunk chunk, MeshWork work)
    {
        for (int i = work.Layers.Count - 1; i >= 0; i--)
        {
            work.Layers[i].IsActive = false;

            // A mesher that was disposed is not kept by the works that are used again.
            if (!work.Layers[i].Registration.IsActive) work.Layers.RemoveAt(i);
        }

        foreach (LayerMesherRegistration registration in _layers)
        {
            if (!registration.HasContent(chunk) || !IsActive(registration)) continue;
            LayerWork? layer = null;
            foreach (LayerWork known in work.Layers)
            {
                if (ReferenceEquals(known.Registration, registration)) layer = known;
            }

            if (layer is null)
            {
                layer = new LayerWork(registration);
                work.Layers.Add(layer);
            }

            layer.IsActive = layer.Mesher.TryFreeze(grid, coordinate);
            if (!layer.IsActive) continue;
            for (int i = 0; i < layer.Channels.Length; i++) CopyChannel(grid, coordinate, registration.Channels[i], layer.Channels[i]);
        }
    }

    // The values of a channel in the cells of Copy.
    internal static void CopyChannel(Grid grid, ChunkCoordinate coordinate, DenseChannelDefinition channel, uint[] values)
    {
        for (int cy = -1; cy <= 1; cy++)
        {
            for (int cz = -1; cz <= 1; cz++)
            {
                for (int cx = -1; cx <= 1; cx++)
                {
                    Range(cx, out int x0, out int x1);
                    Range(cy, out int y0, out int y1);
                    Range(cz, out int z0, out int z1);
                    if (grid.Storage.TryGetChunk(new ChunkCoordinate(coordinate.X + cx, coordinate.Y + cy, coordinate.Z + cz), out Chunk? source))
                    {
                        source!.CopyChannel(
                            channel,
                            new LocalBlockCoordinate(x0 & 31, y0 & 31, z0 & 31),
                            new LocalBlockCoordinate((x1 - 1) & 31, (y1 - 1) & 31, (z1 - 1) & 31),
                            values.AsSpan(MeshInput.Index(x0, y0, z0)),
                            MeshInput.Size,
                            MeshInput.Size * MeshInput.Size);
                        continue;
                    }

                    for (int y = y0; y < y1; y++)
                    {
                        for (int z = z0; z < z1; z++) values.AsSpan(MeshInput.Index(x0, y, z), x1 - x0).Fill(channel.DefaultValue);
                    }
                }
            }
        }
    }

    private void Recycle(MeshWork work)
    {
        work.Entry = null;
        work.Input.Instances.Clear();
        _pool.Push(work);
    }

    // The frozen copy: the cells of the chunk and a border of one cell from its 26 neighbors.
    private void Copy(Grid grid, ChunkCoordinate coordinate, Chunk chunk, MeshInput input)
    {
        uint[] states = input.States;
        uint absent = grid.Residency == GridResidency.Kept ? 0 : MeshInput.NotLoaded;
        BlockVisuals visuals = _visuals!;
        input.Instances.Clear();
        for (int cy = -1; cy <= 1; cy++)
        {
            for (int cz = -1; cz <= 1; cz++)
            {
                for (int cx = -1; cx <= 1; cx++)
                {
                    Chunk? source = chunk;
                    if ((cx | cy | cz) != 0 && !grid.Storage.TryGetChunk(new ChunkCoordinate(coordinate.X + cx, coordinate.Y + cy, coordinate.Z + cz), out source))
                    {
                        source = null;
                    }

                    Range(cx, out int x0, out int x1);
                    Range(cy, out int y0, out int y1);
                    Range(cz, out int z0, out int z1);
                    bool instances = source is not null && visuals.HasInstanceStates && HasInstanceState(source.Palette, visuals);
                    for (int y = y0; y < y1; y++)
                    {
                        for (int z = z0; z < z1; z++)
                        {
                            int row = MeshInput.Index(x0, y, z);
                            if (source is null)
                            {
                                states.AsSpan(row, x1 - x0).Fill(absent);
                                continue;
                            }

                            Palette palette = source.Palette;
                            int local = VoxelCoordinates.ToIndex(new LocalBlockCoordinate(x0 & 31, y & 31, z & 31));
                            if (palette.IsUniform)
                            {
                                states.AsSpan(row, x1 - x0).Fill(palette.GetEntry(0));
                            }
                            else
                            {
                                for (int x = 0; x < x1 - x0; x++)
                                {
                                    states[row + x] = palette.Get(local + x);
                                }
                            }

                            if (instances)
                            {
                                for (int x = 0; x < x1 - x0; x++)
                                {
                                    CopyInstance(input, source, row + x, local + x, (cx | cy | cz) == 0);
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    private void CopyInstance(MeshInput input, Chunk source, int cell, int local, bool own)
    {
        uint state = input.States[cell];
        BlockVisuals visuals = _visuals!;
        if ((visuals.Occludes(state) & BlockVisuals.InstanceBit) == 0)
        {
            return;
        }

        byte occludes = 0;
        if (_blocks.GetOpacity(state) == Nobara.Blocks.BlockOpacity.Opaque)
        {
            FaceMask mask = _shapes.Get(state, source.GetBlockDataView(local)).Opacity;
            for (int direction = 0; direction < 6; direction++)
            {
                if (mask[BlockVisuals.FaceOf(direction)])
                {
                    occludes |= (byte)(1 << direction);
                }
            }
        }

        input.Instances.Add(new InstanceCell(cell, occludes, own ? source.CopyBlockData(local) : BlockDataView.Empty));
    }

    private static bool HasInstanceState(Palette palette, BlockVisuals visuals)
    {
        for (int i = 0; i < palette.Count; i++)
        {
            if ((visuals.Occludes(palette.GetEntry(i)) & BlockVisuals.InstanceBit) != 0)
            {
                return true;
            }
        }

        return false;
    }

    // The cells of a neighbor that the copy holds along an axis: the last layer, the chunk, or the first layer.
    private static void Range(int offset, out int from, out int to)
    {
        (from, to) = offset switch
        {
            < 0 => (-1, 0),
            > 0 => (32, 33),
            _ => (0, 32),
        };
    }

    private void OnSessionStarting(WorldSession session)
    {
        _task = session.Loading.Add("meshed chunks of the simulation area");
        _voxelTask = null;
        foreach (LoadingTask task in session.Loading.Tasks)
        {
            if (task.Module == "nobara.voxel" && task.Name == "chunks of the simulation area")
            {
                _voxelTask = task;
            }
        }
    }

    // The session waits until every chunk of the simulation area is loaded and meshed.
    private void TrackLoading()
    {
        if (_task is not { State: LoadingTaskState.Running })
        {
            return;
        }

        if (_voxelTask is { State: not LoadingTaskState.Completed })
        {
            return;
        }

        int active = 0;
        int meshed = 0;
        foreach (GridEntry grid in _grids.Values)
        {
            foreach (ChunkEntry entry in grid.Chunks.Values)
            {
                if (_loading.GetStatus(grid.Grid, entry.Coordinate).Level == TicketLevel.Active)
                {
                    active++;
                    meshed += entry.IsMeshed ? 1 : 0;
                }
            }
        }

        if (meshed == active)
        {
            _task.Complete();
        }
        else
        {
            _task.Report((double)meshed / active);
        }
    }

    private void OnSessionEnded(WorldSession session)
    {
        foreach (MeshWork work in _running)
        {
            work.Handle.Complete();
            if (work.Entry is { } entry)
            {
                entry.Running = null;
            }

            Recycle(work);
        }

        _running.Clear();
        foreach (GridEntry grid in _grids.Values)
        {
            if (grid.Group.IsValid)
            {
                _destroyGroups.Add(grid.Group);
            }

            foreach (ChunkEntry entry in grid.Chunks.Values)
            {
                entry.Removed = true;
            }
        }

        _grids.Clear();
        _dirty.Clear();
        _chunkCount = 0;
        _sectionCount = 0;
        _task = null;
        _voxelTask = null;
    }

    /// <summary>The order of the remeshes: chunks changed by an action first, then the nearest the camera.</summary>
    internal sealed class DistanceOrder : IComparer<ChunkEntry>
    {
        public int Compare(ChunkEntry? x, ChunkEntry? y) =>
            x!.Urgent != y!.Urgent ? (x.Urgent ? -1 : 1) : x.Distance.CompareTo(y.Distance);
    }

    private sealed class MesherRegistration(ChunkRemesher owner, string shapeId, IBlockMesher mesher) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed || owner._started)
            {
                return;
            }

            _disposed = true;
            if (owner._meshers.TryGetValue(shapeId, out IBlockMesher? registered) && ReferenceEquals(registered, mesher))
            {
                owner._meshers.Remove(shapeId);
            }
        }
    }
}
