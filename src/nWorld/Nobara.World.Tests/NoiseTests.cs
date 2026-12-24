// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Voxel;

namespace Nobara.World.Tests;

public sealed class NoiseTests
{
    private const int Far = 1_000_000_000;

    private static readonly GenerationSeed Seed = new(42);

    public static TheoryData<NoiseAlgorithm> Algorithms => new(Enum.GetValues<NoiseAlgorithm>());

    /// <summary>These bits are frozen: a generated world depends on them.</summary>
    [Theory]
    [InlineData(NoiseAlgorithm.Perlin, 0, 0, 0, 0x40083ADFC9817BC4, 0xC00C9B8A63330A7E)]
    [InlineData(NoiseAlgorithm.Perlin, 123.25, -45.5, 67.125, 0x401E106008B5424C, 0x401981D90DA6F5E6)]
    [InlineData(NoiseAlgorithm.Perlin, 999999999, 17, -999999999, 0x40109B5266C38FC1, 0xBFF355D9BB9F7ACC)]
    [InlineData(NoiseAlgorithm.Perlin, -1000000000.5, -300, 1000000000.75, 0x3FCE6C758189DBB0, 0x4017F94A222016EC)]
    [InlineData(NoiseAlgorithm.Simplex, 0, 0, 0, 0x402DAB053A937B32, 0xC0212176665768CE)]
    [InlineData(NoiseAlgorithm.Simplex, 123.25, -45.5, 67.125, 0xC02DC54F5E9B92E7, 0x4017873E032A02AD)]
    [InlineData(NoiseAlgorithm.Simplex, 999999999, 17, -999999999, 0x4025F43C44C9333B, 0xC008953C147F4C23)]
    [InlineData(NoiseAlgorithm.Simplex, -1000000000.5, -300, 1000000000.75, 0x401B659CC1A1CD23, 0xC01ED0254A6B3D1E)]
    [InlineData(NoiseAlgorithm.Value, 0, 0, 0, 0xC01DCE937696E3EE, 0xC000E12A684FD538)]
    [InlineData(NoiseAlgorithm.Value, 123.25, -45.5, 67.125, 0x402396E260419FBF, 0xC00783DACE43D17C)]
    [InlineData(NoiseAlgorithm.Value, 999999999, 17, -999999999, 0xC02BC11F7554CE96, 0x402833644FE2DFE2)]
    [InlineData(NoiseAlgorithm.Value, -1000000000.5, -300, 1000000000.75, 0x400249D3D95F95E4, 0xC0171ACA0353D2FC)]
    public void ValuesKeepTheirBits(NoiseAlgorithm algorithm, double x, double y, double z, ulong flat, ulong volume)
    {
        var noise = new Noise(new NoiseSettings { Algorithm = algorithm, Frequency = 0.037, Octaves = 3, Amplitude = 24 }, Seed);
        Assert.Equal(flat, BitConverter.DoubleToUInt64Bits(noise.Evaluate(x, z)));
        Assert.Equal(volume, BitConverter.DoubleToUInt64Bits(noise.Evaluate(x, y, z)));
    }

    [Fact]
    public void EverySettingEntersTheValue()
    {
        var settings = new NoiseSettings { Frequency = 0.037, Octaves = 3, Lacunarity = 2.3, Persistence = 0.7, Amplitude = 24 };
        double value = new Noise(settings, Seed).Evaluate(123.25, 67.125);
        Assert.Equal(0x3FFC9FEBDADA59BCUL, BitConverter.DoubleToUInt64Bits(value));
        AssertSameBits(-value, new Noise(settings with { Amplitude = -24 }, Seed).Evaluate(123.25, 67.125));
    }

    [Theory]
    [MemberData(nameof(Algorithms))]
    public void ABlockOfPointsHasTheBitsOfEachPoint(NoiseAlgorithm algorithm)
    {
        foreach (double frequency in new[] { 0.013, 0.9, 5.3 })
        {
            var noise = new Noise(new NoiseSettings { Algorithm = algorithm, Frequency = frequency, Octaves = 3, Amplitude = 10 }, Seed);
            foreach (int corner in new[] { 0, -7, Far, -Far })
            {
                foreach (int spacing in new[] { 1, 4 })
                {
                    double[] flat = new double[9 * 5];
                    noise.Fill(flat, corner, -corner, 9, 5, spacing);
                    double[] volume = new double[9 * 6 * 5];
                    noise.Fill(volume, new BlockCoordinate(corner, corner + 3, -corner), 9, 6, 5, spacing);
                    for (int z = 0; z < 5; z++)
                    {
                        for (int x = 0; x < 9; x++)
                        {
                            double px = corner + (x * spacing);
                            double pz = -corner + (z * spacing);
                            AssertSameBits(noise.Evaluate(px, pz), flat[x + (9 * z)]);
                            for (int y = 0; y < 6; y++)
                            {
                                AssertSameBits(noise.Evaluate(px, corner + 3 + (y * spacing), pz), volume[x + (9 * (z + (5 * y)))]);
                            }
                        }
                    }
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(Algorithms))]
    public void AChunkIsFilledInTheOrderOfItsBlocks(NoiseAlgorithm algorithm)
    {
        var noise = new Noise(new NoiseSettings { Algorithm = algorithm }, Seed);
        double[] values = new double[VoxelCoordinates.ChunkVolume];
        noise.FillChunk(values, new ChunkCoordinate(-2, 1, 31_250_000));
        var local = new LocalBlockCoordinate(3, 17, 30);
        AssertSameBits(noise.Evaluate(-64 + 3, 32 + 17, Far + 30), values[VoxelCoordinates.ToIndex(local)]);
    }

    [Theory]
    [MemberData(nameof(Algorithms))]
    public void NeighborsAreAsCloseFarFromTheOrigin(NoiseAlgorithm algorithm)
    {
        var noise = new Noise(new NoiseSettings { Algorithm = algorithm, Frequency = 0.01 }, Seed);
        (double flat, double volume) near = LargestStep(noise, 0);
        Assert.InRange(near.flat, 0.01, 0.08);
        Assert.InRange(near.volume, 0.01, 0.08);
        foreach (int distance in new[] { Far, -Far, int.MaxValue - 5_000 })
        {
            // The largest step is that of the steepest cell met: it varies a little from one region to another.
            (double flat, double volume) far = LargestStep(noise, distance);
            Assert.InRange(far.flat, near.flat * 0.7, near.flat * 1.3);
            Assert.InRange(far.volume, near.volume * 0.7, near.volume * 1.3);
        }
    }

    [Theory]
    [MemberData(nameof(Algorithms))]
    public void TheNoiseIsContinuousAcrossItsCells(NoiseAlgorithm algorithm)
    {
        // Steps of about 1/500 block, over 20 cells: a jump at the border of a cell would be far above what the steepest slope gives.
        var noise = new Noise(new NoiseSettings { Algorithm = algorithm, Frequency = 0.25 }, Seed);
        foreach (double start in new double[] { 0, Far, -Far })
        {
            double flat = noise.Evaluate(start, start);
            double volume = noise.Evaluate(start, start, start);
            for (int i = 1; i < 40_000; i++)
            {
                double x = start + (i / 512.0);
                double z = start + (i / 1024.0);
                double nextFlat = noise.Evaluate(x, z);
                double nextVolume = noise.Evaluate(x, z, z);
                Assert.True(Math.Abs(nextFlat - flat) < 0.006, $"{flat} to {nextFlat} at {i}");
                Assert.True(Math.Abs(nextVolume - volume) < 0.006, $"{volume} to {nextVolume} at {i}");
                (flat, volume) = (nextFlat, nextVolume);
            }
        }
    }

    [Theory]
    [MemberData(nameof(Algorithms))]
    public void ValuesFillTheAmplitudeWithoutPassingIt(NoiseAlgorithm algorithm)
    {
        foreach (int octaves in new[] { 1, 5 })
        {
            var noise = new Noise(new NoiseSettings { Algorithm = algorithm, Frequency = 0.17, Octaves = octaves, Amplitude = 24 }, Seed);
            double[] flat = new double[512 * 512];
            double[] volume = new double[64 * 64 * 64];
            noise.Fill(flat, 0, 0, 512, 512);
            noise.Fill(volume, new BlockCoordinate(0, 0, 0), 64, 64, 64);
            foreach (double[] values in new[] { flat, volume })
            {
                Assert.InRange(values.Max(), octaves == 1 ? 16 : 10, 24);
                Assert.InRange(values.Min(), -24, octaves == 1 ? -16 : -10);
                Assert.InRange(values.Average(), -1, 1);
            }
        }
    }

    [Theory]
    [MemberData(nameof(Algorithms))]
    public void TheNoiseDoesNotRepeatAtThePowersOfTwo(NoiseAlgorithm algorithm)
    {
        // At a frequency of 1, one block is one cell: a lattice index cut to n bits would repeat after 2^n blocks.
        var noise = new Noise(new NoiseSettings { Algorithm = algorithm, Frequency = 1 }, Seed);
        for (int bit = 4; bit <= 32; bit++)
        {
            double shift = Math.ScaleB(1, bit);
            double start = -Math.ScaleB(1, bit - 1);
            int same = 0;
            for (int i = 0; i < 16; i++)
            {
                same += noise.Evaluate(start + i, 3) == noise.Evaluate(start + shift + i, 3) ? 1 : 0;
                same += noise.Evaluate(3, start + i, 5) == noise.Evaluate(3, start + shift + i, 5) ? 1 : 0;
            }

            // Gradient noises have few directions, so some values meet by chance.
            Assert.InRange(same, 0, 12);
        }
    }

    [Theory]
    [MemberData(nameof(Algorithms))]
    public void TheSeedAndTheOctavesChangeTheOrigin(NoiseAlgorithm algorithm)
    {
        var settings = new NoiseSettings { Algorithm = algorithm };
        double[] origins = [.. Enumerable.Range(0, 50).Select(i => new Noise(settings, Seed.Derive((ulong)i)).Evaluate(0, 0))];
        Assert.Equal(50, origins.Distinct().Count());
        Assert.DoesNotContain(0, origins);
    }

    [Theory]
    [MemberData(nameof(Algorithms))]
    public void EvaluatingDoesNotAllocate(NoiseAlgorithm algorithm)
    {
        var noise = new Noise(new NoiseSettings { Algorithm = algorithm, Octaves = 2 }, Seed);
        double[] values = new double[VoxelCoordinates.ChunkVolume];
        float[] weights = [1, 2];

        // The runtime may allocate now and then on this thread, such as while it compiles methods again: a round without allocation must come.
        long allocated = -1;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            noise.FillChunk(values, new ChunkCoordinate(round, 0, 0));
            noise.Fill(values.AsSpan(0, 1024), 0, 0, 32, 32);
            DerivedRandom random = Seed.Derive("example.trees").Derive(new ChunkCoordinate(round, 0, 0)).CreateRandom();
            random.Shuffle(values.AsSpan(0, 16));
            values[0] = noise.Evaluate(round, 0) + noise.Evaluate(round, 0, 0) + random.NextWeighted(weights) + DeterministicMath.Sin(2.5 + round);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);
    }

    [Fact]
    public void InvalidSettingsAreRefused()
    {
        NoiseSettings[] invalid =
        [
            new() { Algorithm = (NoiseAlgorithm)9 },
            new() { Octaves = 0 },
            new() { Octaves = 17 },
            new() { Frequency = 0 },
            new() { Frequency = double.NaN },
            new() { Frequency = 1e6, Octaves = 2 },
            new() { Lacunarity = 0 },
            new() { Lacunarity = double.PositiveInfinity },
            new() { Persistence = -1 },
            new() { Persistence = 1e300, Octaves = 4 },
            new() { Amplitude = double.NaN },
        ];
        Assert.All(invalid, settings => Assert.Throws<ArgumentException>(() => new Noise(settings, Seed)));
    }

    [Fact]
    public void InvalidBlocksOfPointsAreRefused()
    {
        var noise = new Noise(new NoiseSettings(), Seed);
        double[] values = new double[8];
        Assert.Throws<ArgumentException>(() => noise.Fill(values, 0, 0, 3, 3));
        Assert.Throws<ArgumentException>(() => noise.FillChunk(values, default));
        Assert.Throws<ArgumentException>(() => noise.Fill(values, new BlockCoordinate(0, 0, 0), 65536, 65536, 65536));
        Assert.Throws<ArgumentOutOfRangeException>(() => noise.Fill(values, 0, 0, 0, 8));
        Assert.Throws<ArgumentOutOfRangeException>(() => noise.Fill(values, new BlockCoordinate(0, 0, 0), 2, -2, -2));
        Assert.Throws<ArgumentOutOfRangeException>(() => noise.Fill(values, 0, 0, 8, 1, 0));
    }

    private static (double Flat, double Volume) LargestStep(Noise noise, int start)
    {
        // Lines along X, about ten cells apart.
        double flat = 0;
        double volume = 0;
        double[] line = new double[4_000];
        for (int i = 0; i < 40; i++)
        {
            int other = start - (i * 1_037);
            noise.Fill(line, start, other, line.Length, 1);
            flat = Math.Max(flat, Largest(line));
            noise.Fill(line, new BlockCoordinate(start, other, other), line.Length, 1, 1);
            volume = Math.Max(volume, Largest(line));
        }

        return (flat, volume);
    }

    private static double Largest(double[] line) => line.Zip(line.Skip(1), (left, right) => Math.Abs(right - left)).Max();

    private static void AssertSameBits(double expected, double actual) =>
        Assert.Equal(BitConverter.DoubleToUInt64Bits(expected), BitConverter.DoubleToUInt64Bits(actual));
}
