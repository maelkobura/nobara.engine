// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core.Mathematics;
using Nobara.Network.Tests.Support;

namespace Nobara.Network.Tests;

public sealed class GeneratedSerializationTests
{
    private static AllDefaults Defaults(long far = 1_000_000_000) => new()
    {
        Flag = true,
        U8 = byte.MaxValue,
        S8 = sbyte.MinValue,
        U16 = ushort.MaxValue,
        S16 = short.MinValue,
        U32 = uint.MaxValue,
        S32 = int.MinValue,
        U64 = ulong.MaxValue,
        S64 = long.MinValue,
        Single = -1234.5678f,
        Double = Math.PI * 1e300,
        Flat = new Vector2(float.MaxValue, float.Epsilon),
        Velocity = new Vector3(-0f, 1e-30f, 3.5f),
        Rotation = Quaternion.Normalize(new Quaternion(0.1f, -0.7f, 0.2f, 0.6f)),
        Position = WorldPosition.FromBlocks(far + 0.125, -far - 0.75, far + 17.5),
        Gait = Gait.Swim,
        Tools = Tools.Hoe | Tools.Can,
        Weather = Weather.Frost,
    };

    private static Encoded Encoded() => new()
    {
        Small = 31,
        Wide = (1UL << 40) - 1,
        Ranged = -100,
        Offset = 1003,
        VarSigned = -123456,
        VarUnsigned = ulong.MaxValue,
        VarShort = short.MinValue,
        VarByte = 200,
        Speed = 3.14159f,
        Uv = new Vector2(0.25f, 0.999f),
        Offset3 = new Vector3(-63.9f, 0f, 12.34f),
        Fine = Quaternion.CreateFromYawPitchRoll(1.2f, -0.4f, 2.9f),
        Feet = WorldPosition.FromBlocks(-1_000_000_000.3, 64.2, 1_000_000_000.9),
        LocalOnly = 42,
    };

    [Fact]
    public void Default_encodings_read_back_exactly()
    {
        AllDefaults value = Defaults();
        AllDefaults read = RoundTrip(value);

        Assert.Equal(value.Flag, read.Flag);
        Assert.Equal(value.U8, read.U8);
        Assert.Equal(value.S8, read.S8);
        Assert.Equal(value.U16, read.U16);
        Assert.Equal(value.S16, read.S16);
        Assert.Equal(value.U32, read.U32);
        Assert.Equal(value.S32, read.S32);
        Assert.Equal(value.U64, read.U64);
        Assert.Equal(value.S64, read.S64);
        Assert.Equal(value.Single, read.Single);
        Assert.Equal(value.Double, read.Double);
        Assert.Equal(value.Flat, read.Flat);
        Assert.Equal(value.Velocity, read.Velocity);
        Assert.Equal(value.Position, read.Position);
        Assert.Equal(value.Gait, read.Gait);
        Assert.Equal(value.Tools, read.Tools);
        Assert.Equal(value.Weather, read.Weather);
        AssertSameRotation(value.Rotation, read.Rotation, CompressedQuaternion.MaxComponentError(CompressedQuaternion.DefaultBitsPerComponent) * 3);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1_000_000_000)]
    [InlineData(-1_000_000_000)]
    public void A_far_position_reads_back_without_loss(long far)
    {
        AllDefaults value = Defaults(far);
        AllDefaults read = RoundTrip(value);

        Assert.Equal(value.Position, read.Position);
        Assert.Equal(Vector3.Zero, read.Position.RelativeTo(value.Position));
    }

    [Fact]
    public void Encoded_fields_read_back_within_their_announced_error()
    {
        Encoded value = Encoded();
        Encoded read = RoundTrip(value);

        Assert.Equal(value.Small, read.Small);
        Assert.Equal(value.Wide, read.Wide);
        Assert.Equal(value.Ranged, read.Ranged);
        Assert.Equal(value.Offset, read.Offset);
        Assert.Equal(value.VarSigned, read.VarSigned);
        Assert.Equal(value.VarUnsigned, read.VarUnsigned);
        Assert.Equal(value.VarShort, read.VarShort);
        Assert.Equal(value.VarByte, read.VarByte);
        Assert.Equal(0, read.LocalOnly);

        var speed = new QuantizedFloat(-10f, 10f, 0.01f);
        Assert.InRange(MathF.Abs(read.Speed - value.Speed), 0f, (float)speed.MaxError + 1e-6f);
        var uv = new QuantizedFloat(0f, 1f, 0.001f);
        Assert.InRange(Vector2.Abs(read.Uv - value.Uv).X, 0f, (float)uv.MaxError + 1e-6f);
        Assert.InRange(Vector2.Abs(read.Uv - value.Uv).Y, 0f, (float)uv.MaxError + 1e-6f);
        var offset = new QuantizedFloat(-64f, 64f, 1f / 256f);
        Vector3 offsetError = Vector3.Abs(read.Offset3 - value.Offset3);
        Assert.InRange(MathF.Max(offsetError.X, MathF.Max(offsetError.Y, offsetError.Z)), 0f, (float)offset.MaxError + 1e-5f);
        AssertSameRotation(value.Fine, read.Fine, CompressedQuaternion.MaxComponentError(16) * 3);

        var feet = new QuantizedFloat(0f, WorldPosition.ChunkSize, 1f / 512f);
        Vector3 feetError = Vector3.Abs(read.Feet.RelativeTo(value.Feet));
        Assert.InRange(MathF.Max(feetError.X, MathF.Max(feetError.Y, feetError.Z)), 0f, (float)feet.MaxError + 1e-5f);
    }

    [Fact]
    public void Nested_structs_read_back()
    {
        var value = new Outer { Id = 7, Inner = Encoded(), Leaf = new Nested.Leaf { @event = -9, Health = 50.5f } };
        Outer read = RoundTrip(value);

        Assert.Equal(7, read.Id);
        Assert.Equal(value.Inner.Wide, read.Inner.Wide);
        Assert.Equal(value.Inner.Feet.ChunkX, read.Inner.Feet.ChunkX);
        Assert.Equal(-9, read.Leaf.@event);
        Assert.Equal(50.5f, read.Leaf.Health);
    }

    [Fact]
    public void A_difference_without_change_takes_one_bit_per_field()
    {
        Encoded baseline = Encoded();
        Encoded value = baseline;
        value.LocalOnly = 1;
        value.Speed += 0.001f;

        Span<byte> buffer = stackalloc byte[256];
        var writer = new BitWriter(buffer);
        NetSerializer.WriteDelta(ref writer, baseline, value);

        Assert.False(NetSerializer.HasChanges(baseline, value));
        Assert.False(writer.HasError);
        Assert.Equal(13, writer.BitPosition);
        var reader = new BitReader(writer.WrittenSpan);
        Assert.True(NetSerializer.ReadDelta(ref reader, baseline, out Encoded read));
        Assert.Equal(baseline.Speed, read.Speed);
        Assert.Equal(baseline.LocalOnly, read.LocalOnly);
    }

    [Fact]
    public void A_difference_with_one_change_writes_that_field_only()
    {
        Encoded baseline = Encoded();
        Encoded value = baseline;
        value.Ranged = 99;

        Span<byte> buffer = stackalloc byte[256];
        var writer = new BitWriter(buffer);
        NetSerializer.WriteDelta(ref writer, baseline, value);

        Assert.True(NetSerializer.HasChanges(baseline, value));
        Assert.Equal(13 + 8, writer.BitPosition);
        var reader = new BitReader(writer.WrittenSpan);
        Assert.True(NetSerializer.ReadDelta(ref reader, baseline, out Encoded read));
        Assert.Equal(99, read.Ranged);
        Assert.Equal(baseline.Wide, read.Wide);
    }

    [Fact]
    public void A_difference_with_every_change_reads_like_a_full_write()
    {
        AllDefaults baseline = default;
        baseline.Rotation = Quaternion.Identity;
        AllDefaults value = Defaults();

        Span<byte> buffer = stackalloc byte[512];
        var writer = new BitWriter(buffer);
        NetSerializer.WriteDelta(ref writer, baseline, value);
        var full = new BitWriter(stackalloc byte[512]);
        NetSerializer.Write(ref full, value);

        Assert.Equal(full.BitPosition + 18, writer.BitPosition);
        var reader = new BitReader(writer.WrittenSpan);
        Assert.True(NetSerializer.ReadDelta(ref reader, baseline, out AllDefaults read));
        Assert.Equal(value.Position, read.Position);
        Assert.Equal(value.S64, read.S64);
        Assert.Equal(value.Tools, read.Tools);
    }

    [Fact]
    public void A_nested_difference_writes_only_the_changed_inner_fields()
    {
        var baseline = new Outer { Id = 1, Inner = Encoded(), Leaf = new Nested.Leaf { @event = 2, Health = 10f } };
        Outer value = baseline;
        value.Leaf.Health = 20f;

        Span<byte> buffer = stackalloc byte[256];
        var writer = new BitWriter(buffer);
        NetSerializer.WriteDelta(ref writer, baseline, value);

        // The change bits of Id, Inner, and Leaf, then the two change bits of Leaf and its health on 8 bits.
        Assert.Equal(3 + 2 + 8, writer.BitPosition);
        var reader = new BitReader(writer.WrittenSpan);
        Assert.True(NetSerializer.ReadDelta(ref reader, baseline, out Outer read));
        Assert.Equal(20f, read.Leaf.Health);
        Assert.Equal(2, read.Leaf.@event);
    }

    [Fact]
    public void A_difference_may_be_read_into_its_baseline()
    {
        var state = new Outer { Id = 1, Inner = Encoded(), Leaf = new Nested.Leaf { @event = 2, Health = 10f } };
        Outer value = state;
        value.Id = 5;
        value.Leaf.@event = 6;

        Span<byte> buffer = stackalloc byte[256];
        var writer = new BitWriter(buffer);
        NetSerializer.WriteDelta(ref writer, state, value);
        var reader = new BitReader(writer.WrittenSpan);

        Assert.True(NetSerializer.ReadDelta(ref reader, state, out state));
        Assert.Equal(5, state.Id);
        Assert.Equal(6, state.Leaf.@event);
        Assert.Equal(10f, state.Leaf.Health);
    }

    [Fact]
    public void A_struct_left_at_its_default_value_reads_back_with_an_identity_rotation()
    {
        AllDefaults read = RoundTrip(default(AllDefaults));

        Assert.Equal(Quaternion.Identity, read.Rotation);
        Assert.False(NetSerializer.HasChanges(default(AllDefaults), new AllDefaults { Rotation = Quaternion.Identity }));
    }

    [Fact]
    public void An_empty_struct_writes_nothing()
    {
        var writer = new BitWriter(stackalloc byte[4]);
        NetSerializer.Write(ref writer, new Empty { Ignored = 3 });
        NetSerializer.WriteDelta(ref writer, default(Empty), new Empty { Ignored = 3 });

        Assert.Equal(0, writer.BitPosition);
        Assert.Equal(0, NetSerializer.MaxBitCount<Empty>());
        var reader = new BitReader([]);
        Assert.True(NetSerializer.Read(ref reader, out Empty read));
        Assert.Equal(0, read.Ignored);
    }

    [Fact]
    public void Written_sizes_stay_within_the_announced_maximum()
    {
        var random = new Random(1234);
        Span<byte> buffer = stackalloc byte[1024];
        for (int i = 0; i < 500; i++)
        {
            Encoded a = RandomEncoded(random);
            Encoded b = RandomEncoded(random);
            var writer = new BitWriter(buffer);
            NetSerializer.Write(ref writer, a);
            Assert.False(writer.HasError);
            Assert.InRange(writer.BitPosition, 0, NetSerializer.MaxBitCount<Encoded>());

            writer = new BitWriter(buffer);
            NetSerializer.WriteDelta(ref writer, a, b);
            Assert.InRange(writer.BitPosition, 0, NetSerializer.MaxDeltaBitCount<Encoded>());
        }

        var full = new BitWriter(buffer);
        NetSerializer.Write(ref full, Defaults());
        Assert.InRange(full.BitPosition, 0, NetSerializer.MaxBitCount<AllDefaults>());
    }

    [Fact]
    public void A_value_its_encoding_cannot_hold_fails_the_write()
    {
        Encoded value = Encoded();
        value.Ranged = 101;
        var writer = new BitWriter(stackalloc byte[256]);
        NetSerializer.Write(ref writer, value);
        Assert.True(writer.HasError);

        AllDefaults defaults = Defaults();
        defaults.Gait = (Gait)9;
        writer = new BitWriter(stackalloc byte[256]);
        NetSerializer.Write(ref writer, defaults);
        Assert.True(writer.HasError);

        defaults = Defaults();
        defaults.Tools = (Tools)4;
        writer = new BitWriter(stackalloc byte[256]);
        NetSerializer.Write(ref writer, defaults);
        Assert.True(writer.HasError);

        defaults = Defaults();
        defaults.Single = float.NaN;
        writer = new BitWriter(stackalloc byte[256]);
        NetSerializer.Write(ref writer, defaults);
        Assert.True(writer.HasError);
    }

    [Fact]
    public void Every_truncation_of_a_write_fails_the_read()
    {
        Span<byte> buffer = stackalloc byte[512];
        var writer = new BitWriter(buffer);
        NetSerializer.Write(ref writer, new Outer { Id = 3, Inner = Encoded(), Leaf = new Nested.Leaf { Health = 1f } });
        int bits = writer.BitPosition;

        for (int length = 0; length < bits; length++)
        {
            var reader = new BitReader(writer.WrittenSpan, length);
            Assert.False(NetSerializer.Read(ref reader, out Outer _), "read " + length + " of " + bits + " bits");
            Assert.True(reader.HasError);
        }
    }

    [Fact]
    public void Random_input_never_throws_nor_reads_outside_the_buffer()
    {
        var random = new Random(42);
        var bytes = new byte[96];
        for (int i = 0; i < 5000; i++)
        {
            int length = random.Next(bytes.Length + 1);
            random.NextBytes(bytes);
            ReadAll(bytes.AsSpan(0, length));
        }
    }

    [Fact]
    public void An_enumeration_code_out_of_its_range_fails_the_read()
    {
        // Gait goes from 0 to 5, on 3 bits; codes 6 and 7 are not values.
        Span<byte> buffer = stackalloc byte[512];
        var writer = new BitWriter(buffer);
        NetSerializer.Write(ref writer, Defaults());
        int gaitBit = writer.BitPosition - 3 - 4 - 3;
        byte[] bytes = writer.WrittenSpan.ToArray();
        SetBits(bytes, gaitBit, 3, 7);

        var reader = new BitReader(bytes, writer.BitPosition);
        Assert.False(NetSerializer.Read(ref reader, out AllDefaults _));
    }

    [Theory]
    [InlineData(30_000, true)]
    [InlineData(40_000, false)]
    [InlineData(-40_000, false)]
    public void A_narrow_variable_length_field_out_of_its_type_fails_the_read(int varShort, bool valid)
    {
        Span<byte> buffer = stackalloc byte[512];
        var writer = new BitWriter(buffer);
        writer.WriteBits(31, 5);
        writer.WriteBits(1, 40);
        writer.WriteRanged(0, -100, 100);
        writer.WriteRanged(1000, 1000, 1003);
        writer.WriteVarInt32(0);
        writer.WriteVarUInt64(0);
        writer.WriteVarInt32(varShort);
        writer.WriteVarUInt32(0);
        writer.WriteQuantized(0f, new QuantizedFloat(-10f, 10f, 0.01f));
        writer.WriteVector2(Vector2.Zero, new QuantizedFloat(0f, 1f, 0.001f));
        writer.WriteVector3(Vector3.Zero, new QuantizedFloat(-64f, 64f, 1f / 256f));
        writer.WriteQuaternion(Quaternion.Identity, 16);
        writer.WriteWorldPosition(default, new QuantizedFloat(0f, WorldPosition.ChunkSize, 1f / 512f));

        var reader = new BitReader(writer.WrittenSpan, writer.BitPosition);
        Assert.Equal(valid, NetSerializer.Read(ref reader, out Encoded read));
        if (valid)
        {
            Assert.Equal(0, reader.RemainingBits);
            Assert.Equal(varShort, read.VarShort);
        }
    }

    [Fact]
    public void Writing_and_reading_allocate_nothing()
    {
        Encoded encoded = Encoded();
        Encoded changed = encoded;
        changed.Ranged = 3;
        AllDefaults defaults = Defaults();
        var pool = new NetworkBufferPool();
        Exercise(pool, encoded, changed, defaults);

        long allocated = 0;
        for (int round = 0; round < 10; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            Exercise(pool, encoded, changed, defaults);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            if (allocated == 0)
            {
                break;
            }
        }

        Assert.Equal(0, allocated);
    }

    private static void Exercise(NetworkBufferPool pool, Encoded encoded, Encoded changed, AllDefaults defaults)
    {
        NetworkBuffer buffer = pool.Rent(512);
        var writer = buffer.CreateWriter();
        NetSerializer.Write(ref writer, encoded);
        NetSerializer.WriteDelta(ref writer, encoded, changed);
        NetSerializer.Write(ref writer, defaults);
        _ = NetSerializer.HasChanges(encoded, changed);
        buffer.Length = writer.BytesWritten;

        var reader = buffer.CreateReader();
        NetSerializer.Read(ref reader, out Encoded _);
        NetSerializer.ReadDelta(ref reader, encoded, out Encoded _);
        NetSerializer.Read(ref reader, out AllDefaults _);
        buffer.Dispose();
    }

    private static void ReadAll(ReadOnlySpan<byte> bytes)
    {
        var reader = new BitReader(bytes);
        NetSerializer.Read(ref reader, out AllDefaults _);
        reader = new BitReader(bytes);
        NetSerializer.Read(ref reader, out Encoded _);
        reader = new BitReader(bytes);
        NetSerializer.Read(ref reader, out Outer _);
        reader = new BitReader(bytes);
        NetSerializer.ReadDelta(ref reader, default(Outer), out Outer _);
    }

    private static T RoundTrip<T>(T value)
        where T : unmanaged, INetSerializable<T>
    {
        var buffer = new byte[(NetSerializer.MaxBitCount<T>() + 7) / 8];
        var writer = new BitWriter(buffer);
        NetSerializer.Write(ref writer, value);
        Assert.False(writer.HasError);

        var reader = new BitReader(writer.WrittenSpan, writer.BitPosition);
        Assert.True(NetSerializer.Read(ref reader, out T read));
        Assert.Equal(0, reader.RemainingBits);
        return read;
    }

    private static Encoded RandomEncoded(Random random) => new()
    {
        Small = (byte)random.Next(32),
        Wide = (ulong)random.NextInt64(1L << 40),
        Ranged = random.Next(-100, 101),
        Offset = random.Next(1000, 1004),
        VarSigned = random.Next(int.MinValue, int.MaxValue),
        VarUnsigned = (ulong)random.NextInt64() * 2,
        VarShort = (short)random.Next(short.MinValue, short.MaxValue + 1),
        VarByte = (byte)random.Next(256),
        Speed = (random.NextSingle() * 30f) - 15f,
        Uv = new Vector2(random.NextSingle(), random.NextSingle()),
        Offset3 = new Vector3(random.NextSingle() * 200f - 100f, random.NextSingle(), -random.NextSingle()),
        Fine = Quaternion.Normalize(new Quaternion(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() + 0.01f)),
        Feet = WorldPosition.FromBlocks((random.NextDouble() - 0.5) * 4e9, (random.NextDouble() - 0.5) * 4e9, (random.NextDouble() - 0.5) * 4e9),
    };

    private static void AssertSameRotation(Quaternion expected, Quaternion actual, float tolerance)
    {
        // A quaternion and its opposite are the same rotation.
        float dot = MathF.Abs(Quaternion.Dot(expected, actual));
        Assert.InRange(1f - dot, -1e-6f, tolerance);
    }

    private static void SetBits(byte[] bytes, int position, int count, int value)
    {
        for (int i = 0; i < count; i++, position++)
        {
            int mask = 1 << (position & 7);
            bytes[position >> 3] = (byte)(((value >> i) & 1) != 0 ? bytes[position >> 3] | mask : bytes[position >> 3] & ~mask);
        }
    }
}
