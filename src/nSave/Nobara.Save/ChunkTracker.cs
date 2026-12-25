// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Nobara.Save.Records;
using Nobara.Voxel;

namespace Nobara.Save;

/// <summary>What the save knows of a chunk in memory. The job that reads the chunk creates it; it then belongs to the loop thread.</summary>
internal sealed class TrackedChunk
{
    private volatile bool _isWritten;

    /// <summary>Gets or sets the chunk.</summary>
    public Chunk? Chunk { get; set; }

    /// <summary>Gets or sets the version of the chunk that the save holds.</summary>
    public uint Version { get; set; }

    /// <summary>Gets or sets the version of the block data changed in place that the save holds.</summary>
    public uint BlockData { get; set; }

    /// <summary>Gets or sets the version of the channels written in place that the save holds.</summary>
    public uint Channels { get; set; }

    /// <summary>Gets or sets the version of its scheduled ticks that the save holds.</summary>
    public uint Scheduled { get; set; }

    /// <summary>
    /// Gets whether the save was read for this chunk: its blocks and its
    /// entities are in memory, whether the save had some or not. A chunk that
    /// a batch made without loading it is not: the save may hold another.
    /// </summary>
    public bool IsFromSave { get; init; }

    /// <summary>
    /// Gets or sets whether a generator just made the chunk, and nothing of
    /// it was handed to the save yet: it counts as changed until then.
    /// </summary>
    public bool IsNew { get; set; }

    /// <summary>Gets or sets whether a module changed what it saves with the chunk since the save holds it (<see cref="ChunkContribution.MarkChanged"/>).</summary>
    public bool HasChangedSection { get; set; }

    /// <summary>Gets or sets whether the blocks of a chunk that is not <see cref="IsFromSave"/> were written, so that the save holds them. Any thread may use it.</summary>
    public bool IsWritten
    {
        get => _isWritten;
        set => _isWritten = value;
    }

    /// <summary>Gets what modules absent from the context attached to the chunk in the save, which the next write gives back.</summary>
    public IReadOnlyList<Section> Sections { get; init; } = [];
}

/// <summary>
/// The chunks of the terrains in memory, and the state in which the save
/// holds each: the one it had when it loaded, then the one of the last
/// capture. A chunk that a generator just made is saved once, changed or not:
/// the generator is not asked for it again.
/// </summary>
internal sealed class ChunkTracker(IBlockTicks ticks)
{
    private readonly Dictionary<Grid, Dictionary<ChunkCoordinate, TrackedChunk>> _grids = new(ReferenceEqualityComparer.Instance);

    // What was read for the chunk that nVoxel is putting in memory: it tells of its content, then of the chunk.
    private Grid? _readTerrain;
    private ChunkCoordinate _readChunk;
    private TrackedChunk? _read;

    /// <summary>Takes what the save knows of a chunk whose content is applied now.</summary>
    /// <returns><see langword="false"/> when the chunk was in memory already: its content is replaced by the one of the save.</returns>
    public bool OnRead(Grid terrain, ChunkCoordinate coordinate, TrackedChunk tracked)
    {
        if (_grids.TryGetValue(terrain, out Dictionary<ChunkCoordinate, TrackedChunk>? chunks) && chunks.ContainsKey(coordinate))
        {
            if (terrain.Storage.TryGetChunk(coordinate, out Chunk? chunk)) chunks[coordinate] = Take(tracked, terrain, chunk!);
            return false;
        }

        (_readTerrain, _readChunk, _read) = (terrain, coordinate, tracked);
        return true;
    }

    /// <summary>Follows a chunk that enters memory.</summary>
    public void OnLoaded(Grid terrain, ChunkCoordinate coordinate)
    {
        if (!terrain.Storage.TryGetChunk(coordinate, out Chunk? chunk)) return;
        TrackedChunk? tracked = ReferenceEquals(_readTerrain, terrain) && _readChunk == coordinate ? _read : null;
        if (tracked is null) tracked = new TrackedChunk();
        else (_readTerrain, _read) = (null, null);
        ref Dictionary<ChunkCoordinate, TrackedChunk>? chunks = ref CollectionsMarshal.GetValueRefOrAddDefault(_grids, terrain, out _);
        (chunks ??= [])[coordinate] = Take(tracked, terrain, chunk!);
    }

    /// <summary>Stops following a chunk that leaves memory, and tells whether it changed since the save holds it.</summary>
    public bool TryRemove(Grid terrain, ChunkCoordinate coordinate, [NotNullWhen(true)] out TrackedChunk? tracked, out bool changed)
    {
        tracked = null;
        changed = false;
        if (!_grids.TryGetValue(terrain, out Dictionary<ChunkCoordinate, TrackedChunk>? known) || !known.Remove(coordinate, out tracked)) return false;
        if (known.Count == 0) _grids.Remove(terrain);
        changed = HasChanged(tracked, terrain, coordinate);
        return true;
    }

    /// <summary>Finds what the save knows of a chunk in memory.</summary>
    public TrackedChunk? Find(Grid terrain, ChunkCoordinate coordinate) =>
        _grids.TryGetValue(terrain, out Dictionary<ChunkCoordinate, TrackedChunk>? chunks) ? chunks.GetValueOrDefault(coordinate) : null;

    /// <summary>Counts a chunk in memory as changed, because what a module saves with it did.</summary>
    public void MarkSectionChanged(Grid terrain, ChunkCoordinate coordinate)
    {
        if (Find(terrain, coordinate) is { } tracked) tracked.HasChangedSection = true;
    }

    /// <summary>Adds the chunks of a terrain that changed since the save holds them, and takes their state as the one that the next save holds.</summary>
    public void TakeChanged(Grid terrain, HashSet<ChunkCoordinate> changed)
    {
        if (!_grids.TryGetValue(terrain, out Dictionary<ChunkCoordinate, TrackedChunk>? chunks)) return;
        foreach ((ChunkCoordinate coordinate, TrackedChunk tracked) in chunks)
        {
            if (!HasChanged(tracked, terrain, coordinate)) continue;
            Take(tracked, terrain, tracked.Chunk!);
            tracked.IsNew = false;
            changed.Add(coordinate);
        }
    }

    /// <summary>Takes a chunk that a generator just made for the save, as it was made.</summary>
    /// <returns><see langword="null"/> when it left memory, or changed since: the next save writes it as any chunk that changed.</returns>
    public TrackedChunk? TakeNew(Grid terrain, ChunkCoordinate coordinate)
    {
        if (Find(terrain, coordinate) is not { IsNew: true } tracked || DiffersFromSave(tracked, terrain, coordinate)) return null;
        tracked.IsNew = false;
        return tracked;
    }

    /// <summary>Adds the chunks of a terrain that are in memory to a set.</summary>
    public void AddLoaded(Grid terrain, HashSet<ChunkCoordinate> loaded)
    {
        if (_grids.TryGetValue(terrain, out Dictionary<ChunkCoordinate, TrackedChunk>? chunks)) loaded.UnionWith(chunks.Keys);
    }

    /// <summary>Tells whether a chunk of a terrain in a box is in memory.</summary>
    public bool IsAnyLoaded(Grid terrain, ChunkBox box) =>
        _grids.TryGetValue(terrain, out Dictionary<ChunkCoordinate, TrackedChunk>? chunks) && GridRecords.Meets(box, chunks.Keys, chunks.Count, chunks.ContainsKey);

    private bool HasChanged(TrackedChunk tracked, Grid terrain, ChunkCoordinate coordinate) => tracked.IsNew || DiffersFromSave(tracked, terrain, coordinate);

    private bool DiffersFromSave(TrackedChunk tracked, Grid terrain, ChunkCoordinate coordinate) =>
        tracked.HasChangedSection || tracked.Version != tracked.Chunk!.Version || tracked.BlockData != tracked.Chunk.BlockDataVersion || tracked.Channels != tracked.Chunk.ChannelVersion || tracked.Scheduled != ticks.GetScheduledVersion(terrain, coordinate);

    private TrackedChunk Take(TrackedChunk tracked, Grid terrain, Chunk chunk)
    {
        tracked.Chunk = chunk;
        tracked.Version = chunk.Version;
        tracked.BlockData = chunk.BlockDataVersion;
        tracked.Channels = chunk.ChannelVersion;
        tracked.Scheduled = ticks.GetScheduledVersion(terrain, chunk.Coordinate);
        tracked.HasChangedSection = false;
        return tracked;
    }
}
