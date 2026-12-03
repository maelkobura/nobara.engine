// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;

namespace Nobara.Network.Tests;

/// <summary>The quantization of floats and the compression of rotations: their sizes and their errors.</summary>
public sealed class QuantizationTests
{
    [Theory]
    [InlineData(-10f, 10f, 0.5f, 40u, 6)]
    [InlineData(0f, 1f, 0.25f, 4u, 3)]
    [InlineData(0f, 10f, 1f, 10u, 4)]
    [InlineData(0f, 1f, 2f, 1u, 1)]
    [InlineData(0f, 32f, 1f / 1024, 32768u, 16)]
    [InlineData(-8f, 8f, 1f / 8, 128u, 8)]
    public void Takes_the_fewest_steps_within_the_precision_and_the_bits_to_count_them(float min, float max, float precision, uint steps, int bits)
    {
        var quantization = new QuantizedFloat(min, max, precision);

        Assert.Equal(steps, quantization.Steps);
        Assert.Equal(bits, quantization.BitCount);
        Assert.Equal(((double)max - min) / steps, quantization.Step, 12);
        Assert.True(quantization.Step <= precision);
        Assert.Equal(quantization.Step / 2, quantization.MaxError);
        Assert.Equal(min, quantization.Min);
        Assert.Equal(max, quantization.Max);
        Assert.Equal(precision, quantization.Precision);
    }

    [Fact]
    public void Takes_11_bits_for_a_hundredth_over_twenty_units()
    {
        var quantization = new QuantizedFloat(-10f, 10f, 0.01f);

        // 0.01 in single precision is a little smaller than a hundredth; the count of steps stays round.
        Assert.Equal(2000u, quantization.Steps);
        Assert.Equal(11, quantization.BitCount);
        Assert.Equal(0.01, quantization.Step, 12);
    }

    [Fact]
    public void Takes_up_to_32_bits()
    {
        var quantization = new QuantizedFloat(-1f, 1f, 1e-9f);

        Assert.Equal(31, quantization.BitCount);
        Assert.True(quantization.Step <= 1e-9f * (1 + 1e-6));
        Assert.True(QuantizedFloat.MaxBitCount >= quantization.BitCount);
    }

    [Fact]
    public void Gives_back_the_multiples_of_a_precision_that_divides_the_interval_exactly()
    {
        var quantization = new QuantizedFloat(-10f, 10f, 0.5f);
        for (int i = 0; i <= 40; i++)
        {
            float value = -10f + (i * 0.5f);
            Assert.Equal((uint)i, quantization.Quantize(value));
            Assert.Equal(value, quantization.Dequantize((uint)i));
        }
    }

    [Theory]
    [InlineData(-10f, 10f, 0.01f)]
    [InlineData(0f, 32f, 1f / 1024)]
    [InlineData(-1f, 1f, 0.001f)]
    [InlineData(-1000f, 3000f, 0.1f)]
    [InlineData(5f, 6f, 0.3f)]
    [InlineData(-0.5f, 0.5f, 1e-6f)]
    public void Comes_back_within_its_largest_error_over_a_dense_sweep(float min, float max, float precision)
    {
        var quantization = new QuantizedFloat(min, max, precision);
        double tolerance = quantization.MaxError + (Math.Max(Math.Abs(min), Math.Abs(max)) * 1.2e-7);
        const int Samples = 200_000;
        double worst = 0;
        for (int i = 0; i <= Samples; i++)
        {
            float value = (float)(min + (((double)max - min) * i / Samples));
            uint code = quantization.Quantize(value);
            Assert.InRange(code, 0u, quantization.Steps);
            worst = Math.Max(worst, Math.Abs(quantization.Dequantize(code) - (double)value));
        }

        Assert.InRange(worst, 0, tolerance);
    }

    [Fact]
    public void Comes_back_within_its_largest_error_through_the_writer_and_the_reader()
    {
        var quantization = new QuantizedFloat(-10f, 10f, 0.01f);
        double tolerance = quantization.MaxError + (10 * 1.2e-7);
        var buffer = new byte[8];
        for (int i = 0; i <= 20_000; i++)
        {
            float value = -10f + (i * 0.001f);
            var writer = new BitWriter(buffer);
            writer.WriteQuantized(value, quantization);
            Assert.Equal(11, writer.BitPosition);
            var reader = new BitReader(writer.WrittenSpan);
            float read = reader.ReadQuantized(quantization);
            Assert.False(reader.HasError);
            Assert.InRange(Math.Abs(read - (double)value), 0, tolerance);
        }
    }

    [Fact]
    public void Clamps_values_out_of_its_bounds()
    {
        var quantization = new QuantizedFloat(-2f, 6f, 0.1f);

        Assert.Equal(0u, quantization.Quantize(-2f));
        Assert.Equal(0u, quantization.Quantize(-100f));
        Assert.Equal(0u, quantization.Quantize(float.NegativeInfinity));
        Assert.Equal(0u, quantization.Quantize(float.NaN));
        Assert.Equal(quantization.Steps, quantization.Quantize(6f));
        Assert.Equal(quantization.Steps, quantization.Quantize(1e30f));
        Assert.Equal(quantization.Steps, quantization.Quantize(float.PositiveInfinity));
        Assert.Equal(-2f, quantization.Dequantize(0));
        Assert.Equal(6f, quantization.Dequantize(quantization.Steps));
        Assert.Equal(6f, quantization.Dequantize(uint.MaxValue));

        var buffer = new byte[4];
        var writer = new BitWriter(buffer);
        writer.WriteQuantized(-50f, quantization);
        writer.WriteQuantized(50f, quantization);
        Assert.False(writer.HasError);
        var reader = new BitReader(writer.WrittenSpan);
        Assert.Equal(-2f, reader.ReadQuantized(quantization));
        Assert.Equal(6f, reader.ReadQuantized(quantization));
    }

    [Theory]
    [InlineData(float.NaN, 1f, 0.1f)]
    [InlineData(0f, float.PositiveInfinity, 0.1f)]
    [InlineData(float.NegativeInfinity, 0f, 0.1f)]
    [InlineData(1f, 1f, 0.1f)]
    [InlineData(2f, 1f, 0.1f)]
    [InlineData(0f, 1f, 0f)]
    [InlineData(0f, 1f, -0.1f)]
    [InlineData(0f, 1f, float.NaN)]
    [InlineData(0f, 1f, float.PositiveInfinity)]
    [InlineData(0f, 1f, 1e-10f)]
    [InlineData(-1e30f, 1e30f, 1f)]
    public void Refuses_bounds_or_a_precision_that_are_not_valid(float min, float max, float precision)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new QuantizedFloat(min, max, precision));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(CompressedQuaternion.DefaultBitsPerComponent)]
    [InlineData(16)]
    [InlineData(CompressedQuaternion.MaxBitsPerComponent)]
    public void Comes_back_as_the_same_rotation_within_a_bounded_error_per_component(int bits)
    {
        var random = new Random(4242 + bits);
        float bound = (4 * CompressedQuaternion.MaxComponentError(bits)) + 1e-5f;
        Assert.Equal(2 + (3 * bits), CompressedQuaternion.BitCount(bits));
        for (int i = 0; i < 5000; i++)
        {
            Quaternion rotation = i < Edges.Length ? Quaternion.Normalize(Edges[i]) : RandomRotation(random);
            Quaternion decoded = CompressedQuaternion.Decode(CompressedQuaternion.Encode(rotation, bits), bits);
            AssertSameRotation(rotation, decoded, bound);
            Assert.InRange(decoded.Length(), 1f - 1e-5f, 1f + 1e-5f);
        }
    }

    [Fact]
    public void Normalizes_a_rotation_before_compressing_it()
    {
        Quaternion rotation = Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(1f, 2f, 3f)), 1.1f);
        int bits = CompressedQuaternion.DefaultBitsPerComponent;

        Assert.Equal(CompressedQuaternion.Encode(rotation, bits), CompressedQuaternion.Encode(rotation * 7.5f, bits));
        Assert.Equal(CompressedQuaternion.Encode(rotation, bits), CompressedQuaternion.Encode(Quaternion.Negate(rotation), bits));
    }

    [Fact]
    public void Ignores_code_bits_above_its_size()
    {
        int bits = 10;
        Quaternion rotation = Quaternion.CreateFromYawPitchRoll(0.3f, 0.2f, 0.1f);
        ulong code = CompressedQuaternion.Encode(rotation, bits);

        Assert.Equal(CompressedQuaternion.Decode(code, bits), CompressedQuaternion.Decode(code | (ulong.MaxValue << CompressedQuaternion.BitCount(bits)), bits));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(21)]
    [InlineData(64)]
    public void Refuses_a_number_of_bits_per_component_out_of_range(int bits)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CompressedQuaternion.Encode(Quaternion.Identity, bits));
        Assert.Throws<ArgumentOutOfRangeException>(() => CompressedQuaternion.Decode(0, bits));
    }

    private static readonly Quaternion[] Edges =
    [
        Quaternion.Identity,
        new(0f, 0f, 0f, -1f),
        new(1f, 0f, 0f, 0f),
        new(0f, -1f, 0f, 0f),
        new(0.5f, 0.5f, 0.5f, 0.5f),
        new(-0.5f, 0.5f, -0.5f, 0.5f),
        new(0.70710677f, 0.70710677f, 0f, 0f),
        new(0f, 0.70710677f, 0f, -0.70710677f),
        new(1e-4f, 0f, 0f, 1f),
    ];

    private static Quaternion RandomRotation(Random random)
    {
        // Uniform over the rotations, from three uniform numbers.
        double u1 = random.NextDouble();
        double u2 = random.NextDouble() * 2 * Math.PI;
        double u3 = random.NextDouble() * 2 * Math.PI;
        double a = Math.Sqrt(1 - u1);
        double b = Math.Sqrt(u1);
        return new Quaternion((float)(a * Math.Sin(u2)), (float)(a * Math.Cos(u2)), (float)(b * Math.Sin(u3)), (float)(b * Math.Cos(u3)));
    }

    private static void AssertSameRotation(Quaternion expected, Quaternion actual, float bound)
    {
        // A quaternion and its opposite are the same rotation.
        if (Quaternion.Dot(expected, actual) < 0)
        {
            actual = Quaternion.Negate(actual);
        }

        Assert.InRange(MathF.Abs(actual.X - expected.X), 0f, bound);
        Assert.InRange(MathF.Abs(actual.Y - expected.Y), 0f, bound);
        Assert.InRange(MathF.Abs(actual.Z - expected.Z), 0f, bound);
        Assert.InRange(MathF.Abs(actual.W - expected.W), 0f, bound);
    }
}
