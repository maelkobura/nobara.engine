// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Text;
using Nobara.Core.Mathematics;

namespace Nobara.Network.Tests;

/// <summary>The bit writer and reader: round trips of every value, refused writes, and malformed input that never throws.</summary>
public sealed class BitStreamTests
{
    private static readonly QuantizedFloat Unit = new(-1f, 1f, 0.001f);

    private static readonly QuantizedFloat ChunkLocal = new(0f, WorldPosition.ChunkSize, 1f / 1024);

    private delegate void Write(ref BitWriter writer);

    private delegate void Read(ref BitReader reader);

    [Fact]
    public void Reads_back_every_bit_count_at_every_bit_offset()
    {
        var buffer = new byte[32];
        for (int offset = 0; offset < 8; offset++)
        {
            for (int count = 0; count <= 64; count++)
            {
                ulong value = count == 64 ? 0xA5C3_0F96_5AF0_3C69 : 0xA5C3_0F96_5AF0_3C69 & ((1UL << count) - 1);
                var writer = new BitWriter(buffer);
                writer.WriteBits(0b101_0101 & ((1UL << offset) - 1), offset);
                writer.WriteBits(value, count);
                writer.WriteBits(0b11, 2);
                Assert.False(writer.HasError);
                Assert.Equal(offset + count + 2, writer.BitPosition);
                Assert.Equal((offset + count + 2 + 7) / 8, writer.BytesWritten);

                var reader = new BitReader(writer.WrittenSpan);
                Assert.Equal(0b101_0101 & ((1UL << offset) - 1), reader.ReadBits(offset));
                Assert.Equal(value, reader.ReadBits(count));
                Assert.Equal(0b11UL, reader.ReadBits(2));
                Assert.False(reader.HasError);
            }
        }
    }

    [Fact]
    public void Clears_the_bits_after_the_last_one_written_in_a_reused_buffer()
    {
        byte[] buffer = [0xFF, 0xFF, 0xFF];
        var writer = new BitWriter(buffer);
        writer.WriteBits(0b1, 1);
        writer.WriteBits(0, 8);

        Assert.Equal(new byte[] { 0x01, 0x00 }, writer.WrittenSpan.ToArray());
    }

    [Fact]
    public void Reads_back_booleans_on_one_bit_each()
    {
        bool[] values = [true, false, false, true, true, true, false, true, false];
        var buffer = new byte[2];
        var writer = new BitWriter(buffer);
        foreach (bool value in values)
        {
            writer.WriteBool(value);
        }

        Assert.Equal(values.Length, writer.BitPosition);
        var reader = new BitReader(buffer);
        foreach (bool value in values)
        {
            Assert.Equal(value, reader.ReadBool());
        }

        Assert.False(reader.HasError);
    }

    [Fact]
    public void Reads_back_full_width_integers_at_their_bounds()
    {
        var buffer = new byte[128];
        var writer = new BitWriter(buffer);
        writer.WriteBool(true);
        writer.WriteByte(byte.MinValue);
        writer.WriteByte(byte.MaxValue);
        writer.WriteSByte(sbyte.MinValue);
        writer.WriteSByte(sbyte.MaxValue);
        writer.WriteUInt16(ushort.MinValue);
        writer.WriteUInt16(ushort.MaxValue);
        writer.WriteInt16(short.MinValue);
        writer.WriteInt16(short.MaxValue);
        writer.WriteUInt32(uint.MinValue);
        writer.WriteUInt32(uint.MaxValue);
        writer.WriteInt32(int.MinValue);
        writer.WriteInt32(int.MaxValue);
        writer.WriteInt32(-1);
        writer.WriteUInt64(ulong.MinValue);
        writer.WriteUInt64(ulong.MaxValue);
        writer.WriteInt64(long.MinValue);
        writer.WriteInt64(long.MaxValue);
        writer.WriteInt64(-1);
        Assert.False(writer.HasError);
        Assert.Equal(1 + (4 * 8) + (4 * 16) + (5 * 32) + (5 * 64), writer.BitPosition);

        var reader = new BitReader(writer.WrittenSpan);
        Assert.True(reader.ReadBool());
        Assert.Equal(byte.MinValue, reader.ReadByte());
        Assert.Equal(byte.MaxValue, reader.ReadByte());
        Assert.Equal(sbyte.MinValue, reader.ReadSByte());
        Assert.Equal(sbyte.MaxValue, reader.ReadSByte());
        Assert.Equal(ushort.MinValue, reader.ReadUInt16());
        Assert.Equal(ushort.MaxValue, reader.ReadUInt16());
        Assert.Equal(short.MinValue, reader.ReadInt16());
        Assert.Equal(short.MaxValue, reader.ReadInt16());
        Assert.Equal(uint.MinValue, reader.ReadUInt32());
        Assert.Equal(uint.MaxValue, reader.ReadUInt32());
        Assert.Equal(int.MinValue, reader.ReadInt32());
        Assert.Equal(int.MaxValue, reader.ReadInt32());
        Assert.Equal(-1, reader.ReadInt32());
        Assert.Equal(ulong.MinValue, reader.ReadUInt64());
        Assert.Equal(ulong.MaxValue, reader.ReadUInt64());
        Assert.Equal(long.MinValue, reader.ReadInt64());
        Assert.Equal(long.MaxValue, reader.ReadInt64());
        Assert.Equal(-1L, reader.ReadInt64());
        Assert.False(reader.HasError);
    }

    [Theory]
    [InlineData(0L, 0L, 0L, 0)]
    [InlineData(-7L, -7L, -7L, 0)]
    [InlineData(long.MinValue, long.MinValue, long.MinValue, 0)]
    [InlineData(1L, 0L, 1L, 1)]
    [InlineData(-5L, -5L, 10L, 4)]
    [InlineData(10L, -5L, 10L, 4)]
    [InlineData(3L, -5L, 10L, 4)]
    [InlineData(100L, -100L, 100L, 8)]
    [InlineData(long.MinValue, long.MinValue, long.MaxValue, 64)]
    [InlineData(long.MaxValue, long.MinValue, long.MaxValue, 64)]
    [InlineData(0L, long.MinValue, long.MaxValue, 64)]
    [InlineData(-1L, long.MinValue, long.MaxValue, 64)]
    [InlineData(long.MaxValue, long.MaxValue - 3, long.MaxValue, 2)]
    public void Reads_back_ranged_integers_on_the_bits_of_their_interval(long value, long min, long max, int bits)
    {
        var buffer = new byte[16];
        var writer = new BitWriter(buffer);
        writer.WriteRanged(value, min, max);
        writer.WriteBool(true);
        Assert.False(writer.HasError);
        Assert.Equal(bits + 1, writer.BitPosition);

        var reader = new BitReader(writer.WrittenSpan);
        Assert.Equal(value, reader.ReadRanged(min, max));
        Assert.True(reader.ReadBool());
        Assert.False(reader.HasError);
    }

    [Theory]
    [InlineData(0UL, 0UL, 0)]
    [InlineData(0b1010_0000UL, 0b1011_0000UL, 8)]
    [InlineData(0b0011_0000UL, 0b1011_0000UL, 8)]
    [InlineData(0UL, 0b1UL, 1)]
    [InlineData(0x8000_0000_0000_0001UL, 0x8000_0000_0000_0001UL, 64)]
    [InlineData(ulong.MaxValue, ulong.MaxValue, 64)]
    public void Reads_back_flags_on_the_bits_of_their_mask(ulong value, ulong mask, int bits)
    {
        var buffer = new byte[16];
        var writer = new BitWriter(buffer);
        writer.WriteFlags(value, mask);
        Assert.False(writer.HasError);
        Assert.Equal(bits, writer.BitPosition);

        var reader = new BitReader(buffer, bits);
        Assert.Equal(value, reader.ReadFlags(mask));
        Assert.False(reader.HasError);
    }

    [Theory]
    [InlineData(0u, 1)]
    [InlineData(1u, 1)]
    [InlineData(127u, 1)]
    [InlineData(128u, 2)]
    [InlineData(16_383u, 2)]
    [InlineData(16_384u, 3)]
    [InlineData(0x0FFF_FFFFu, 4)]
    [InlineData(0x1000_0000u, 5)]
    [InlineData(uint.MaxValue, 5)]
    public void Reads_back_unsigned_32_bit_varints_on_their_groups(uint value, int groups)
    {
        var buffer = new byte[8];
        var writer = new BitWriter(buffer);
        writer.WriteVarUInt32(value);
        Assert.Equal(groups * 8, writer.BitPosition);

        var reader = new BitReader(writer.WrittenSpan);
        Assert.Equal(value, reader.ReadVarUInt32());
        Assert.False(reader.HasError);
        Assert.Equal(0, reader.RemainingBits);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-1, 1)]
    [InlineData(1, 1)]
    [InlineData(-64, 1)]
    [InlineData(63, 1)]
    [InlineData(64, 2)]
    [InlineData(-65, 2)]
    [InlineData(int.MaxValue, 5)]
    [InlineData(int.MinValue, 5)]
    public void Reads_back_signed_32_bit_varints_zigzag_encoded(int value, int groups)
    {
        var buffer = new byte[8];
        var writer = new BitWriter(buffer);
        writer.WriteVarInt32(value);
        Assert.Equal(groups * 8, writer.BitPosition);

        var reader = new BitReader(writer.WrittenSpan);
        Assert.Equal(value, reader.ReadVarInt32());
        Assert.False(reader.HasError);
    }

    [Theory]
    [InlineData(0UL, 1)]
    [InlineData(127UL, 1)]
    [InlineData(128UL, 2)]
    [InlineData(uint.MaxValue, 5)]
    [InlineData(0x0100_0000_0000_0000UL, 9)]
    [InlineData(0x7FFF_FFFF_FFFF_FFFFUL, 9)]
    [InlineData(0x8000_0000_0000_0000UL, 10)]
    [InlineData(ulong.MaxValue, 10)]
    public void Reads_back_unsigned_64_bit_varints_on_their_groups(ulong value, int groups)
    {
        var buffer = new byte[16];
        var writer = new BitWriter(buffer);
        writer.WriteVarUInt64(value);
        Assert.Equal(groups * 8, writer.BitPosition);

        var reader = new BitReader(writer.WrittenSpan);
        Assert.Equal(value, reader.ReadVarUInt64());
        Assert.False(reader.HasError);
    }

    [Theory]
    [InlineData(0L, 1)]
    [InlineData(-1L, 1)]
    [InlineData(1L, 1)]
    [InlineData(int.MinValue, 5)]
    [InlineData(long.MaxValue, 10)]
    [InlineData(long.MinValue, 10)]
    public void Reads_back_signed_64_bit_varints_zigzag_encoded(long value, int groups)
    {
        var buffer = new byte[16];
        var writer = new BitWriter(buffer);
        writer.WriteVarInt64(value);
        Assert.Equal(groups * 8, writer.BitPosition);

        var reader = new BitReader(writer.WrittenSpan);
        Assert.Equal(value, reader.ReadVarInt64());
        Assert.False(reader.HasError);
    }

    [Fact]
    public void Reads_back_floats_and_doubles_bit_for_bit()
    {
        float[] singles = [0f, -0f, 1.5f, -3.25e-5f, float.MaxValue, float.MinValue, float.Epsilon, -float.Epsilon, MathF.PI];
        double[] doubles = [0d, -0d, 1e300, -1e-300, double.MaxValue, double.MinValue, double.Epsilon, Math.E];
        var buffer = new byte[256];
        var writer = new BitWriter(buffer);
        writer.WriteBool(true);
        foreach (float value in singles)
        {
            writer.WriteSingle(value);
        }

        foreach (double value in doubles)
        {
            writer.WriteDouble(value);
        }

        Assert.False(writer.HasError);
        var reader = new BitReader(writer.WrittenSpan);
        Assert.True(reader.ReadBool());
        foreach (float value in singles)
        {
            Assert.Equal(BitConverter.SingleToUInt32Bits(value), BitConverter.SingleToUInt32Bits(reader.ReadSingle()));
        }

        foreach (double value in doubles)
        {
            Assert.Equal(BitConverter.DoubleToUInt64Bits(value), BitConverter.DoubleToUInt64Bits(reader.ReadDouble()));
        }

        Assert.False(reader.HasError);
    }

    [Fact]
    public void Reads_back_full_vectors_exactly()
    {
        var two = new Vector2(-1.25f, 3e7f);
        var three = new Vector3(float.MaxValue, -0.001f, 42f);
        var buffer = new byte[32];
        var writer = new BitWriter(buffer);
        writer.WriteVector2(two);
        writer.WriteVector3(three);
        Assert.False(writer.HasError);
        Assert.Equal(64 + 96, writer.BitPosition);

        var reader = new BitReader(writer.WrittenSpan);
        Assert.Equal(two, reader.ReadVector2());
        Assert.Equal(three, reader.ReadVector3());
        Assert.False(reader.HasError);
    }

    [Fact]
    public void Reads_back_quantized_vectors_within_the_error_of_their_quantization()
    {
        var two = new Vector2(-0.3333f, 0.9999f);
        var three = new Vector3(-1f, 0.123456f, 1f);
        var buffer = new byte[32];
        var writer = new BitWriter(buffer);
        writer.WriteQuantized(0.5f, Unit);
        writer.WriteVector2(two, Unit);
        writer.WriteVector3(three, Unit);
        Assert.False(writer.HasError);
        Assert.Equal(6 * Unit.BitCount, writer.BitPosition);

        var reader = new BitReader(writer.WrittenSpan);
        double tolerance = Unit.MaxError + 1e-6;
        Assert.InRange(reader.ReadQuantized(Unit), 0.5f - tolerance, 0.5f + tolerance);
        Vector2 readTwo = reader.ReadVector2(Unit);
        Vector3 readThree = reader.ReadVector3(Unit);
        Assert.False(reader.HasError);
        Assert.InRange(Math.Abs(readTwo.X - two.X), 0, tolerance);
        Assert.InRange(Math.Abs(readTwo.Y - two.Y), 0, tolerance);
        Assert.InRange(Math.Abs(readThree.X - three.X), 0, tolerance);
        Assert.InRange(Math.Abs(readThree.Y - three.Y), 0, tolerance);
        Assert.InRange(Math.Abs(readThree.Z - three.Z), 0, tolerance);
    }

    [Fact]
    public void Reads_back_a_quaternion_as_the_same_rotation()
    {
        Quaternion rotation = Quaternion.CreateFromYawPitchRoll(0.7f, -1.2f, 2.9f);
        var buffer = new byte[16];
        var writer = new BitWriter(buffer);
        writer.WriteQuaternion(rotation);
        writer.WriteQuaternion(rotation * 3f, CompressedQuaternion.MaxBitsPerComponent);
        Assert.False(writer.HasError);
        Assert.Equal(CompressedQuaternion.BitCount(CompressedQuaternion.DefaultBitsPerComponent) + CompressedQuaternion.BitCount(20), writer.BitPosition);

        var reader = new BitReader(writer.WrittenSpan);
        Quaternion coarse = reader.ReadQuaternion();
        Quaternion fine = reader.ReadQuaternion(CompressedQuaternion.MaxBitsPerComponent);
        Assert.False(reader.HasError);
        Assert.InRange(MathF.Abs(Quaternion.Dot(coarse, rotation)), 0.9999f, 1.0001f);
        Assert.InRange(MathF.Abs(Quaternion.Dot(fine, rotation)), 0.999999f, 1.000001f);
    }

    [Fact]
    public void Reads_back_world_positions_full_and_quantized()
    {
        var position = new WorldPosition(-3, 70, int.MinValue, new Vector3(0f, 31.999f, 12.5f));
        var buffer = new byte[64];
        var writer = new BitWriter(buffer);
        writer.WriteWorldPosition(position);
        writer.WriteWorldPosition(position, ChunkLocal);
        Assert.False(writer.HasError);

        var reader = new BitReader(writer.WrittenSpan);
        Assert.Equal(position, reader.ReadWorldPosition());
        WorldPosition quantized = reader.ReadWorldPosition(ChunkLocal);
        Assert.False(reader.HasError);
        AssertWithin(position, quantized, ChunkLocal.MaxError + 1e-5);
    }

    [Theory]
    [InlineData(1e9, -1e9, 1e9)]
    [InlineData(-1e9, 1e9, -1e9)]
    [InlineData(1e9 + 0.25, -1e9 + 17.5, 1e9 - 31.875)]
    [InlineData(-1e9 - 0.123456, 1e9 + 31.999, -1e9 + 7.777)]
    public void Reads_back_a_position_a_billion_blocks_away(double x, double y, double z)
    {
        WorldPosition position = WorldPosition.FromBlocks(x, y, z);
        var buffer = new byte[64];
        var writer = new BitWriter(buffer);
        writer.WriteWorldPosition(position);
        writer.WriteWorldPosition(position, ChunkLocal);
        Assert.False(writer.HasError);

        var reader = new BitReader(writer.WrittenSpan);
        WorldPosition full = reader.ReadWorldPosition();
        WorldPosition quantized = reader.ReadWorldPosition(ChunkLocal);
        Assert.False(reader.HasError);
        Assert.Equal(position, full);
        AssertWithin(position, quantized, ChunkLocal.MaxError + 1e-5);
    }

    [Fact]
    public void Reads_back_raw_bytes_from_the_next_byte_boundary()
    {
        byte[] payload = [0x00, 0xFF, 0x12, 0x34, 0x80];
        var buffer = new byte[16];
        Array.Fill(buffer, (byte)0xEE);
        var writer = new BitWriter(buffer);
        writer.WriteBits(0b101, 3);
        writer.WriteBytes(payload);
        writer.WriteBytes([]);
        writer.WriteBool(true);
        Assert.False(writer.HasError);
        Assert.Equal(0b0000_0101, buffer[0]);
        Assert.Equal(8 + (payload.Length * 8) + 1, writer.BitPosition);

        var reader = new BitReader(writer.WrittenSpan);
        Assert.Equal(0b101UL, reader.ReadBits(3));
        var read = new byte[payload.Length];
        Assert.True(reader.ReadBytes(read));
        Assert.True(reader.ReadBytes([]));
        Assert.True(reader.ReadBool());
        Assert.False(reader.HasError);
        Assert.Equal(payload, read);
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("héllo wörld")]
    [InlineData("日本語のテキスト")]
    [InlineData("game \U0001F3AE pad")]
    public void Reads_back_strings_in_utf8_including_non_ascii(string value)
    {
        int bytes = Encoding.UTF8.GetByteCount(value);
        var buffer = new byte[128];
        var writer = new BitWriter(buffer);
        writer.WriteBool(true);
        writer.WriteString(value, bytes);
        writer.WriteString(value, 64);
        writer.WriteBool(true);
        Assert.False(writer.HasError);

        var reader = new BitReader(writer.WrittenSpan);
        Assert.True(reader.ReadBool());
        Assert.Equal(value, reader.ReadString(bytes));
        Span<char> chars = stackalloc char[64];
        int count = reader.ReadString(chars, 64);
        Assert.True(reader.ReadBool());
        Assert.False(reader.HasError);
        Assert.Equal(value, chars[..count].ToString());
    }

    [Fact]
    public void Fails_a_write_that_does_not_fit_and_writes_nothing_after()
    {
        AssertWriteFails((ref BitWriter w) => w.WriteBits(0, 64), bufferSize: 8, prefixBits: 1);
        AssertWriteFails((ref BitWriter w) => w.WriteUInt32(1), bufferSize: 4, prefixBits: 1);
        AssertWriteFails((ref BitWriter w) => w.WriteVarUInt64(ulong.MaxValue), bufferSize: 10, prefixBits: 1, keepsPosition: false);
        AssertWriteFails((ref BitWriter w) => w.WriteBytes(new byte[4]), bufferSize: 4, prefixBits: 1, keepsPosition: false);
        AssertWriteFails((ref BitWriter w) => w.WriteString("abcd", 16), bufferSize: 4, prefixBits: 1, keepsPosition: false);
        AssertWriteFails((ref BitWriter w) => w.WriteBool(true), bufferSize: 0, prefixBits: 0);
    }

    [Fact]
    public void Fails_a_value_out_of_its_bounds()
    {
        AssertWriteFails((ref BitWriter w) => w.WriteRanged(11, 0, 10));
        AssertWriteFails((ref BitWriter w) => w.WriteRanged(-1, 0, 10));
        AssertWriteFails((ref BitWriter w) => w.WriteRanged(1, 0, 0));
        AssertWriteFails((ref BitWriter w) => w.WriteRanged(long.MinValue, long.MinValue + 1, long.MaxValue));
        AssertWriteFails((ref BitWriter w) => w.WriteFlags(0b100, 0b011));
        AssertWriteFails((ref BitWriter w) => w.WriteFlags(1, 0));
    }

    [Fact]
    public void Fails_a_value_with_bits_beyond_its_count()
    {
        AssertWriteFails((ref BitWriter w) => w.WriteBits(0b1000, 3));
        AssertWriteFails((ref BitWriter w) => w.WriteBits(1, 0));
        AssertWriteFails((ref BitWriter w) => w.WriteBits(1UL << 63, 63));
    }

    [Fact]
    public void Fails_a_value_that_is_not_finite()
    {
        AssertWriteFails((ref BitWriter w) => w.WriteSingle(float.NaN));
        AssertWriteFails((ref BitWriter w) => w.WriteSingle(float.PositiveInfinity));
        AssertWriteFails((ref BitWriter w) => w.WriteSingle(float.NegativeInfinity));
        AssertWriteFails((ref BitWriter w) => w.WriteDouble(double.NaN));
        AssertWriteFails((ref BitWriter w) => w.WriteDouble(double.PositiveInfinity));
        AssertWriteFails((ref BitWriter w) => w.WriteDouble(double.NegativeInfinity));
        AssertWriteFails((ref BitWriter w) => w.WriteQuantized(float.NaN, Unit));
        AssertWriteFails((ref BitWriter w) => w.WriteVector2(new Vector2(float.NaN, 0f)));
        AssertWriteFails((ref BitWriter w) => w.WriteVector3(new Vector3(1f, 2f, float.PositiveInfinity)), keepsPosition: false);
        AssertWriteFails((ref BitWriter w) => w.WriteVector3(new Vector3(float.NaN, 0f, 0f), Unit));
        AssertWriteFails((ref BitWriter w) => w.WriteQuaternion(new Quaternion(float.NaN, 0f, 0f, 1f)));
        AssertWriteFails((ref BitWriter w) => w.WriteQuaternion(new Quaternion(float.PositiveInfinity, 0f, 0f, 1f)));
    }

    [Fact]
    public void Fails_a_string_too_long_or_with_a_lone_surrogate()
    {
        AssertWriteFails((ref BitWriter w) => w.WriteString("abcdef", 5));
        AssertWriteFails((ref BitWriter w) => w.WriteString("é", 1));
        AssertWriteFails((ref BitWriter w) => w.WriteString("\uD800", 16), keepsPosition: false);
        AssertWriteFails((ref BitWriter w) => w.WriteString("a\uDC00b", 16), keepsPosition: false);
        AssertWriteFails((ref BitWriter w) => w.WriteString("tail\uD83C", 16), keepsPosition: false);
    }

    [Fact]
    public void Lets_the_caller_fail_the_writer_and_the_reader()
    {
        var buffer = new byte[8];
        var writer = new BitWriter(buffer);
        writer.Fail();
        writer.WriteUInt32(7);
        Assert.True(writer.HasError);
        Assert.Equal(0, writer.BitPosition);

        var reader = new BitReader(buffer);
        reader.Fail();
        Assert.Equal(0u, reader.ReadUInt32());
        Assert.True(reader.HasError);
        Assert.Equal(0, reader.BitPosition);
    }

    [Fact]
    public void Throws_for_arguments_that_are_programming_errors()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new BitWriter(new byte[16]).WriteBits(0, 65));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BitWriter(new byte[16]).WriteBits(0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BitWriter(new byte[16]).WriteRanged(0, 1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BitWriter(new byte[16]).WriteQuaternion(Quaternion.Identity, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BitWriter(new byte[16]).WriteQuaternion(Quaternion.Identity, 21));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BitWriter(new byte[16]).WriteString("a", -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BitReader(new byte[16]).ReadBits(65));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BitReader(new byte[16]).ReadBits(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BitReader(new byte[16]).ReadRanged(0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BitReader(new byte[16]).ReadQuaternion(21));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BitReader(new byte[16]).ReadString(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BitReader(new byte[16]).ReadString(new char[4], -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BitReader(new byte[2], 17));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BitReader(new byte[2], -1));
    }

    [Fact]
    public void Refuses_a_message_truncated_at_every_length()
    {
        var buffer = new byte[512];
        var writer = new BitWriter(buffer);
        WriteEverything(ref writer);
        Assert.False(writer.HasError);
        int bits = writer.BitPosition;

        var whole = new BitReader(buffer, bits);
        Assert.True(ReadsEverythingBack(ref whole));
        Assert.False(whole.HasError);

        for (int length = 0; length < bits; length++)
        {
            var reader = new BitReader(buffer, length);
            ReadsEverythingBack(ref reader);
            Assert.True(reader.HasError, $"A message truncated to {length} bits was read without error.");
            Assert.InRange(reader.BitPosition, 0, length);
        }

        for (int length = 0; length < writer.BytesWritten - 1; length++)
        {
            var reader = new BitReader(buffer.AsSpan(0, length));
            ReadsEverythingBack(ref reader);
            Assert.True(reader.HasError, $"A message truncated to {length} bytes was read without error.");
        }
    }

    [Fact]
    public void Returns_default_values_once_a_read_failed()
    {
        byte[] buffer = [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF];
        var reader = new BitReader(buffer, 4);
        Assert.Equal(0u, reader.ReadUInt32());
        Assert.True(reader.HasError);
        Assert.Equal(0UL, reader.ReadBits(1));
        Assert.False(reader.ReadBool());
        Assert.Equal(0, reader.ReadSingle());
        Assert.Equal(-3L, reader.ReadRanged(-3, 3));
        Assert.Equal(Unit.Min, reader.ReadQuantized(Unit));
        Assert.Equal(Quaternion.Identity, reader.ReadQuaternion());
        Assert.Equal(default, reader.ReadWorldPosition());
        Assert.Equal(string.Empty, reader.ReadString(16));
        Assert.False(reader.ReadBytes(new byte[1]));
        Assert.False(reader.AlignToByte());
        Assert.Equal(0, reader.BitPosition);
    }

    [Fact]
    public void Refuses_a_32_bit_varint_longer_than_five_groups_or_wider_than_32_bits()
    {
        AssertReadFails([0x80, 0x80, 0x80, 0x80, 0x80, 0x00], (ref BitReader r) => Assert.Equal(0u, r.ReadVarUInt32()));
        AssertReadFails([0xFF, 0xFF, 0xFF, 0xFF, 0x1F], (ref BitReader r) => Assert.Equal(0u, r.ReadVarUInt32()));
        AssertReadFails([0x80, 0x80, 0x80, 0x80, 0x10], (ref BitReader r) => Assert.Equal(0u, r.ReadVarUInt32()));
        AssertReadFails([0xFF, 0xFF, 0xFF, 0xFF, 0x1F], (ref BitReader r) => Assert.Equal(0, r.ReadVarInt32()));
        AssertReadFails([0x80, 0x80], (ref BitReader r) => Assert.Equal(0u, r.ReadVarUInt32()));

        var largest = new BitReader([0xFF, 0xFF, 0xFF, 0xFF, 0x0F]);
        Assert.Equal(uint.MaxValue, largest.ReadVarUInt32());
        Assert.False(largest.HasError);
    }

    [Fact]
    public void Refuses_a_64_bit_varint_longer_than_ten_groups_or_wider_than_64_bits()
    {
        AssertReadFails([0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x00], (ref BitReader r) => Assert.Equal(0UL, r.ReadVarUInt64()));
        AssertReadFails([0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x02], (ref BitReader r) => Assert.Equal(0UL, r.ReadVarUInt64()));
        AssertReadFails([0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x03], (ref BitReader r) => Assert.Equal(0L, r.ReadVarInt64()));

        var largest = new BitReader([0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x01]);
        Assert.Equal(ulong.MaxValue, largest.ReadVarUInt64());
        Assert.False(largest.HasError);
    }

    [Fact]
    public void Refuses_codes_above_their_bounds()
    {
        var tenSteps = new QuantizedFloat(-1f, 9f, 1f);
        Assert.Equal(10u, tenSteps.Steps);
        Assert.Equal(4, tenSteps.BitCount);
        AssertReadFails(Bits(11, 4), (ref BitReader r) => Assert.Equal(-1f, r.ReadQuantized(tenSteps)));
        AssertReadFails(Bits(15, 4), (ref BitReader r) => Assert.Equal(new Vector2(-1f), r.ReadVector2(tenSteps)));
        AssertReadFails(Bits(0xFFF, 12), (ref BitReader r) => Assert.Equal(new Vector3(-1f), r.ReadVector3(tenSteps)));
        AssertReadFails(Bits(11, 4), (ref BitReader r) => Assert.Equal(-5L, r.ReadRanged(-5, 5)));
        AssertReadFails(Bits(15, 4), (ref BitReader r) => Assert.Equal(0L, r.ReadRanged(0, 10)));
        AssertReadFails(Bits(0b010, 3), (ref BitReader r) => Assert.Equal(0UL, r.ReadFlags(0b101)));
    }

    [Fact]
    public void Refuses_floats_that_are_not_finite()
    {
        AssertReadFails(Bits(BitConverter.SingleToUInt32Bits(float.NaN), 32), (ref BitReader r) => Assert.Equal(0f, r.ReadSingle()));
        AssertReadFails(Bits(BitConverter.SingleToUInt32Bits(float.PositiveInfinity), 32), (ref BitReader r) => Assert.Equal(0f, r.ReadSingle()));
        AssertReadFails(Bits(BitConverter.SingleToUInt32Bits(float.NegativeInfinity), 32), (ref BitReader r) => Assert.Equal(0f, r.ReadSingle()));
        AssertReadFails(Bits(BitConverter.DoubleToUInt64Bits(double.NaN), 64), (ref BitReader r) => Assert.Equal(0d, r.ReadDouble()));
        AssertReadFails(Bits(BitConverter.DoubleToUInt64Bits(double.PositiveInfinity), 64), (ref BitReader r) => Assert.Equal(0d, r.ReadDouble()));
        AssertReadFails(Bits(0x7FC0_0001_7FC0_0001, 64), (ref BitReader r) => r.ReadVector2());
    }

    [Theory]
    [InlineData(-0.001f)]
    [InlineData(32f)]
    [InlineData(1000f)]
    [InlineData(float.NaN)]
    public void Refuses_a_full_position_with_a_local_value_out_of_its_chunk(float local)
    {
        foreach (int axis in new[] { 0, 1, 2 })
        {
            var buffer = new byte[32];
            var writer = new BitWriter(buffer);
            writer.WriteVarInt32(1);
            writer.WriteVarInt32(2);
            writer.WriteVarInt32(3);
            for (int i = 0; i < 3; i++)
            {
                writer.WriteBits(BitConverter.SingleToUInt32Bits(i == axis ? local : 1f), 32);
            }

            AssertReadFails(writer.WrittenSpan.ToArray(), (ref BitReader r) => Assert.Equal(default, r.ReadWorldPosition()));
        }
    }

    [Theory]
    [InlineData(-8f, 40f, -1f, 0)]
    [InlineData(-8f, 40f, 33f, 5)]
    [InlineData(0f, 32f, 32f, int.MaxValue)]
    public void Refuses_a_quantized_position_with_a_local_value_out_of_its_chunk(float min, float max, float local, int chunk)
    {
        // The largest value of a quantization comes back exactly: 32 on the far edge of the last chunk has no next chunk.
        var wide = new QuantizedFloat(min, max, 0.25f);
        var buffer = new byte[32];
        var writer = new BitWriter(buffer);
        writer.WriteVarInt32(chunk);
        writer.WriteVarInt32(0);
        writer.WriteVarInt32(0);
        writer.WriteVector3(new Vector3(local, 1f, 1f), wide);
        Assert.False(writer.HasError);

        AssertReadFails(writer.WrittenSpan.ToArray(), (ref BitReader r) => Assert.Equal(default, r.ReadWorldPosition(wide)));
    }

    [Fact]
    public void Carries_a_quantized_local_value_on_the_far_edge_into_the_next_chunk()
    {
        var buffer = new byte[32];
        var writer = new BitWriter(buffer);
        writer.WriteWorldPosition(new WorldPosition(4, 0, 0, new Vector3(31.99999f, 0f, 0f)), ChunkLocal);

        var reader = new BitReader(writer.WrittenSpan);
        WorldPosition position = reader.ReadWorldPosition(ChunkLocal);
        Assert.False(reader.HasError);
        Assert.Equal(new WorldPosition(5, 0, 0, Vector3.Zero), position);
    }

    [Fact]
    public void Refuses_a_string_longer_than_its_limit_or_than_the_input()
    {
        byte[] tooLong = [10, .. "0123456789"u8];
        AssertReadFails(tooLong, (ref BitReader r) => Assert.Equal(string.Empty, r.ReadString(5)));
        AssertReadFails(tooLong, (ref BitReader r) => Assert.Equal(0, r.ReadString(new char[16], 5)));

        byte[] truncated = [100, (byte)'a', (byte)'b', (byte)'c'];
        AssertReadFails(truncated, (ref BitReader r) => Assert.Equal(string.Empty, r.ReadString(200)));
        AssertReadFails(truncated, (ref BitReader r) => Assert.Equal(0, r.ReadString(new char[256], 200)));

        byte[] hugeLength = [0xFF, 0xFF, 0xFF, 0xFF, 0x0F, 0x41];
        AssertReadFails(hugeLength, (ref BitReader r) => Assert.Equal(string.Empty, r.ReadString(int.MaxValue)));

        byte[] fits = [5, .. "hello"u8];
        AssertReadFails(fits, (ref BitReader r) => Assert.Equal(0, r.ReadString(new char[4], 16)));
    }

    [Theory]
    [InlineData(new byte[] { 2, 0xC3, 0x28 })]
    [InlineData(new byte[] { 1, 0xFF })]
    [InlineData(new byte[] { 1, 0x80 })]
    [InlineData(new byte[] { 2, 0xC0, 0x80 })]
    [InlineData(new byte[] { 3, 0xED, 0xA0, 0x80 })]
    [InlineData(new byte[] { 3, 0xE6, 0x97, 0x41 })]
    [InlineData(new byte[] { 2, 0xE6, 0x97 })]
    public void Refuses_invalid_utf8(byte[] input)
    {
        AssertReadFails(input, (ref BitReader r) => Assert.Equal(string.Empty, r.ReadString(16)));
        AssertReadFails(input, (ref BitReader r) => Assert.Equal(0, r.ReadString(new char[16], 16)));
    }

    [Fact]
    public void Reads_random_input_without_throwing_or_reading_outside_it()
    {
        var random = new Random(20261203);
        Read[] reads = AllReads();
        var input = new byte[96];
        int failures = 0;
        for (int round = 0; round < 4000; round++)
        {
            int length = random.Next(0, input.Length + 1);
            random.NextBytes(input.AsSpan(0, length));
            ReadOnlySpan<byte> span = input.AsSpan(0, length);

            // Each read alone at the start of the input, then all of them in a random order.
            foreach (Read read in reads)
            {
                var reader = new BitReader(span);
                read(ref reader);
                Assert.InRange(reader.BitPosition, 0, length * 8);
                failures += reader.HasError ? 1 : 0;
            }

            var chained = new BitReader(span, random.Next(0, (length * 8) + 1));
            int start = random.Next(reads.Length);
            for (int i = 0; i < reads.Length; i++)
            {
                reads[(start + (i * 7)) % reads.Length](ref chained);
                Assert.InRange(chained.RemainingBits, 0, length * 8);
            }
        }

        // The input is random, so most reads fail somewhere; a sanity check that the reads ran.
        Assert.True(failures > 0);
    }

    [Fact]
    public void Writes_and_reads_without_allocation_in_a_preallocated_buffer()
    {
        var buffer = new byte[512];
        var chars = new char[64];
        int checksum = 0;

        void Work()
        {
            var writer = new BitWriter(buffer);
            WriteEverything(ref writer);
            var reader = new BitReader(writer.WrittenSpan);
            checksum += ReadsEverythingBack(ref reader, chars) ? 1 : 0;
        }

        AssertNoAllocation(Work);
        Assert.True(checksum > 0);
    }

    [Fact]
    public void Writes_and_reads_without_allocation_on_the_stack()
    {
        int checksum = 0;

        void Work()
        {
            Span<byte> buffer = stackalloc byte[512];
            Span<char> chars = stackalloc char[64];
            var writer = new BitWriter(buffer);
            WriteEverything(ref writer);
            var reader = new BitReader(writer.WrittenSpan);
            checksum += ReadsEverythingBack(ref reader, chars) ? 1 : 0;
        }

        AssertNoAllocation(Work);
        Assert.True(checksum > 0);
    }

    internal static void AssertNoAllocation(Action work)
    {
        // The first round compiles the code paths.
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

    private static void WriteEverything(ref BitWriter writer)
    {
        writer.WriteBool(true);
        writer.WriteBits(0b1_0110, 5);
        writer.WriteByte(0xAB);
        writer.WriteSByte(-100);
        writer.WriteUInt16(60_000);
        writer.WriteInt16(-30_000);
        writer.WriteUInt32(4_000_000_000);
        writer.WriteInt32(-2_000_000_000);
        writer.WriteUInt64(0xDEAD_BEEF_0123_4567);
        writer.WriteInt64(-0x1234_5678_9ABC);
        writer.WriteRanged(-250, -1000, 1000);
        writer.WriteRanged(long.MinValue + 5, long.MinValue, long.MaxValue);
        writer.WriteRanged(4, 4, 4);
        writer.WriteFlags(0b1_0001, 0b1_0101);
        writer.WriteVarUInt32(300);
        writer.WriteVarInt32(-70_000);
        writer.WriteVarUInt64(1UL << 50);
        writer.WriteVarInt64(long.MinValue);
        writer.WriteSingle(-2.5f);
        writer.WriteDouble(1e-200);
        writer.WriteQuantized(0.25f, Unit);
        writer.WriteVector2(new Vector2(1f, -1f));
        writer.WriteVector2(new Vector2(0.5f, -0.5f), Unit);
        writer.WriteVector3(new Vector3(1f, 2f, 3f));
        writer.WriteVector3(new Vector3(0f, 0.75f, -0.75f), Unit);
        writer.WriteQuaternion(Quaternion.Identity);
        writer.WriteWorldPosition(new WorldPosition(-1, 2, 300_000, new Vector3(1.5f, 2.5f, 3.5f)));
        writer.WriteWorldPosition(new WorldPosition(7, -8, 9, new Vector3(4f, 5f, 6f)), ChunkLocal);
        writer.WriteBytes([1, 2, 3]);
        writer.WriteString("héllo", 16);
        writer.WriteBool(true);
    }

    private static bool ReadsEverythingBack(ref BitReader reader) => ReadsEverythingBack(ref reader, new char[64]);

    private static bool ReadsEverythingBack(ref BitReader reader, Span<char> chars)
    {
        bool same = reader.ReadBool();
        same &= reader.ReadBits(5) == 0b1_0110;
        same &= reader.ReadByte() == 0xAB;
        same &= reader.ReadSByte() == -100;
        same &= reader.ReadUInt16() == 60_000;
        same &= reader.ReadInt16() == -30_000;
        same &= reader.ReadUInt32() == 4_000_000_000;
        same &= reader.ReadInt32() == -2_000_000_000;
        same &= reader.ReadUInt64() == 0xDEAD_BEEF_0123_4567;
        same &= reader.ReadInt64() == -0x1234_5678_9ABC;
        same &= reader.ReadRanged(-1000, 1000) == -250;
        same &= reader.ReadRanged(long.MinValue, long.MaxValue) == long.MinValue + 5;
        same &= reader.ReadRanged(4, 4) == 4;
        same &= reader.ReadFlags(0b1_0101) == 0b1_0001;
        same &= reader.ReadVarUInt32() == 300;
        same &= reader.ReadVarInt32() == -70_000;
        same &= reader.ReadVarUInt64() == 1UL << 50;
        same &= reader.ReadVarInt64() == long.MinValue;
        same &= reader.ReadSingle() == -2.5f;
        same &= reader.ReadDouble() == 1e-200;
        same &= MathF.Abs(reader.ReadQuantized(Unit) - 0.25f) <= Unit.MaxError + 1e-6;
        same &= reader.ReadVector2() == new Vector2(1f, -1f);
        same &= Vector2.Distance(reader.ReadVector2(Unit), new Vector2(0.5f, -0.5f)) < 0.01f;
        same &= reader.ReadVector3() == new Vector3(1f, 2f, 3f);
        same &= Vector3.Distance(reader.ReadVector3(Unit), new Vector3(0f, 0.75f, -0.75f)) < 0.01f;
        same &= MathF.Abs(Quaternion.Dot(reader.ReadQuaternion(), Quaternion.Identity)) > 0.999f;
        same &= reader.ReadWorldPosition() == new WorldPosition(-1, 2, 300_000, new Vector3(1.5f, 2.5f, 3.5f));
        same &= reader.ReadWorldPosition(ChunkLocal) == new WorldPosition(7, -8, 9, new Vector3(4f, 5f, 6f));
        Span<byte> bytes = stackalloc byte[3];
        same &= reader.ReadBytes(bytes) && bytes[0] == 1 && bytes[1] == 2 && bytes[2] == 3;
        int count = reader.ReadString(chars, 16);
        same &= chars[..count].SequenceEqual("héllo");
        same &= reader.ReadBool();
        return same && !reader.HasError;
    }

    private static Read[] AllReads() =>
    [
        static (ref BitReader r) => r.ReadBool(),
        static (ref BitReader r) => r.ReadBits(13),
        static (ref BitReader r) => r.ReadBits(64),
        static (ref BitReader r) => r.ReadByte(),
        static (ref BitReader r) => r.ReadSByte(),
        static (ref BitReader r) => r.ReadUInt16(),
        static (ref BitReader r) => r.ReadInt16(),
        static (ref BitReader r) => r.ReadUInt32(),
        static (ref BitReader r) => r.ReadInt32(),
        static (ref BitReader r) => r.ReadUInt64(),
        static (ref BitReader r) => r.ReadInt64(),
        static (ref BitReader r) => AssertValidOrDefault(ref r, r.ReadRanged(-1000, 1000), v => v is >= -1000 and <= 1000, -1000),
        static (ref BitReader r) => r.ReadRanged(long.MinValue, long.MaxValue),
        static (ref BitReader r) => AssertValidOrDefault(ref r, r.ReadRanged(3, 3), v => v == 3, 3),
        static (ref BitReader r) => AssertValidOrDefault(ref r, r.ReadFlags(0b1010_0101), v => (v & ~0b1010_0101UL) == 0, 0UL),
        static (ref BitReader r) => r.ReadVarUInt32(),
        static (ref BitReader r) => r.ReadVarInt32(),
        static (ref BitReader r) => r.ReadVarUInt64(),
        static (ref BitReader r) => r.ReadVarInt64(),
        static (ref BitReader r) => AssertValidOrDefault(ref r, r.ReadSingle(), float.IsFinite, 0f),
        static (ref BitReader r) => AssertValidOrDefault(ref r, r.ReadDouble(), double.IsFinite, 0d),
        static (ref BitReader r) => AssertValidOrDefault(ref r, r.ReadQuantized(Unit), v => v is >= -1f and <= 1f, Unit.Min),
        static (ref BitReader r) => r.ReadVector2(),
        static (ref BitReader r) => r.ReadVector2(Unit),
        static (ref BitReader r) => r.ReadVector3(),
        static (ref BitReader r) => r.ReadVector3(Unit),
        static (ref BitReader r) => AssertValidOrDefault(ref r, r.ReadQuaternion(), q => MathF.Abs(q.Length() - 1f) < 1e-4f, Quaternion.Identity),
        static (ref BitReader r) => AssertValidOrDefault(ref r, r.ReadQuaternion(2), q => MathF.Abs(q.Length() - 1f) < 1e-4f, Quaternion.Identity),
        static (ref BitReader r) => AssertValidOrDefault(ref r, r.ReadWorldPosition(), InChunk, default),
        static (ref BitReader r) => AssertValidOrDefault(ref r, r.ReadWorldPosition(ChunkLocal), InChunk, default),
        static (ref BitReader r) => r.ReadBytes(new byte[5]),
        static (ref BitReader r) => r.ReadString(new char[16], 16),
        static (ref BitReader r) => r.ReadString(24),
        static (ref BitReader r) => r.AlignToByte(),
    ];

    private static bool InChunk(WorldPosition position) =>
        position.Local.X is >= 0f and < WorldPosition.ChunkSize
        && position.Local.Y is >= 0f and < WorldPosition.ChunkSize
        && position.Local.Z is >= 0f and < WorldPosition.ChunkSize;

    private static void AssertValidOrDefault<T>(ref BitReader reader, T value, Func<T, bool> valid, T fallback)
    {
        if (reader.HasError)
        {
            Assert.Equal(fallback, value);
        }
        else
        {
            Assert.True(valid(value), $"The value {value} was read without error but is not valid.");
        }
    }

    private static void AssertWriteFails(Write write, int bufferSize = 64, int prefixBits = 3, bool keepsPosition = true)
    {
        var buffer = new byte[bufferSize];
        var writer = new BitWriter(buffer);
        writer.WriteBits(0, prefixBits);
        Assert.False(writer.HasError);
        int before = writer.BitPosition;

        write(ref writer);
        Assert.True(writer.HasError);
        if (keepsPosition)
        {
            Assert.Equal(before, writer.BitPosition);
        }

        int after = writer.BitPosition;
        writer.WriteBool(true);
        writer.WriteBits(0, 0);
        writer.WriteUInt32(7);
        writer.WriteBytes([1]);
        writer.WriteString("a", 4);
        Assert.False(writer.AlignToByte());
        Assert.True(writer.HasError);
        Assert.Equal(after, writer.BitPosition);
    }

    private static void AssertReadFails(byte[] input, Read read)
    {
        var reader = new BitReader(input);
        read(ref reader);
        Assert.True(reader.HasError);
        Assert.InRange(reader.BitPosition, 0, input.Length * 8);

        int position = reader.BitPosition;
        Assert.Equal(0u, reader.ReadUInt32());
        Assert.Equal(position, reader.BitPosition);
    }

    private static byte[] Bits(ulong value, int count)
    {
        var buffer = new byte[8];
        var writer = new BitWriter(buffer);
        writer.WriteBits(value, count);
        Assert.False(writer.HasError);
        return writer.WrittenSpan.ToArray();
    }

    private static void AssertWithin(WorldPosition expected, WorldPosition actual, double tolerance)
    {
        Vector3 offset = actual.RelativeTo(expected);
        Assert.InRange(Math.Abs(offset.X), 0, tolerance);
        Assert.InRange(Math.Abs(offset.Y), 0, tolerance);
        Assert.InRange(Math.Abs(offset.Z), 0, tolerance);
    }
}
