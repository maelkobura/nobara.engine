// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core.Logging;
using Nobara.Heightmap.Tests.Support;
using Nobara.ResourceCompiler.Nof;
using Nobara.World;

namespace Nobara.Heightmap.Tests;

/// <summary>What the features of a module bring to the terrain of another.</summary>
public sealed class FeatureTests
{
    [Fact]
    public void TheFeaturesGrowInTheirBiomesOnTheirGround()
    {
        CompiledModule worlds = HeightmapWorld.Worlds();
        using var without = new HeightmapWorld(content: worlds);
        using var world = new HeightmapWorld(content: [worlds, HeightmapWorld.Features(worlds)]);
        Area before = without.LoadArea(-4, -4, 8);
        Area area = world.LoadArea(-4, -4, 8);

        // The indexes of the blocks are not the same in both worlds.
        var states = new[] { "bedrock", "stone", "dirt", "grass", "sand", "sandstone", "snow" }.ToDictionary(n => without.Block("worlds." + n), n => world.Block("worlds." + n));
        states[0] = 0;
        uint air = 0, grass = world.Block("worlds.grass"), sand = world.Block("worlds.sand"), stone = world.Block("worlds.stone");

        // The trunk stands up.
        BlockType oak = world.Blocks.Get("block:example.features.log");
        StateProperty orientation = oak.GetProperty("orientation");
        uint log = world.Blocks.With(oak.DefaultState, orientation, orientation.IndexOf("up")), leaves = world.Block("features.leaves"), ore = world.Block("features.iron_ore");
        uint cactus = world.Block("features.cactus"), mushroom = world.Block("features.mushroom");
        var counts = new Dictionary<uint, int>();
        for (int y = 0; y < area.Height; y++)
        {
            for (int z = 0; z < area.Size; z++)
            {
                for (int x = 0; x < area.Size; x++)
                {
                    uint old = states[before[x, y, z]];
                    uint block = area[x, y, z];
                    if (block == old) continue;
                    counts[block] = counts.GetValueOrDefault(block) + 1;
                    if (block == ore) Assert.Equal(stone, old);
                    if (block == cactus || block == log || block == leaves || block == mushroom) Assert.Equal(air, old);
                    if (block == cactus) Assert.True(states[before[x, y - 1, z]] == sand && area.Biome(x, z) == "biome:example.worlds.desert");
                    if (block == log && area[x, y - 1, z] != log) Assert.True(states[before[x, y - 1, z]] == grass && area.Biome(x, z) == "biome:example.worlds.plains");
                    if (block == mushroom) Assert.Equal(stone, states[before[x, y - 1, z]]);
                }
            }
        }

        Assert.All([log, leaves, ore, cactus, mushroom, stone], b => Assert.True(counts.GetValueOrDefault(b) > 0, $"{world.Blocks.TypeOf(b).ObjectId} is nowhere"));
        Assert.DoesNotContain(world.Log.Entries, e => e.Level >= LogLevel.Warning);
    }

    // A world without features costs what it did before: no stage waits for the chunks around.
    [Fact]
    public void WithoutFeaturesTheStageReadsNothing()
    {
        using var world = new HeightmapWorld();
        StageOptions options = world.Generation.Generator.Stages.Single(s => s.Name == HeightmapStages.Features).Options;

        Assert.Equal((0, 0), (options.HorizontalRadius, options.VerticalRadius));
        Assert.Empty(options.Reads);
    }
}
