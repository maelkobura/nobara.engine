// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.InteropServices;
using Google.Protobuf;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Save.Records;
using Nobara.Voxel;

namespace Nobara.Save;

/// <content>
/// The grids other than the terrains. Their index, the record of each, is in
/// memory as long as the world is open. A grid is created, whole, when a
/// loaded chunk of the terrain meets its box, and leaves memory when none
/// does any longer.
/// </content>
internal sealed partial class OpenWorld
{
    /// <summary>The ticks between two looks at the grids that the loaded terrain left.</summary>
    private const ulong GridCheckInterval = 30;

    private readonly List<SavedGrid> _reading = [];
    private readonly List<Chunk> _residents = [];
    private readonly HashSet<string> _warnedOfOwners = new(StringComparer.Ordinal);
    private ulong _nextGridCheck;

    /// <summary>Gets or sets whether the session ends: no grid enters or leaves memory any longer, since the modules that own them have ended.</summary>
    public bool IsEnding { get; set; }

    /// <summary>Follows a chunk of a terrain that enters memory, which may reach grids of the index.</summary>
    public void OnTerrainLoaded(Grid terrain, ChunkCoordinate chunk)
    {
        // With every grid in memory, none can be reached: one that leaves is not near any chunk.
        if (DimensionOf(terrain.Dimension) is { } dimension && dimension.Grids.Count > dimension.Live.Count) dimension.Reached.Add(chunk);
    }

    /// <summary>Follows a chunk of a terrain that leaves memory, and may have been near a grid that was not looked at since it was created.</summary>
    public void OnTerrainUnloaded(Grid terrain, ChunkCoordinate chunk) => DimensionOf(terrain.Dimension)?.LeftTerrain.Add(chunk);

    /// <summary>Stops reading grids, before the world closes.</summary>
    public void StopReading()
    {
        foreach (SavedGrid saved in _reading) saved.Reading!.Cancel();
        _reading.Clear();
    }

    /// <summary>Destroys the grids that nSave holds for a module that does not take them back, or that their module forgot as they left, once the session ended.</summary>
    public void DestroyHeldGrids()
    {
        ModuleContext context = _services.Context;
        foreach (DimensionCapture dimension in _dimensions)
        {
            foreach (SavedGrid saved in dimension.Leaving)
            {
                if (saved.Grid is { IsDestroyed: false } grid && OwnerContextOf(grid) is { } owner) _services.Voxels.Destroy(owner, grid);
            }

            dimension.Leaving.Clear();
        }

        foreach (Grid grid in _services.Voxels.Grids.Where(g => g.OwnerModuleId == context.Module.Id).ToArray()) _services.Voxels.Destroy(context, grid);
    }

    // Takes the index, as the world opens.
    private void AddIndex(DimensionCapture dimension, List<GridRecord> records)
    {
        foreach (GridRecord record in records)
        {
            var saved = new SavedGrid(record.Entity.PersistentId, dimension.Id, record.Owner) { Record = record, Storage = record.Storage };
            saved.Stored.UnionWith(GridRecords.ChunksOf(record));
            dimension.Grids.Add(saved.Id, saved);
            _captured.Add(saved.Key, record.ToByteString());
        }

        if (TerrainOf(dimension) is { } terrain) _services.Chunks.AddLoaded(terrain, dimension.Reached);
    }

    // Copies the grids in memory that changed, and removes from the save those that are gone.
    private void AddGrids(DimensionCapture dimension, EntityWorld world, List<CapturedItem> items, List<(ModuleContext Module, Exception Exception)> faults)
    {
        int pass = ++dimension.GridPass;
        PersistentIds.WorldIds ids = Ids.For(world);
        foreach (Grid grid in _services.Voxels.Grids)
        {
            if (grid.Dimension != dimension.Id || !_services.Grids.IsSaved(grid)) continue;
            SavedGrid saved = Follow(dimension, ids, grid);
            saved.Pass = pass;
            AddGrid(saved, world, items, faults);
        }

        List<SavedGrid>? gone = null;
        foreach (SavedGrid saved in dimension.Live.Values)
        {
            if (saved.Pass != pass) (gone ??= []).Add(saved);
        }

        if (gone is null) return;
        foreach (SavedGrid saved in gone)
        {
            Discard(saved, items);
            dimension.Live.Remove(saved.Grid!);
            dimension.Grids.Remove(saved.Id);
            if (saved.Grid!.IsDestroyed) ids.Forget(saved.Grid.Entity, isDestroyed: true);
        }
    }

    private static SavedGrid Follow(DimensionCapture dimension, PersistentIds.WorldIds ids, Grid grid)
    {
        if (dimension.Live.TryGetValue(grid, out SavedGrid? saved)) return saved;
        saved = new SavedGrid(ids.GetOrAssign(grid.Entity), dimension.Id, grid.OwnerModuleId) { Grid = grid };
        dimension.Live.Add(grid, saved);
        dimension.Grids.Add(saved.Id, saved);
        return saved;
    }

    private void AddGrid(SavedGrid saved, EntityWorld world, List<CapturedItem> items, List<(ModuleContext Module, Exception Exception)> faults)
    {
        Grid grid = saved.Grid!;
        bool hasBlocks = false;
        var kept = new SortedDictionary<ChunkCoordinate, Chunk>(ChunkOrder.Instance);
        var changed = new HashSet<ChunkCoordinate>();
        foreach (Chunk chunk in ResidentsOf(grid))
        {
            ref GridChunk known = ref CollectionsMarshal.GetValueRefOrAddDefault(saved.Chunks, chunk.Coordinate, out bool exists);
            uint scheduled = _services.Ticks.GetScheduledVersion(grid, chunk.Coordinate);
            if (!exists || known.Version != chunk.Version || known.BlockData != chunk.BlockDataVersion || known.Channels != chunk.ChannelVersion || known.Scheduled != scheduled)
            {
                known = new GridChunk(chunk.Version, chunk.BlockDataVersion, chunk.ChannelVersion, scheduled, chunk.HasBlocks(), chunk.IsEmpty() && _services.Ticks.CountScheduled(grid, chunk.Coordinate) == 0);
                changed.Add(chunk.Coordinate);
            }

            hasBlocks |= known.HasBlocks;
            if (!known.IsEmpty) kept.Add(chunk.Coordinate, chunk);
        }

        if (!hasBlocks)
        {
            // Nothing to see: a split brings the blocks of the grid at the next tick, or the grid lost its last one.
            Discard(saved, items);
            return;
        }

        GridStorageMode storage = GridRecords.ChooseStorage(saved.Storage, kept.Keys);
        bool moves = storage != saved.Storage;
        foreach (ChunkCoordinate chunk in saved.Stored)
        {
            if (moves || !kept.ContainsKey(chunk)) items.Add(new DeletionItem(saved.KeyOf(saved.Storage, chunk)));
        }

        foreach ((ChunkCoordinate coordinate, Chunk chunk) in kept)
        {
            if (moves || changed.Contains(coordinate) || !saved.Stored.Contains(coordinate)) items.Add(new GridChunkItem(saved.KeyOf(storage, coordinate), saved, grid, chunk));
        }

        saved.Storage = storage;
        saved.Stored.Clear();
        saved.Stored.UnionWith(kept.Keys);
        var record = new GridRecord
        {
            FormatVersion = SaveFormat.Version,
            Owner = saved.Owner,
            Storage = storage,
            Box = GridRecords.BoxOf(grid.Transform, grid.Bounds, kept.Keys),
            Bounds = grid.Bounds is { } bounds ? GridRecords.ToRecord(bounds) : null,
        };
        foreach (ChunkCoordinate chunk in kept.Keys) record.Chunks.Add([chunk.X, chunk.Y, chunk.Z]);
        foreach (GridContributor contributor in _services.Participants.GridContributors)
        {
            // The save keeps the previous section of a module that stopped, that failed to load it, or that fails now.
            Section? previous = saved.Record?.Sections.FirstOrDefault(contributor.Owns);
            Section? section = previous;
            if (_services.Context.IsModuleActive(contributor.Module.Module.Id))
            {
                try
                {
                    if (contributor.Capture(grid) is { } data)
                    {
                        section = new Section { Module = contributor.Module.Module.Id, Name = contributor.Name, Version = contributor.Version, Data = data };
                        saved.Orphans = Array.FindAll(saved.Orphans, orphan => !contributor.Owns(orphan));
                    }
                    else
                    {
                        section = Array.Find(saved.Orphans, contributor.Owns);
                    }
                }
                catch (Exception exception) when (exception is not (OutOfMemoryException or EngineStopException))
                {
                    faults.Add((contributor.Module, Fault(contributor, "save", saved, exception)));
                }
            }

            if (section is not null) record.Sections.Add(section);
        }

        record.Sections.Add(saved.Orphans.Where(orphan => !_services.Participants.GridContributors.Any(contributor => contributor.Owns(orphan))));
        items.Add(new GridItem(saved, record, world, grid.Entity, Ids));
    }

    // Removes what the save holds of a grid.
    private void Discard(SavedGrid saved, List<CapturedItem> items)
    {
        if (saved.Record is null && saved.Stored.Count == 0) return;
        foreach (ChunkCoordinate chunk in saved.Stored) items.Add(new DeletionItem(saved.KeyOf(saved.Storage, chunk)));
        items.Add(new DeletionItem(saved.Key));
        _captured.Remove(saved.Key);
        saved.Stored.Clear();
        saved.Storage = GridStorageMode.Unspecified;
        saved.Record = null;
    }

    // Takes the records of the grids, once copied, and leaves out those that did not change.
    private void TakeGrids(List<CapturedItem> items) => items.RemoveAll(item =>
    {
        if (item is not GridItem { Error: null } grid) return false;
        grid.Grid.Record = grid.Record;
        return !TakeIfChanged(grid.Key, grid.Record);
    });

    // Creates the grids that the loaded terrain reached, and unloads those that it left. Call it between two ticks.
    private void SettleGrids()
    {
        if (IsEnding) return;
        for (int i = _reading.Count - 1; i >= 0; i--)
        {
            SavedGrid saved = _reading[i];
            if (!saved.Reading!.Handle.IsCompleted) continue;
            _reading.RemoveAt(i);
            GridReading reading = saved.Reading;
            saved.Reading = null;
            using GridContent content = reading.Content;
            Exception? error = reading.Error ?? (reading.IsComplete ? CreateGrid(saved, content) : new InvalidOperationException("the job that reads it failed."));
            if (error is null) continue;
            saved.HasFailed = true;
            _services.Context.Logger.Error($"The grid {saved.Id} of {saved.Dimension} of world '{Info.Name}' cannot be loaded, and stays in the save as it is: {error.Message}", error);
        }

        foreach (DimensionCapture dimension in _dimensions)
        {
            if (dimension.Reached.Count == 0) continue;
            foreach (SavedGrid saved in dimension.Grids.Values)
            {
                if (!saved.IsOutOfMemory || saved.HasFailed || !GridRecords.Meets(saved.Record!.Box, dimension.Reached, dimension.Reached.Count, dimension.Reached.Contains)) continue;
                saved.Reading = new GridReading(saved, Cache, _services.Tools, Unknown);
                saved.Reading.Handle = _services.Context.Jobs.Schedule(new ReadGridJob(saved.Reading), default(JobHandle), JobPriority.Background);
                _reading.Add(saved);
            }

            dimension.Reached.Clear();
        }

        if (_services.Time.Tick >= _nextGridCheck)
        {
            _nextGridCheck = _services.Time.Tick + GridCheckInterval;
            foreach (DimensionCapture dimension in _dimensions) FindLeavingGrids(dimension);
        }

        foreach (DimensionCapture dimension in _dimensions) UnloadGrids(dimension);
    }

    // Creates a grid with its chunks, in the name of the module that created it first.
    private Exception? CreateGrid(SavedGrid saved, GridContent content)
    {
        GridRecord record = saved.Record!;
        DimensionCapture dimension = DimensionOf(saved.Dimension)!;
        _services.Grids.TryGetOwner(saved.Owner, out SavedGrids.Registration? owner);
        ModuleContext context = owner?.Module ?? _services.Context;
        Grid? grid = null;
        var problems = new List<string>();
        try
        {
            if (!_services.Worlds.TryGet(saved.Dimension, out EntityWorld? world)) throw new InvalidOperationException("its dimension has no entity world.");
            grid = _services.Voxels.CreateGrid(context, saved.Dimension, new GridOptions { Transform = TransformOf(record), Bounds = GridRecords.BoundsOf(record) }, content);
            if (!_services.Tools.Entities.TryReadInto(world, grid.Entity, record.Entity, Ids, problems)) throw new InvalidOperationException("an entity in memory has its persistent identifier.");
        }
        catch (Exception exception) when (exception is not (OutOfMemoryException or EngineStopException))
        {
            if (grid is { IsDestroyed: false }) _services.Voxels.Destroy(context, grid);
            return exception;
        }

        foreach (string problem in problems) _services.Context.Logger.Warning($"In the grid {saved.Id} of {saved.Dimension} of world '{Info.Name}': {problem}");
        saved.Grid = grid;
        saved.WasReached = true;
        dimension.Live.Add(grid, saved);
        foreach (Chunk chunk in ResidentsOf(grid))
        {
            // What was just read is what the save holds: it did not change.
            saved.Chunks[chunk.Coordinate] = new GridChunk(chunk.Version, chunk.BlockDataVersion, chunk.ChannelVersion, _services.Ticks.GetScheduledVersion(grid, chunk.Coordinate), chunk.HasBlocks(), IsEmpty: false);
        }

        LoadSections(saved, grid, record);
        if (owner is not null)
        {
            Tell(owner, static (o, g) => o.OnLoaded(g), grid);
        }
        else if (_services.Modules.Contains(saved.Owner) && _warnedOfOwners.Add(saved.Owner))
        {
            _services.Context.Logger.Warning($"Module '{saved.Owner}' created grids that world '{Info.Name}' holds, and does not take them back: nSave holds them. Register the module with ISavedGrids.AddOwner.");
        }

        return null;
    }

    private void LoadSections(SavedGrid saved, Grid grid, GridRecord record)
    {
        var orphans = new List<Section>();
        foreach (Section section in record.Sections)
        {
            GridContributor? owner = null;
            foreach (GridContributor contributor in _services.Participants.GridContributors)
            {
                if (contributor.Owns(section)) owner = contributor;
            }

            if (owner is null || !_services.Context.IsModuleActive(owner.Module.Module.Id))
            {
                orphans.Add(section);
                continue;
            }

            try
            {
                owner.Load(grid, section);
            }
            catch (Exception exception) when (exception is not (OutOfMemoryException or EngineStopException))
            {
                _faults.Add((owner.Module, Fault(owner, "load", saved, exception)));
                orphans.Add(section);
            }
        }

        saved.Orphans = [.. orphans];
    }

    // Tells the modules which of their grids the loaded terrain left.
    private void FindLeavingGrids(DimensionCapture dimension)
    {
        if (TerrainOf(dimension) is not { } terrain || !_services.Worlds.TryGet(dimension.Id, out EntityWorld? world)) return;
        PersistentIds.WorldIds ids = Ids.For(world);
        int known = dimension.Leaving.Count;
        IReadOnlyList<Grid> grids = _services.Voxels.Grids;
        for (int i = 0; i < grids.Count; i++)
        {
            Grid grid = grids[i];
            if (grid.Dimension != dimension.Id || !_services.Grids.IsSaved(grid)) continue;
            SavedGrid saved = Follow(dimension, ids, grid);
            if (saved.IsLeaving) continue;
            ChunkBox box = BoxOf(grid);
            if (_services.Chunks.IsAnyLoaded(terrain, box))
            {
                saved.WasReached = true;
                continue;
            }

            // The terrain may have come and gone since the last look.
            saved.WasReached |= GridRecords.Meets(box, dimension.LeftTerrain, dimension.LeftTerrain.Count, dimension.LeftTerrain.Contains);
            if (saved.WasReached && IsDestroyable(grid) && HasBlocks(grid)) dimension.Leaving.Add(saved);
        }

        dimension.LeftTerrain.Clear();

        // A grid that could not be loaded is tried again the next time the terrain reaches it.
        foreach (SavedGrid saved in dimension.Grids.Values)
        {
            if (saved.HasFailed && !_services.Chunks.IsAnyLoaded(terrain, saved.Record!.Box)) saved.HasFailed = false;
        }

        for (int i = known; i < dimension.Leaving.Count; i++)
        {
            SavedGrid saved = dimension.Leaving[i];
            saved.IsLeaving = true;

            // The module of another grid may just have destroyed this one.
            if (!saved.Grid!.IsDestroyed && _services.Grids.TryGetOwner(saved.Grid.OwnerModuleId, out SavedGrids.Registration? owner)) Tell(owner, static (o, g) => o.OnUnloading(g), saved.Grid);
        }
    }

    // Unloads the grids that leave, each once no batch that would change it waits: a split or a merge under way ends first, on both grids.
    private void UnloadGrids(DimensionCapture dimension)
    {
        if (dimension.Leaving.Count == 0 || TerrainOf(dimension) is not { } terrain || !_services.Worlds.TryGet(dimension.Id, out EntityWorld? world)) return;
        List<SavedGrid>? ready = null;
        for (int i = dimension.Leaving.Count - 1; i >= 0; i--)
        {
            SavedGrid saved = dimension.Leaving[i];
            Grid grid = saved.Grid!;
            if (!grid.IsDestroyed)
            {
                if (!_services.Grids.IsSaved(grid) || IsReached(terrain, grid))
                {
                    GiveBack(saved);
                }
                else if (_services.Batches.HasPending(grid))
                {
                    continue;
                }
                else if (!HasBlocks(grid) || !IsDestroyable(grid))
                {
                    GiveBack(saved);
                }
                else
                {
                    (ready ??= []).Add(saved);
                }
            }

            dimension.Leaving.RemoveAt(i);
        }

        if (ready is null) return;

        // The entities attached to these grids have an identifier from now on: they stay, and find their grid again.
        ScanEntities(dimension, world, GetPlayers(), dimension.Again);
        foreach (SavedGrid saved in ready)
        {
            // A module told of another grid may have destroyed this one: the next point removes it from the save.
            if (!saved.Grid!.IsDestroyed) Unload(dimension, world, saved);
        }
    }

    // Tells the module of a grid that was about to leave that it stays.
    private void GiveBack(SavedGrid saved)
    {
        saved.IsLeaving = false;
        if (_services.Grids.TryGetOwner(saved.Grid!.OwnerModuleId, out SavedGrids.Registration? owner)) Tell(owner, static (o, g) => o.OnLoaded(g), saved.Grid);
    }

    private void Unload(DimensionCapture dimension, EntityWorld world, SavedGrid saved)
    {
        Grid grid = saved.Grid!;
        var items = new List<CapturedItem>();
        AddGrid(saved, world, items, _faults);
        CopyAll(items, _faults);
        TakeGrids(items);
        bool isWhole = true;
        foreach (CapturedItem item in items)
        {
            if (item.Error is { } error)
            {
                // The grid stays in memory: the next look at it, or the next point, tries again.
                isWhole = false;
                _services.Context.Logger.Error($"The record '{item.Key}' of world '{Info.Name}' cannot be captured as its grid leaves memory: {error.Message}", error);
                Retry(item);
                continue;
            }

            Cache.Add(item, writeNow: true);
        }

        if (!isWhole)
        {
            GiveBack(saved);
            return;
        }

        DetachKept(world, [grid.Entity]);
        Ids.For(world).Forget(grid.Entity);
        world.AnnounceUnloading(grid.Entity);
        _services.Voxels.Destroy(OwnerContextOf(grid)!, grid);
        dimension.Live.Remove(grid);
        saved.Grid = null;
        saved.IsLeaving = false;
        saved.WasReached = false;
        saved.Chunks.Clear();
    }

    private bool IsReached(Grid terrain, Grid grid) => _services.Chunks.IsAnyLoaded(terrain, BoxOf(grid));

    private ChunkBox BoxOf(Grid grid) => GridRecords.BoxOf(grid.Transform, grid.Bounds, ResidentsOf(grid).ConvertAll(static chunk => chunk.Coordinate));

    // Only the module that created a grid can destroy it: nSave does for those that registered, and for itself.
    private bool IsDestroyable(Grid grid) => OwnerContextOf(grid) is not null;

    private ModuleContext? OwnerContextOf(Grid grid)
    {
        if (grid.OwnerModuleId == _services.Context.Module.Id) return _services.Context;
        return _services.Grids.TryGetOwner(grid.OwnerModuleId, out SavedGrids.Registration? owner) ? owner.Module : null;
    }

    private bool HasBlocks(Grid grid) => ResidentsOf(grid).Exists(static chunk => chunk.HasBlocks());

    // The chunks of a grid, in a list that the next call fills again.
    private List<Chunk> ResidentsOf(Grid grid)
    {
        _residents.Clear();
        grid.Storage.GetResidentChunks(_residents);
        return _residents;
    }

    private void Tell(SavedGrids.Registration owner, Action<IGridOwner, Grid> tell, Grid grid)
    {
        try
        {
            tell(owner.Owner, grid);
        }
        catch (Exception exception) when (exception is not (OutOfMemoryException or EngineStopException))
        {
            _faults.Add((owner.Module, exception));
        }
    }

    private WorldTransform TransformOf(GridRecord record)
    {
        string name = _services.Tools.Entities.TransformName;
        ComponentRecord transform = record.Entity.Components.FirstOrDefault(c => c.Type == name) ?? throw new InvalidOperationException("its record has no transform.");
        return TransformConverter.ToTransform(TransformRecord.Parser.ParseFrom(transform.Data));
    }

    private static InvalidOperationException Fault(GridContributor contributor, string action, SavedGrid saved, Exception exception) =>
        new($"The grid contributor '{contributor}' failed to {action} the grid {saved.Id} of {saved.Dimension}: {exception.Message}", exception);
}
