// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.World.Tests;

public sealed class DerivedRandomTests
{
    [Fact]
    public void BitsAreThoseOfSplitMix64()
    {
        // The published reference values of the algorithm for this seed.
        DerivedRandom random = new GenerationSeed(1234567).CreateRandom();
        Assert.Equal(6457827717110365317UL, random.NextUInt64());
        Assert.Equal(3203168211198807973UL, random.NextUInt64());
        Assert.Equal(9817491932198370423UL, random.NextUInt64());
    }

    [Fact]
    public void DrawsKeepTheirValues()
    {
        DerivedRandom random = new GenerationSeed(42).CreateRandom();
        Assert.Equal(74, random.NextInt32(100));
        Assert.Equal(-7, random.NextInt32(-10, 10));
        Assert.Equal(0x3FD1D499D5C4C3E6UL, BitConverter.DoubleToUInt64Bits(random.NextDouble()));
        Assert.Equal(0x3EB039C2U, BitConverter.SingleToUInt32Bits(random.NextSingle()));
        Assert.True(random.NextBoolean(0.5));
        Assert.Equal(2, random.NextWeighted([1, 2, 3]));
        int[] order = [0, 1, 2, 3, 4, 5, 6, 7];
        random.Shuffle<int>(order);
        Assert.Equal([4, 6, 7, 0, 3, 2, 5, 1], order);
    }

    [Fact]
    public void IntegersAreSpreadEvenly()
    {
        DerivedRandom random = Create(1);
        int[] counts = new int[7];
        for (int i = 0; i < 70_000; i++)
        {
            counts[random.NextInt32(-3, 4) + 3]++;
        }

        Assert.All(counts, count => Assert.InRange(count, 9_600, 10_400));
    }

    [Fact]
    public void ALargeLimitGivesNoBias()
    {
        // Without a second draw, the first third would come twice as often as each other one.
        DerivedRandom random = Create(2);
        const uint range = 3_000_000_000;
        int low = 0;
        for (int i = 0; i < 100_000; i++)
        {
            long value = (long)random.NextInt32(int.MinValue, (int)(int.MinValue + range)) - int.MinValue;
            Assert.InRange(value, 0, range - 1);
            low += value % 3 == 0 ? 1 : 0;
        }

        Assert.InRange(low, 32_700, 33_970);
    }

    [Fact]
    public void RealNumbersFillTheirRange()
    {
        DerivedRandom random = Create(3);
        double sum = 0;
        double singles = 0;
        for (int i = 0; i < 100_000; i++)
        {
            double value = random.NextDouble();
            float single = random.NextSingle();
            Assert.True(value is >= 0 and < 1 && single is >= 0 and < 1);
            sum += value;
            singles += single;
        }

        Assert.InRange(sum / 100_000, 0.495, 0.505);
        Assert.InRange(singles / 100_000, 0.495, 0.505);
    }

    [Fact]
    public void ProbabilitiesAndWeightsAreRespected()
    {
        DerivedRandom random = Create(4);
        int hits = 0;
        int[] counts = new int[5];
        for (int i = 0; i < 100_000; i++)
        {
            hits += random.NextBoolean(0.2) ? 1 : 0;
            counts[random.NextWeighted([0, 1, 0, 3, 0])]++;
            Assert.False(random.NextBoolean(0));
            Assert.True(random.NextBoolean(1));
        }

        Assert.InRange(hits, 19_500, 20_500);
        Assert.Equal(0, counts[0] + counts[2] + counts[4]);
        Assert.InRange(counts[1], 24_400, 25_600);
    }

    [Fact]
    public void EveryOrderIsAsLikely()
    {
        DerivedRandom random = Create(5);
        var counts = new Dictionary<string, int>();
        for (int i = 0; i < 60_000; i++)
        {
            char[] order = ['a', 'b', 'c'];
            random.Shuffle<char>(order);
            string key = new(order);
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }

        Assert.Equal(6, counts.Count);
        Assert.All(counts.Values, count => Assert.InRange(count, 9_600, 10_400));
    }

    [Fact]
    public void InvalidArgumentsAreRefused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Create(6).NextInt32(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Create(6).NextInt32(5, 5));
        Assert.Throws<ArgumentException>(() => Create(6).NextWeighted([]));
        Assert.Throws<ArgumentException>(() => Create(6).NextWeighted([0, 0]));
        Assert.Throws<ArgumentException>(() => Create(6).NextWeighted([1, -1]));
        Assert.Throws<ArgumentException>(() => Create(6).NextWeighted([1, float.NaN]));
        Assert.Throws<ArgumentException>(() => Create(6).NextWeighted([1, float.PositiveInfinity]));
    }

    private static DerivedRandom Create(ulong seed) => new GenerationSeed(seed).CreateRandom();
}
