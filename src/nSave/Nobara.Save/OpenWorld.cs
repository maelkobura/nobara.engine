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
    IHeightMaps Heights,
    IGameTime Time,
    ChunkTracker Chunks,
    PersistentComponentRegistry Components,
    SaveParticipantRegistry Participants,
    ISavedPlayers? Players,
    ContextModules Modules,
    CaptureTools Tools);

/// <summary>
/// The world open in the context: its storage, its persistent identifiers,
/// and what the last capture saw of the game, so that the next one copies
/// only what changed. What a point that failed captured waits here for the
/// next one. It belongs to the loop thread.
/// </summary>
internal sealed class OpenWorld
{
    private readonly CaptureServices _services;
    private readonly WorldRecord _metadata;
    private readonly ulong _firstTick;
    private readonly ulong _firstGameTime;
    private readonly List<DimensionCapture> _dimensions = [];
    private readonly JobData[] _reads;

    // The records last captured that are compared as a whole: metadata and players.
    private readonly Dictionary<StorageKey, ByteString> _captured = [];
    private readonly HashSet<(SaveParticipant Participant, SaveDomain Domain)> _sections = [];
    private Dictionary<StorageKey, CapturedItem> _waiting = [];
    private bool _warnedOfUnplaced;

    public OpenWorld(CaptureServices services, WorldOpening opening)
    {
        _services = services;
        Storage = opening.Storage!;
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
            _dimensions.Add(new DimensionCapture(dimension, record));
        }

        foreach (LoadedSection section in opening.Sections) _sections.Add((section.Participant, section.Domain));
        _reads = [services.Worlds.Structure, services.Voxels.ChunkAccess, .. services.Components.Components.Select(c => c.Info.Data)];
    }

    /// <summary>Gets the world in the backend.</summary>
    public IStorageWorld Storage { get; }

    /// <summary>Gets the name and the UUID of the world.</summary>
    public SavedWorld Info { get; }

    /// <summary>Gets the persistent identifiers of the world.</summary>
    public PersistentIds Ids { get; }

    /// <summary>Gets the ticks that the world has run since it was created.</summary>
    public ulong GameTime => _firstGameTime + (_services.Time.Tick - _firstTick);

    /// <summary>
    /// Copies what changed since the last capture, while nothing else runs:
    /// the loop thread calls it between two ticks, shares the copy with the
    /// workers, and waits for them.
    /// </summary>
    /// <returns>The point, whose jobs are still to schedule. <see cref="SavePointWork.Error"/> tells when something could not be copied: the point then writes nothing.</returns>
    public SavePointWork Capture()
    {
        long started = Stopwatch.GetTimestamp();
        var items = new List<CapturedItem>();
        List<SavedPlayer> players = GetPlayers();
        foreach (DimensionCapture dimension in _dimensions) AddDimension(dimension, players, items);
        foreach (SavedPlayer player in players)
        {
            items.Add(new PlayerItem(player, WorldOf(player), Ids));
        }

        // Parallel copies of chunks and entities; a batch of a few chunks is worth handing over.
        if (items.Count > 0)
        {
            _services.Context.Jobs.ScheduleFor(new CaptureJob(items, _services.Tools), items.Count, batchSize: 4, new JobAccess(_reads, [])).Complete();
        }

        foreach (CapturedItem item in items) item.RequireCaptured();
        items.RemoveAll(item => item is PlayerItem { Record: { } record } && !TakeIfChanged(item.Key, record));
        var faults = new List<(ModuleContext Module, Exception Exception)>();
        AddSections(players, items, faults);
        AddMetadata(items);

        Exception? error = null;
        for (int i = items.Count - 1; i >= 0; i--)
        {
            CapturedItem item = items[i];
            if (item.Error is null) continue;
            error ??= new InvalidOperationException($"The record '{item.Key}' cannot be captured: {item.Error.Message}", item.Error);
            Retry(item);
            items.RemoveAt(i);
        }

        // What an earlier point captured and did not write goes with this one, unless this one captured it again.
        foreach (CapturedItem item in items)
        {
            if (_waiting.Remove(item.Key, out CapturedItem? earlier) && item is ChunkItem chunk && earlier is ChunkItem before) chunk.Inherit(before);
        }

        items.AddRange(_waiting.Values);
        _waiting = [];
        return new SavePointWork(_services.Tools, Storage, items, _services.Time.Tick, started)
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
        List<(ModuleContext, Exception)> faults = work.Faults;
        foreach (CapturedItem item in work.Items)
        {
            if (item is EntityItem entities)
            {
                foreach ((PersistentComponent component, Exception exception) in entities.Faults) faults.Add((component.Module, exception));
                entities.Faults.Clear();
            }

            if (item is SectionItem { Error: { } error } section)
            {
                // The save keeps the previous section, and the next point asks the participant again.
                faults.Add((section.Participant.Module, new InvalidOperationException($"The save participant '{section.Participant}' failed to serialize the {section.Domain}.", error)));
                section.Participant.MarkChanged(section.Domain);
                continue;
            }

            if (item.Postponed != StorageFailure.None)
            {
                _services.Context.Logger.Error($"The record '{item.Key}' of world '{Info.Name}' cannot be read ({item.Postponed}): the save point leaves it as it is, and keeps the changes in memory.");
            }

            if (item.Error is not null) Retry(item);
            else if (work.Error is not null || item.Postponed != StorageFailure.None) _waiting[item.Key] = item;
        }
    }

    // Makes the next point capture again an item that could not be captured or encoded.
    private void Retry(CapturedItem item)
    {
        if (item is ChunkItem chunk) _dimensions.Find(dimension => dimension.Id == chunk.Dimension)!.Again.Add(chunk.Coordinate);
        else _captured.Remove(item.Key);
    }

    // The world of the entity of a player, or null when they have none that lives.
    private EntityWorld? WorldOf(in SavedPlayer player) =>
        !player.Entity.IsNull && _services.Worlds.TryGet(player.Dimension, out EntityWorld? world) && world.IsAlive(player.Entity) ? world : null;

    private List<SavedPlayer> GetPlayers()
    {
        var players = new List<SavedPlayer>();
        _services.Players?.Get(players);
        foreach (SavedPlayer player in players)
        {
            // Players first, so that the entities that name them find their identifier.
            if (WorldOf(player) is { } world) Ids.For(world).GetOrAssign(player.Entity);
        }

        return players;
    }

    private void AddDimension(DimensionCapture dimension, List<SavedPlayer> players, List<CapturedItem> items)
    {
        if (!_services.Voxels.TryGetTerrain(dimension.Id, out Grid? terrain) || !_services.Worlds.TryGet(dimension.Id, out EntityWorld? world)) return;
        HashSet<ChunkCoordinate> changed = dimension.Again;
        dimension.Again = [];
        _services.Chunks.TakeChanged(terrain!, changed);
        ScanEntities(dimension, world, players, changed);
        if (changed.Count == 0) return;

        // A chunk record holds every entity of the chunk, changed or not.
        var entities = new Dictionary<ChunkCoordinate, List<(ulong Id, EntityId Entity)>>();
        foreach ((EntityId entity, TrackedEntity tracked) in dimension.Entities)
        {
            if (!changed.Contains(tracked.Chunk)) continue;
            ref List<(ulong, EntityId)>? list = ref CollectionsMarshal.GetValueRefOrAddDefault(entities, tracked.Chunk, out _);
            (list ??= []).Add((tracked.PersistentId, entity));
        }

        var columns = new Dictionary<(int X, int Z), int[]?>();
        foreach (ChunkCoordinate coordinate in changed)
        {
            EntityId[] inside = [];
            if (entities.TryGetValue(coordinate, out List<(ulong Id, EntityId Entity)>? list))
            {
                list.Sort(static (a, b) => a.Id.CompareTo(b.Id));
                inside = list.Select(e => e.Entity).ToArray();
            }

            int[]? heights = null;
            if (terrain!.Storage.TryGetChunk(coordinate, out Chunk? chunk))
            {
                ref int[]? column = ref CollectionsMarshal.GetValueRefOrAddDefault(columns, (coordinate.X, coordinate.Z), out bool copied);
                if (!copied)
                {
                    int[] copy = new int[ChunkRecords.ColumnHeightCount];
                    column = _services.Heights.CopyColumn(terrain, coordinate.X, coordinate.Z, copy) ? copy : null;
                }

                heights = column;
            }

            items.Add(new ChunkItem(dimension.Id, coordinate, terrain, chunk, world, inside, heights, Ids));
        }
    }

    // Finds the persistent entities that appeared, changed, moved to another chunk, or left, and the chunks to write for them.
    private void ScanEntities(DimensionCapture dimension, EntityWorld world, List<SavedPlayer> players, HashSet<ChunkCoordinate> changed)
    {
        PersistentIds.WorldIds ids = Ids.For(world);
        dimension.Query ??= world.Query(new QueryDescription { None = [_services.Voxels.GridComponent] });
        uint since = dimension.Since;
        dimension.Since = world.AdvanceChangeVersion();
        int pass = ++dimension.Pass;
        HashSet<EntityId> ofPlayers = [.. players.Where(p => p.Dimension == dimension.Id && !p.Entity.IsNull).Select(p => p.Entity)];
        ComponentType<WorldTransform> transform = _services.Worlds.WorldTransform;
        foreach (ChunkView view in dimension.Query)
        {
            if (!dimension.Archetypes.TryGetValue(view.Archetype, out ArchetypeInfo? archetype))
            {
                archetype = new ArchetypeInfo(view.Archetype, _services.Components.Components);
                dimension.Archetypes.Add(view.Archetype, archetype);
            }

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
                    changed.Add(tracked.Chunk);
                    changed.Add(chunk);
                }
                else if (!ReferenceEquals(tracked.Archetype, view.Archetype) || archetype.HasChanged(view, i, since))
                {
                    // Another archetype: a component was added or removed, which change versions do not tell.
                    changed.Add(chunk);
                }

                tracked.Chunk = chunk;
                tracked.Archetype = view.Archetype;
                tracked.Pass = pass;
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
            changed.Add(tracked.Chunk);
            if (!world.IsAlive(entity)) ids.Forget(entity);
        }
    }

    private void WarnOfUnplaced(EntityWorld world, EntityId entity)
    {
        if (_warnedOfUnplaced) return;
        _warnedOfUnplaced = true;
        _services.Context.Logger.Warning($"The {entity} of the {world} is persistent and has no world transform: an entity is saved with the chunk it is in, so it is not saved. Give it a transform, or keep its data in a save participant.");
    }

    private void AddSections(List<SavedPlayer> players, List<CapturedItem> items, List<(ModuleContext Module, Exception Exception)> faults)
    {
        foreach (SaveParticipant participant in _services.Participants.Participants)
        {
            if (!_services.Context.IsModuleActive(participant.ModuleId)) continue;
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

        /// <summary>Gets or sets the entities of the dimension, grids excepted; its entity world lives as long as the session.</summary>
        public EntityQuery? Query { get; set; }

        /// <summary>Gets or sets the version of the entity world that the last capture ended.</summary>
        public uint Since { get; set; }

        /// <summary>Gets or sets the number of the last scan, which the entities it saw carry.</summary>
        public int Pass { get; set; }

        public Dictionary<EntityArchetype, ArchetypeInfo> Archetypes { get; } = new(ReferenceEqualityComparer.Instance);

        public Dictionary<EntityId, TrackedEntity> Entities { get; } = [];

        /// <summary>Gets or sets the chunks to capture whether they changed or not: the last capture of them failed.</summary>
        public HashSet<ChunkCoordinate> Again { get; set; } = [];
    }

    /// <summary>Where the last capture saw a persistent entity.</summary>
    private struct TrackedEntity
    {
        public ulong PersistentId;
        public ChunkCoordinate Chunk;
        public EntityArchetype Archetype;
        public int Pass;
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
