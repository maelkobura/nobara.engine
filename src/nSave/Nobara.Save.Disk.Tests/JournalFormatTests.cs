// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;

namespace Nobara.Save.Disk.Tests;

/// <summary>The journal file: its layout, and how a torn, corrupted, or foreign file reads.</summary>
public sealed class JournalFormatTests
{
    // The first entry of a journal with a single entry on the group "world".
    private const int KindOffset = 16;
    private const int FlagsOffset = 17;
    private const int RootIndexOffset = 18;
    private const int ReservedOffset = 19;
    private const int PathOffset = 22;
    private const int SequenceOffset = PathOffset + 5;
    private const int FirstSegmentOffset = SequenceOffset + 8;
    private const int LengthOffset = FirstSegmentOffset + 4;

    private static readonly JournalEntry Single = Entry("world", ContainerKind.Named, isNew: false, rootIndex: 1, sequence: 7);

    [Fact]
    public void RoundTripsAnEmptyJournal()
    {
        byte[] bytes = JournalFormat.Write([]);

        Assert.Equal(24, bytes.Length);
        Assert.Equal(StorageFailure.None, JournalFormat.Read(bytes, out JournalState state, out JournalEntry[] entries));
        Assert.Equal(JournalState.Complete, state);
        Assert.Empty(entries);
    }

    [Fact]
    public void RoundTripsSeveralEntries()
    {
        JournalEntry[] written = Several();
        byte[] bytes = JournalFormat.Write(written);

        Assert.True(bytes.AsSpan(0, 8).SequenceEqual(JournalFormat.Signature));
        Assert.Equal(StorageFailure.None, JournalFormat.Read(bytes, out JournalState state, out JournalEntry[] entries));
        Assert.Equal(JournalState.Complete, state);
        Assert.Equal(written, entries);
    }

    [Fact]
    public void ReadsAnEmptyFileAsEmpty()
    {
        Assert.Equal(StorageFailure.None, JournalFormat.Read([], out JournalState state, out JournalEntry[] entries));
        Assert.Equal(JournalState.Empty, state);
        Assert.Empty(entries);
    }

    [Fact]
    public void ReadsEveryTruncationAsIncomplete()
    {
        byte[] bytes = JournalFormat.Write(Several());
        for (int length = 1; length < bytes.Length; length++)
        {
            Assert.Equal(StorageFailure.None, JournalFormat.Read(bytes.AsSpan(0, length), out JournalState state, out JournalEntry[] entries));
            Assert.Equal(JournalState.Incomplete, state);
            Assert.Empty(entries);
        }
    }

    [Fact]
    public void ReadsAChangedByteAsIncomplete()
    {
        byte[] original = JournalFormat.Write(Several());
        for (int offset = 10; offset < original.Length; offset++)
        {
            byte[] bytes = (byte[])original.Clone();
            bytes[offset] ^= 0x40;
            Assert.Equal(StorageFailure.None, JournalFormat.Read(bytes, out JournalState state, out _));
            Assert.Equal(JournalState.Incomplete, state);
        }
    }

    [Fact]
    public void ReadsZerosAsIncomplete()
    {
        foreach (int length in new[] { 1, 8, 64 })
        {
            Assert.Equal(StorageFailure.None, JournalFormat.Read(new byte[length], out JournalState state, out _));
            Assert.Equal(JournalState.Incomplete, state);
        }
    }

    [Fact]
    public void ReadsBytesAppendedAfterTheChecksumAsIncomplete()
    {
        byte[] bytes = [.. JournalFormat.Write([Single]), 0];

        Assert.Equal(StorageFailure.None, JournalFormat.Read(bytes, out JournalState state, out _));
        Assert.Equal(JournalState.Incomplete, state);
    }

    [Fact]
    public void RefusesAnotherVersionEvenWithAWrongChecksum()
    {
        byte[] bytes = JournalFormat.Write([Single]);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(8), 2);

        Assert.Equal(StorageFailure.UnsupportedVersion, JournalFormat.Read(bytes, out _, out _));
        Assert.Equal(StorageFailure.UnsupportedVersion, JournalFormat.Read(bytes.AsSpan(0, 10), out _, out _));
    }

    [Fact]
    public void RefusesAForeignSignature()
    {
        byte[] bytes = JournalFormat.Write([Single]);
        bytes[3] = (byte)'C';

        Assert.Equal(StorageFailure.UnknownFormat, JournalFormat.Read(bytes, out _, out _));
        Assert.Equal(StorageFailure.UnknownFormat, JournalFormat.Read("{}"u8, out _, out _));
    }

    [Theory]
    [InlineData(KindOffset, 3)]
    [InlineData(KindOffset, 0)]
    [InlineData(FlagsOffset, 2)]
    [InlineData(RootIndexOffset, 2)]
    [InlineData(ReservedOffset, 1)]
    [InlineData(10, 1)]
    [InlineData(PathOffset, (byte)'W')]
    [InlineData(PathOffset, 0xFF)]
    public void RefusesAWholeJournalWithAnInvalidByte(int offset, byte value)
    {
        byte[] bytes = JournalFormat.Write([Single]);
        bytes[offset] = value;

        AssertCorrupted(bytes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(1000)]
    public void RefusesAWholeJournalWhoseEntriesDoNotAddUp(int count)
    {
        // The checksum holds, so the journal was written whole: a count that
        // does not match its entries is damage, and must not be ignored.
        byte[] bytes = JournalFormat.Write([Single]);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), count);

        AssertCorrupted(bytes);
    }

    [Fact]
    public void RefusesAWholeJournalWithAZeroSequence()
    {
        byte[] bytes = JournalFormat.Write([Single]);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(SequenceOffset), 0);

        AssertCorrupted(bytes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void RefusesAWholeJournalWithAnEmptyDirectory(int length)
    {
        byte[] bytes = JournalFormat.Write([Single]);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(LengthOffset), length);

        AssertCorrupted(bytes);
    }

    [Fact]
    public void RefusesAWholeJournalWhoseDirectoryStartsInTheHeader()
    {
        byte[] bytes = JournalFormat.Write([Single]);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(FirstSegmentOffset), 0);

        AssertCorrupted(bytes);
    }

    [Fact]
    public void RefusesAWholeJournalThatNamesAGroupTwice()
    {
        // Two groups whose paths differ by their last byte only.
        byte[] bytes = JournalFormat.Write([Single, Single with { GroupPath = "worle" }]);
        int second = SequenceOffset + 20 + PathOffset - KindOffset + 4;
        bytes[second] = (byte)'d';

        AssertCorrupted(bytes);
    }

    [Fact]
    public void RefusesInvalidEntriesWhenWriting()
    {
        Assert.Throws<ArgumentNullException>(() => JournalFormat.Write(null!));
        Assert.Throws<ArgumentException>(() => JournalFormat.Write([Single with { GroupPath = "World" }]));
        Assert.Throws<ArgumentException>(() => JournalFormat.Write([Single with { GroupPath = null! }]));
        Assert.Throws<ArgumentException>(() => JournalFormat.Write([Single with { Kind = (ContainerKind)3 }]));
        Assert.Throws<ArgumentException>(() => JournalFormat.Write([Single with { RootIndex = 2 }]));
        Assert.Throws<ArgumentException>(() => JournalFormat.Write([Single with { Root = Single.Root with { Sequence = 0 } }]));
        Assert.Throws<ArgumentException>(() => JournalFormat.Write([Single with { Root = new ContainerRoot(1, new SlotEntry(1, 0, 0)) }]));
        Assert.Throws<ArgumentException>(() => JournalFormat.Write([Single with { Root = new ContainerRoot(1, new SlotEntry(0, 10, 0)) }]));
        Assert.Throws<ArgumentException>(() => JournalFormat.Write([Single, Single with { RootIndex = 0 }]));
    }

    private static JournalEntry[] Several() =>
    [
        Entry("world", ContainerKind.Named, isNew: false, rootIndex: 0, sequence: 3),
        Entry("dimensions/overworld/terrain/-1.0.12", ContainerKind.Indexed, isNew: true, rootIndex: 0, sequence: 1),
        Entry("players/7f3c1a52-1d7e-4a51-9a61-3c2f9f1b8d10", ContainerKind.Named, isNew: true, rootIndex: 1, sequence: ulong.MaxValue),
        Entry("grids/a_b", ContainerKind.Indexed, isNew: false, rootIndex: 1, sequence: 42),
    ];

    private static JournalEntry Entry(string path, ContainerKind kind, bool isNew, int rootIndex, ulong sequence) =>
        new(path, kind, isNew, rootIndex, new ContainerRoot(sequence, new SlotEntry((uint)(sequence % 1000) + 1, 100 + rootIndex, 0xDEADBEEF)));

    private static void AssertCorrupted(byte[] bytes)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(bytes.Length - 4), Crc32C.Compute(bytes.AsSpan(0, bytes.Length - 4)));
        Assert.Equal(StorageFailure.Corrupted, JournalFormat.Read(bytes, out JournalState state, out JournalEntry[] entries));
        Assert.Equal(JournalState.Incomplete, state);
        Assert.Empty(entries);
    }
}
