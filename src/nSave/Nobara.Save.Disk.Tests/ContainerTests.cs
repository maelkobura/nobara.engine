// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;
using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;
using Nobara.Save.Tests.Support;

namespace Nobara.Save.Disk.Tests;

/// <summary>The container file: layout, writing out of place, publication, and what happens to a damaged file.</summary>
public sealed class ContainerTests : IDisposable
{
    private const int Segment = 512;

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "nobara-save-container-tests", Guid.NewGuid().ToString("N"));

    public ContainerTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // A file still open; the temporary folder is left behind.
        }
    }

    [Fact]
    public void RoundTripsABlobAndKeepsItAcrossOpenings()
    {
        string path = File("a.nbr");
        using (ContainerFile file = ContainerFile.Create(path, ContainerKind.Indexed, 512, Segment, 4))
        {
            file.Publish([Indexed(3, file.Write(Blob(100, 1)))]);
            Assert.Equal(Blob(100, 1), Read(file, 3));
        }

        using ContainerFile reopened = ContainerFile.Open(path, 4);
        Assert.Equal(ContainerKind.Indexed, reopened.Kind);
        Assert.Equal(512, reopened.SlotCount);
        Assert.Equal(Segment, reopened.SegmentSize);
        Assert.Equal(Blob(100, 1), Read(reopened, 3));
        Assert.Equal(StorageReadStatus.Absent, reopened.Read(4, null, new ArrayBufferWriter<byte>(), 0).Status);
    }

    [Fact]
    public void RoundTrips512BlobsABlobLargerThanASegmentAndAnEmptyBlob()
    {
        string path = File("b.nbr");
        using (ContainerFile file = ContainerFile.Create(path, ContainerKind.Indexed, 512, Segment, 4))
        {
            var updates = new List<SlotUpdate>();
            for (int slot = 0; slot < 512; slot++)
            {
                int length = slot switch { 0 => 0, 1 => (Segment * 7) + 3, _ => slot % 600 };
                updates.Add(Indexed(slot, file.Write(Blob(length, slot))));
            }

            file.Publish(updates.ToArray());
        }

        using ContainerFile reopened = ContainerFile.Open(path, 4);
        for (int slot = 0; slot < 512; slot++)
        {
            int length = slot switch { 0 => 0, 1 => (Segment * 7) + 3, _ => slot % 600 };
            Assert.Equal(Blob(length, slot), Read(reopened, slot));
        }

        Assert.Equal(512, reopened.Count);
    }

    [Fact]
    public void KeepsThePublishedVersionReadableUntilTheNewOneIsPublished()
    {
        string path = File("c.nbr");
        using (ContainerFile file = ContainerFile.Create(path, ContainerKind.Indexed, 8, Segment, 4))
        {
            file.Publish([Indexed(0, file.Write(Blob(1500, 1)))]);
            SlotEntry next = file.Write(Blob(1500, 2));

            Assert.Equal(Blob(1500, 1), Read(file, 0));
            Assert.Equal(Blob(1500, 2), ReadEntry(file, next));
            Assert.True(file.TryGetEntry(0, null, out SlotEntry published));
            Assert.NotEqual(published.FirstSegment, next.FirstSegment);

            // A prepared directory changes nothing until it is applied.
            file.Prepare([Indexed(0, next)]);
            Assert.Equal(Blob(1500, 1), Read(file, 0));
        }

        // The process stops before the root is applied: the file reopens at the published version.
        using ContainerFile reopened = ContainerFile.Open(path, 4);
        Assert.Equal(Blob(1500, 1), Read(reopened, 0));
    }

    [Fact]
    public void ReusesTheSegmentsOfAReplacedVersionOnlyOnceTheNewOneIsPublished()
    {
        using ContainerFile file = ContainerFile.Create(File("d.nbr"), ContainerKind.Indexed, 8, Segment, 1);
        SlotEntry first = file.Write(Blob(Segment * 2, 1));
        file.Publish([Indexed(0, first)]);

        SlotEntry second = file.Write(Blob(Segment * 2, 2));
        Assert.True(second.FirstSegment >= first.FirstSegment + 2);
        file.Publish([Indexed(0, second)]);
        SlotEntry third = file.Write(Blob(Segment * 2, 3));

        Assert.Equal(first.FirstSegment, third.FirstSegment);
        Assert.Equal(Blob(Segment * 2, 2), Read(file, 0));
    }

    [Fact]
    public void FreesSegmentsWrittenButNeverPublishedWhenItOpens()
    {
        string path = File("e.nbr");
        int used;
        using (ContainerFile file = ContainerFile.Create(path, ContainerKind.Indexed, 8, Segment, 4))
        {
            file.Publish([Indexed(0, file.Write(Blob(100, 1)))]);
            used = file.UsedSegments;
            file.Write(Blob(Segment * 10, 2));
            Assert.Equal(used + 10, file.UsedSegments);
        }

        using ContainerFile reopened = ContainerFile.Open(path, 4);
        Assert.Equal(used, reopened.UsedSegments);
        Assert.True(reopened.SegmentCount >= used + 10);
        SlotEntry reused = reopened.Write(Blob(Segment * 10, 3));
        Assert.True(reused.FirstSegment < used + 10, $"segment {reused.FirstSegment}");
    }

    [Fact]
    public void FreesTheSegmentsOfADiscardedBlob()
    {
        using ContainerFile file = ContainerFile.Create(File("f.nbr"), ContainerKind.Indexed, 8, Segment, 1);
        int used = file.UsedSegments;
        SlotEntry entry = file.Write(Blob(Segment * 3, 1));

        file.Discard(entry);

        Assert.Equal(used, file.UsedSegments);
        Assert.Equal(entry.FirstSegment, file.Write(Blob(Segment * 3, 2)).FirstSegment);
    }

    [Fact]
    public void GrowsTheFileByBlocksOfSegments()
    {
        using ContainerFile file = ContainerFile.Create(File("g.nbr"), ContainerKind.Indexed, 8, Segment, 16);
        Assert.Equal(1, file.SegmentCount);

        file.Write(Blob(10, 1));
        Assert.Equal(17, file.SegmentCount);
        Assert.Equal(17L * Segment, new FileInfo(file.Path).Length);

        // Segments 2 to 16 are free at the end: the blob starts there, and the file grows by 16 segments.
        Assert.Equal(2u, file.Write(Blob(Segment * 20, 2)).FirstSegment);
        Assert.Equal(33, file.SegmentCount);
    }

    [Fact]
    public void AddsAndRemovesNamedSlots()
    {
        string path = File("world.nbw");
        using (ContainerFile file = ContainerFile.Create(path, ContainerKind.Named, 0, Segment, 4))
        {
            file.Publish([Named("meta", file.Write(Blob(10, 1))), Named("module/section", file.Write(Blob(20, 2))), Named("é", file.Write(Blob(3, 3)))]);
            file.Publish([Named("module/section", null), Named("other", file.Write(Blob(5, 4)))]);
        }

        using ContainerFile reopened = ContainerFile.Open(path, 4);
        Assert.Equal(["meta", "other", "é"], reopened.ListSlots().Names);
        Assert.Equal(Blob(10, 1), Read(reopened, "meta"));
        Assert.Equal(Blob(3, 3), Read(reopened, "é"));
        Assert.Equal(StorageReadStatus.Absent, reopened.Read(-1, "module/section", new ArrayBufferWriter<byte>(), 0).Status);
    }

    [Fact]
    public void HasNoRenamingButMovesASlotByAWriteAndADeletionInOnePublication()
    {
        // A slot is its name: what a rename would do is a new slot and the
        // removal of the old one, published together, so that no state holds
        // both or neither.
        string path = File("players.nbw");
        using ContainerFile file = ContainerFile.Create(path, ContainerKind.Named, 0, Segment, 4);
        file.Publish([Named("old", file.Write(Blob(10, 1)))]);
        int used = file.UsedSegments;

        file.Publish([Named("new", file.Write(Read(file, "old"))), Named("old", null)]);

        Assert.Equal(["new"], file.ListSlots().Names);
        Assert.Equal(Blob(10, 1), Read(file, "new"));
        Assert.Equal(used, file.UsedSegments);
    }

    [Fact]
    public void RefusesAnUpdateOfAnotherKind()
    {
        using ContainerFile named = ContainerFile.Create(File("named.nbw"), ContainerKind.Named, 0, Segment, 4);
        using ContainerFile indexed = ContainerFile.Create(File("indexed.nbr"), ContainerKind.Indexed, 8, Segment, 4);

        Assert.Throws<ArgumentException>(() => named.Prepare([Indexed(0, null)]));
        Assert.Throws<ArgumentOutOfRangeException>(() => indexed.Prepare([Named("a", null)]));
    }

    [Fact]
    public void FreesNothingAndRefusesWritesWhenTheRootCannotBeWritten()
    {
        // Whether the root reached the medium is unknown: neither the new
        // directory nor the old one may be reused before the file reopens.
        string path = File("m.nbr");
        int used;
        using (ContainerFile file = ContainerFile.Create(path, ContainerKind.Indexed, 8, Segment, 4))
        {
            file.Publish([Indexed(0, file.Write(Blob(700, 1)))]);
            SlotEntry next = file.Write(Blob(700, 2));
            used = file.UsedSegments;
            file.BeforeRootWrite = () => throw new IOException("The medium fails.");

            Assert.Equal(StorageFailure.IOError, Assert.Throws<StorageException>(() => file.Publish([Indexed(0, next)])).Reason);
            file.Discard(next);

            Assert.Equal(used + 1, file.UsedSegments);
            Assert.Equal(StorageFailure.IOError, Assert.Throws<StorageException>(() => file.Write(Blob(10, 3))).Reason);
            Assert.Equal(Blob(700, 1), Read(file, 0));
        }

        using ContainerFile reopened = ContainerFile.Open(path, 4);
        Assert.Equal(Blob(700, 1), Read(reopened, 0));
    }

    [Fact]
    public void RefusesAnUnknownSignatureAndAnotherVersion()
    {
        string path = File("h.nbr");
        ContainerFile.Create(path, ContainerKind.Indexed, 8, Segment, 4).Dispose();
        byte[] bytes = System.IO.File.ReadAllBytes(path);

        byte[] other = bytes.ToArray();
        other[1] = (byte)'X';
        System.IO.File.WriteAllBytes(path, other);
        Assert.Equal(StorageFailure.UnknownFormat, Assert.Throws<StorageException>(() => ContainerFile.Open(path, 4)).Reason);

        System.IO.File.WriteAllBytes(path, "not a container at all"u8.ToArray());
        Assert.Equal(StorageFailure.UnknownFormat, Assert.Throws<StorageException>(() => ContainerFile.Open(path, 4)).Reason);

        byte[] later = bytes.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(later.AsSpan(8), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(later.AsSpan(60), Crc32C.Compute(later.AsSpan(0, 60)));
        System.IO.File.WriteAllBytes(path, later);
        Assert.Equal(StorageFailure.UnsupportedVersion, Assert.Throws<StorageException>(() => ContainerFile.Open(path, 4)).Reason);

        byte[] damaged = bytes.ToArray();
        damaged[12] ^= 1;
        System.IO.File.WriteAllBytes(path, damaged);
        Assert.Equal(StorageFailure.Corrupted, Assert.Throws<StorageException>(() => ContainerFile.Open(path, 4)).Reason);
    }

    [Fact]
    public void NeverMisreadsAFileTruncatedAtAnyPosition()
    {
        string path = File("i.nbw");
        var expected = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using (ContainerFile file = ContainerFile.Create(path, ContainerKind.Named, 0, Segment, 2))
        {
            for (int round = 0; round < 3; round++)
            {
                var updates = new List<SlotUpdate>();
                for (int i = 0; i < 4; i++)
                {
                    string name = $"slot {i}";
                    expected[name] = Blob((i * 300) + round, (round * 10) + i);
                    updates.Add(Named(name, file.Write(expected[name])));
                }

                file.Publish(updates.ToArray());
            }
        }

        // The copy loses one byte more at each step, from the end to the start.
        string copy = File("i-copy.nbw");
        System.IO.File.Copy(path, copy);
        using SafeFileHandle handle = System.IO.File.OpenHandle(copy, FileMode.Open, FileAccess.ReadWrite);
        for (long length = RandomAccess.GetLength(handle) - 1; length >= 0; length--)
        {
            RandomAccess.SetLength(handle, length);
            ContainerFile truncated;
            try
            {
                truncated = ContainerFile.OpenBorrowed(copy, handle, 2);
            }
            catch (StorageException exception)
            {
                Assert.True(exception.Reason is StorageFailure.Truncated or StorageFailure.Corrupted or StorageFailure.UnknownFormat, $"{length}: {exception.Reason}");
                continue;
            }

            using (truncated)
            {
                foreach ((string name, byte[] blob) in expected)
                {
                    var buffer = new ArrayBufferWriter<byte>();
                    StorageRead read = truncated.Read(-1, name, buffer, 0);
                    if (read.IsFound)
                    {
                        Assert.Equal(blob, buffer.WrittenSpan.ToArray());
                    }
                    else
                    {
                        Assert.Equal(StorageFailure.Truncated, read.Failure);
                    }
                }
            }
        }
    }

    [Fact]
    public void FallsBackToTheOtherRootWhenTheNewerOneIsTornAndRefusesTwoDamagedRoots()
    {
        string path = File("j.nbr");
        using (ContainerFile file = ContainerFile.Create(path, ContainerKind.Indexed, 8, Segment, 4))
        {
            file.Publish([Indexed(0, file.Write(Blob(50, 1)))]);
            file.Publish([Indexed(0, file.Write(Blob(50, 2)))]);
        }

        // The second publication wrote the second root: tearing it leaves the first one current.
        byte[] bytes = System.IO.File.ReadAllBytes(path);
        byte[] torn = bytes.ToArray();
        torn[ContainerFormat.RootOffset + ContainerFormat.RootLength + 3] ^= 0xFF;
        System.IO.File.WriteAllBytes(path, torn);
        using (ContainerFile reopened = ContainerFile.Open(path, 4))
        {
            Assert.Equal(Blob(50, 1), Read(reopened, 0));
        }

        torn[ContainerFormat.RootOffset + 3] ^= 0xFF;
        System.IO.File.WriteAllBytes(path, torn);
        Assert.Equal(StorageFailure.Corrupted, Assert.Throws<StorageException>(() => ContainerFile.Open(path, 4)).Reason);
    }

    [Fact]
    public void ReportsADamagedBlobAsCorrupted()
    {
        string path = File("k.nbr");
        uint segment;
        using (ContainerFile file = ContainerFile.Create(path, ContainerKind.Indexed, 8, Segment, 4))
        {
            SlotEntry entry = file.Write(Blob(50, 1));
            segment = entry.FirstSegment;
            file.Publish([Indexed(0, entry)]);
        }

        byte[] bytes = System.IO.File.ReadAllBytes(path);
        bytes[(segment * Segment) + 10] ^= 1;
        System.IO.File.WriteAllBytes(path, bytes);

        using ContainerFile reopened = ContainerFile.Open(path, 4);
        var buffer = new ArrayBufferWriter<byte>();
        StorageRead read = reopened.Read(0, null, buffer, 0);
        Assert.Equal(StorageReadStatus.Failed, read.Status);
        Assert.Equal(StorageFailure.Corrupted, read.Failure);
        Assert.Equal(0, buffer.WrittenCount);
    }

    [Fact]
    public void ReadsABlobWithoutAllocating()
    {
        using ContainerFile file = ContainerFile.Create(File("l.nbw"), ContainerKind.Named, 0, Segment, 4);
        file.Publish([Named("meta", file.Write(Blob(3000, 1)))]);
        var buffer = new ArrayBufferWriter<byte>(4096);

        AllocationRounds.AssertNone(() =>
        {
            for (int i = 0; i < 50; i++)
            {
                buffer.ResetWrittenCount();
                file.Read(-1, "meta", buffer, 0);
            }
        });
    }

    private static SlotUpdate Indexed(int slot, SlotEntry? entry) => new(slot, null, entry);

    private static SlotUpdate Named(string name, SlotEntry? entry) => new(-1, name, entry);

    private static byte[] Read(ContainerFile file, int slot) => Read(file, slot, null);

    private static byte[] Read(ContainerFile file, string name) => Read(file, -1, name);

    private static byte[] Read(ContainerFile file, int slot, string? name)
    {
        var buffer = new ArrayBufferWriter<byte>();
        StorageRead read = file.Read(slot, name, buffer, 0);
        Assert.Equal(StorageReadStatus.Found, read.Status);
        return buffer.WrittenSpan.ToArray();
    }

    private static byte[] ReadEntry(ContainerFile file, SlotEntry entry)
    {
        var buffer = new ArrayBufferWriter<byte>();
        Assert.True(file.Read(entry, buffer, 0).IsFound);
        return buffer.WrittenSpan.ToArray();
    }

    private static byte[] Blob(int length, int seed)
    {
        byte[] bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private string File(string name) => Path.Combine(_folder, name);
}
