// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core.Mathematics;
using Nobara.Network.Entities;
using Nobara.Voxel;

namespace Nobara.Network.Voxel.Tests;

/// <summary>The record of a chunk difference, without an engine.</summary>
public sealed class ChunkDiffWireTests
{
    [Theory]
    [InlineData(0, 0, 0, (byte)0)]
    [InlineData(-3, 7, 1_000_000_000, (byte)8)]
    public void Reads_back_the_header_it_wrote(int x, int y, int z, byte bits)
    {
        var flags = (DiffFlags)bits;
        var buffer = new DiffBuffer();
        var written = new ChunkDiffHeader(new ChunkCoordinate(x, y, z), 10, 12, flags, 3, 0, 3);
        ChunkDiffWire.WriteHeader(buffer, written);
        buffer.WriteBytes([1, 2, 3]);

        Assert.True(ChunkDiffWire.TryReadHeader(buffer.Span, out ChunkDiffHeader read, out string? reason), reason);
        Assert.Equal(written.Chunk, read.Chunk);
        Assert.Equal(10u, read.Before);
        Assert.Equal(12u, read.After);
        Assert.Equal(flags, read.Flags);
        Assert.Equal(3, read.RawLength);
        Assert.False(read.IsCompressed);
    }

    [Theory]
    [InlineData((byte)16, 1UL << 16)]
    [InlineData((byte)(16 | 32 | 8), ((ulong)int.MaxValue << 16) | ushort.MaxValue)]
    public void Reads_back_the_grid_of_a_header(byte bits, ulong grid)
    {
        var buffer = new DiffBuffer();
        ChunkDiffWire.WriteHeader(buffer, new ChunkDiffHeader(new ChunkCoordinate(-1, 2, 3), 0, 7, (DiffFlags)bits, 3, 0, 3, grid));
        buffer.WriteBytes([1, 2, 3]);

        Assert.True(ChunkDiffWire.TryReadHeader(buffer.Span, out ChunkDiffHeader read, out string? reason), reason);
        Assert.True(read.IsOnGrid);
        Assert.Equal(grid, read.Grid);
        Assert.Equal((bits & 32) != 0, read.IsFresh);
        Assert.Equal(7u, read.After);
    }

    [Theory]
    [InlineData((byte)32, 1UL << 16)]
    [InlineData((byte)(16 | 1), 1UL << 16)]
    [InlineData((byte)16, 5UL)]
    [InlineData((byte)16, ((ulong)int.MaxValue + 1) << 16)]
    public void Refuses_a_grid_header_that_contradicts_itself(byte bits, ulong grid)
    {
        var buffer = new DiffBuffer();
        ChunkDiffWire.WriteHeader(buffer, new ChunkDiffHeader(default, 0, 1, (DiffFlags)bits, 3, 0, 3, grid));
        buffer.WriteBytes([1, 2, 3]);

        Assert.False(ChunkDiffWire.TryReadHeader(buffer.Span, out _, out string? reason));
        Assert.NotNull(reason);
    }

    [Fact]
    public void Gives_back_a_payload_that_was_compressed()
    {
        byte[] raw = new byte[600];
        for (int i = 0; i < raw.Length; i++)
        {
            raw[i] = (byte)(i / 100);
        }

        byte[] packed = new byte[ChunkDiffWire.MaxCompressedLength(raw.Length)];
        int length = K4os.Compression.LZ4.LZ4Codec.Encode(raw, packed);
        var buffer = new DiffBuffer();
        ChunkDiffWire.WriteHeader(buffer, new ChunkDiffHeader(default, 1, 2, DiffFlags.Compressed, raw.Length, 0, length));
        buffer.WriteBytes(packed.AsSpan(0, length));

        Assert.True(ChunkDiffWire.TryReadHeader(buffer.Span, out ChunkDiffHeader header, out string? reason), reason);
        Assert.True(header.IsCompressed);
        Assert.True(ChunkDiffWire.TryGetPayload(buffer.Span, header, new byte[raw.Length], out ReadOnlySpan<byte> payload, out reason), reason);
        Assert.True(payload.SequenceEqual(raw));
    }

    [Fact]
    public void Refuses_a_compressed_payload_of_another_length_than_announced()
    {
        byte[] raw = new byte[600];
        byte[] packed = new byte[ChunkDiffWire.MaxCompressedLength(raw.Length)];
        int length = K4os.Compression.LZ4.LZ4Codec.Encode(raw, packed);
        var buffer = new DiffBuffer();
        ChunkDiffWire.WriteHeader(buffer, new ChunkDiffHeader(default, 1, 2, DiffFlags.Compressed, raw.Length + 5, 0, length));
        buffer.WriteBytes(packed.AsSpan(0, length));

        Assert.True(ChunkDiffWire.TryReadHeader(buffer.Span, out ChunkDiffHeader header, out _));
        Assert.False(ChunkDiffWire.TryGetPayload(buffer.Span, header, new byte[raw.Length + 5], out _, out string? reason));
        Assert.NotNull(reason);
    }

    [Fact]
    public void Refuses_a_malformed_header()
    {
        var buffer = new DiffBuffer();

        // Truncated.
        buffer.WriteZigzag(1);
        Assert.False(ChunkDiffWire.TryReadHeader(buffer.Span, out _, out string? reason));
        Assert.Contains("truncated", reason, StringComparison.Ordinal);

        // A flag that does not exist, then a whole chunk that claims to be compressed.
        foreach (byte flags in new byte[] { 0x80, (byte)(DiffFlags.Full | DiffFlags.Compressed) })
        {
            buffer.Clear();
            buffer.WriteZigzag(0);
            buffer.WriteZigzag(0);
            buffer.WriteZigzag(0);
            buffer.WriteVarUInt(1);
            buffer.WriteVarUInt(2);
            buffer.WriteByte(flags);
            buffer.WriteVarUInt(3);
            buffer.WriteVarUInt(3);
            buffer.WriteBytes([1, 2, 3]);
            Assert.False(ChunkDiffWire.TryReadHeader(buffer.Span, out _, out _));
        }

        // A length that does not agree with the record, or out of bounds.
        foreach (ulong raw in new ulong[] { 0, 4, (ulong)ChunkWire.MaxDiffSize + 1 })
        {
            buffer.Clear();
            buffer.WriteZigzag(0);
            buffer.WriteZigzag(0);
            buffer.WriteZigzag(0);
            buffer.WriteVarUInt(1);
            buffer.WriteVarUInt(2);
            buffer.WriteByte(0);
            buffer.WriteVarUInt(raw);
            buffer.WriteBytes([1, 2, 3]);
            Assert.False(ChunkDiffWire.TryReadHeader(buffer.Span, out _, out _), $"A length of {raw} was accepted.");
        }
    }

    [Fact]
    public void Reads_the_values_of_a_buffer_and_flags_a_read_past_its_end()
    {
        var buffer = new DiffBuffer(16);
        buffer.WriteByte(200);
        buffer.WriteUInt16(0xBEEF);
        buffer.WriteVarUInt(uint.MaxValue);
        buffer.WriteZigzag(-12345);
        buffer.WriteString("héllo");

        var reader = new DiffReader(buffer.Span);
        Assert.Equal(200, reader.ReadByte());
        Assert.Equal(0xBEEF, reader.ReadUInt16());
        Assert.Equal(uint.MaxValue, reader.ReadVarUInt());
        Assert.Equal(-12345, reader.ReadZigzag());
        Assert.Equal("héllo", reader.ReadString(ChunkDiffWire.MaxNameBytes));
        Assert.False(reader.HasError);
        reader.ReadByte();
        Assert.True(reader.HasError);
    }

    [Fact]
    public void Refuses_a_string_that_is_too_long_or_not_utf8()
    {
        var buffer = new DiffBuffer();
        buffer.WriteVarUInt(300);
        buffer.WriteBytes(new byte[300]);
        var reader = new DiffReader(buffer.Span);
        Assert.Null(reader.ReadString(ChunkDiffWire.MaxNameBytes));
        Assert.True(reader.HasError);

        buffer.Clear();
        buffer.WriteVarUInt(2);
        buffer.WriteBytes([0xC3, 0x28]);
        reader = new DiffReader(buffer.Span);
        Assert.Null(reader.ReadString(ChunkDiffWire.MaxNameBytes));
        Assert.True(reader.HasError);
    }

    [Fact]
    public void Refuses_events_that_claim_more_than_the_bounds()
    {
        var buffer = new DiffBuffer();
        buffer.WriteVarUInt(ChunkDiffWire.MaxEvents + 1);
        var reader = new DiffReader(buffer.Span);
        Assert.False(ChunkDiffWire.TryReadEvents(ref reader, null, default, [], out string? reason));
        Assert.NotNull(reason);
    }

    [Theory]
    [InlineData(0, (ushort)0)]
    [InlineData(1, (ushort)0)]
    [InlineData(int.MaxValue, ushort.MaxValue)]
    public void Reads_back_the_entity_of_an_actor_and_its_network_identifier(int index, ushort generation)
    {
        var id = new NetworkEntityId(index, generation);
        var buffer = new DiffBuffer();
        WriteEvent(buffer, BlockActor.OfEntity(0x0000_0003_0000_0007UL), id);

        var reader = new DiffReader(buffer.Span);
        var events = new List<ChunkDisplayEvent>();
        Assert.True(ChunkDiffWire.TryReadEvents(ref reader, null, new ChunkCoordinate(1, 2, 3), events, out string? reason), reason);
        Assert.Equal(0, reader.Remaining);
        ChunkDisplayEvent read = Assert.Single(events);
        Assert.Equal(BlockActorKind.Entity, read.ActorKind);
        Assert.Equal(0x0000_0003_0000_0007UL, read.ActorEntity);
        Assert.Equal(id, read.ActorNetworkId);
        Assert.False(read.IsLocalActor);
        Assert.Equal(2, read.CellCount);
        Assert.Equal(new DisplayCell(5, 0, 9), Assert.Single(read.Cells));
    }

    [Fact]
    public void Writes_no_network_identifier_for_an_actor_that_is_not_an_entity()
    {
        var buffer = new DiffBuffer();
        WriteEvent(buffer, BlockActor.OfCommand("fill"), new NetworkEntityId(4, 1));

        var reader = new DiffReader(buffer.Span);
        var events = new List<ChunkDisplayEvent>();
        Assert.True(ChunkDiffWire.TryReadEvents(ref reader, null, default, events, out string? reason), reason);
        ChunkDisplayEvent read = Assert.Single(events);
        Assert.Equal("fill", read.ActorName);
        Assert.Equal(default, read.ActorNetworkId);
    }

    [Theory]
    [InlineData(1UL)]
    [InlineData((ulong)int.MaxValue + 2)]
    [InlineData(ulong.MaxValue)]
    public void Refuses_an_event_whose_network_entity_is_out_of_bounds(ulong indexPlusOne)
    {
        var buffer = new DiffBuffer();
        buffer.WriteVarUInt(1);
        buffer.WriteString("hand");
        buffer.WriteByte((byte)BlockActorKind.Entity);
        buffer.WriteVarUInt(7);
        buffer.WriteVarUInt(indexPlusOne);
        buffer.WriteUInt16(0);
        buffer.WriteVarUInt(0);
        buffer.WriteVarUInt(0);

        var reader = new DiffReader(buffer.Span);
        Assert.False(ChunkDiffWire.TryReadEvents(ref reader, null, default, [], out string? reason));
        Assert.NotNull(reason);
    }

    [Fact]
    public void Refuses_an_event_whose_network_entity_has_no_generation()
    {
        var buffer = new DiffBuffer();
        buffer.WriteVarUInt(1);
        buffer.WriteString("hand");
        buffer.WriteByte((byte)BlockActorKind.Entity);
        buffer.WriteVarUInt(7);
        buffer.WriteVarUInt(5);

        var reader = new DiffReader(buffer.Span);
        Assert.False(ChunkDiffWire.TryReadEvents(ref reader, null, default, [], out string? reason));
        Assert.NotNull(reason);
    }

    /// <summary>Writes one display event, as a server writes it: a cause, an actor, two cells changed and one listed.</summary>
    private static void WriteEvent(DiffBuffer buffer, BlockActor actor, NetworkEntityId actorId)
    {
        buffer.WriteVarUInt(1);
        buffer.WriteString("hand");
        ChunkDiffWire.WriteActor(buffer, actor, actorId);
        buffer.WriteVarUInt(2);
        buffer.WriteVarUInt(1);
        buffer.WriteUInt16(5);
        buffer.WriteVarUInt(0);
        buffer.WriteVarUInt(9);
    }
}
