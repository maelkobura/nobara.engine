// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using Google.Protobuf;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Save.Records;
using Nobara.Voxel;

namespace Nobara.Save;

/// <summary>
/// What the jobs of a save point need besides what it captured: the services
/// that turn the world into records. The same for every point of a context.
/// </summary>
/// <param name="Entities">Writes entities.</param>
/// <param name="Chunks">Writes chunks, one instance per thread.</param>
/// <param name="Records">Turns records into blobs.</param>
internal sealed record CaptureTools(EntityRecords Entities, ThreadLocal<ChunkRecords> Chunks, StoredRecords Records);

/// <summary>
/// One blob of a save point. <see cref="Capture"/> copies what the game may
/// change, during the freeze; <see cref="Encode"/> then makes the blob, in
/// the background.
/// </summary>
internal abstract class CapturedItem(StorageKey key)
{
    /// <summary>Gets the key of the blob.</summary>
    public StorageKey Key { get; } = key;

    /// <summary>Gets the blob, once encoded; <see langword="null"/> when there is nothing to write.</summary>
    public byte[]? Blob { get; protected set; }

    /// <summary>Gets whether <see cref="Capture"/> ran to its end. A job that fails leaves it false.</summary>
    public bool IsCaptured { get; private set; }

    /// <summary>Gets what the capture or the encoding threw.</summary>
    public Exception? Error { get; private set; }

    /// <summary>Gets why the item waits for a later point instead of being written: what it adds to cannot be read.</summary>
    public StorageFailure Postponed { get; protected set; }

    /// <summary>Gets the number of entities in the item.</summary>
    public virtual int EntityCount => 0;

    /// <summary>Copies the state of the game, while the loop thread waits.</summary>
    [AllocatingWork("Runs only for what changed, at the save points that the game asks for; records are protobuf messages.")]
    public void Capture(CaptureTools tools)
    {
        try
        {
            CaptureCore(tools);
            IsCaptured = true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Error = exception;
        }
    }

    /// <summary>Takes the failure of a capture whose job did not run to its end.</summary>
    public void RequireCaptured()
    {
        if (!IsCaptured) Error ??= new InvalidOperationException("The job that captures it failed.");
    }

    /// <summary>Makes the blob, unless an earlier point that failed made it.</summary>
    public void Encode(CaptureTools tools, IStorageWorld storage)
    {
        if (Blob is not null || Error is not null) return;
        try
        {
            Postponed = StorageFailure.None;
            if (Build(tools, storage) is { } record) Blob = tools.Records.Encode(record);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Error = exception;
        }
    }

    protected virtual void CaptureCore(CaptureTools tools)
    {
    }

    protected abstract IMessage? Build(CaptureTools tools, IStorageWorld storage);
}

/// <summary>A record made on the loop thread: the metadata of the world or of a dimension.</summary>
internal sealed class RecordItem(StorageKey key, IMessage record) : CapturedItem(key)
{
    protected override IMessage Build(CaptureTools tools, IStorageWorld storage) => record;
}

/// <summary>The section of a save participant.</summary>
internal sealed class SectionItem(SaveParticipant participant, SaveDomain domain, Func<ByteString> serialize)
    : CapturedItem(StorageKey.Named(domain.Group, participant.Slot))
{
    public SaveParticipant Participant { get; } = participant;

    public SaveDomain Domain { get; } = domain;

    protected override IMessage Build(CaptureTools tools, IStorageWorld storage) => new Section
    {
        FormatVersion = SaveFormat.Version,
        Module = Participant.ModuleId,
        Name = Participant.Name,
        Version = Participant.Version,
        Data = serialize(),
    };
}

/// <summary>An item that holds entities.</summary>
internal abstract class EntityItem(StorageKey key, PersistentIds ids) : CapturedItem(key)
{
    /// <summary>Gets the converters of components that threw, to report on the loop thread.</summary>
    public List<(PersistentComponent Component, Exception Exception)> Faults { get; } = [];

    protected EntityRecord? Write(CaptureTools tools, EntityWorld world, EntityId entity, bool always) =>
        tools.Entities.Write(world, entity, ids, always, Faults);
}

/// <summary>A player and their entity.</summary>
internal sealed class PlayerItem(SavedPlayer player, EntityWorld? world, PersistentIds ids) : EntityItem(SaveKeys.PlayerRecord(player.Id), ids)
{
    /// <summary>Gets the record, once captured.</summary>
    public PlayerRecord? Record { get; private set; }

    public override int EntityCount => Record?.Entity is null ? 0 : 1;

    protected override void CaptureCore(CaptureTools tools)
    {
        var record = new PlayerRecord
        {
            FormatVersion = SaveFormat.Version,
            Uuid = WorldOpening.ToRecord(player.Id),
            Name = player.Name,
            Dimension = checked((uint)player.Dimension.Value),
        };
        if (world is not null) record.Entity = Write(tools, world, player.Entity, always: true);
        Record = record;
    }

    protected override IMessage? Build(CaptureTools tools, IStorageWorld storage) => Record;
}

/// <summary>
/// A chunk of the terrain with the persistent entities in it. When the chunk
/// is not in memory, its blocks are the ones of the save, and only its
/// entities are replaced.
/// </summary>
internal sealed class ChunkItem(DimensionId dimension, ChunkCoordinate coordinate, Grid terrain, Chunk? chunk, EntityWorld world, EntityId[] entities, int[]? heights, PersistentIds ids)
    : EntityItem(SaveKeys.TerrainChunk(dimension, coordinate), ids)
{
    private readonly List<EntityRecord> _entities = new(entities.Length);
    private ChunkRecord? _blocks;
    private int[]? _heights = heights;

    public DimensionId Dimension { get; } = dimension;

    public ChunkCoordinate Coordinate { get; } = coordinate;

    public override int EntityCount => _entities.Count;

    /// <summary>Takes the blocks of an earlier point that was not committed, when this one has none: the chunk left memory since.</summary>
    public void Inherit(ChunkItem earlier)
    {
        if (_blocks is not null || earlier._blocks is null) return;
        _blocks = earlier._blocks;
        _heights = earlier._heights;
    }

    protected override void CaptureCore(CaptureTools tools)
    {
        if (chunk is not null) _blocks = tools.Chunks.Value!.Write(terrain, chunk, ChunkSections.All, default);
        foreach (EntityId entity in entities)
        {
            if (Write(tools, world, entity, always: false) is { } record) _entities.Add(record);
        }
    }

    protected override IMessage? Build(CaptureTools tools, IStorageWorld storage)
    {
        ChunkRecord? record = _blocks;
        if (record is null)
        {
            try
            {
                record = tools.Records.Read(storage, Key, ChunkRecord.Parser, static r => r.FormatVersion);
            }
            catch (StorageException exception) when (exception.Reason is not (StorageFailure.IOError or StorageFailure.AccessDenied))
            {
                // The stored chunk is damaged, or newer than this engine: writing over it would lose its blocks.
                Postponed = exception.Reason;
                return null;
            }

            if (record is null && _entities.Count == 0) return null;
            record ??= new ChunkRecord { FormatVersion = SaveFormat.Version };
        }

        if (_heights is not null)
        {
            record.ColumnHeights.Clear();
            record.ColumnHeights.AddRange(_heights);
        }

        record.Entities.Clear();
        record.Entities.Add(_entities);
        return record;
    }
}

/// <summary>A save point once captured: what its jobs encode, write, and commit while the game goes on.</summary>
internal sealed class SavePointWork(CaptureTools tools, IStorageWorld storage, List<CapturedItem> items, ulong tick, long started)
{
    /// <summary>Gets the blobs of the point, those that an earlier point failed to write included.</summary>
    public List<CapturedItem> Items { get; } = items;

    /// <summary>Gets the tick captured.</summary>
    public ulong Tick { get; } = tick;

    /// <summary>Gets or sets how long the simulation was frozen.</summary>
    public TimeSpan FreezeDuration { get; set; }

    /// <summary>Gets or sets the jobs.</summary>
    public JobHandle Handle { get; set; }

    /// <summary>Gets the exceptions of modules, to charge to them once the point ended: they may stop the context.</summary>
    public List<(ModuleContext Module, Exception Exception)> Faults { get; init; } = [];

    /// <summary>Gets or sets what made the point fail.</summary>
    public Exception? Error { get; set; }

    /// <summary>Gets whether the job of the commit ran to its end: only then is the point saved. A job that fails leaves it false.</summary>
    public bool IsCommitted { get; private set; }

    /// <summary>Gets the bytes written.</summary>
    public long BytesWritten { get; private set; }

    /// <summary>Gets how long the point took, once <see cref="Finish"/> ran.</summary>
    public TimeSpan Duration { get; private set; }

    /// <summary>Encodes an item, in a job.</summary>
    [AllocatingWork("Runs in the background, at the save points that the game asks for; records are protobuf messages.")]
    public void Encode(int index) => Items[index].Encode(tools, storage);

    /// <summary>Writes the blobs in one batch and commits it, in a job. The committed data does not change when it fails.</summary>
    [AllocatingWork("Runs in the background, once per save point; storage backends allocate.")]
    public void Commit()
    {
        try
        {
            foreach (CapturedItem item in Items)
            {
                // A participant that fails keeps its previous section; anything else that fails would leave a hole in the point.
                if (item is { Error: { } error } and not SectionItem) throw new InvalidOperationException($"The record '{item.Key}' cannot be written: {error.Message}", error);
            }

            if (!Items.Exists(item => item.Blob is not null))
            {
                IsCommitted = true;
                return;
            }

            long bytes = 0;
            using (IStorageBatch batch = storage.OpenBatch())
            {
                foreach (CapturedItem item in Items)
                {
                    if (item.Blob is not { } blob) continue;
                    batch.Write(item.Key, blob);
                    bytes += blob.Length;
                }

                batch.Commit();
            }

            BytesWritten = bytes;
            IsCommitted = true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Error = exception;
        }
        finally
        {
            Finish();
        }
    }

    /// <summary>Takes the failure of a job that did not run to its end, once the jobs are done.</summary>
    public void RequireCommitted()
    {
        if (!IsCommitted) Error ??= new InvalidOperationException("The job that writes the save point failed.");
    }

    /// <summary>Records how long the point took.</summary>
    public void Finish() => Duration = Stopwatch.GetElapsedTime(started);

    /// <summary>Gets what to tell the requester.</summary>
    public SavePointResult ToResult()
    {
        Exception? cause = Error;
        while (cause is not (null or StorageException)) cause = cause.InnerException;
        return new SavePointResult
        {
            Succeeded = Error is null,
            Failure = (cause as StorageException)?.Reason ?? StorageFailure.None,
            Message = Error?.Message,
            Tick = Tick,
            FreezeDuration = FreezeDuration,
            Duration = Duration,
            Chunks = Items.Count(item => item is ChunkItem),
            Entities = Items.Sum(item => item.EntityCount),
            Players = Items.Count(item => item is PlayerItem),
            Sections = Items.Count(item => item is SectionItem { Error: null }),
            BytesWritten = BytesWritten,
        };
    }
}

/// <summary>Copies the state of the game into the items of a point, while the loop thread waits.</summary>
internal readonly struct CaptureJob(List<CapturedItem> items, CaptureTools tools) : IJobFor
{
    public void Execute(int index) => items[index].Capture(tools);
}

/// <summary>Encodes the items of a point in the background.</summary>
internal readonly struct EncodeJob(SavePointWork work) : IJobFor
{
    public void Execute(int index) => work.Encode(index);
}

/// <summary>Writes and commits a point in the background.</summary>
internal readonly struct CommitJob(SavePointWork work) : IJob
{
    public void Execute() => work.Commit();
}
