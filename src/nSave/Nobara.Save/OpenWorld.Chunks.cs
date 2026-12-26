// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Save.Records;
using Nobara.Voxel;

namespace Nobara.Save;

/// <content>
/// The chunks that enter and leave memory. Both happen during a tick, where
/// entities cannot be created or destroyed: what concerns them waits for the
/// next frame start, in <see cref="Settle"/>.
/// </content>
internal sealed partial class OpenWorld
{
    private readonly List<LoadedChunk> _arrivals = [];
    private readonly List<LoadedChunk> _generated = [];
    private readonly List<Departure> _departures = [];
    private readonly HashSet<(DimensionId Dimension, ChunkCoordinate Chunk)> _leaving = [];
    private readonly List<(ModuleContext Module, Exception Exception)> _faults = [];
    private readonly List<(EntityId Child, EntityId Parent, ParentRecord Place)> _reunited = [];
    private bool _keepsChunksWaiting;

    /// <summary>Gets or sets what asks nVoxel again for the chunks that <see cref="Offer"/> kept for later.</summary>
    public Action? WakeProvider { get; set; }

    /// <summary>Tells whether a chunk can be read now: not while its entities are still to leave memory.</summary>
    public ChunkOffer Offer(in ChunkRequest request)
    {
        if (_leaving.Count == 0 || !_leaving.Contains((request.Dimension, request.Chunk))) return ChunkOffer.Accepted;
        _keepsChunksWaiting = true;
        return ChunkOffer.Later;
    }

    /// <summary>Reads a chunk of a terrain from the cache, then from the committed data, in a job. A chunk that the save does not hold is left to the next provider.</summary>
    [AllocatingWork("Runs in a background job, once per chunk loaded; records are protobuf messages.")]
    public void Read(in ChunkRequest request, ChunkContent content)
    {
        if (!Cache.TryEnterRead())
        {
            // The session ended while the chunk was asked for: nobody sees it.
            content.Decline();
            return;
        }

        try
        {
            ChunkRecord? record = Cache.Read(SaveKeys.TerrainChunk(request.Dimension, request.Chunk), ChunkRecord.Parser, static r => r.FormatVersion);
            if (record is null || record.Voxel.IsEmpty)
            {
                if (DimensionOf(request.Dimension) is { LacksGenerator: true } dimension)
                {
                    content.Refuse($"world '{Info.Name}' does not hold it, and no module runs the generator of the {dimension.Id}, '{dimension.Record.Generator}'");
                    return;
                }

                content.Decline();
            }
            else if (!_services.Tools.Chunks.Value!.TryRead(record, content, out string? error))
            {
                content.Refuse($"world '{Info.Name}' holds it, and it cannot be read: {error}");
                return;
            }

            Unknown.Count(content);
            var loaded = new LoadedChunk(this, request.Dimension, request.Chunk, record);
            if (!content.IsDeclined) loaded.ReadSections(content);
            loaded.Column = ReadHeights(request, content);

            // Declined, the chunk is the one of the next provider, or of nobody: then it is not saved.
            bool isMissing = content.IsDeclined;
            content.Applied = () => loaded.Apply(isGenerated: isMissing && content.IsProduced);
        }
        catch (StorageException exception)
        {
            content.Refuse($"world '{Info.Name}' holds it, and it cannot be read: {exception.Message}");
        }
        finally
        {
            Cache.ExitRead();
        }
    }

    /// <summary>Tells which chunks of a terrain <see cref="Read"/> would find, on any thread.</summary>
    public void FindSaved(DimensionId dimension, ReadOnlySpan<ChunkCoordinate> chunks, Span<bool> saved)
    {
        // The session ended meanwhile: nothing is saved any longer.
        if (!Cache.TryEnterRead()) return;
        try
        {
            for (int i = 0; i < chunks.Length; i++)
            {
                try
                {
                    // A record may hold entities only.
                    saved[i] = Cache.Read(SaveKeys.TerrainChunk(dimension, chunks[i]), ChunkRecord.Parser, static r => r.FormatVersion) is { Voxel.IsEmpty: false };
                }
                catch (StorageException)
                {
                    // No generator replaces a chunk that cannot be read.
                    saved[i] = true;
                }
            }
        }
        finally
        {
            Cache.ExitRead();
        }
    }

    /// <summary>Copies a chunk of a terrain that leaves memory, when its blocks changed since the save holds them.</summary>
    public void OnUnloading(Grid terrain, ChunkCoordinate coordinate, TrackedChunk tracked, bool changed)
    {
        ChunkRecord? blocks = null;
        ColumnItem? column = null;
        if (changed)
        {
            using (_unloading.Enter()) blocks = _services.Tools.WriteChunk(terrain, tracked.Chunk!, _faults);
            if (tracked.IsFromSave)
            {
                var items = new List<CapturedItem>(1);
                AddColumn(terrain.Dimension, terrain, coordinate, items);
                column = items.Count > 0 ? (ColumnItem)items[0] : null;
            }
        }

        // The chunk is returned to its pool: only what the save knows of it stays.
        tracked.Chunk = null;
        _departures.Add(new Departure(terrain, coordinate, tracked, blocks, column));
        _leaving.Add((terrain.Dimension, coordinate));
    }

    /// <summary>
    /// Creates the entities of the chunks that entered memory, writes in the
    /// cache those that a generator just made, and the changed chunks that
    /// left memory, with their entities, which leave it too. Call it on the
    /// loop thread, between two ticks.
    /// </summary>
    public void Settle()
    {
        // A chunk that leaves is not offered again before this method ran: arrivals come first.
        if (_arrivals.Count > 0)
        {
            foreach (LoadedChunk arrival in _arrivals) CreateEntities(arrival);
            _arrivals.Clear();
        }

        WriteGenerated();
        if (_departures.Count > 0)
        {
            List<SavedPlayer> players = GetPlayers();
            foreach (DimensionCapture dimension in _dimensions)
            {
                List<Departure> departures = _departures.FindAll(departure => departure.Terrain.Dimension == dimension.Id);
                if (departures.Count > 0 && _services.Worlds.TryGet(dimension.Id, out EntityWorld? world)) Leave(dimension, world, players, departures);
            }

            _departures.Clear();
            _leaving.Clear();
            if (_keepsChunksWaiting) WakeProvider?.Invoke();
            _keepsChunksWaiting = false;
        }

        SettleGrids();
        AttachReunited();
        Unknown.WarnOfNew(_services.Context.Logger, Info.Name);
        Cache.Flush();
        if (Cache.Current.TakeError() is { } error)
        {
            _services.Context.Logger.Error($"What left memory, or was just generated, cannot be written in the cache of world '{Info.Name}': {error.Message} It stays in memory until the next save point.", error);
        }

        if (_faults.Count > 0)
        {
            // A module may stop the context: what it threw is told last.
            (ModuleContext Module, Exception Exception)[] faults = [.. _faults];
            _faults.Clear();
            foreach ((ModuleContext module, Exception exception) in faults) module.ReportFault(exception);
        }
    }

    // Writes the chunks that a generator made since the last call: a save point is not longer after many of them.
    private void WriteGenerated()
    {
        if (_generated.Count == 0) return;
        var items = new List<CapturedItem>(_generated.Count * 2);
        var columns = new HashSet<(DimensionId Dimension, int X, int Z)>();
        foreach (LoadedChunk made in _generated)
        {
            if (DimensionOf(made.Dimension) is not { } dimension || TerrainOf(dimension) is not { } terrain || !_services.Worlds.TryGet(dimension.Id, out EntityWorld? world)) continue;
            if (_services.Chunks.TakeNew(terrain, made.Chunk) is not { } tracked) continue;
            items.Add(new ChunkItem(
                new ChunkCapture
                {
                    Dimension = dimension.Id,
                    Coordinate = made.Chunk,
                    World = world,
                    Terrain = terrain,
                    Chunk = tracked.Chunk,
                    Tracked = tracked,
                    BlocksOnly = true,
                },
                Ids));

            // The chunks of a column bring the same heights: most of the time, the first one wrote them.
            if (columns.Add((dimension.Id, made.Chunk.X, made.Chunk.Z))
                && CopyColumn(dimension.Id, terrain, made.Chunk) is { } column
                && (made.Column is null || !column.IsIn(made.Column)))
            {
                items.Add(column);
            }
        }

        _generated.Clear();
        CopyToCache(items, null);
    }

    // Copies items while the simulation waits, then writes them in the cache in the background.
    private void CopyToCache(List<CapturedItem> items, Action<ChunkItem>? onFailed)
    {
        CopyAll(items, _faults);
        foreach (CapturedItem item in items)
        {
            if (item.Error is { } error)
            {
                _services.Context.Logger.Error($"The record '{item.Key}' of world '{Info.Name}' cannot be captured: {error.Message}", error);
                Retry(item);
                if (item is ChunkItem chunk) onFailed?.Invoke(chunk);
                continue;
            }

            Cache.Add(item, writeNow: true);
        }
    }

    private void Leave(DimensionCapture dimension, EntityWorld world, List<SavedPlayer> players, List<Departure> departures)
    {
        ScanEntities(dimension, world, players, dimension.Again);
        Dictionary<ChunkCoordinate, EntityId[]> entities = EntitiesOf(dimension, [.. departures.Select(departure => departure.Chunk)]);
        var items = new List<CapturedItem>();
        foreach (Departure departure in departures)
        {
            bool changed = dimension.Again.Remove(departure.Chunk);
            if (departure.Column is { } column) items.Add(column);
            if (!changed && departure.Blocks is null) continue;
            items.Add(new ChunkItem(
                new ChunkCapture
                {
                    Dimension = dimension.Id,
                    Coordinate = departure.Chunk,
                    World = world,
                    Terrain = departure.Terrain,
                    Blocks = departure.Blocks,
                    Tracked = departure.Tracked,
                    Entities = entities.GetValueOrDefault(departure.Chunk, []),
                    Left = dimension.TakeLeft(departure.Chunk),
                },
                Ids));
        }

        // The entities of a chunk that cannot be captured stay alive, and the next point captures them again.
        CopyToCache(items, chunk => entities.Remove(chunk.Coordinate));
        RemoveEntities(dimension, world, entities.Values.SelectMany(static e => e).ToHashSet());
    }

    // An entity leaves memory with its chunk; those attached to it that stay, such as a passenger in the next chunk, are detached first.
    private void RemoveEntities(DimensionCapture dimension, EntityWorld world, HashSet<EntityId> leaving)
    {
        if (leaving.Count == 0) return;
        PersistentIds.WorldIds ids = Ids.For(world);
        DetachKept(world, leaving);

        // All of them first: an entity may be destroyed with its parent.
        foreach (EntityId entity in leaving)
        {
            if (world.IsAlive(entity)) world.AnnounceUnloading(entity);
        }

        foreach (EntityId entity in leaving)
        {
            ids.Forget(entity, isDestroyed: !world.IsAlive(entity));
            dimension.Entities.Remove(entity);
            if (world.IsAlive(entity)) world.Destroy(entity);
        }
    }

    // Detaches the entities that stay from those that leave; they are attached again when their parent is back.
    private void DetachKept(EntityWorld world, HashSet<EntityId> leaving)
    {
        PersistentIds.WorldIds ids = Ids.For(world);
        var kept = new List<EntityId>();
        foreach (EntityId entity in leaving) FindKept(entity);
        foreach (EntityId entity in kept)
        {
            ParentRecord? parent = _services.Tools.Entities.ParentOf(world, entity, Ids);
            world.ClearParent(entity);
            if (parent is not null) ids.WaitForParent(entity, parent);
        }

        void FindKept(EntityId parent)
        {
            foreach (EntityId child in world.GetChildren(parent))
            {
                // Entities with an identifier are those that the save knows, players included.
                if (leaving.Contains(child)) continue;
                if (ids.TryGetId(child, out _)) kept.Add(child);
                else FindKept(child);
            }
        }
    }

    // Attaches entities to their parent, once both are in memory.
    private void AttachReunited()
    {
        foreach (DimensionCapture dimension in _dimensions)
        {
            if (!_services.Worlds.TryGet(dimension.Id, out EntityWorld? world)) continue;
            Ids.For(world).TakeReunited(_reunited);
            foreach ((EntityId child, EntityId parent, ParentRecord place) in _reunited)
            {
                // What the game did since counts before what the save tells.
                if (!world.IsAlive(child) || !world.IsAlive(parent) || !world.GetParent(child).IsNull) continue;
                try
                {
                    _services.Tools.Entities.Attach(world, child, parent, place);
                }
                catch (ArgumentException exception)
                {
                    _services.Context.Logger.Warning($"An entity of {dimension.Id} of world '{Info.Name}' is not attached to the persistent entity {place.PersistentId}: {exception.Message}");
                }
            }

            _reunited.Clear();
        }
    }

    private void CreateEntities(LoadedChunk arrival)
    {
        if (!_services.Worlds.TryGet(arrival.Dimension, out EntityWorld? world)) return;
        DimensionCapture dimension = DimensionOf(arrival.Dimension)!;
        PersistentIds.WorldIds ids = Ids.For(world);

        // An entity that walked out of the chunk while it was not in memory is alive elsewhere, or died there: the record is older.
        // A point may have captured that since, while the record was read.
        HashSet<ulong>? left = dimension.Left.GetValueOrDefault(arrival.Chunk);
        var captured = Cache.FindItem(SaveKeys.TerrainChunk(arrival.Dimension, arrival.Chunk)) as ChunkItem;
        List<EntityRecord> records =
        [
            .. arrival.Entities.Where(e =>
                !ids.TryGetEntity(e.PersistentId, out _) && left?.Contains(e.PersistentId) != true && captured?.HasLost(e.PersistentId) != true),
        ];
        if (records.Count == 0) return;
        var created = new EntityId[records.Count];
        var problems = new List<string>();
        _services.Tools.Entities.Read(world, records, Ids, created, problems);
        foreach (string problem in problems) _services.Context.Logger.Warning($"In the {arrival.Chunk} of {arrival.Dimension} of world '{Info.Name}': {problem}");

        // What was just read is what the save holds: it did not change.
        uint ended = world.AdvanceChangeVersion();
        for (int i = 0; i < created.Length; i++)
        {
            EntityId entity = created[i];
            if (entity.IsNull) continue;
            EntityArchetype archetype = world.GetArchetypeOf(entity);
            if (!archetype.Has(_services.Worlds.WorldTransform)) continue;
            dimension.Entities[entity] = new TrackedEntity
            {
                PersistentId = records[i].PersistentId,
                Chunk = arrival.Chunk,
                Archetype = archetype,
                Pass = dimension.Pass,
                Since = ended,
            };
        }
    }

    private ColumnRecord? ReadHeights(in ChunkRequest request, ChunkContent content)
    {
        StorageKey key = SaveKeys.TerrainColumn(request.Dimension, request.Chunk.X, request.Chunk.Z);
        string reason;
        try
        {
            if (Cache.Read(key, ColumnRecord.Parser, static r => r.FormatVersion) is not { } column) return null;
            if (ChunkRecords.TryReadHeights(column, content)) return column;
            reason = "it does not hold the heights of a column";
        }
        catch (StorageException exception)
        {
            reason = exception.Message;
        }

        // Heights come from blocks: the ones of the chunks in memory are known without them.
        _services.Context.Logger.Warning($"The record '{key}' of world '{Info.Name}' is left out: {reason}");
        return null;
    }

    // The content of a chunk that the save was asked for is applied, whichever provider made it.
    private void OnRead(LoadedChunk loaded, TrackedChunk tracked)
    {
        if (DimensionOf(loaded.Dimension) is not { } dimension || TerrainOf(dimension) is not { } terrain) return;

        // The entities of a chunk read already are there, unlike those of a chunk that a batch made without reading it.
        _faults.AddRange(loaded.Faults);
        bool wasRead = _services.Chunks.Find(terrain, loaded.Chunk) is { IsFromSave: true };
        bool isNew = _services.Chunks.OnRead(terrain, loaded.Chunk, tracked);
        if (!wasRead && loaded.Entities.Count > 0) _arrivals.Add(loaded);
        if (tracked.IsNew) _generated.Add(loaded);
        if (!isNew) return;
        foreach ((ChunkContributor contributor, Action<Grid, ChunkCoordinate> load) in loaded.Loads)
        {
            try
            {
                load(terrain, loaded.Chunk);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                _faults.Add((contributor.Module, ChunkContributions.Fault(contributor, "load", loaded.Chunk, exception)));
            }
        }
    }

    /// <summary>A chunk read from the save, until it is in memory.</summary>
    private sealed class LoadedChunk(OpenWorld world, DimensionId dimension, ChunkCoordinate chunk, ChunkRecord? record)
    {
        private TrackedChunk _tracked = new() { IsFromSave = true };

        public DimensionId Dimension { get; } = dimension;

        public ChunkCoordinate Chunk { get; } = chunk;

        public IReadOnlyList<EntityRecord> Entities { get; } = record?.Entities ?? (IReadOnlyList<EntityRecord>)[];

        /// <summary>Gets or sets the record of its column, or <see langword="null"/> when the save has none that can be read.</summary>
        public ColumnRecord? Column { get; set; }

        /// <summary>Gets what gives the sections of the chunk to their modules.</summary>
        public List<(ChunkContributor Contributor, Action<Grid, ChunkCoordinate> Load)> Loads { get; } = [];

        /// <summary>Gets what modules threw as they read their section.</summary>
        public List<(ModuleContext Module, Exception Exception)> Faults { get; } = [];

        /// <summary>Reads what modules attached to the chunk, in its job.</summary>
        public void ReadSections(ChunkContent content)
        {
            if (record is not { Sections.Count: > 0 }) return;
            _tracked = new TrackedChunk { IsFromSave = true, Sections = world._services.Tools.Contributions.Read(record.Sections, Chunk, content, Loads, Faults) };
        }

        /// <summary>Takes its place in the world, on the loop thread, as its content is applied.</summary>
        /// <param name="isGenerated">Whether the save does not hold the blocks, and another provider made them.</param>
        public void Apply(bool isGenerated)
        {
            _tracked.IsNew = isGenerated;
            world.OnRead(this, _tracked);
        }
    }

    /// <summary>A chunk that left memory, and what changed in it.</summary>
    private readonly record struct Departure(Grid Terrain, ChunkCoordinate Chunk, TrackedChunk Tracked, ChunkRecord? Blocks, ColumnItem? Column);
}

/// <summary>
/// The save as a source of chunks: the first one that nVoxel asks, since what
/// the game changed counts before what a generator makes.
/// </summary>
internal sealed class SavedChunkProvider(WorldSaves saves) : IChunkContentProvider
{
    /// <summary>The priority of the save among the providers of a server; generators keep the default one, 0.</summary>
    public const int Priority = 1_000_000;

    public ChunkOffer Offer(in ChunkRequest request) => saves.OfferChunk(request);

    [HotPath]
    public void Produce(in ChunkRequest request, ChunkContent content) => saves.ReadChunk(request, content);
}
