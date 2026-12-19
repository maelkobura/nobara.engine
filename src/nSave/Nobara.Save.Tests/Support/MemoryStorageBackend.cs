// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;

namespace Nobara.Save.Tests.Support;

/// <summary>
/// A storage backend in memory, for the tests only: it shows that the
/// contract assumes no file. A crash is simulated by <see cref="Crash"/>,
/// which drops a world without closing it.
/// </summary>
/// <param name="maxBlobSize">The largest blob.</param>
public sealed class MemoryStorageBackend(long maxBlobSize = MemoryStorageBackend.DefaultMaxBlobSize) : IStorageBackend
{
    /// <summary>The largest blob by default: 64 MiB.</summary>
    public const long DefaultMaxBlobSize = 64L << 20;

    private readonly long _maxBlobSize = maxBlobSize;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, WorldData> _worlds = new(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc/>
    public string Name => "memory";

    /// <summary>Gets or sets the room left, which a test lowers to fill the medium; <see langword="null"/> for unknown.</summary>
    public long? AvailableSpace { get; set; }

    /// <inheritdoc/>
    public IReadOnlyList<string> ListWorlds()
    {
        lock (_gate)
        {
            return _worlds.Values.Select(world => world.Name).ToArray();
        }
    }

    /// <inheritdoc/>
    public bool WorldExists(string name)
    {
        WorldNames.Check(name);
        lock (_gate)
        {
            return _worlds.ContainsKey(name);
        }
    }

    /// <inheritdoc/>
    public IStorageWorld CreateWorld(string name)
    {
        WorldNames.Check(name);
        lock (_gate)
        {
            if (_worlds.ContainsKey(name))
            {
                throw new StorageException(StorageFailure.WorldExists, $"World '{name}' exists already.");
            }

            var data = new WorldData(name) { IsOpen = true };
            _worlds.Add(name, data);
            return new MemoryWorld(this, data);
        }
    }

    /// <inheritdoc/>
    public IStorageWorld OpenWorld(string name)
    {
        WorldNames.Check(name);
        lock (_gate)
        {
            if (!_worlds.TryGetValue(name, out WorldData? data))
            {
                throw new StorageException(StorageFailure.WorldNotFound, $"World '{name}' does not exist.");
            }

            if (data.IsOpen)
            {
                throw new StorageException(StorageFailure.WorldLocked, $"World '{name}' is open already.");
            }

            data.IsOpen = true;
            return new MemoryWorld(this, data);
        }
    }

    /// <inheritdoc/>
    public void DeleteWorld(string name)
    {
        WorldNames.Check(name);
        lock (_gate)
        {
            if (!_worlds.TryGetValue(name, out WorldData? data))
            {
                throw new StorageException(StorageFailure.WorldNotFound, $"World '{name}' does not exist.");
            }

            if (data.IsOpen)
            {
                throw new StorageException(StorageFailure.WorldLocked, $"World '{name}' is open.");
            }

            _worlds.Remove(name);
        }
    }

    /// <summary>Simulates a crash of the process that holds a world: its open batches vanish, and it closes without anything else.</summary>
    /// <param name="world">A world of this backend.</param>
    public void Crash(IStorageWorld world)
    {
        var memory = (MemoryWorld)world;
        lock (_gate)
        {
            memory.Crash();
        }
    }

    /// <summary>Copies what is committed in a world, open or not, over another one that is closed.</summary>
    /// <param name="source">The name of the world.</param>
    /// <param name="target">The name of the copy, which is replaced when it exists.</param>
    public void Copy(string source, string target)
    {
        lock (_gate)
        {
            WorldData from = _worlds[source];
            var copy = new WorldData(target);
            foreach ((string path, StorageGroup group) in from.Groups) copy.Groups.Add(path, group);
            foreach ((StorageKey key, byte[] blob) in from.Blobs) copy.Blobs.Add(key, blob);
            _worlds[target] = copy;
        }
    }

    private sealed class WorldData(string name)
    {
        public string Name { get; } = name;

        public bool IsOpen { get; set; }

        /// <summary>Gets the group stored at each path, committed or written by a batch.</summary>
        public Dictionary<string, StorageGroup> Groups { get; } = new(StringComparer.Ordinal);

        public Dictionary<StorageKey, byte[]> Blobs { get; } = [];
    }

    private sealed class MemoryWorld(MemoryStorageBackend owner, WorldData stored) : IStorageWorld
    {
        private readonly MemoryStorageBackend backend = owner;
        private readonly WorldData data = stored;
        private readonly List<MemoryBatch> _batches = [];
        private bool _closed;

        public string Name => data.Name;

        public StorageLimits Limits => new(backend._maxBlobSize, backend.AvailableSpace);

        public StorageRead Read(in StorageKey key, IBufferWriter<byte> destination)
        {
            ArgumentNullException.ThrowIfNull(destination);
            lock (backend._gate)
            {
                CheckOpen();
                return ReadCommitted(key, destination, 0);
            }
        }

        public void Read(ReadOnlySpan<StorageKey> keys, Span<StorageRead> results, IBufferWriter<byte> destination)
        {
            ArgumentNullException.ThrowIfNull(destination);
            if (results.Length < keys.Length)
            {
                throw new ArgumentException("There are fewer results than keys.", nameof(results));
            }

            lock (backend._gate)
            {
                CheckOpen();
                int offset = 0;
                for (int i = 0; i < keys.Length; i++)
                {
                    results[i] = ReadCommitted(keys[i], destination, offset);
                    offset += results[i].Length;
                }
            }
        }

        public IReadOnlyList<StorageGroup> ListGroups()
        {
            lock (backend._gate)
            {
                CheckOpen();
                return data.Blobs.Keys.Select(key => key.Group).Distinct().ToArray();
            }
        }

        public IReadOnlyList<StorageKey> ListSlots(StorageGroup group)
        {
            lock (backend._gate)
            {
                CheckOpen();
                if (Mismatch(group) is { } failure)
                {
                    throw failure;
                }

                return data.Blobs.Keys.Where(key => key.Group == group).OrderBy(key => key.Index).ThenBy(key => key.Name, StringComparer.Ordinal).ToArray();
            }
        }

        public IStorageBatch OpenBatch()
        {
            lock (backend._gate)
            {
                CheckOpen();
                var batch = new MemoryBatch(this);
                _batches.Add(batch);
                return batch;
            }
        }

        public void Dispose()
        {
            lock (backend._gate)
            {
                if (_closed)
                {
                    return;
                }

                foreach (MemoryBatch batch in _batches.ToArray())
                {
                    batch.Abandon();
                }

                Close();
            }
        }

        public void Crash() => Dispose();

        private void Close()
        {
            _closed = true;
            data.IsOpen = false;
        }

        private void CheckOpen() => ObjectDisposedException.ThrowIf(_closed, this);

        private StorageException? Mismatch(StorageGroup group) =>
            data.Groups.TryGetValue(group.Path, out StorageGroup stored) && stored != group
                ? new StorageException(StorageFailure.GroupMismatch, $"Group '{group}' is stored as '{stored}'.")
                : null;

        private StorageRead ReadCommitted(in StorageKey key, IBufferWriter<byte> destination, int offset)
        {
            if (Mismatch(key.Group) is not null)
            {
                return StorageRead.Failed(StorageFailure.GroupMismatch);
            }

            return data.Blobs.TryGetValue(key, out byte[]? blob) ? Copy(blob, destination, offset) : StorageRead.Absent;
        }

        private static StorageRead Copy(byte[] blob, IBufferWriter<byte> destination, int offset)
        {
            blob.CopyTo(destination.GetSpan(blob.Length));
            destination.Advance(blob.Length);
            return StorageRead.Found(offset, blob.Length);
        }

        private sealed class MemoryBatch(MemoryWorld world) : IStorageBatch
        {
            private readonly Dictionary<StorageKey, byte[]?> _changes = [];
            private long _size;
            private bool _released;

            public bool IsOpen { get; private set; } = true;

            public StorageFailure Failure { get; private set; }

            private Lock Gate => world.backend._gate;

            public void Write(in StorageKey key, ReadOnlySpan<byte> blob)
            {
                lock (Gate)
                {
                    CheckOpen();
                    if (blob.Length > world.backend._maxBlobSize)
                    {
                        throw Fail(StorageFailure.BlobTooLarge, $"A blob of {blob.Length} bytes is larger than {world.backend._maxBlobSize} bytes.");
                    }

                    if (world.backend.AvailableSpace is { } space && _size + blob.Length > space)
                    {
                        throw Fail(StorageFailure.OutOfSpace, "The memory backend has no room left.");
                    }

                    Claim(key.Group);
                    _size += blob.Length;
                    _changes[key] = blob.ToArray();
                }
            }

            public void Delete(in StorageKey key)
            {
                lock (Gate)
                {
                    CheckOpen();
                    Claim(key.Group);
                    _changes[key] = null;
                }
            }

            public StorageRead Read(in StorageKey key, IBufferWriter<byte> destination)
            {
                ArgumentNullException.ThrowIfNull(destination);
                lock (Gate)
                {
                    if (_released)
                    {
                        throw new InvalidOperationException("The batch is committed or abandoned.");
                    }

                    if (world.Mismatch(key.Group) is null && _changes.TryGetValue(key, out byte[]? blob))
                    {
                        return blob is null ? StorageRead.Absent : Copy(blob, destination, 0);
                    }

                    return world.ReadCommitted(key, destination, 0);
                }
            }

            public void Commit()
            {
                lock (Gate)
                {
                    CheckOpen();
                    if (world._batches[0] != this)
                    {
                        throw new InvalidOperationException("A batch opened before this one is still open: batches are committed in the order in which they were opened.");
                    }

                    foreach ((StorageKey key, byte[]? blob) in _changes)
                    {
                        if (blob is null)
                        {
                            world.data.Blobs.Remove(key);
                        }
                        else
                        {
                            world.data.Blobs[key] = blob;
                        }
                    }

                    Release();
                }
            }

            public void Abandon()
            {
                lock (Gate)
                {
                    Release();
                }
            }

            public void Dispose() => Abandon();

            public void Close()
            {
                IsOpen = false;
                world._batches.Remove(this);
            }

            private void Release()
            {
                Close();
                _released = true;
                _changes.Clear();
            }

            private void Claim(StorageGroup group)
            {
                if (world.Mismatch(group) is { } failure)
                {
                    Fail(failure.Reason, failure.Message);
                    throw failure;
                }

                world.data.Groups[group.Path] = group;
            }

            private StorageException Fail(StorageFailure reason, string message)
            {
                Failure = reason;
                Close();
                return new StorageException(reason, message);
            }

            private void CheckOpen()
            {
                world.CheckOpen();
                if (!IsOpen)
                {
                    throw new InvalidOperationException(Failure == StorageFailure.None ? "The batch is committed or abandoned." : $"The batch failed: {Failure}.");
                }
            }
        }
    }
}
