// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;
using Nobara.Save.Tests.Support;

namespace Nobara.Save.Tests;

/// <summary>The conformance suite on the memory backend, and what only the memory backend simulates: crashes and a full medium.</summary>
public sealed class MemoryStorageTests : StorageConformanceTests
{
    private static readonly StorageGroup World = StorageGroup.Named("world");
    private static readonly StorageGroup Region = StorageGroup.Indexed("dimensions/overworld/terrain/0.0.0", 512);

    [Fact]
    public void LosesAnUncommittedBatchInACrashAndKeepsTheLastCommittedOne()
    {
        var backend = new MemoryStorageBackend();
        StorageKey key = StorageKey.Named(World, "meta");
        IStorageWorld world = backend.CreateWorld("Alpha");
        Commit(world, batch =>
        {
            batch.Write(key, Bytes(1));
            batch.Write(StorageKey.Indexed(Region, 0), Bytes(2));
        });
        IStorageBatch pending = world.OpenBatch();
        pending.Write(key, Bytes(3));
        pending.Write(StorageKey.Indexed(Region, 1), Bytes(4));

        backend.Crash(world);

        using IStorageWorld reopened = backend.OpenWorld("Alpha");
        Assert.Equal([1], ReadBytes(reopened, key));
        Assert.Equal([2], ReadBytes(reopened, StorageKey.Indexed(Region, 0)));
        Assert.Equal(StorageReadStatus.Absent, reopened.Read(StorageKey.Indexed(Region, 1), new ArrayBufferWriter<byte>()).Status);
    }

    [Fact]
    public void FailsABatchWhenTheMediumIsFull()
    {
        var backend = new MemoryStorageBackend();
        using IStorageWorld world = backend.CreateWorld("Alpha");
        StorageKey key = StorageKey.Named(World, "meta");
        Commit(world, batch => batch.Write(key, Bytes(1)));
        backend.AvailableSpace = 10;

        IStorageBatch batch = world.OpenBatch();
        batch.Write(StorageKey.Indexed(Region, 0), new byte[8]);

        Assert.Equal(StorageFailure.OutOfSpace, Assert.Throws<StorageException>(() => batch.Write(key, new byte[8])).Reason);
        Assert.Equal(StorageFailure.OutOfSpace, batch.Failure);
        Assert.Equal(10, world.Limits.AvailableSpace);
        Assert.Equal([1], ReadBytes(world, key));
    }

    protected override IStorageBackend CreateBackend(long maxBlobSize = MaxBlobSize) => new MemoryStorageBackend(maxBlobSize);
}
