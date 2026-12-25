// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Mathematics;
using Nobara.Voxel;
using Nobara.World.Tests.Support;

namespace Nobara.World.Tests;

/// <summary>What a terrain stage mixes near the border between two biomes.</summary>
public sealed class BiomeBlendTests
{
    private const int Far = 1_000_000_000 / 32;

    [Theory]
    [InlineData(4)]
    [InlineData(17)]
    [InlineData(64)]
    public void TheWeightsAddUpToOneAndChangeLittleFromAColumnToTheNext(int radius)
    {
        using GeneratedWorld world = BiomeWorlds.Start();
        BiomeSampler sampler = world.Sampler();
        var blend = new BiomeBlend(sampler, radius);
        int count = sampler.Generator.Biomes.Length;
        double[] heights = [60, 120, -500];
        bool mixed = false;
        foreach (ChunkCoordinate chunk in new ChunkCoordinate[] { new(0, 0, 0), new(1, 0, 0), new(-3, 0, 5), new(Far, 0, -Far) })
        {
            double[][] weights = [.. Enumerable.Range(0, count).Select(b => Weights(chunk, b))];
            double[] next = Weights(new ChunkCoordinate(chunk.X + 1, 0, chunk.Z), 1);
            double[] mix = new double[1024];
            blend.Mix(mix, Biomes(chunk), heights);
            for (int i = 0; i < 1024; i++)
            {
                Assert.Equal(1, weights.Sum(w => w[i]), 1e-12);
                Assert.All(weights, w => Assert.InRange(w[i], 0, 1 + 1e-12));
                Assert.Equal(weights.Select((w, b) => w[i] * heights[b]).Sum(), mix[i], 1e-9);
                mixed |= weights[1][i] is > 0.01 and < 0.99;

                // The kernel is the steepest between its middle and its edge; a cell may enter all at once when it is as wide as the radius.
                double neighbor = i % 32 < 31 ? weights[1][i + 1] : next[i - 31];
                Assert.InRange(Math.Abs(neighbor - weights[1][i]), 0, Math.Min(0.6, 3.0 / radius));
            }
        }

        Assert.True(mixed);

        ushort[] Biomes(ChunkCoordinate chunk)
        {
            ushort[] biomes = new ushort[blend.CellCount];
            blend.FillBiomes(biomes, chunk, BiomeWorlds.Surface);
            return biomes;
        }

        double[] Weights(ChunkCoordinate chunk, int biome)
        {
            double[] result = new double[1024];
            blend.FillWeights(result, Biomes(chunk), biome);
            return result;
        }
    }

    [Fact]
    public void AColumnFarFromEveryBorderHasASingleBiome()
    {
        using GeneratedWorld world = BiomeWorlds.Start();
        BiomeSampler sampler = world.Sampler();
        var blend = new BiomeBlend(sampler, 8);
        ushort[] biomes = new ushort[blend.CellCount];
        double[] weights = new double[1024];

        // Under every surface, only caves.
        blend.FillBiomes(biomes, default, -40);
        blend.FillWeights(weights, biomes, sampler.Select(new BlockCoordinate(0, -40, 0)));
        Assert.All(weights, w => Assert.Equal(1, w, 1e-12));

        Assert.Throws<ArgumentOutOfRangeException>(() => new BiomeBlend(sampler, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BiomeBlend(sampler, 65));
        Assert.Throws<ArgumentException>(() => blend.FillWeights(new double[10], biomes, 0));
        Assert.Throws<ArgumentException>(() => blend.FillWeights(weights, new ushort[10], 0));
    }
}
