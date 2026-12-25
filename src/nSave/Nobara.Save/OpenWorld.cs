// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Runtime.InteropServices;
using Google.Protobuf;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Save.Records;
using Nobara.Voxel;

namespace Nobara.Save;

/// <summary>The services of the context that a capture reads.</summary>
internal sealed record CaptureServices(
    ModuleContext Context,
    IEntityWorlds Worlds,
    IVoxelWorlds Voxels,
    IVoxelBatches Batches,
    IHeightMaps Heights,
    IGameTime Time,
    ChunkTracker Chunks,
    PersistentComponentRegistry Components,
    SaveParticipantRegistry Participants,
    SavedGrids Grids,
    IBlockTicks Ticks,
    ISavedPlayers? Players,
    ContextModules Modules,
    CaptureTools Tools);

/// <summary>
/// The world open in the context: its storage, its persistent identifiers,
/// and what the last capture saw of the game, so that the next one copies
/// only what changed. What left memory since waits in its cache for the next
/// point, with what a point that failed captured. It belongs to the loop
/// thread, except for what reads a chunk or a player.
/// </summary>
internal sealed partial class OpenWorld
{
    private readonly CaptureServices _services;
    private readonly WorldRecord _metadata;
    private readonly ulong _firstTick;
    private readonly ulong _firstGameTime;
    private readonly List<DimensionCapture> _dimensions = [];
    private readonly JobData[] _reads;
    private readonly LoopAccess _unloading;

    // The records last captured that are compared as a whole: metadata, players, and grids.
    private readonly Dictionary<StorageKey, ByteString> _captured = [];
    private readonly HashSet<(SaveParticipant Participant, SaveDomain Domain)> _sections = [];
    private bool _warnedOfUnplaced;

    public OpenWorld(CaptureServices services, WorldOpening opening)
    {
        _services = services;
        Storage = opening.Storage!;
        Cache = new SaveCache(services.Context, services.Tools, Storage);
        Unknown = new UnknownBlocks(services.Tools.Blocks, services.Tools.Originals);
        _metadata = opening.Metadata;
        Info = new SavedWorld(Storage.Name, WorldOpening.ToGuid(_metadata.Uuid));
        Ids = new PersistentIds(_metadata.NextPersistentId);
        _firstTick = services.Time.Tick;
        _firstGameTime = _metadata.GameTime;
        _captured.Add(SaveKeys.WorldMetadata, _metadata.ToByteString());
        foreach (DimensionId dimension in services.Voxels.Dimensions)
        {
            DimensionRecord record = opening.Dimensions.TryGetValue(dimension, out DimensionRecord? read) ? read : new DimensionRecord { FormatVersion = SaveFormat.Version };
            if (read is not null) _captured.Add(SaveKeys.DimensionMetadata(dimension), read.ToByteString());
            var capture = new DimensionCapture(dimension, record);
            _dimensions.Add(capture);
            if (opening.Grids.TryGetValue(dimension, out List<GridRecord>? grids)) AddIndex(capture, grids);
        }

        foreach (LoadedSection section in opening.Sections) _sections.Add((section.Participant, section.Domain));
        _reads = [services.Worlds.Structure, services.Voxels.ChunkAccess, .. services.Components.Components.Select(c => c.Info.Data), .. services.Participants.Contributors.SelectMany(c => c.Reads)];
        _unloading = services.Context.Jobs.DeclareLoopAccess("chunks that nSave copies as they unload", [services.Voxels.ChunkAccess, .. services.Participants.Contributors.SelectMany(c => c.Reads)], []);
    }

    /// <summary>Gets the world in the backend.</summary>
    public IStorageWorld Storage { get; }

    /// <summary>Gets what left memory since the last point.</summary>
    public SaveCache Cache { get; }

    /// <summary>Gets the blocks that the world holds and this context lacks.</summary>
    public UnknownBlocks Unknown { get; }

    /// <summary>Gets the name and the UUID of the world.</summary>
    public SavedWorld Info { get; }

    /// <summary>Gets the persistent identifiers of the world.</summary>
    public PersistentIds Ids { get; }

    /// <summary>Gets the ticks that the world has run since it was created.</summary>
    public ulong GameTime => _firstGameTime + (_services.Time.Tick - _firstTick);

    /// <summary>Gets the generator recorded for a dimension.</summary>
    public bool TryGetGenerator(DimensionId id, out SavedGenerator generator)
    {
        generator = DimensionOf(id) is { Record.Generator.Length: > 0 } dimension ? new SavedGenerator(dimension.Record.Generator, dimension.Record.Seed) : default;
        return generator.Id is not null;
    }

    /// <summary>Records the generator that makes a dimension in this session.</summary>
    /// <returns>Whether the dimension had none.</returns>
    public bool SetGenerator(DimensionId id, SavedGenerator generator)
    {
        DimensionCapture dimension = DimensionOf(id) ?? throw new ArgumentException($"nVoxel does not know the {id}.", nameof(id));
        bool isFirst = dimension.Record.Generator.Length == 0;
        (dimension.Record.Generator, dimension.Record.Seed) = (generator.Id, generator.Seed);
        dimension.HasGenerator = true;
        return isFirst;
    }

    /// <summary>Tells which dimensions were made by a generator that no module runs in this session.</summary>
    public void WarnOfAbsentGenerators()
    {
        foreach (DimensionCapture dimension in _dimensions)
        {
            if (dimension.LacksGenerator) _services.Context.Logger.Warning($"The {dimension.Id} of world '{Info.Name}' was made by '{dimension.Record.Generator}', which no module runs here: the chunks that the save holds load, and the others are refused until the generator is back.");
        }
    }

    /// <summary>
    /// Copies what changed since the last capture, while nothing else runs:
    /// the loop thread calls it between two ticks, shares the copy with the
    /// workers, and waits for them.
    /// </summary>
    /// <returns>The point, whose jobs are still to schedule. <see cref="SavePointWork.Error"/> tells when something could not be copied: the point then writes nothing.</returns>
    public SavePointWork Capture()
    {
        long started = Stopwatch.GetTimestamp();
        Settle();
        var items = new List<CapturedItem>();
        List<SavedPlayer> players = GetPlayers();
        var faults = new List<(ModuleContext Module, Exception Exception)>();

        // Grids first, like players, so that the entities that name them find their identifier.
        foreach (DimensionCapture dimension in _dimensions)
        {
            if (_services.Worlds.TryGet(dimension.Id, out EntityWorld? world)) AddGrids(dimension, world, items, faults);
        }

        foreach (DimensionCapture dimension in _dimensions) AddDimension(dimension, players, items);
        foreach (SavedPlayer player in players)
        {
            items.Add(new PlayerItem(player, WorldOf(player), Ids, _unused.GetValueOrDefault(player.Id)));
        }

        CopyAll(items, faults);
        TakeGrids(items);
        items.RemoveAll(item => item is PlayerItem { Record: { } record } && !TakeIfChanged(item.Key, record));
        AddSections(players, items, faults);
        AddMetadata(items);

        Exception? error = null;
        foreach (CapturedItem item in items)
        {
            if (item.Error is null)
            {
                Cache.Add(item, writeNow: false);
                continue;
            }

            error ??= new InvalidOperationException($"The record '{item.Key}' cannot be captured: {item.Error.Message}", item.Error);
            Retry(item);
        }

        // A point that misses something writes nothing: what it copied waits in the cache.
        CacheLayer? layer = error is null ? Cache.Seal() : null;
        return new SavePointWork(layer, layer is null ? items : [.. layer.Items.Values], _services.Time.Tick, started)
        {
            Faults = faults,
            Error = error,
            FreezeDuration = Stopwatch.GetElapsedTime(started),
        };
    }

    /// <summary>Takes the end of a point: what it did not write waits for the next one.</summary>
    /// <param name="work">The point, whose jobs are done.</param>
    public void Finish(SavePointWork work)
    {
        if (work.Error is not null) Cache.TakeBack();
        foreach (CapturedItem item in work.Items)
        {
            if (item is SectionItem { Fault: { } fault } section)
            {
                // The save keeps the previous section, and the next point asks the participant again.
                work.Faults.Add((section.Participant.Module, new InvalidOperationException($"The save participant '{section.Participant}' failed to serialize the {section.Domain}.", fault)));
                section.Participant.MarkChanged(section.Domain);
            }
            else if (item.IsLost)
            {
                _services.Context.Logger.Error($"The record '{item.Key}' of world '{Info.Name}' is lost: its batch failed, and cannot be read ({item.Error?.Message}). The save keeps the one of the last point.", item.Error);

                // What is still in memory is written again by the next point.
                if (item is GridChunkItem gridChunk) gridChunk.Forget();
                (item as ChunkItem)?.Forget();
            }
            else if (item.Postponed != StorageFailure.None)
            {
                _services.Context.Logger.Error($"The record '{item.Key}' of world '{Info.Name}' cannot be read ({item.Postponed}): the save point leaves it as it is, and keeps the changes in memory.");
            }
            else if (item is ChunkItem { IsInConflict: true } chunk)
            {
                _services.Context.Logger.Error($"The {chunk.Coordinate} of {chunk.Dimension} was written without being loaded, and world '{Info.Name}' holds other blocks for it: the save keeps its own. Hold a ticket on a chunk before writing in it.");
            }
        }

        Cache.Release(item => !item.IsLost && (work.Error is not null || item.Postponed != StorageFailure.None));
    }

    // Copies items in parallel, while nothing else runs.
    private void CopyAll(List<CapturedItem> items, List<(ModuleContext Module, Exception Exception)> faults)
    {
        if (items.Count == 0) return;

        // A batch of a few chunks is worth handing over.
        _services.Context.Jobs.ScheduleFor(new CaptureJob(items, _services.Tools), items.Count, batchSize: 4, new JobAccess(_reads, [])).Complete();
        foreach (CapturedItem item in items)
        {
            item.RequireCaptured();
            if (item is not EntityItem entities) continue;
            foreach ((PersistentComponent component, Exception exception) in entities.Faults) faults.Add((component.Module, exception));
            if (item is ChunkItem chunk) faults.AddRange(chunk.ContributorFaults);
        }
    }

    // Makes the next point capture again an item that could not be captured.
    private void Retry(CapturedItem item)
    {
        if (item is GridChunkItem gridChunk)
        {
            gridChunk.Forget();
            return;
        }

        if (item is not ChunkItem chunk)
        {
            _captured.Remove(item.Key);
            return;
        }

        DimensionCapture dimension = DimensionOf(chunk.Dimension)!;
        dimension.Again.Add(chunk.Coordinate);
        if (chunk.Left is not { } left) return;
        if (dimension.Left.TryGetValue(chunk.Coordinate, out HashSet<ulong>? since)) since.UnionWith(left);
        else dimension.Left.Add(chunk.Coordinate, left);
    }

    private DimensionCapture? DimensionOf(DimensionId id)
    {
        foreach (DimensionCapture dimension in _dimensions)
        {
            if (dimension.Id == id) return dimension;
        }

        return null;
    }

    // The terrain of a dimension, looked up once among the grids of the session.
    private Grid? TerrainOf(DimensionCapture dimension)
    {
        if (dimension.Terrain is null or { IsDestroyed: true }) dimension.Terrain = _services.Voxels.TryGetTerrain(dimension.Id, out Grid? terrain) ? terrain : null;
        return dimension.Terrain;
    }

    // The world of the entity of a player, or null when they have none that lives.
    private EntityWorld? WorldOf(in SavedPlayer player) =>
        !player.Entity.IsNull && _services.Worlds.TryGet(player.Dimension, out EntityWorld? world) && world.IsAlive(player.Entity) ? world : null;

    private List<SavedPlayer> GetPlayers()
    {
        var players = new List<SavedPlayer>();
        _services.Players?.Get(players);
        players.RemoveAll(player => _refused.Contains(player.Id));
        foreach (SavedPlayer player in players)
        {
            // Players first, so that the entities that name them find their identifier.
            if (WorldOf(player) is { } world) Ids.For(world).GetOrAssign(player.Entity);
        }

        return players;
    }

    private void AddDimension(DimensionCapture dimension, List<SavedPlayer> players, List<CapturedItem> items)
    {
        if (TerrainOf(dimension) is not { } terrain || !_services.Worlds.TryGet(dimension.Id, out EntityWorld? world)) return;
        HashSet<ChunkCoordinate> changed = dimension.Again;
        dimension.Again = [];
        _services.Chunks.TakeChanged(terrain, changed);
        HashSet<(int X, int Z)> columns = [.. changed.Select(chunk => (chunk.X, chunk.Z))];
        ScanEntities(dimension, world, players, changed);
        if (changed.Count == 0) return;
        Dictionary<ChunkCoordinate, EntityId[]> entities = EntitiesOf(dimension, changed);
        foreach (ChunkCoordinate coordinate in changed)
        {
            TrackedChunk? tracked = _services.Chunks.Find(terrain, coordinate);
            items.Add(new ChunkItem(
                new ChunkCapture
                {
                    Dimension = dimension.Id,
                    Coordinate = coordinate,
                    World = world,
                    Terrain = terrain,
                    Chunk = tracked?.Chunk,
                    Tracked = tracked,
                    Entities = entities.GetValueOrDefault(coordinate, []),
                    Left = dimension.TakeLeft(coordinate),
                },
                Ids));
            if (tracked is { IsFromSave: true } && columns.Remove((coordinate.X, coordinate.Z))) AddColumn(dimension.Id, terrain, coordinate, items);
        }
    }

    // The heights of a column whose blocks changed. The chunks of a column are saved at different times, so the heights are not theirs.
    private void AddColumn(DimensionId dimension, Grid terrain, ChunkCoordinate chunk, List<CapturedItem> items)
    {
        if (CopyColumn(dimension, terrain, chunk) is { } column) items.Add(column);
    }

    private ColumnItem? CopyColumn(DimensionId dimension, Grid terrain, ChunkCoordinate chunk)
    {
        int[] heights = new int[ChunkRecords.ColumnHeightCount];
        if (!_services.Heights.CopyColumn(terrain, chunk.X, chunk.Z, heights)) return null;
        int[] generated = new int[ChunkRecords.ColumnHeightCount];
        if (!_services.Heights.CopyGeneratedColumn(terrain, chunk.X, chunk.Z, generated)) generated = [];
        return new ColumnItem(dimension, chunk.X, chunk.Z, heights, generated);
    }

    // The persistent entities in some chunks, in the order of their identifiers: a chunk record holds every one, changed or not.
    private static Dictionary<ChunkCoordinate, EntityId[]> EntitiesOf(DimensionCapture dimension, HashSet<ChunkCoordinate> chunks)
    {
        var entities = new Dictionary<ChunkCoordinate, List<(ulong Id, EntityId Entity)>>();
        foreach ((EntityId entity, TrackedEntity tracked) in dimension.Entities)
        {
            if (!chunks.Contains(tracked.Chunk)) continue;
            ref List<(ulong, EntityId)>? list = ref CollectionsMarshal.GetValueRefOrAddDefault(entities, tracked.Chunk, out _);
            (list ??= []).Add((tracked.PersistentId, entity));
        }

        return entities.ToDictionary(e => e.Key, e => e.Value.OrderBy(static e => e.Id).Select(static e => e.Entity).ToArray());
    }

    // Finds the persistent entities that appeared, changed, moved to another chunk, or left, and the chunks to write for them.
    private void ScanEntities(DimensionCapture dimension, EntityWorld world, List<SavedPlayer> players, HashSet<ChunkCoordinate> changed)
    {
        PersistentIds.WorldIds ids = Ids.For(world);
        dimension.Query ??= world.Query(new QueryDescription { None = [_services.Voxels.GridComponent] });
        uint ended = world.AdvanceChangeVersion();
        int pass = ++dimension.Pass;
        HashSet<EntityId> ofPlayers = [.. players.Where(p => p.Dimension == dimension.Id && !p.Entity.IsNull).Select(p => p.Entity)];
        ComponentType<WorldTransform> transform = _services.Worlds.WorldTransform;
        foreach (ChunkView view in dimension.Query)
        {
            ArchetypeInfo archetype = dimension.InfoOf(view.Archetype, _services.Components.Components);
            bool placed = view.Archetype.Has(transform);
            ReadOnlySpan<EntityId> entities = view.Entities;
            ReadOnlySpan<WorldTransform> transforms = placed ? view.Read(transform) : default;
            for (int i = 0; i < entities.Length; i++)
            {
                EntityId entity = entities[i];
                if ((!archetype.IsPersistent && !ids.HasOrphans(entity)) || ofPlayers.Contains(entity)) continue;
                if (!placed)
                {
                    WarnOfUnplaced(world, entity);
                    continue;
                }

                WorldPosition position = transforms[i].Position;
                var chunk = new ChunkCoordinate(position.ChunkX, position.ChunkY, position.ChunkZ);
                ref TrackedEntity tracked = ref CollectionsMarshal.GetValueRefOrAddDefault(dimension.Entities, entity, out bool known);
                if (!known)
                {
                    tracked.PersistentId = ids.GetOrAssign(entity);
                    changed.Add(chunk);
                }
                else if (tracked.Chunk != chunk)
                {
                    dimension.Leave(tracked);
                    changed.Add(tracked.Chunk);
                    changed.Add(chunk);
                }
                else if (!ReferenceEquals(tracked.Archetype, view.Archetype) || archetype.HasChanged(view, i, tracked.Since))
                {
                    // Another archetype: a component was added or removed, which change versions do not tell.
                    changed.Add(chunk);
                }

                tracked.Chunk = chunk;
                tracked.Archetype = view.Archetype;
                tracked.Pass = pass;
                tracked.Since = ended;
            }
        }

        List<EntityId>? gone = null;
        foreach ((EntityId entity, TrackedEntity tracked) in dimension.Entities)
        {
            if (tracked.Pass != pass) (gone ??= []).Add(entity);
        }

        if (gone is null) return;
        foreach (EntityId entity in gone)
        {
            dimension.Entities.Remove(entity, out TrackedEntity tracked);
            dimension.Leave(tracked);
            changed.Add(tracked.Chunk);
            if (!world.IsAlive(entity)) ids.Forget(entity, isDestroyed: true);
        }
    }

    private void WarnOfUnplaced(EntityWorld world, EntityId entity)
    {
        if (_warnedOfUnplaced) return;
        _warnedOfUnplaced = true;
        _services.Context.Logger.Warning($"The {entity} of the {world} is persistent and has no world transform: an entity is saved with the chunk it is in, so it is not saved. Give it a transform, or keep its data in a save participant.");
    }

    private void AddSections(List<SavedPlayer> players, List<CapturedItem> items, List<(ModuleContext Module, Exception Exception)> faults, SaveDomainKind? only = null)
    {
        foreach (SaveParticipant participant in _services.Participants.Participants)
        {
            if (!_services.Context.IsModuleActive(participant.ModuleId) || (only is { } kind && participant.Kind != kind)) continue;
            switch (participant.Kind)
            {
                case SaveDomainKind.World:
                    AddSection(participant, SaveDomain.World, items, faults);
                    break;
                case SaveDomainKind.Dimension:
                    foreach (DimensionCapture dimension in _dimensions) AddSection(participant, SaveDomain.Of(dimension.Id), items, faults);
                    break;
                default:
                    foreach (SavedPlayer player in players) AddSection(participant, SaveDomain.Of(player.Id), items, faults);
                    break;
            }
        }
    }

    private void AddSection(SaveParticipant participant, SaveDomain domain, List<CapturedItem> items, List<(ModuleContext Module, Exception Exception)> faults)
    {
        // A domain without a section yet is captured whether it changed or not.
        bool isNew = _sections.Add((participant, domain));
        if (!participant.TakeChanged(domain) && !isNew) return;
        try
        {
            items.Add(new SectionItem(participant, domain, participant.Capture(domain)));
        }
        catch (Exception exception) when (exception is not (OutOfMemoryException or EngineStopException))
        {
            // The save keeps the previous section, and the next point asks the participant again.
            participant.MarkChanged(domain);
            faults.Add((participant.Module, new InvalidOperationException($"The save participant '{participant}' failed to capture the {domain}.", exception)));
        }
    }

    // Last, once every entity captured has its persistent identifier.
    private void AddMetadata(List<CapturedItem> items)
    {
        _metadata.NextPersistentId = Ids.Next;
        _metadata.GameTime = GameTime;
        _services.Modules.CopyTo(_metadata);
        AddIfChanged(SaveKeys.WorldMetadata, _metadata);
        foreach (DimensionCapture dimension in _dimensions)
        {
            dimension.Record.Time = _services.Time.GetClock(dimension.Id);
            AddIfChanged(SaveKeys.DimensionMetadata(dimension.Id), dimension.Record);
        }

        void AddIfChanged<T>(StorageKey key, T record)
            where T : IDeepCloneable<T>, IMessage
        {
            if (TakeIfChanged(key, record)) items.Add(new RecordItem(key, record.Clone()));
        }
    }

    private bool TakeIfChanged(StorageKey key, IMessage record)
    {
        ByteString bytes = record.ToByteString();
        if (_captured.TryGetValue(key, out ByteString? last) && last.Equals(bytes)) return false;
        _captured[key] = bytes;
        return true;
    }

    /// <summary>What the last capture saw of a dimension.</summary>
    private sealed class DimensionCapture(DimensionId id, DimensionRecord record)
    {
        public DimensionId Id { get; } = id;

        public DimensionRecord Record { get; } = record;

        /// <summary>Gets or sets whether a module makes the terrain in this session with the generator recorded.</summary>
        public bool HasGenerator { get; set; }

        /// <summary>Gets whether the generator recorded is gone. Known before the first chunk is read, and unchanged since.</summary>
        public bool LacksGenerator => !HasGenerator && Record.Generator.Length > 0;

        /// <summary>Gets or sets the terrain of the dimension, once looked up.</summary>
        public Grid? Terrain { get; set; }

        /// <summary>Gets or sets the entities of the dimension, grids excepted; its entity world lives as long as the session.</summary>
        public EntityQuery? Query { get; set; }

        /// <summary>Gets the grids of the index, in memory or not, by persistent identifier.</summary>
        public Dictionary<ulong, SavedGrid> Grids { get; } = [];

        /// <summary>Gets the saved grids that are in memory.</summary>
        public Dictionary<Grid, SavedGrid> Live { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>Gets the grids whose module was told that they leave memory, until they do.</summary>
        public List<SavedGrid> Leaving { get; } = [];

        /// <summary>Gets the chunks of the terrain loaded since the last look at the grids out of memory.</summary>
        public HashSet<ChunkCoordinate> Reached { get; } = [];

        /// <summary>Gets the chunks of the terrain unloaded since the last look at the grids in memory.</summary>
        public HashSet<ChunkCoordinate> LeftTerrain { get; } = [];

        /// <summary>Gets or sets the number of the last capture of the grids, which those it saw carry.</summary>
        public int GridPass { get; set; }

        /// <summary>Gets or sets the number of the last scan, which the entities it saw carry.</summary>
        public int Pass { get; set; }

        public Dictionary<EntityArchetype, ArchetypeInfo> Archetypes { get; } = new(ReferenceEqualityComparer.Instance);

        public Dictionary<EntityId, TrackedEntity> Entities { get; } = [];

        /// <summary>Gets or sets the chunks to capture whether they seem to have changed or not: an earlier scan of the entities found that they did, or the last capture of them failed.</summary>
        public HashSet<ChunkCoordinate> Again { get; set; } = [];

        /// <summary>Gets the identifiers of the entities that left each chunk, or died in it, since it was last captured: the save still holds them there.</summary>
        public Dictionary<ChunkCoordinate, HashSet<ulong>> Left { get; } = [];

        /// <summary>Records that an entity is no longer in the chunk where it was.</summary>
        public void Leave(in TrackedEntity tracked)
        {
            ref HashSet<ulong>? left = ref CollectionsMarshal.GetValueRefOrAddDefault(Left, tracked.Chunk, out _);
            (left ??= []).Add(tracked.PersistentId);
        }

        /// <summary>Takes the entities that left a chunk, as it is captured.</summary>
        public HashSet<ulong>? TakeLeft(ChunkCoordinate chunk) => Left.Remove(chunk, out HashSet<ulong>? left) ? left : null;

        /// <summary>Gets what is persistent in an archetype.</summary>
        public ArchetypeInfo InfoOf(EntityArchetype archetype, IReadOnlyList<PersistentComponent> components)
        {
            if (!Archetypes.TryGetValue(archetype, out ArchetypeInfo? info))
            {
                info = new ArchetypeInfo(archetype, components);
                Archetypes.Add(archetype, info);
            }

            return info;
        }
    }

    /// <summary>Where the last capture saw a persistent entity.</summary>
    private struct TrackedEntity
    {
        public ulong PersistentId;
        public ChunkCoordinate Chunk;
        public EntityArchetype Archetype;
        public int Pass;

        /// <summary>The version of the entity world when the save last saw its components.</summary>
        public uint Since;
    }

    /// <summary>The persistent components of an archetype.</summary>
    private sealed class ArchetypeInfo
    {
        private readonly ComponentType[] _components;

        public ArchetypeInfo(EntityArchetype archetype, IReadOnlyList<PersistentComponent> components)
        {
            PersistentComponent[] held = components.Where(c => archetype.Has(c.Handle)).ToArray();
            _components = held.Select(c => c.Handle).ToArray();
            IsPersistent = held.Any(c => c.MakesEntityPersistent);
        }

        public bool IsPersistent { get; }

        public bool HasChanged(in ChunkView view, int index, uint since)
        {
            foreach (ComponentType component in _components)
            {
                if (view.HasChangedSince(component, index, since)) return true;
            }

            return false;
        }
    }
}
