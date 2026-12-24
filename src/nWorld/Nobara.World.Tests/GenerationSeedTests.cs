// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Voxel;

namespace Nobara.World.Tests;

/// <summary>The derived seeds and the draws are frozen, like the generated worlds that depend on them.</summary>
public sealed class GenerationSeedTests
{
    private static readonly GenerationSeed Seed = new(42);

    [Fact]
    public void DerivedSeedsKeepTheirBits()
    {
        Assert.Equal(0x6EAB8625DF268FBCUL, Seed.Derive(7UL).Value);
        Assert.Equal(0x6066E5368B19FCAEUL, Seed.Derive("example.trees").Value);
        Assert.Equal(0x5DB787A5BFD43F90UL, Seed.Derive(-5, 1_000_000_000).Value);
        Assert.Equal(0x6F14A82F119AE144UL, Seed.Derive(1, -2, 3).Value);
    }

    [Fact]
    public void ChunksAndBlocksDeriveTheSeedOfTheirCoordinates()
    {
        Assert.Equal(Seed.Derive(1, -2, 3), Seed.Derive(new ChunkCoordinate(1, -2, 3)));
        Assert.Equal(Seed.Derive(1, -2, 3), Seed.Derive(new BlockCoordinate(1, -2, 3)));
    }

    [Fact]
    public void SeedsOfNeighborsAndOfOtherKindsDiffer()
    {
        var seeds = new HashSet<ulong>();
        int count = 0;
        void Add(GenerationSeed seed)
        {
            seeds.Add(seed.Value);
            count++;
        }

        for (int x = -16; x < 16; x++)
        {
            for (int z = -16; z < 16; z++)
            {
                Add(Seed.Derive(x, z));
                for (int y = -4; y < 4; y++)
                {
                    Add(Seed.Derive(x, y, z));
                }
            }
        }

        for (ulong i = 0; i < 1000; i++)
        {
            Add(Seed.Derive(i));
        }

        Add(Seed.Derive("a").Derive("b"));
        Add(Seed.Derive("b").Derive("a"));
        Add(Seed.Derive("ab"));
        Add(Seed.Derive("aB"));
        Add(Seed.Derive(""));
        Assert.Equal(count, seeds.Count);
    }

    [Fact]
    public void EachBitOfAPositionChangesAboutHalfOfTheSeed()
    {
        for (int bit = 0; bit < 32; bit++)
        {
            int changed = 0;
            for (int i = 0; i < 1000; i++)
            {
                changed += System.Numerics.BitOperations.PopCount(Seed.Derive(i, 5, -i).Value ^ Seed.Derive(i, 5 ^ (1 << bit), -i).Value);
            }

            Assert.InRange(changed / 1000.0, 31, 33);
        }
    }
}
