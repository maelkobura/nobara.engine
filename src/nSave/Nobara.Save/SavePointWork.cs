// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using Google.Protobuf;
using Nobara.Blocks;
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
/// <param name="Contributions">Writes and reads what modules add to chunks.</param>
/// <param name="Blocks">The blocks of the context.</param>
/// <param name="Originals">The block states that records name and the context lacks.</param>
internal sealed record CaptureTools(EntityRecords Entities, ThreadLocal<ChunkRecords> Chunks, StoredRecords Records, ChunkContributions Contributions, IBlockRegistry Blocks, IOriginalStates Originals)
{
    /// <summary>Writes a chunk with what modules add to it.</summary>
    public ChunkRecord WriteChunk(Grid terrain, Chunk chunk, List<(ModuleContext Module, Exception Exception)> faults)
    {
        ChunkRecord record = Chunks.Value!.Write(terrain, chunk, ChunkSections.All);
        Contributions.Capture(terrain, chunk, record, faults);
        return record;
    }
}

/// <summary>
/// One blob of the save that the game changed. <see cref="Capture"/> copies
/// what the game may change, while it is frozen; <see cref="Encode"/> then
/// makes the blob, in the background. The blob stays in memory until a batch
/// holds it.
/// </summary>
internal abstract class CapturedItem(StorageKey key)
{
    private readonly Lock _lock = new();
    private byte[]? _blob;
    private CacheLayer? _layer;
    private bool _isEncoded;

    /// <summary>Gets the key of the blob.</summary>
    public StorageKey Key { get; } = key;

    /// <summary>Gets or sets the item that this one replaces and that no point committed yet, which holds what this one adds to; <see langword="null"/> when the committed data does.</summary>
    public CapturedItem? Before { get; set; }

    /// <summary>Gets the blob when it is in memory and no batch holds it; <see langword="null"/> before it is encoded, or when there is nothing to write.</summary>
    public byte[]? Blob
    {
        get
        {
            lock (_lock) return _blob;
        }
    }

    /// <summary>Gets whether <see cref="Capture"/> ran to its end. A job that fails leaves it false.</summary>
    public bool IsCaptured { get; private set; }

    /// <summary>Gets what the capture or the last encoding threw.</summary>
    public Exception? Error { get; private set; }

    /// <summary>Gets why the item waits for a later point instead of being written: what it adds to cannot be read.</summary>
    public StorageFailure Postponed { get; protected set; }

    /// <summary>Gets whether the blob is gone: the batch that held it failed, and cannot be read.</summary>
    public bool IsLost { get; private set; }

    /// <summary>Gets whether the item removes the blob of its key, instead of writing one.</summary>
    public virtual bool IsDeletion => false;

    /// <summary>Gets the number of entities in the item.</summary>
    public virtual int EntityCount => 0;

    /// <summary>Copies the state of the game, while the loop thread waits.</summary>
    [AllocatingWork("Runs only for what changed, at the save points that the game asks for and when it leaves memory; records are protobuf messages.")]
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

    /// <summary>Makes the blob, once; after a failure, the next call tries again.</summary>
    [AllocatingWork("Runs in the background, for what a save point or the cache writes; records are protobuf messages.")]
    public void Encode(CaptureTools tools, IStorageWorld storage)
    {
        lock (_lock)
        {
            if (_isEncoded || IsLost) return;
            try
            {
                Error = null;
                Postponed = StorageFailure.None;
                IMessage? record = IsDeletion ? null : Build(tools, storage);
                if (Postponed != StorageFailure.None) return;
                if (record is not null) _blob = tools.Records.Encode(record);
                _isEncoded = true;
                Before = null;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Error = exception;
            }
        }
    }

    /// <summary>Reads the record of the item, wherever its blob is, encoding it when no job did.</summary>
    /// <returns>The record, or <see langword="null"/> when the item stores none.</returns>
    /// <exception cref="StorageException">The record cannot be read.</exception>
    public T? Read<T>(CaptureTools tools, IStorageWorld storage, MessageParser<T> parser, Func<T, uint> formatVersion)
        where T : class, IMessage<T>
    {
        byte[]? blob;
        lock (_lock)
        {
            Encode(tools, storage);
            if (Postponed != StorageFailure.None) throw new StorageException(Postponed, $"The record '{Key}' of world '{storage.Name}' cannot be read: {Postponed}.");
            if (Error is StorageException known) throw new StorageException(known.Reason, known.Message, known);
            if (Error is { } error) throw new InvalidOperationException($"The record '{Key}' cannot be read: {error.Message}", error);
            blob = _blob ?? _layer?.Read(Key);
        }

        return blob is null ? null : tools.Records.Decode(blob, Key, storage.Name, parser, formatVersion);
    }

    /// <summary>Leaves the blob to the batch that holds it.</summary>
    internal void LeaveMemory(CacheLayer layer)
    {
        lock (_lock)
        {
            _layer = layer;
            _blob = null;
        }
    }

    /// <summary>Takes the blob back from a batch that failed.</summary>
    internal void ComeBack(CacheLayer layer)
    {
        lock (_lock)
        {
            if (_layer != layer) return;
            try
            {
                _blob = layer.Read(Key);
            }
            catch (StorageException exception)
            {
                Error = exception;
                IsLost = true;
            }

            _layer = null;
        }
    }

    protected virtual void CaptureCore(CaptureTools tools)
    {
    }

    /// <summary>Makes the record, from the copy; <see langword="null"/> for nothing to write.</summary>
    protected abstract IMessage? Build(CaptureTools tools, IStorageWorld storage);

    /// <summary>Reads the record that this item replaces.</summary>
    /// <exception cref="StorageException">Something is stored and cannot be read.</exception>
    protected T? ReadBefore<T>(CaptureTools tools, IStorageWorld storage, MessageParser<T> parser, Func<T, uint> formatVersion)
        where T : class, IMessage<T> =>
        Before is { } before ? before.Read(tools, storage, parser, formatVersion) : tools.Records.Read(storage, Key, parser, formatVersion);
}

/// <summary>A record made on the loop thread: the metadata of the world or of a dimension.</summary>
internal sealed class RecordItem(StorageKey key, IMessage record) : CapturedItem(key)
{
    protected override IMessage Build(CaptureTools tools, IStorageWorld storage) => record;
}

/// <summary>The removal of what the save holds under a key.</summary>
internal sealed class DeletionItem(StorageKey key) : CapturedItem(key)
{
    public override bool IsDeletion => true;

    protected override IMessage? Build(CaptureTools tools, IStorageWorld storage) => null;
}

/// <summary>The heights of a column of chunks of a terrain, and those that its generation gave, when it gave some.</summary>
internal sealed class ColumnItem(DimensionId dimension, int x, int z, int[] heights, int[] generated) : CapturedItem(SaveKeys.TerrainColumn(dimension, x, z))
{
    /// <summary>Tells whether a record holds the same heights.</summary>
    public bool IsIn(ColumnRecord record) => record.Heights.SequenceEqual(heights) && record.GeneratedHeights.SequenceEqual(generated);

    protected override IMessage Build(CaptureTools tools, IStorageWorld storage) =>
        new ColumnRecord { FormatVersion = SaveFormat.Version, Heights = { heights }, GeneratedHeights = { generated } };
}

/// <summary>The section of a save participant.</summary>
internal sealed class SectionItem(SaveParticipant participant, SaveDomain domain, Func<ByteString> serialize)
    : CapturedItem(StorageKey.Named(domain.Group, participant.Slot))
{
    public SaveParticipant Participant { get; } = participant;

    public SaveDomain Domain { get; } = domain;

    /// <summary>Gets what the participant threw: the section then stays as it was.</summary>
    public Exception? Fault { get; private set; }

    protected override IMessage? Build(CaptureTools tools, IStorageWorld storage)
    {
        ByteString data;
        try
        {
            data = serialize();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Fault = exception;

            // This item takes the place of the section until a point commits it: it must not hide it.
            return ReadBefore(tools, storage, Section.Parser, static r => r.FormatVersion);
        }

        return new Section
        {
            FormatVersion = SaveFormat.Version,
            Module = Participant.ModuleId,
            Name = Participant.Name,
            Version = Participant.Version,
            Data = data,
        };
    }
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
/// <param name="player">The player.</param>
/// <param name="world">The world of their entity, or <see langword="null"/> when none lives.</param>
/// <param name="ids">The persistent identifiers.</param>
/// <param name="kept">What the save knew of the player and this context could not use: the entity to write when none lives, with its dimension.</param>
internal sealed class PlayerItem(SavedPlayer player, EntityWorld? world, PersistentIds ids, PlayerRecord? kept = null) : EntityItem(SaveKeys.PlayerRecord(player.Id), ids)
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
        if (world is not null)
        {
            record.Entity = Write(tools, world, player.Entity, always: true);
        }
        else if (kept is not null)
        {
            record.Dimension = kept.Dimension;
            record.Entity = kept.Entity;
        }

        Record = record;
    }

    protected override IMessage? Build(CaptureTools tools, IStorageWorld storage) => Record;
}

/// <summary>What a capture copies of a chunk of the terrain.</summary>
internal sealed class ChunkCapture
{
    /// <summary>Gets the dimension of the terrain.</summary>
    public required DimensionId Dimension { get; init; }

    /// <summary>Gets the coordinate of the chunk.</summary>
    public required ChunkCoordinate Coordinate { get; init; }

    /// <summary>Gets the world of the entities.</summary>
    public required EntityWorld World { get; init; }

    /// <summary>Gets the terrain.</summary>
    public required Grid Terrain { get; init; }

    /// <summary>Gets the chunk, when it is in memory.</summary>
    public Chunk? Chunk { get; init; }

    /// <summary>Gets the blocks and the sections of modules, when the chunk left memory after they changed; <see langword="null"/> with no <see cref="Chunk"/> either for those of the save.</summary>
    public ChunkRecord? Blocks { get; init; }

    /// <summary>Gets what the save knows of the chunk in memory, or of the one that just left it.</summary>
    public TrackedChunk? Tracked { get; init; }

    /// <summary>Gets the persistent entities in the chunk.</summary>
    public EntityId[] Entities { get; init; } = [];

    /// <summary>Gets the identifiers of the entities that left the chunk, or <see langword="null"/>.</summary>
    public HashSet<ulong>? Left { get; init; }

    /// <summary>
    /// Gets whether only the blocks are copied, with what goes with them: the
    /// record keeps the entities that the save holds in the chunk, and the
    /// next point captures those that changed.
    /// </summary>
    public bool BlocksOnly { get; init; }
}

/// <summary>
/// A chunk of the terrain with the persistent entities in it. A chunk that
/// was loaded from the save, or found absent from it, is written whole. The
/// record of any other, and of one that a generator just made, is completed:
/// it keeps the blocks and the entities of the save that are not in memory.
/// </summary>
internal sealed class ChunkItem(ChunkCapture source, PersistentIds ids) : EntityItem(SaveKeys.TerrainChunk(source.Dimension, source.Coordinate), ids)
{
    private readonly List<EntityRecord> _entities = new(source.Entities.Length);
    private ChunkRecord? _blocks = source.Blocks;

    // Read now: the chunk may be loaded again before a job builds the record.
    private readonly bool _isWhole = source.Tracked is { IsFromSave: true } && !source.BlocksOnly;

    public DimensionId Dimension => source.Dimension;

    public ChunkCoordinate Coordinate => source.Coordinate;

    /// <summary>Gets the identifiers of the entities that left the chunk, or <see langword="null"/>.</summary>
    public HashSet<ulong>? Left => source.Left;

    /// <summary>Gets the exceptions of the modules that add to chunks, to charge to them on the loop thread.</summary>
    public List<(ModuleContext Module, Exception Exception)> ContributorFaults { get; } = [];

    /// <summary>Gets whether the save holds other blocks than those of the chunk in memory, which was never loaded: its blocks are not written.</summary>
    public bool IsInConflict { get; private set; }

    public override int EntityCount => _entities.Count;

    /// <summary>Counts the chunk as never handed to the save: if it is still in memory, the next point writes it.</summary>
    public void Forget()
    {
        if (source.Tracked is { } tracked) tracked.IsNew = true;
    }

    /// <summary>Tells whether an entity that the save held in the chunk is no longer there, once captured.</summary>
    public bool HasLost(ulong persistentId) => source.Left?.Contains(persistentId) == true && _entities.TrueForAll(e => e.PersistentId != persistentId);

    protected override void CaptureCore(CaptureTools tools)
    {
        if (source.Chunk is not null) _blocks = tools.WriteChunk(source.Terrain, source.Chunk, ContributorFaults);
        foreach (EntityId entity in source.Entities)
        {
            if (Write(tools, source.World, entity, always: false) is { } record) _entities.Add(record);
        }
    }

    protected override IMessage? Build(CaptureTools tools, IStorageWorld storage)
    {
        ChunkRecord? before = null;
        if (_blocks is null || !_isWhole)
        {
            try
            {
                before = ReadBefore(tools, storage, ChunkRecord.Parser, static r => r.FormatVersion);
            }
            catch (StorageException exception) when (exception.Reason is not (StorageFailure.IOError or StorageFailure.AccessDenied))
            {
                // The stored chunk is damaged, or newer than this engine: writing over it would lose its blocks.
                Postponed = exception.Reason;
                return null;
            }
        }

        ChunkRecord? blocks = _blocks;
        if (blocks is not null && source.Tracked is { IsFromSave: false } tracked)
        {
            // A batch made the chunk without loading it: the save may hold it already.
            IsInConflict = before is { Voxel.IsEmpty: false } && !tracked.IsWritten;
            if (IsInConflict) blocks = before;
            else tracked.IsWritten = true;
        }

        blocks ??= before;
        var record = new ChunkRecord { FormatVersion = SaveFormat.Version };
        if (blocks is not null)
        {
            record.Voxel = blocks.Voxel;
            record.BlockStates.Add(blocks.BlockStates);
            record.Sections.Add(blocks.Sections);
        }

        // With the blocks of the context come the sections of its modules; those of absent modules follow them.
        if (_blocks is not null && ReferenceEquals(blocks, _blocks)) record.Sections.Add(source.Tracked?.Sections ?? []);
        IEnumerable<EntityRecord> entities = _entities;
        if (!_isWhole && before is not null)
        {
            HashSet<ulong> here = [.. _entities.Select(e => e.PersistentId)];
            entities = entities.Concat(before.Entities.Where(e => !here.Contains(e.PersistentId) && source.Left?.Contains(e.PersistentId) != true));
        }

        record.Entities.Add(entities.OrderBy(static e => e.PersistentId));
        return before is null && blocks is null && record.Entities.Count == 0 ? null : record;
    }
}

/// <summary>A save point once captured: what its jobs encode, write, and commit while the game goes on.</summary>
/// <param name="layer">The layer that the point commits, or <see langword="null"/> when the capture failed.</param>
/// <param name="items">The items of the point, what left memory since the last one included.</param>
/// <param name="tick">The tick captured.</param>
/// <param name="started">When the capture started.</param>
internal sealed class SavePointWork(CacheLayer? layer, List<CapturedItem> items, ulong tick, long started)
{
    /// <summary>Gets the items of the point, what left memory since the last one and what an earlier point failed to write included.</summary>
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

    /// <summary>Gets how long the point took, once <see cref="Finish"/> ran.</summary>
    public TimeSpan Duration { get; private set; }

    /// <summary>Writes the blobs in one batch and commits it, in a job. The committed data does not change when it fails.</summary>
    [AllocatingWork("Runs in the background, once per save point; storage backends allocate.")]
    public void Commit()
    {
        try
        {
            layer!.Commit(Items);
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
        bool succeeded = Error is null;
        return new SavePointResult
        {
            Succeeded = succeeded,
            Failure = (cause as StorageException)?.Reason ?? StorageFailure.None,
            Message = Error?.Message,
            Tick = Tick,
            FreezeDuration = FreezeDuration,
            Duration = Duration,
            Chunks = Items.Count(item => item is ChunkItem or GridChunkItem),
            Grids = Items.Count(item => item is GridItem),
            Entities = Items.Sum(item => item.EntityCount),
            Players = Items.Count(item => item is PlayerItem),
            Sections = Items.Count(item => item is SectionItem { Fault: null }),
            BytesWritten = succeeded ? layer?.BytesWritten ?? 0 : 0,
        };
    }
}

/// <summary>Copies the state of the game into the items of a point, while the loop thread waits.</summary>
internal readonly struct CaptureJob(List<CapturedItem> items, CaptureTools tools) : IJobFor
{
    public void Execute(int index) => items[index].Capture(tools);
}

/// <summary>Writes and commits a point in the background.</summary>
internal readonly struct CommitJob(SavePointWork work) : IJob
{
    public void Execute() => work.Commit();
}
