// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;

namespace Nobara.Save.Tests.Support;

/// <summary>
/// A backend that a test can stop before it writes, to see the game run
/// during a save point, and whose writes a test can make fail. It counts the
/// commits, and leaves the rest to another backend.
/// </summary>
/// <param name="inner">The backend that stores the worlds.</param>
public sealed class GatedBackend(IStorageBackend inner) : IStorageBackend
{
    private readonly ManualResetEventSlim _gate = new(initialState: true);
    private int _commits;
    private volatile bool _once;

    /// <inheritdoc/>
    public string Name => inner.Name;

    /// <summary>Gets or sets why writes fail; <see cref="StorageFailure.None"/> for writes that succeed.</summary>
    public StorageFailure FailWrites { get; set; }

    /// <summary>Gets or sets why reads of the committed data fail; <see cref="StorageFailure.None"/> for reads that succeed.</summary>
    public StorageFailure FailReads { get; set; }

    /// <summary>Gets or sets whether the next batch runs out of memory, which fails the job that opens it.</summary>
    public bool ExhaustMemory { get; set; }

    /// <summary>Gets the number of batches committed.</summary>
    public int Commits => Volatile.Read(ref _commits);

    /// <summary>Gets the keys that the last batch wrote, committed or not.</summary>
    public List<StorageKey> LastKeys { get; private set; } = [];

    /// <summary>Makes the next batches wait for <see cref="Open"/>.</summary>
    public void Close() => _gate.Reset();

    /// <summary>Lets batches go on.</summary>
    public void Open() => _gate.Set();

    /// <summary>Lets one batch go on, then waits again: the next point may start in the frame that ends the first one.</summary>
    public void OpenOnce()
    {
        _once = true;
        _gate.Set();
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> ListWorlds() => inner.ListWorlds();

    /// <inheritdoc/>
    public bool WorldExists(string name) => inner.WorldExists(name);

    /// <inheritdoc/>
    public IStorageWorld CreateWorld(string name) => new World(this, inner.CreateWorld(name));

    /// <inheritdoc/>
    public IStorageWorld OpenWorld(string name) => new World(this, inner.OpenWorld(name));

    /// <inheritdoc/>
    public void DeleteWorld(string name) => inner.DeleteWorld(name);

    private sealed class World(GatedBackend owner, IStorageWorld world) : IStorageWorld
    {
        public string Name => world.Name;

        public StorageLimits Limits => world.Limits;

        public StorageRead Read(in StorageKey key, IBufferWriter<byte> destination) =>
            owner.FailReads == StorageFailure.None ? world.Read(key, destination) : StorageRead.Failed(owner.FailReads);

        public void Read(ReadOnlySpan<StorageKey> keys, Span<StorageRead> results, IBufferWriter<byte> destination) => world.Read(keys, results, destination);

        public IReadOnlyList<StorageGroup> ListGroups() => world.ListGroups();

        public IReadOnlyList<StorageKey> ListSlots(StorageGroup group) => world.ListSlots(group);

        public IStorageBatch OpenBatch()
        {
            if (!owner._gate.Wait(TimeSpan.FromSeconds(20))) throw new TimeoutException("The test did not open the gate.");
            if (owner._once)
            {
                owner._once = false;
                owner._gate.Reset();
            }

            if (owner.ExhaustMemory) throw new OutOfMemoryException("An exhausted memory simulated by a test.");
            owner.LastKeys = [];
            return new Batch(owner, world.OpenBatch());
        }

        public void Dispose() => world.Dispose();
    }

    /// <summary>A batch that fails when the test asks for it; what it wrote then stays readable, as the contract says.</summary>
    private sealed class Batch(GatedBackend owner, IStorageBatch batch) : IStorageBatch
    {
        private readonly Dictionary<StorageKey, byte[]> _written = [];
        private StorageFailure _failure;

        public bool IsOpen => batch.IsOpen;

        public StorageFailure Failure => _failure != StorageFailure.None ? _failure : batch.Failure;

        public void Write(in StorageKey key, ReadOnlySpan<byte> blob)
        {
            if (_failure == StorageFailure.None && owner.FailWrites != StorageFailure.None)
            {
                _failure = owner.FailWrites;
                batch.Abandon();
                throw new StorageException(_failure, "A failure simulated by a test.");
            }

            batch.Write(key, blob);
            lock (owner.LastKeys) owner.LastKeys.Add(key);
            _written[key] = blob.ToArray();
        }

        public void Delete(in StorageKey key) => batch.Delete(key);

        public StorageRead Read(in StorageKey key, IBufferWriter<byte> destination)
        {
            if (_failure == StorageFailure.None) return batch.Read(key, destination);
            if (!_written.TryGetValue(key, out byte[]? blob)) return StorageRead.Absent;
            destination.Write(blob);
            return StorageRead.Found(0, blob.Length);
        }

        public void Commit()
        {
            batch.Commit();
            Interlocked.Increment(ref owner._commits);
        }

        public void Abandon() => batch.Abandon();

        public void Dispose() => batch.Dispose();
    }
}
