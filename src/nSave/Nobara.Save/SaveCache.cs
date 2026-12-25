// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;
using Nobara.Core;
using Nobara.Core.Jobs;

namespace Nobara.Save;

/// <summary>
/// What left memory or was generated since the last save point, kept in the
/// batch that the next point commits: a chunk or a player read again before that point is
/// read from here first, and after a crash nothing of it exists. A point
/// seals the layer it commits; what is written meanwhile goes to a new one,
/// for the point after.
/// </summary>
/// <remarks>
/// The loop thread adds items and seals layers; any thread reads. The batch
/// of a layer is written by one chain of background jobs, which the commit of
/// the point ends: batches are never open two at a time.
/// </remarks>
internal sealed class SaveCache(ModuleContext context, CaptureTools tools, IStorageWorld storage)
{
    private readonly Lock _gate = new();
    private readonly ReaderWriterLockSlim _readers = new();
    private readonly List<CapturedItem> _unwritten = [];
    private CacheLayer _current = new(storage, tools);
    private CacheLayer? _sealed;
    private JobHandle _tail;
    private bool _isClosed;

    /// <summary>Gets the layer that the next point commits.</summary>
    public CacheLayer Current => _current;

    /// <summary>Adds an item, in the place of the one of the same key. Call it on the loop thread.</summary>
    /// <param name="item">The item, captured.</param>
    /// <param name="writeNow">Whether <see cref="Flush"/> writes it, so that it leaves memory, rather than the commit of the next point.</param>
    public void Add(CapturedItem item, bool writeNow)
    {
        lock (_gate)
        {
            item.Before = Find(item.Key);
            _current.Items[item.Key] = item;
        }

        if (writeNow) _unwritten.Add(item);
    }

    /// <summary>Schedules the writing of the items added since the last call.</summary>
    public void Flush()
    {
        if (_unwritten.Count == 0) return;
        CapturedItem[] items = [.. _unwritten];
        _unwritten.Clear();
        JobHandle encoded = Encode(items);
        _tail = context.Jobs.Schedule(new WriteItemsJob(_current, items), context.Jobs.Combine([encoded, _tail]), JobPriority.Background);
    }

    /// <summary>Takes the current layer for a point, and starts the next one.</summary>
    /// <returns>The layer, for <see cref="Commit"/>.</returns>
    public CacheLayer Seal()
    {
        Flush();
        lock (_gate)
        {
            _sealed = _current;
            _current = new CacheLayer(storage, tools);
            return _sealed;
        }
    }

    /// <summary>Schedules the encoding of the items of a point, then its commit, behind the writes under way.</summary>
    public JobHandle Commit(SavePointWork work)
    {
        JobHandle encoded = Encode([.. work.Items]);
        _tail = context.Jobs.Schedule(new CommitJob(work), context.Jobs.Combine([encoded, _tail]), JobPriority.Background);
        return _tail;
    }

    /// <summary>Takes back what the batch of the sealed layer holds, once the jobs of its point are done and did not commit it, even those that never ran.</summary>
    public void TakeBack() => _sealed?.TakeBack();

    /// <summary>Finds an item that no point committed yet. Call it on the loop thread.</summary>
    public CapturedItem? FindItem(in StorageKey key)
    {
        lock (_gate) return Find(key);
    }

    /// <summary>Ends the point of the sealed layer: what it did not commit goes with the next one, unless something newer does.</summary>
    /// <param name="keep">Tells which items wait for the next point.</param>
    public void Release(Predicate<CapturedItem> keep)
    {
        lock (_gate)
        {
            if (_sealed is null) return;
            foreach (CapturedItem item in _sealed.Items.Values)
            {
                if (keep(item)) _current.Items.TryAdd(item.Key, item);
            }

            _sealed = null;
        }
    }

    /// <summary>Keeps the world open for the reads of a thread that is not the loop thread.</summary>
    /// <returns><see langword="false"/> when the world is closed; otherwise, call <see cref="ExitRead"/>.</returns>
    public bool TryEnterRead()
    {
        _readers.EnterReadLock();
        if (!_isClosed) return true;
        _readers.ExitReadLock();
        return false;
    }

    /// <summary>Ends what <see cref="TryEnterRead"/> started.</summary>
    public void ExitRead() => _readers.ExitReadLock();

    /// <summary>Reads the newest record of a key: in the cache, then in the committed data.</summary>
    /// <returns>The record, or <see langword="null"/> when the key holds none.</returns>
    /// <exception cref="StorageException">Something is stored and cannot be read.</exception>
    public T? Read<T>(in StorageKey key, MessageParser<T> parser, Func<T, uint> formatVersion)
        where T : class, IMessage<T>
    {
        CapturedItem? item;
        lock (_gate) item = Find(key);
        return item is null ? tools.Records.Read(storage, key, parser, formatVersion) : item.Read(tools, storage, parser, formatVersion);
    }

    /// <summary>Waits for the writes under way, then throws away what no point committed. The world can be closed then.</summary>
    public void Close()
    {
        _tail.Complete();
        _readers.EnterWriteLock();
        try
        {
            _isClosed = true;
            _current.Abandon();
            _sealed?.Abandon();
        }
        finally
        {
            _readers.ExitWriteLock();
        }
    }

    private JobHandle Encode(CapturedItem[] items) =>
        context.Jobs.ScheduleFor(new EncodeJob(items, tools, storage), items.Length, batchSize: 4, default(JobHandle), JobPriority.Background);

    private CapturedItem? Find(in StorageKey key) =>
        _current.Items.TryGetValue(key, out CapturedItem? item) || (_sealed is not null && _sealed.Items.TryGetValue(key, out item)) ? item : null;
}

/// <summary>
/// The items of one save point, by key, and the batch that receives them. An
/// item leaves memory once the batch holds it. When the batch fails, such as
/// on a full medium, its items come back to memory, and the commit of the
/// point tries again with a new batch.
/// </summary>
internal sealed class CacheLayer(IStorageWorld storage, CaptureTools tools)
{
    private readonly Lock _batchLock = new();
    private readonly List<CapturedItem> _written = [];
    private IStorageBatch? _batch;
    private bool _isCommitted;
    private bool _writesAtCommit;
    private Exception? _error;

    /// <summary>Gets the newest item of each key; the loop thread changes it, under the gate of the cache.</summary>
    public Dictionary<StorageKey, CapturedItem> Items { get; } = [];

    /// <summary>Gets the bytes given to the batch.</summary>
    public long BytesWritten { get; private set; }

    /// <summary>Takes what made the batch fail before the commit of the point, once.</summary>
    public Exception? TakeError() => Interlocked.Exchange(ref _error, null);

    /// <summary>Writes items in the batch, in a job; a failure leaves them in memory.</summary>
    [AllocatingWork("Runs in the background, when chunks or players leave memory; storage backends allocate.")]
    public void Write(CapturedItem[] items)
    {
        if (_writesAtCommit) return;
        bool done = false;
        try
        {
            foreach (CapturedItem item in items) Write(item);
            done = true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Volatile.Write(ref _error, exception);
        }
        finally
        {
            if (!done) TakeBack();
        }
    }

    /// <summary>Writes what the batch lacks, and commits it. Nothing is committed when it throws.</summary>
    public void Commit(List<CapturedItem> items)
    {
        bool done = false;
        try
        {
            foreach (CapturedItem item in items)
            {
                // Anything that cannot be written would leave a hole in the point.
                if (item.Error is { } error) throw new InvalidOperationException($"The record '{item.Key}' cannot be written: {error.Message}", error);
            }

            foreach (CapturedItem item in items) Write(item);
            lock (_batchLock)
            {
                _batch?.Commit();
                _batch?.Dispose();
                _batch = null;
                _isCommitted = true;
            }

            done = true;
        }
        finally
        {
            if (!done) TakeBack();
        }
    }

    /// <summary>Reads a blob that the batch holds, or held when it was committed.</summary>
    /// <exception cref="StorageException">The blob cannot be read.</exception>
    public byte[] Read(in StorageKey key)
    {
        lock (_batchLock)
        {
            return tools.Records.ReadBlob(storage, _isCommitted ? null : _batch, key)
                ?? throw new StorageException(StorageFailure.Corrupted, $"The record '{key}' of world '{storage.Name}' is no longer in the cache.");
        }
    }

    /// <summary>Throws the batch away.</summary>
    public void Abandon()
    {
        lock (_batchLock)
        {
            _batch?.Dispose();
            _batch = null;
        }
    }

    private void Write(CapturedItem item)
    {
        if (item.IsDeletion)
        {
            // Writing it twice does no harm: the batch reads as if the key held nothing.
            lock (_batchLock)
            {
                _batch ??= storage.OpenBatch();
                _batch.Delete(item.Key);
            }

            return;
        }

        if (item.Blob is not { } blob) return;
        lock (_batchLock)
        {
            _batch ??= storage.OpenBatch();
            _batch.Write(item.Key, blob);
        }

        BytesWritten += blob.Length;
        _written.Add(item);
        item.LeaveMemory(this);
    }

    /// <summary>Gives the items their blobs back, and throws the batch away: it would keep the next one from being committed.</summary>
    public void TakeBack()
    {
        if (_isCommitted) return;
        _writesAtCommit = true;
        foreach (CapturedItem item in _written) item.ComeBack(this);
        _written.Clear();
        BytesWritten = 0;
        Abandon();
    }
}

/// <summary>Encodes items in the background.</summary>
internal readonly struct EncodeJob(CapturedItem[] items, CaptureTools tools, IStorageWorld storage) : IJobFor
{
    public void Execute(int index) => items[index].Encode(tools, storage);
}

/// <summary>Writes what left memory in the batch of the next point, in the background.</summary>
internal readonly struct WriteItemsJob(CacheLayer layer, CapturedItem[] items) : IJob
{
    public void Execute() => layer.Write(items);
}
