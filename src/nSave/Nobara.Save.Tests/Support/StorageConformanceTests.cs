// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;

namespace Nobara.Save.Tests.Support;

/// <summary>
/// The conformance suite of the storage contract: reads, writes, batches,
/// groups, worlds, and limits. Every backend runs it, by a test class that
/// derives from it and creates the backend.
/// </summary>
/// <remarks>
/// A crash cannot be simulated in the same way on every medium: each backend
/// checks recovery after a crash, at every step of a commit, in its own
/// tests. The suite checks what a commit over several groups leaves.
/// </remarks>
public abstract class StorageConformanceTests
{
    /// <summary>The largest blob of the backends the suite creates.</summary>
    protected const long MaxBlobSize = 1 << 20;

    private static readonly StorageGroup Region = StorageGroup.Indexed("dimensions/overworld/terrain/0.0.0", 512);
    private static readonly StorageGroup Players = StorageGroup.Named("players");
    private static readonly StorageGroup World = StorageGroup.Named("world");

    /// <summary>Creates a backend whose largest blob is <paramref name="maxBlobSize"/> bytes.</summary>
    /// <param name="maxBlobSize">The largest blob.</param>
    /// <returns>The backend, with no world.</returns>
    protected abstract IStorageBackend CreateBackend(long maxBlobSize = MaxBlobSize);

    [Fact]
    public void CreatesListsAndDeletesWorlds()
    {
        IStorageBackend backend = CreateBackend();
        Assert.Empty(backend.ListWorlds());

        backend.CreateWorld("Alpha").Dispose();
        backend.CreateWorld("beta 2").Dispose();

        Assert.Equal(["Alpha", "beta 2"], backend.ListWorlds().Order(StringComparer.Ordinal));
        Assert.True(backend.WorldExists("ALPHA"));
        backend.DeleteWorld("alpha");
        Assert.False(backend.WorldExists("Alpha"));
        Assert.Equal(["beta 2"], backend.ListWorlds());
    }

    [Fact]
    public void RefusesWorldsWithNamedReasons()
    {
        IStorageBackend backend = CreateBackend();
        backend.CreateWorld("Alpha").Dispose();

        Assert.Equal(StorageFailure.WorldExists, Assert.Throws<StorageException>(() => backend.CreateWorld("alpha")).Reason);
        Assert.Equal(StorageFailure.WorldNotFound, Assert.Throws<StorageException>(() => backend.OpenWorld("Gamma")).Reason);
        Assert.Equal(StorageFailure.WorldNotFound, Assert.Throws<StorageException>(() => backend.DeleteWorld("Gamma")).Reason);
        foreach (string name in new[] { "", "a/b", "..", "CON", "nul.txt", " lead", "trail.", "é" })
        {
            Assert.Equal(StorageFailure.InvalidWorldName, Assert.Throws<StorageException>(() => backend.CreateWorld(name)).Reason);
        }
    }

    [Fact]
    public void OpensAWorldForOneUserAtATime()
    {
        IStorageBackend backend = CreateBackend();
        IStorageWorld world = backend.CreateWorld("Alpha");

        Assert.Equal(StorageFailure.WorldLocked, Assert.Throws<StorageException>(() => backend.OpenWorld("Alpha")).Reason);
        Assert.Equal(StorageFailure.WorldLocked, Assert.Throws<StorageException>(() => backend.DeleteWorld("Alpha")).Reason);

        world.Dispose();
        using IStorageWorld again = backend.OpenWorld("Alpha");
        Assert.Equal("Alpha", again.Name);
    }

    [Fact]
    public void KeepsABatchApartUntilItIsCommitted()
    {
        using IStorageWorld world = CreateBackend().CreateWorld("Alpha");
        StorageKey key = StorageKey.Indexed(Region, 7);
        var buffer = new ArrayBufferWriter<byte>();

        IStorageBatch batch = world.OpenBatch();
        batch.Write(key, Bytes(1, 2, 3));

        Assert.Equal(StorageReadStatus.Absent, world.Read(key, buffer).Status);
        Assert.Equal([1, 2, 3], ReadBytes(batch, key));
        Assert.Empty(world.ListGroups());

        batch.Commit();

        Assert.False(batch.IsOpen);
        Assert.Equal([1, 2, 3], ReadBytes(world, key));
        Assert.Equal([Region], world.ListGroups());
    }

    [Fact]
    public void RoundTripsNamedIndexedAndEmptyBlobs()
    {
        using IStorageWorld world = CreateBackend().CreateWorld("Alpha");
        StorageKey named = StorageKey.Named(Players, "7f3c1a52-1d7e-4a51-9a61-3c2f9f1b8d10");
        StorageKey indexed = StorageKey.Indexed(Region, 511);
        StorageKey empty = StorageKey.Named(World, "empty");

        Commit(world, batch =>
        {
            batch.Write(named, Bytes(9, 8, 7));
            batch.Write(indexed, Bytes(4));
            batch.Write(empty, []);
        });

        Assert.Equal([9, 8, 7], ReadBytes(world, named));
        Assert.Equal([4], ReadBytes(world, indexed));
        StorageRead read = world.Read(empty, new ArrayBufferWriter<byte>());
        Assert.Equal(StorageReadStatus.Found, read.Status);
        Assert.Equal(0, read.Length);
        Assert.Equal(StorageReadStatus.Absent, world.Read(StorageKey.Indexed(Region, 0), new ArrayBufferWriter<byte>()).Status);
        Assert.Equal(StorageReadStatus.Absent, world.Read(StorageKey.Named(StorageGroup.Named("nowhere"), "x"), new ArrayBufferWriter<byte>()).Status);
    }

    [Fact]
    public void RoundTripsALargeBlob()
    {
        using IStorageWorld world = CreateBackend().CreateWorld("Alpha");
        byte[] blob = Random(200_003, seed: 1);
        StorageKey key = StorageKey.Named(World, "large");

        Commit(world, batch => batch.Write(key, blob));

        Assert.Equal(blob, ReadBytes(world, key));
    }

    [Fact]
    public void RoundTripsEverySlotOfAGroupAndListsThem()
    {
        IStorageBackend backend = CreateBackend();
        using (IStorageWorld world = backend.CreateWorld("Alpha"))
        {
            Commit(world, batch =>
            {
                for (int slot = Region.SlotCount - 1; slot >= 0; slot--)
                {
                    batch.Write(StorageKey.Indexed(Region, slot), Random(slot * 7 % 300, seed: slot));
                }
            });
        }

        using IStorageWorld reopened = backend.OpenWorld("Alpha");
        IReadOnlyList<StorageKey> slots = reopened.ListSlots(Region);
        Assert.Equal(Enumerable.Range(0, Region.SlotCount), slots.Select(key => key.Index));
        for (int slot = 0; slot < Region.SlotCount; slot++)
        {
            Assert.Equal(Random(slot * 7 % 300, seed: slot), ReadBytes(reopened, StorageKey.Indexed(Region, slot)));
        }
    }

    [Fact]
    public void ListsNamedSlotsInOrdinalOrder()
    {
        using IStorageWorld world = CreateBackend().CreateWorld("Alpha");
        Commit(world, batch =>
        {
            batch.Write(StorageKey.Named(World, "b"), Bytes(1));
            batch.Write(StorageKey.Named(World, "B"), Bytes(2));
            batch.Write(StorageKey.Named(World, "a.long name"), Bytes(3));
        });

        Assert.Equal(["B", "a.long name", "b"], world.ListSlots(World).Select(key => key.Name));
        Assert.Empty(world.ListSlots(Players));
    }

    [Fact]
    public void DeletesKeys()
    {
        using IStorageWorld world = CreateBackend().CreateWorld("Alpha");
        StorageKey kept = StorageKey.Indexed(Region, 1);
        StorageKey deleted = StorageKey.Indexed(Region, 2);
        Commit(world, batch =>
        {
            batch.Write(kept, Bytes(1));
            batch.Write(deleted, Bytes(2));
        });

        Commit(world, batch =>
        {
            batch.Delete(deleted);
            batch.Delete(StorageKey.Indexed(Region, 3));
            Assert.Equal(StorageReadStatus.Absent, batch.Read(deleted, new ArrayBufferWriter<byte>()).Status);
            Assert.Equal([2], ReadBytes(world, deleted));
        });

        Assert.Equal(StorageReadStatus.Absent, world.Read(deleted, new ArrayBufferWriter<byte>()).Status);
        Assert.Equal([kept], world.ListSlots(Region));
    }

    [Fact]
    public void ThrowsAwayAnAbandonedBatch()
    {
        using IStorageWorld world = CreateBackend().CreateWorld("Alpha");
        StorageKey key = StorageKey.Named(World, "meta");
        Commit(world, batch => batch.Write(key, Bytes(1)));

        IStorageBatch abandoned = world.OpenBatch();
        abandoned.Write(key, Bytes(2));
        abandoned.Write(StorageKey.Indexed(Region, 0), Bytes(3));
        abandoned.Abandon();
        using (IStorageBatch disposed = world.OpenBatch())
        {
            disposed.Delete(key);
        }

        Assert.False(abandoned.IsOpen);
        Assert.Throws<InvalidOperationException>(() => abandoned.Commit());
        Assert.Equal([1], ReadBytes(world, key));
        Assert.Equal(StorageReadStatus.Absent, world.Read(StorageKey.Indexed(Region, 0), new ArrayBufferWriter<byte>()).Status);
    }

    [Fact]
    public void KeepsTheLastWriteOfAKeyInABatch()
    {
        using IStorageWorld world = CreateBackend().CreateWorld("Alpha");
        StorageKey key = StorageKey.Indexed(Region, 3);

        Commit(world, batch =>
        {
            batch.Write(key, Random(9000, seed: 1));
            batch.Write(key, Bytes(5));
            batch.Delete(key);
            batch.Write(key, Bytes(6, 6));
        });

        Assert.Equal([6, 6], ReadBytes(world, key));
    }

    [Fact]
    public void ReadsSeveralKeysInOneRequest()
    {
        using IStorageWorld world = CreateBackend().CreateWorld("Alpha");
        StorageKey[] keys = [StorageKey.Indexed(Region, 0), StorageKey.Named(World, "absent"), StorageKey.Named(Players, "p"), StorageKey.Indexed(Region, 9)];
        Commit(world, batch =>
        {
            batch.Write(keys[0], Bytes(1, 2));
            batch.Write(keys[2], Bytes(3, 4, 5));
            batch.Write(keys[3], []);
        });

        var buffer = new ArrayBufferWriter<byte>();
        buffer.Write(Bytes(42));
        var results = new StorageRead[keys.Length];
        world.Read(keys, results, buffer);

        Assert.Equal([StorageReadStatus.Found, StorageReadStatus.Absent, StorageReadStatus.Found, StorageReadStatus.Found], results.Select(r => r.Status));
        ReadOnlySpan<byte> written = buffer.WrittenSpan[1..];
        Assert.Equal([1, 2], written.Slice(results[0].Offset, results[0].Length).ToArray());
        Assert.Equal([3, 4, 5], written.Slice(results[2].Offset, results[2].Length).ToArray());
        Assert.Equal(0, results[3].Length);
        Assert.Equal(5, written.Length);
        Assert.Throws<ArgumentException>(() => world.Read(keys, new StorageRead[1], buffer));
    }

    [Fact]
    public void RefusesAPathStoredWithAnotherKind()
    {
        using IStorageWorld world = CreateBackend().CreateWorld("Alpha");
        Commit(world, batch => batch.Write(StorageKey.Indexed(Region, 0), Bytes(1)));

        IStorageBatch named = world.OpenBatch();
        Assert.Equal(StorageFailure.GroupMismatch, Assert.Throws<StorageException>(() => named.Write(StorageKey.Named(StorageGroup.Named(Region.Path), "x"), Bytes(1))).Reason);
        Assert.False(named.IsOpen);
        Assert.Equal(StorageFailure.GroupMismatch, named.Failure);

        using IStorageBatch smaller = world.OpenBatch();
        StorageGroup other = StorageGroup.Indexed(Region.Path, 64);
        Assert.Equal(StorageFailure.GroupMismatch, Assert.Throws<StorageException>(() => smaller.Write(StorageKey.Indexed(other, 0), Bytes(1))).Reason);
        Assert.Equal(StorageReadStatus.Failed, world.Read(StorageKey.Indexed(other, 0), new ArrayBufferWriter<byte>()).Status);
        Assert.Equal(StorageFailure.GroupMismatch, Assert.Throws<StorageException>(() => world.ListSlots(other)).Reason);
        Assert.Equal([1], ReadBytes(world, StorageKey.Indexed(Region, 0)));
    }

    [Fact]
    public void FailsABatchWithATooLargeBlobAndKeepsTheCommittedData()
    {
        using IStorageWorld world = CreateBackend(maxBlobSize: 4096).CreateWorld("Alpha");
        Assert.Equal(4096, world.Limits.MaxBlobSize);
        StorageKey key = StorageKey.Named(World, "meta");
        Commit(world, batch => batch.Write(key, Random(4096, seed: 3)));

        IStorageBatch batch = world.OpenBatch();
        batch.Write(StorageKey.Indexed(Region, 0), Bytes(1));
        StorageException failure = Assert.Throws<StorageException>(() => batch.Write(key, new byte[4097]));

        Assert.Equal(StorageFailure.BlobTooLarge, failure.Reason);
        Assert.False(batch.IsOpen);
        Assert.Equal(StorageFailure.BlobTooLarge, batch.Failure);
        Assert.Throws<InvalidOperationException>(() => batch.Commit());
        Assert.Equal(Random(4096, seed: 3), ReadBytes(world, key));
        Assert.Equal(StorageReadStatus.Absent, world.Read(StorageKey.Indexed(Region, 0), new ArrayBufferWriter<byte>()).Status);
    }

    [Fact]
    public void LeavesWhatAFailedBatchWroteReadableUntilItIsAbandoned()
    {
        using IStorageWorld world = CreateBackend(maxBlobSize: 4096).CreateWorld("Alpha");
        StorageKey key = StorageKey.Indexed(Region, 0);
        StorageKey deleted = StorageKey.Indexed(Region, 1);
        Commit(world, batch => batch.Write(deleted, Bytes(9)));

        IStorageBatch failed = world.OpenBatch();
        failed.Write(key, Random(3000, seed: 5));
        failed.Delete(deleted);
        IStorageBatch next = world.OpenBatch();
        Assert.Throws<StorageException>(() => failed.Write(key, new byte[4097]));
        Assert.Throws<InvalidOperationException>(() => failed.Write(key, Bytes(1)));
        Assert.Throws<InvalidOperationException>(failed.Commit);

        // The blob goes to another batch, which the failed one no longer holds back.
        var buffer = new ArrayBufferWriter<byte>();
        Assert.True(failed.Read(key, buffer).IsFound);
        Assert.Equal(Random(3000, seed: 5), buffer.WrittenSpan.ToArray());
        Assert.Equal(StorageReadStatus.Absent, failed.Read(deleted, new ArrayBufferWriter<byte>()).Status);
        next.Write(key, buffer.WrittenSpan);
        next.Commit();
        Assert.True(failed.Read(key, new ArrayBufferWriter<byte>()).IsFound);

        failed.Abandon();
        failed.Abandon();
        Assert.Throws<InvalidOperationException>(() => failed.Read(key, new ArrayBufferWriter<byte>()));
        Assert.Equal(Random(3000, seed: 5), ReadBytes(world, key));
        Assert.Equal([9], ReadBytes(world, deleted));
    }

    [Fact]
    public void CommitsBatchesInTheOrderInWhichTheyWereOpened()
    {
        using IStorageWorld world = CreateBackend().CreateWorld("Alpha");
        StorageKey key = StorageKey.Named(World, "meta");

        IStorageBatch first = world.OpenBatch();
        IStorageBatch second = world.OpenBatch();
        first.Write(key, Bytes(1));
        second.Write(key, Bytes(2));

        Assert.Throws<InvalidOperationException>(() => second.Commit());
        Assert.True(second.IsOpen);
        Assert.Equal([2], ReadBytes(second, key));
        Assert.Equal([1], ReadBytes(first, key));

        first.Commit();
        Assert.Equal([1], ReadBytes(world, key));
        second.Commit();
        Assert.Equal([2], ReadBytes(world, key));

        IStorageBatch dropped = world.OpenBatch();
        IStorageBatch kept = world.OpenBatch();
        dropped.Write(key, Bytes(3));
        kept.Write(StorageKey.Indexed(Region, 1), Bytes(4));
        dropped.Abandon();
        kept.Commit();
        Assert.Equal([2], ReadBytes(world, key));
        Assert.Equal([4], ReadBytes(world, StorageKey.Indexed(Region, 1)));
    }

    [Fact]
    public void KeepsCommittedDataWhenTheWorldIsReopened()
    {
        IStorageBackend backend = CreateBackend();
        StorageKey key = StorageKey.Named(Players, "p");
        using (IStorageWorld world = backend.CreateWorld("Alpha"))
        {
            Commit(world, batch => batch.Write(key, Bytes(1)));
            Commit(world, batch => batch.Write(key, Bytes(2)));
            IStorageBatch open = world.OpenBatch();
            open.Write(key, Bytes(3));
        }

        using IStorageWorld reopened = backend.OpenWorld("alpha");
        Assert.Equal([2], ReadBytes(reopened, key));
        Assert.Equal([Players], reopened.ListGroups());
    }

    [Fact]
    public void CommitsABatchOverSeveralGroupsAtOnce()
    {
        IStorageBackend backend = CreateBackend();
        StorageKey first = StorageKey.Named(World, "seed");
        StorageKey second = StorageKey.Indexed(Region, 7);
        StorageKey third = StorageKey.Named(Players, "p");
        using (IStorageWorld world = backend.CreateWorld("Alpha"))
        {
            Commit(world, batch =>
            {
                batch.Write(first, Bytes(1));
                batch.Write(second, Bytes(2));
            });
            Commit(world, batch =>
            {
                batch.Write(first, Bytes(3));
                batch.Delete(second);
                batch.Write(third, Bytes(4));
            });

            Assert.Equal([3], ReadBytes(world, first));
            Assert.Equal(StorageReadStatus.Absent, world.Read(second, new ArrayBufferWriter<byte>()).Status);
            Assert.Equal([4], ReadBytes(world, third));
        }

        using IStorageWorld reopened = backend.OpenWorld("Alpha");
        Assert.Equal([3], ReadBytes(reopened, first));
        Assert.Equal(StorageReadStatus.Absent, reopened.Read(second, new ArrayBufferWriter<byte>()).Status);
        Assert.Equal([4], ReadBytes(reopened, third));
        Assert.Equal(["players", "world"], reopened.ListGroups().Select(group => group.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void RefusesCallsOnAClosedWorld()
    {
        IStorageWorld world = CreateBackend().CreateWorld("Alpha");
        IStorageBatch batch = world.OpenBatch();
        world.Dispose();

        Assert.False(batch.IsOpen);
        Assert.Throws<ObjectDisposedException>(() => world.Read(StorageKey.Named(World, "x"), new ArrayBufferWriter<byte>()));
        Assert.Throws<ObjectDisposedException>(() => world.OpenBatch());
        world.Dispose();
    }

    [Fact]
    public void AnnouncesItsLimits()
    {
        using IStorageWorld world = CreateBackend().CreateWorld("Alpha");

        Assert.Equal(MaxBlobSize, world.Limits.MaxBlobSize);
        Assert.True(world.Limits.AvailableSpace is null or > 0);
    }

    [Fact]
    public void ReadsABlobWithoutAllocatingOnceTheBufferHasGrown()
    {
        using IStorageWorld world = CreateBackend().CreateWorld("Alpha");
        StorageKey[] keys = [StorageKey.Indexed(Region, 4), StorageKey.Named(World, "meta"), StorageKey.Named(World, "absent")];
        Commit(world, batch =>
        {
            batch.Write(keys[0], Random(5000, seed: 4));
            batch.Write(keys[1], Random(100, seed: 5));
        });

        var buffer = new ArrayBufferWriter<byte>(16384);
        var results = new StorageRead[keys.Length];
        AllocationRounds.AssertNone(() =>
        {
            for (int i = 0; i < 20; i++)
            {
                buffer.ResetWrittenCount();
                world.Read(keys[0], buffer);
                buffer.ResetWrittenCount();
                world.Read(keys[1], buffer);
                buffer.ResetWrittenCount();
                world.Read(keys, results, buffer);
            }
        });
        Assert.Equal(StorageReadStatus.Found, results[0].Status);
    }

    /// <summary>Opens a batch, lets an action fill it, and commits it.</summary>
    /// <param name="world">The world.</param>
    /// <param name="fill">The action.</param>
    protected static void Commit(IStorageWorld world, Action<IStorageBatch> fill)
    {
        using IStorageBatch batch = world.OpenBatch();
        fill(batch);
        batch.Commit();
    }

    /// <summary>Reads the committed blob of a key, which must be found.</summary>
    /// <param name="world">The world.</param>
    /// <param name="key">The key.</param>
    /// <returns>The blob.</returns>
    protected static byte[] ReadBytes(IStorageWorld world, StorageKey key)
    {
        var buffer = new ArrayBufferWriter<byte>();
        StorageRead read = world.Read(key, buffer);
        Assert.Equal(StorageReadStatus.Found, read.Status);
        return buffer.WrittenSpan.Slice(read.Offset, read.Length).ToArray();
    }

    /// <summary>Reads a key through a batch, which must find it.</summary>
    /// <param name="batch">The batch.</param>
    /// <param name="key">The key.</param>
    /// <returns>The blob.</returns>
    protected static byte[] ReadBytes(IStorageBatch batch, StorageKey key)
    {
        var buffer = new ArrayBufferWriter<byte>();
        StorageRead read = batch.Read(key, buffer);
        Assert.Equal(StorageReadStatus.Found, read.Status);
        return buffer.WrittenSpan.Slice(read.Offset, read.Length).ToArray();
    }

    /// <summary>Gets bytes.</summary>
    /// <param name="values">The bytes.</param>
    /// <returns>The array.</returns>
    protected static byte[] Bytes(params byte[] values) => values;

    /// <summary>Gets reproducible random bytes.</summary>
    /// <param name="length">The length.</param>
    /// <param name="seed">The seed.</param>
    /// <returns>The bytes.</returns>
    protected static byte[] Random(int length, int seed)
    {
        byte[] bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }
}

/// <summary>Checks that code allocates nothing, over up to ten rounds: a round can catch an allocation of the runtime itself.</summary>
public static class AllocationRounds
{
    /// <summary>Runs an action until a round allocates nothing on this thread, ten rounds at most.</summary>
    /// <param name="action">The action, warmed up by a first run.</param>
    public static void AssertNone(Action action)
    {
        action();
        long allocated = 0;
        for (int round = 0; round < 10; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            action();
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            if (allocated == 0)
            {
                return;
            }
        }

        Assert.Fail($"Every round allocated, the last one {allocated} bytes.");
    }
}
