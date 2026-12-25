// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Game;
using Nobara.Core.Mathematics;
using Nobara.Voxel;
using Nobara.World.Tests.Support;

namespace Nobara.World.Tests.Samples;

/// <summary>The code of the guide "Read the biome of a position" does what the guide says.</summary>
public sealed class BiomeReadingTests
{
    [Fact]
    public void TheGuideReadsAndChangesTheBiomes()
    {
        Frost frost = null!;
        using GeneratedWorld world = BiomeWorlds.Start(w =>
        {
            w.Harness.OnPlayInitialize = context => frost = Frost.Add(context);
            w.Declare = stages => stages.Add("example.terrain.lowlands", new StageOptions { Writes = [GenerationData.Blocks] }, context => new Lowlands(context, w.Block("stone")));
        });
        var chunk = new ChunkCoordinate(0, 1, 0);
        world.Load(chunk);

        // The biomes of the test declare no climate: 20.5 + 40 × 0.5 = 40.5, so the block 40 is the highest everywhere.
        uint stone = world.Block("stone");
        Assert.All(world.States(chunk).Select((state, i) => (state, Y: 32 + (i >> 10))), b => Assert.Equal(b.Y <= 40 ? stone : 0, b.state));

        frost.Camp = new BlockCoordinate(3, 40, 3);
        world.Tick(2);
        Assert.False(frost.IsFreezing);

        BiomeReading.Watch(world.Context);
        Biome caves = world.Biomes.Get(BiomeWorlds.Caves);
        Assert.Equal(0, BiomeReading.CountCells(world.Maps, chunk, caves));
        BiomeReading.Curse(world.Maps, new BlockCoordinate(12, 44, 12), caves);
        Assert.Equal(125, BiomeReading.CountCells(world.Maps, chunk, caves));
        Assert.Contains(world.Harness.Log.Entries, e => e.Message.StartsWith("The biomes of", StringComparison.Ordinal));
    }
}
