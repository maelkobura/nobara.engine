// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Voxel;

namespace Nobara.Network.Voxel.Tests;

public sealed class ChunkWireTests
{
    /// <summary>One billion blocks from the origin, in chunks of 32 blocks.</summary>
    private const int Billion = 1_000_000_000 / VoxelCoordinates.ChunkSize;

    public static TheoryData<int, int, int> Coordinates => new()
    {
        { 0, 0, 0 },
        { 3, -2, 17 },
        { Billion, -Billion, Billion },
        { -Billion, Billion, -Billion },
        { int.MaxValue, int.MinValue, int.MaxValue },
        { int.MinValue, int.MaxValue, int.MinValue },
    };

    [Theory]
    [MemberData(nameof(Coordinates))]
    public void A_record_without_heights_reads_back(int x, int y, int z)
    {
        byte[] serialized = Compressible(4_000, seed: 1);
        using var writer = new ChunkRecordWriter();

        Assert.True(writer.TryWrite(new ChunkCoordinate(x, y, z), 7u, serialized, default, out string? reason), reason);
        Assert.Equal(1, writer.FragmentCount);

        ChunkRecordHeader header = ReadBack(writer.Record, serialized, expectedHeights: null);
        Assert.Equal(new ChunkCoordinate(x, y, z), header.Chunk);
    }

    [Theory]
    [MemberData(nameof(Coordinates))]
    public void A_record_with_heights_reads_back(int x, int y, int z)
    {
        byte[] serialized = Compressible(4_000, seed: 2);
        int[] heights = Heights(seed: 3);
        using var writer = new ChunkRecordWriter();

        Assert.True(writer.TryWrite(new ChunkCoordinate(x, y, z), 7u, serialized, heights, out string? reason), reason);

        ChunkRecordHeader header = ReadBack(writer.Record, serialized, heights);
        Assert.Equal(new ChunkCoordinate(x, y, z), header.Chunk);
    }

    [Fact]
    public void A_large_record_is_cut_into_fragments_that_put_it_back_together()
    {
        // Random bytes barely compress: the record spans several fragments.
        byte[] serialized = Noise(200_000, seed: 4);
        int[] heights = Heights(seed: 5);
        using var writer = new ChunkRecordWriter();
        using var assembler = new ChunkFragmentAssembler();
        Assert.True(writer.TryWrite(new ChunkCoordinate(-Billion, 2, Billion), 7u, serialized, heights, out _));
        Assert.True(writer.FragmentCount >= 4);

        ReadOnlySpan<byte> record = default;
        for (int i = 0; i < writer.FragmentCount; i++)
        {
            ReadOnlySpan<byte> fragment = writer.GetFragment(i);
            Assert.True(fragment.Length <= 1 + ChunkWire.FragmentSize);
            Assert.Equal(i < writer.FragmentCount - 1 ? 1 : 0, fragment[0]);
            FragmentResult result = assembler.Add(fragment, out record, out string? reason);
            Assert.Null(reason);
            Assert.Equal(i < writer.FragmentCount - 1 ? FragmentResult.Incomplete : FragmentResult.Complete, result);
        }

        Assert.True(record.SequenceEqual(writer.Record));
        Assert.False(assembler.IsPending);
        ChunkRecordHeader header = ReadBack(record, serialized, heights);
        Assert.Equal(new ChunkCoordinate(-Billion, 2, Billion), header.Chunk);
    }

    [Fact]
    public void A_record_of_one_fragment_passes_through_the_assembler()
    {
        byte[] serialized = Compressible(10_000, seed: 6);
        using var writer = new ChunkRecordWriter();
        using var assembler = new ChunkFragmentAssembler();
        Assert.True(writer.TryWrite(new ChunkCoordinate(1, 2, 3), 7u, serialized, default, out _));

        Assert.Equal(FragmentResult.Complete, assembler.Add(writer.GetFragment(0), out ReadOnlySpan<byte> record, out _));
        Assert.True(record.SequenceEqual(writer.Record));
    }

    [Fact]
    public void Compression_shrinks_a_chunk_of_few_states_and_heights_of_a_plain()
    {
        byte[] serialized = Compressible(VoxelCoordinates.ChunkVolume, seed: 7);
        int[] heights = new int[ChunkWire.HeightCount];
        heights.AsSpan().Fill(64);
        heights.AsSpan(0, 100).Fill(int.MinValue);
        using var writer = new ChunkRecordWriter();

        Assert.True(writer.TryWrite(new ChunkCoordinate(0, 0, 0), 7u, serialized, heights, out _));
        Assert.True(ChunkWire.TryReadHeader(writer.Record, out ChunkRecordHeader header, out _));

        Assert.True(header.ChunkLength * 4 < serialized.Length, $"{header.ChunkLength} bytes from {serialized.Length}");
        Assert.True(header.HeightsLength * 10 < ChunkWire.HeightBytes, $"{header.HeightsLength} bytes from {ChunkWire.HeightBytes}");
    }

    [Fact]
    public void A_chunk_compressed_ahead_gives_the_same_record()
    {
        byte[] serialized = Compressible(5_000, seed: 8);
        int[] heights = Heights(seed: 9);
        byte[] compressed = new byte[ChunkWire.MaxCompressedLength(serialized.Length)];
        int length = ChunkWire.Compress(serialized, compressed);
        using var direct = new ChunkRecordWriter();
        using var cached = new ChunkRecordWriter();

        Assert.True(direct.TryWrite(new ChunkCoordinate(5, -6, 7), 7u, serialized, heights, out _));
        Assert.True(cached.TryWriteCompressed(new ChunkCoordinate(5, -6, 7), 7u, compressed.AsSpan(0, length), serialized.Length, heights, out _));

        Assert.True(direct.Record.SequenceEqual(cached.Record));
    }

    [Fact]
    public void The_writer_refuses_what_a_client_would_refuse()
    {
        using var writer = new ChunkRecordWriter();
        Assert.False(writer.TryWrite(new ChunkCoordinate(0, 0, 0), 7u, new byte[ChunkWire.MaxRawLength + 1], default, out string? reason));
        Assert.NotNull(reason);
        Assert.Equal(0, writer.FragmentCount);

        // Incompressible bytes give a record longer than a client accepts.
        Assert.False(writer.TryWrite(new ChunkCoordinate(0, 0, 0), 7u, Noise(ChunkWire.MaxRecordSize + 1_000, seed: 10), default, out reason));
        Assert.NotNull(reason);
        Assert.True(writer.Record.IsEmpty);
    }

    [Fact]
    public void The_writer_rejects_heights_that_are_not_a_column()
    {
        using var writer = new ChunkRecordWriter();
        Assert.Throws<ArgumentException>(() => writer.TryWrite(new ChunkCoordinate(0, 0, 0), 7u, new byte[10], new int[10], out _));
        Assert.Throws<ArgumentException>(() => writer.TryWrite(new ChunkCoordinate(0, 0, 0), 7u, [], default, out _));
    }

    [Fact]
    public void Every_truncation_of_a_record_is_refused()
    {
        byte[] serialized = Compressible(3_000, seed: 11);
        using var writer = new ChunkRecordWriter();
        Assert.True(writer.TryWrite(new ChunkCoordinate(-Billion, 0, Billion), 7u, serialized, Heights(seed: 12), out _));
        byte[] record = writer.Record.ToArray();

        for (int length = 0; length < record.Length; length++)
        {
            Assert.False(ChunkWire.TryReadHeader(record.AsSpan(0, length), out _, out string? reason), $"{length} bytes");
            Assert.NotNull(reason);
        }
    }

    [Fact]
    public void A_record_with_bytes_after_its_blocks_is_refused()
    {
        using var writer = new ChunkRecordWriter();
        Assert.True(writer.TryWrite(new ChunkCoordinate(1, 1, 1), 7u, Compressible(1_000, seed: 13), default, out _));
        byte[] record = [.. writer.Record, 0];

        Assert.False(ChunkWire.TryReadHeader(record, out _, out string? reason));
        Assert.Contains("length of the record", reason);
    }

    [Theory]
    [InlineData(0u, 10u, 0u, "serialized chunk")]
    [InlineData(ChunkWire.MaxRawLength + 1u, 10u, 0u, "serialized chunk")]
    [InlineData(100u, 0u, 0u, "compressed chunk")]
    [InlineData(10u, 100u, 0u, "compressed chunk")]
    [InlineData(100u, 10u, 100_000u, "compressed heights")]
    [InlineData(100u, 10u, 50u, "length of the record")]
    public void A_header_whose_lengths_are_out_of_bounds_or_disagree_is_refused(uint rawLength, uint chunkLength, uint heightsLength, string expected)
    {
        // The body holds the announced chunk only: the heights it announces, if any, are missing.
        byte[] record = Record(0, 0, 0, rawLength, chunkLength, heightsLength, new byte[chunkLength]);

        Assert.False(ChunkWire.TryReadHeader(record, out _, out string? reason));
        Assert.Contains(expected, reason);
    }

    [Fact]
    public void A_header_whose_attachments_leave_no_chunk_is_refused()
    {
        byte[] record = Record(0, 0, 0, 100, 10, 0, new byte[10], attachmentsLength: 100);

        Assert.False(ChunkWire.TryReadHeader(record, out _, out string? reason));
        Assert.Contains("attachments", reason);
    }

    [Fact]
    public void A_header_with_an_overlong_integer_is_refused()
    {
        // Six groups for a 32-bit integer.
        byte[] record = [0x80, 0x80, 0x80, 0x80, 0x80, 0x01, 0, 0, 1, 1, 0, 0, 0];

        Assert.False(ChunkWire.TryReadHeader(record, out _, out string? reason));
        Assert.Contains("malformed", reason);
    }

    [Fact]
    public void A_record_longer_than_a_client_accepts_is_refused_before_its_header_is_read()
    {
        byte[] record = new byte[ChunkWire.MaxRecordSize + 1];

        Assert.False(ChunkWire.TryReadHeader(record, out _, out string? reason));
        Assert.Contains("longer", reason);
    }

    [Fact]
    public void An_invalid_lz4_block_of_the_chunk_is_refused()
    {
        // A literal run that announces more bytes than the block holds.
        byte[] block = [0xF0, 0xFF, 0xFF, 0x01, 0x02];
        byte[] record = Record(4, 5, 6, 1_000, (uint)block.Length, 0, block);
        Assert.True(ChunkWire.TryReadHeader(record, out ChunkRecordHeader header, out _));

        Assert.False(ChunkWire.TryDecompressChunk(record, header, new byte[header.RawLength], out string? reason));
        Assert.Contains("LZ4", reason);
    }

    [Fact]
    public void A_valid_lz4_block_of_another_length_than_announced_is_refused()
    {
        byte[] serialized = Compressible(500, seed: 14);
        byte[] block = new byte[ChunkWire.MaxCompressedLength(serialized.Length)];
        int length = ChunkWire.Compress(serialized, block);
        byte[] record = Record(0, 0, 0, 499, (uint)length, 0, block.AsSpan(0, length));
        Assert.True(ChunkWire.TryReadHeader(record, out ChunkRecordHeader header, out _));

        Assert.False(ChunkWire.TryDecompressChunk(record, header, new byte[1_000], out string? reason));
        Assert.NotNull(reason);
    }

    [Fact]
    public void An_invalid_lz4_block_of_the_heights_is_refused()
    {
        byte[] serialized = Compressible(500, seed: 15);
        byte[] chunk = new byte[ChunkWire.MaxCompressedLength(serialized.Length)];
        int length = ChunkWire.Compress(serialized, chunk);
        byte[] heights = [0x10, 0x01];
        byte[] record = Record(0, 0, 0, (uint)serialized.Length, (uint)length, (uint)heights.Length, [.. chunk.AsSpan(0, length), .. heights]);
        Assert.True(ChunkWire.TryReadHeader(record, out ChunkRecordHeader header, out _));
        Assert.True(ChunkWire.TryDecompressChunk(record, header, new byte[serialized.Length], out _));

        Assert.False(ChunkWire.TryDecompressHeights(record, header, new int[ChunkWire.HeightCount], out string? reason));
        Assert.Contains("heights", reason);
    }

    [Fact]
    public void The_assembler_rejects_a_fragment_without_a_valid_flag_and_starts_again()
    {
        using var assembler = new ChunkFragmentAssembler();
        Assert.Equal(FragmentResult.Incomplete, assembler.Add([1, 9, 9], out _, out _));

        Assert.Equal(FragmentResult.Rejected, assembler.Add([2, 9, 9], out _, out string? reason));
        Assert.NotNull(reason);
        Assert.False(assembler.IsPending);
        Assert.Equal(FragmentResult.Rejected, assembler.Add([], out _, out _));

        Assert.Equal(FragmentResult.Complete, assembler.Add([0, 7], out ReadOnlySpan<byte> record, out _));
        Assert.Equal([7], record.ToArray());
    }

    [Fact]
    public void The_assembler_rejects_a_fragment_without_bytes_and_drops_the_rest_of_its_record()
    {
        using var assembler = new ChunkFragmentAssembler();
        Assert.Equal(FragmentResult.Incomplete, assembler.Add([1, 9], out _, out _));

        Assert.Equal(FragmentResult.Rejected, assembler.Add([1], out _, out string? reason));
        Assert.NotNull(reason);
        Assert.Equal(FragmentResult.Incomplete, assembler.Add([0, 9, 9], out _, out reason));
        Assert.Null(reason);

        Assert.Equal(FragmentResult.Complete, assembler.Add([0, 5, 6], out ReadOnlySpan<byte> record, out _));
        Assert.Equal([5, 6], record.ToArray());
    }

    [Fact]
    public void Fragments_beyond_the_longest_record_are_rejected_then_dropped_until_the_last()
    {
        using var assembler = new ChunkFragmentAssembler();
        byte[] fragment = new byte[1 + ChunkWire.FragmentSize];
        fragment[0] = 1;
        int accepted = ChunkWire.MaxRecordSize / ChunkWire.FragmentSize;
        for (int i = 0; i < accepted; i++)
        {
            Assert.Equal(FragmentResult.Incomplete, assembler.Add(fragment, out _, out _));
        }

        Assert.Equal(FragmentResult.Rejected, assembler.Add(fragment, out _, out string? reason));
        Assert.Contains("longer", reason);
        Assert.False(assembler.IsPending);

        // The other fragments of the refused record go, the last included, without being rejected twice.
        Assert.Equal(FragmentResult.Incomplete, assembler.Add(fragment, out _, out reason));
        Assert.Null(reason);
        fragment[0] = 0;
        Assert.Equal(FragmentResult.Incomplete, assembler.Add(fragment, out _, out _));

        Assert.Equal(FragmentResult.Complete, assembler.Add([0, 1, 2, 3], out ReadOnlySpan<byte> record, out _));
        Assert.Equal([1, 2, 3], record.ToArray());
    }

    [Fact]
    public void Writing_cutting_assembling_and_reading_a_record_allocate_nothing_once_the_buffers_have_grown()
    {
        byte[] small = Compressible(8_000, seed: 16);
        byte[] large = Noise(150_000, seed: 17);
        int[] heights = Heights(seed: 18);
        byte[] chunk = new byte[large.Length];
        int[] readHeights = new int[ChunkWire.HeightCount];
        using var writer = new ChunkRecordWriter();
        using var assembler = new ChunkFragmentAssembler();
        long checksum = 0;

        void Work()
        {
            for (int i = 0; i < 4; i++)
            {
                byte[] serialized = (i & 1) == 0 ? small : large;
                if (!writer.TryWrite(new ChunkCoordinate(Billion, i, -Billion), 7u, serialized, (i & 2) == 0 ? heights : default, out _))
                {
                    return;
                }

                for (int f = 0; f < writer.FragmentCount; f++)
                {
                    if (assembler.Add(writer.GetFragment(f), out ReadOnlySpan<byte> record, out _) == FragmentResult.Complete
                        && ChunkWire.TryReadHeader(record, out ChunkRecordHeader header, out _)
                        && ChunkWire.TryDecompressChunk(record, header, chunk, out _))
                    {
                        checksum += header.RawLength + chunk[header.RawLength - 1];
                        if (header.HasHeights && ChunkWire.TryDecompressHeights(record, header, readHeights, out _))
                        {
                            checksum += readHeights[17];
                        }
                    }
                }
            }
        }

        AssertNoAllocation(Work);
        Assert.True(checksum > 0);
    }

    private static void AssertNoAllocation(Action work)
    {
        // The first round grows the buffers and compiles the code paths.
        work();

        // The runtime may allocate now and then on this thread, such as while it compiles methods again: a round without allocation must come.
        long allocated = -1;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            work();
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);
    }

    /// <summary>Reads a record back and checks its chunk and its heights.</summary>
    private static ChunkRecordHeader ReadBack(ReadOnlySpan<byte> record, byte[] serialized, int[]? expectedHeights)
    {
        Assert.True(ChunkWire.TryReadHeader(record, out ChunkRecordHeader header, out string? reason), reason);
        Assert.Equal(serialized.Length, header.RawLength);

        byte[] chunk = new byte[header.RawLength];
        Assert.True(ChunkWire.TryDecompressChunk(record, header, chunk, out reason), reason);
        Assert.Equal(serialized, chunk);

        Assert.Equal(expectedHeights is not null, header.HasHeights);
        if (expectedHeights is not null)
        {
            int[] heights = new int[ChunkWire.HeightCount];
            Assert.True(ChunkWire.TryDecompressHeights(record, header, heights, out reason), reason);
            Assert.Equal(expectedHeights, heights);
        }

        return header;
    }

    /// <summary>Writes a record by hand, whatever its lengths announce.</summary>
    private static byte[] Record(int x, int y, int z, uint rawLength, uint chunkLength, uint heightsLength, ReadOnlySpan<byte> body, uint attachmentsLength = 0)
    {
        byte[] header = new byte[ChunkWire.MaxHeaderSize];
        var writer = new BitWriter(header);
        writer.WriteVarInt32(x);
        writer.WriteVarInt32(y);
        writer.WriteVarInt32(z);
        writer.WriteVarUInt32(7);
        writer.WriteVarUInt32(rawLength);
        writer.WriteVarUInt32(chunkLength);
        writer.WriteVarUInt32(heightsLength);
        writer.WriteVarUInt32(attachmentsLength);
        return [.. writer.WrittenSpan, .. body];
    }

    /// <summary>Bytes like those of a chunk with a small palette: long runs of a few values.</summary>
    private static byte[] Compressible(int length, int seed)
    {
        var random = new Random(seed);
        byte[] bytes = new byte[length];
        int i = 0;
        while (i < length)
        {
            int run = Math.Min(length - i, random.Next(16, 256));
            bytes.AsSpan(i, run).Fill((byte)random.Next(4));
            i += run;
        }

        return bytes;
    }

    private static byte[] Noise(int length, int seed)
    {
        byte[] bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    /// <summary>Heights of hilly ground, with columns where none is known.</summary>
    private static int[] Heights(int seed)
    {
        var random = new Random(seed);
        int[] heights = new int[ChunkWire.HeightCount];
        for (int i = 0; i < heights.Length; i++)
        {
            heights[i] = random.Next(20) == 0 ? int.MinValue : 1_000_000 + random.Next(-40, 40);
        }

        return heights;
    }
}
