// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Google.Protobuf;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Save.Records;
using Nobara.Voxel;

namespace Nobara.Save;

/// <summary>A grid of the index of a dimension, in memory or not.</summary>
/// <param name="id">Its persistent identifier.</param>
/// <param name="dimension">Its dimension.</param>
/// <param name="owner">The module that created it, which may be absent.</param>
internal sealed class SavedGrid(ulong id, DimensionId dimension, string owner)
{
    public ulong Id { get; } = id;

    public DimensionId Dimension { get; } = dimension;

    public string Owner { get; } = owner;

    /// <summary>Gets the key of its record.</summary>
    public StorageKey Key => SaveKeys.Grid(Dimension, Id);

    /// <summary>Gets or sets the record last captured or read; <see langword="null"/> when the save holds none.</summary>
    public GridRecord? Record { get; set; }

    /// <summary>Gets or sets where the save holds its chunks.</summary>
    public GridStorageMode Storage { get; set; }

    /// <summary>Gets the chunks that the save holds.</summary>
    public HashSet<ChunkCoordinate> Stored { get; } = [];

    /// <summary>Gets or sets the grid, when it is in memory.</summary>
    public Grid? Grid { get; set; }

    /// <summary>Gets what the last capture saw of the chunks in memory.</summary>
    public Dictionary<ChunkCoordinate, GridChunk> Chunks { get; } = [];

    /// <summary>Gets or sets the sections that no module took: the module is absent, or failed to load them.</summary>
    public Section[] Orphans { get; set; } = [];

    /// <summary>Gets or sets the number of the last capture that saw the grid.</summary>
    public int Pass { get; set; }

    /// <summary>Gets or sets whether a loaded chunk of the terrain met the grid since it is in memory: one created away from any stays.</summary>
    public bool WasReached { get; set; }

    /// <summary>Gets or sets whether its module was told that it leaves memory, and forgot it.</summary>
    public bool IsLeaving { get; set; }

    /// <summary>Gets or sets whether the last reading failed, until the terrain around is unloaded.</summary>
    public bool HasFailed { get; set; }

    /// <summary>Gets or sets the reading under way.</summary>
    public GridReading? Reading { get; set; }

    /// <summary>Gets whether the grid is in the save only.</summary>
    public bool IsOutOfMemory => Grid is null && Reading is null && Record is not null;

    /// <summary>Gets the key of a chunk in a storage.</summary>
    public StorageKey KeyOf(GridStorageMode storage, ChunkCoordinate chunk) =>
        storage == GridStorageMode.Regions ? SaveKeys.GridRegionChunk(Dimension, Id, chunk) : SaveKeys.PackedGridChunk(Dimension, Id, chunk);
}

/// <summary>What the last capture saw of a chunk of a grid.</summary>
internal readonly record struct GridChunk(uint Version, uint BlockData, uint Channels, uint Scheduled, bool HasBlocks, bool IsEmpty);

/// <summary>What the record of a grid tells of its chunks and of its place.</summary>
internal static class GridRecords
{
    /// <summary>Chooses where the chunks of a grid are stored: in the pack while they fit in the size of a region, wherever they are, and in regions beyond.</summary>
    /// <param name="current">Where they are stored now.</param>
    /// <param name="chunks">The chunks, at least one.</param>
    /// <returns>The storage. A grid with regions returns to the pack once it fits in half a region, so that one that keeps crossing the limit is not moved each time.</returns>
    public static GridStorageMode ChooseStorage(GridStorageMode current, IReadOnlyCollection<ChunkCoordinate> chunks)
    {
        int limit = current == GridStorageMode.Regions ? SaveKeys.RegionSize / 2 : SaveKeys.RegionSize;
        return Fits(static c => c.X) && Fits(static c => c.Y) && Fits(static c => c.Z) ? GridStorageMode.Pack : GridStorageMode.Regions;

        bool Fits(Func<ChunkCoordinate, int> axis) => (long)chunks.Max(axis) - chunks.Min(axis) < limit;
    }

    /// <summary>Gets the chunks of the terrain that the chunks of a grid cover, where the grid is.</summary>
    /// <remarks>The corners of the box turn with the grid. Which chunk each one is in needs no absolute coordinate in single precision.</remarks>
    public static ChunkBox BoxOf(in WorldTransform transform, GridBounds? bounds, IReadOnlyCollection<ChunkCoordinate> chunks)
    {
        var origin = new Vector3(float.PositiveInfinity);
        Vector3 end = -origin;
        foreach (ChunkCoordinate chunk in chunks)
        {
            Vector3 corner = new Vector3(chunk.X, chunk.Y, chunk.Z) * VoxelCoordinates.ChunkSize;
            origin = Vector3.Min(origin, corner);
            end = Vector3.Max(end, corner + new Vector3(VoxelCoordinates.ChunkSize));
        }

        if (chunks.Count == 0) origin = end = Vector3.Zero;
        if (chunks.Count > 0 && bounds is { } limits)
        {
            origin = Vector3.Max(origin, new Vector3(limits.Minimum.X, limits.Minimum.Y, limits.Minimum.Z));
            end = Vector3.Min(end, new Vector3(limits.Maximum.X, limits.Maximum.Y, limits.Maximum.Z) + Vector3.One);
        }

        ChunkBox? box = null;
        for (int corner = 0; corner < 8; corner++)
        {
            WorldPosition at = transform.TransformPoint(new Vector3(
                (corner & 1) == 0 ? origin.X : end.X,
                (corner & 2) == 0 ? origin.Y : end.Y,
                (corner & 4) == 0 ? origin.Z : end.Z));
            box ??= new ChunkBox { MinX = at.ChunkX, MinY = at.ChunkY, MinZ = at.ChunkZ, MaxX = at.ChunkX, MaxY = at.ChunkY, MaxZ = at.ChunkZ };
            (box.MinX, box.MaxX) = (Math.Min(box.MinX, at.ChunkX), Math.Max(box.MaxX, at.ChunkX));
            (box.MinY, box.MaxY) = (Math.Min(box.MinY, at.ChunkY), Math.Max(box.MaxY, at.ChunkY));
            (box.MinZ, box.MaxZ) = (Math.Min(box.MinZ, at.ChunkZ), Math.Max(box.MaxZ, at.ChunkZ));
        }

        return box!;
    }

    /// <summary>Tells whether a box holds one of the chunks that a collection has.</summary>
    /// <param name="box">The box.</param>
    /// <param name="chunks">The chunks, gone through when they are fewer than those of the box.</param>
    /// <param name="count">Their number.</param>
    /// <param name="contains">Tells whether the collection has a chunk.</param>
    public static bool Meets(ChunkBox box, IEnumerable<ChunkCoordinate> chunks, int count, Func<ChunkCoordinate, bool> contains)
    {
        if ((1.0 + box.MaxX - box.MinX) * (1.0 + box.MaxY - box.MinY) * (1.0 + box.MaxZ - box.MinZ) > count) return chunks.Any(chunk => Contains(box, chunk));
        for (long y = box.MinY; y <= box.MaxY; y++)
        {
            for (long z = box.MinZ; z <= box.MaxZ; z++)
            {
                for (long x = box.MinX; x <= box.MaxX; x++)
                {
                    if (contains(new ChunkCoordinate((int)x, (int)y, (int)z))) return true;
                }
            }
        }

        return false;
    }

    /// <summary>Gets the chunks that a record lists.</summary>
    public static IEnumerable<ChunkCoordinate> ChunksOf(GridRecord record)
    {
        for (int i = 0; i + 2 < record.Chunks.Count; i += 3) yield return new ChunkCoordinate(record.Chunks[i], record.Chunks[i + 1], record.Chunks[i + 2]);
    }

    /// <summary>Gets the bounds that a grid was created with.</summary>
    public static GridBounds? BoundsOf(GridRecord record) => record.Bounds is { } box
        ? new GridBounds(new BlockCoordinate(box.MinX, box.MinY, box.MinZ), new BlockCoordinate(box.MaxX, box.MaxY, box.MaxZ))
        : null;

    /// <summary>Writes the bounds of a grid.</summary>
    public static BlockBox ToRecord(in GridBounds bounds) => new()
    {
        MinX = bounds.Minimum.X,
        MinY = bounds.Minimum.Y,
        MinZ = bounds.Minimum.Z,
        MaxX = bounds.Maximum.X,
        MaxY = bounds.Maximum.Y,
        MaxZ = bounds.Maximum.Z,
    };

    /// <summary>Tells what is wrong in the record of a grid.</summary>
    /// <returns>The reason to leave the grid out, or <see langword="null"/>.</returns>
    public static string? Check(GridRecord record, StorageKey key, DimensionId dimension)
    {
        if (record.Entity is null || record.Entity.PersistentId == 0 || key != SaveKeys.Grid(dimension, record.Entity.PersistentId)) return "its record is not the one of this grid.";
        if (record.Storage is not (GridStorageMode.Pack or GridStorageMode.Regions)) return $"its storage ({record.Storage}) is unknown.";
        if (record.Chunks.Count == 0 || record.Chunks.Count % 3 != 0) return "its chunks are malformed.";
        if (record.Box is not { } box || box.MinX > box.MaxX || box.MinY > box.MaxY || box.MinZ > box.MaxZ) return "its box is malformed.";
        return null;
    }

    private static bool Contains(ChunkBox box, ChunkCoordinate chunk) =>
        chunk.X >= box.MinX && chunk.X <= box.MaxX && chunk.Y >= box.MinY && chunk.Y <= box.MaxY && chunk.Z >= box.MinZ && chunk.Z <= box.MaxZ;
}

/// <summary>Sorts the chunks of a grid, so that its record does not depend on the order in which they came.</summary>
internal sealed class ChunkOrder : IComparer<ChunkCoordinate>
{
    public static ChunkOrder Instance { get; } = new();

    public int Compare(ChunkCoordinate a, ChunkCoordinate b) => (a.X, a.Y, a.Z).CompareTo((b.X, b.Y, b.Z));
}

/// <summary>The record of a grid: its entity, and what its index entry tells.</summary>
internal sealed class GridItem(SavedGrid grid, GridRecord record, EntityWorld world, EntityId entity, PersistentIds ids) : EntityItem(grid.Key, ids)
{
    public SavedGrid Grid { get; } = grid;

    public GridRecord Record { get; } = record;

    protected override void CaptureCore(CaptureTools tools) => Record.Entity = Write(tools, world, entity, always: true);

    protected override IMessage Build(CaptureTools tools, IStorageWorld storage) => Record;
}

/// <summary>A chunk of a grid, always whole: a grid in memory has all its chunks.</summary>
internal sealed class GridChunkItem(StorageKey key, SavedGrid saved, Grid grid, Chunk chunk) : CapturedItem(key)
{
    // Read now: the chunk is gone once its grid is.
    private readonly ChunkCoordinate _coordinate = chunk.Coordinate;
    private ChunkRecord? _record;

    /// <summary>Makes the next capture copy the chunk again.</summary>
    public void Forget() => saved.Chunks.Remove(_coordinate);

    protected override void CaptureCore(CaptureTools tools) => _record = tools.Chunks.Value!.Write(grid, chunk, ChunkSections.All);

    protected override IMessage? Build(CaptureTools tools, IStorageWorld storage) => _record;
}

/// <summary>The blocks of a grid, read in a job before the grid exists.</summary>
internal sealed class GridReading(SavedGrid saved, SaveCache cache, CaptureTools tools, UnknownBlocks unknown)
{
    private volatile bool _isCanceled;

    public GridContent Content { get; } = new();

    public JobHandle Handle { get; set; }

    public Exception? Error { get; set; }

    /// <summary>Gets whether every chunk was read. A job that fails leaves it false.</summary>
    public bool IsComplete { get; private set; }

    /// <summary>Stops the reading, and waits for its end.</summary>
    public void Cancel()
    {
        _isCanceled = true;
        Handle.Complete();
        Content.Dispose();
    }

    /// <summary>Reads every chunk of the grid. Its record does not change while the grid is out of memory.</summary>
    [AllocatingWork("Runs in a background job, once per grid loaded; records are protobuf messages.")]
    public void Run()
    {
        try
        {
            var content = new ChunkContent();
            foreach (ChunkCoordinate chunk in GridRecords.ChunksOf(saved.Record!))
            {
                if (_isCanceled || !cache.TryEnterRead()) throw new InvalidOperationException("the world is closed.");
                ChunkRecord? record;
                try
                {
                    record = cache.Read(saved.KeyOf(saved.Storage, chunk), ChunkRecord.Parser, static r => r.FormatVersion);
                }
                finally
                {
                    cache.ExitRead();
                }

                content.Clear();
                if (record is null) throw new InvalidOperationException($"the save lacks its {chunk}.");
                if (!tools.Chunks.Value!.TryRead(record, content, out string? error)) throw new InvalidOperationException($"its {chunk} cannot be read: {error}");
                unknown.Count(content);
                Content.Add(chunk, content);
            }

            IsComplete = true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Error = exception;
        }
    }
}

/// <summary>The background job of a <see cref="GridReading"/>.</summary>
internal readonly struct ReadGridJob(GridReading reading) : IJob
{
    public void Execute() => reading.Run();
}
