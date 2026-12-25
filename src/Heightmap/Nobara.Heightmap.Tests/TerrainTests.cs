// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Heightmap.Tests.Support;
using Nobara.ResourceCompiler.Nof;
using Nobara.Voxel;
using Nobara.World;

namespace Nobara.Heightmap.Tests;

/// <summary>The relief, the layers, and the band, without caves.</summary>
public sealed class TerrainTests
{
    private static readonly CompiledModule s_solid = HeightmapWorld.Worlds(HeightmapWorld.NoCaves);

    // The steps between two neighboring columns, for a base height of 28 next to one of 90.
    [Fact]
    public void TheBordersOfTheBiomesHaveNoCliff()
    {
        using var world = new HeightmapWorld(content: s_solid);
        Area area = world.LoadArea(-4, -4, 8);
        int steepest = 0;
        int borders = 0;
        for (int z = 0; z < area.Size; z++)
        {
            for (int x = 1; x < area.Size; x++)
            {
                if (x % 4 != 0 || area.Biome(x, z) == area.Biome(x - 1, z)) continue;
                borders++;
                steepest = Math.Max(steepest, Math.Abs(area.Top(x, z) - area.Top(x - 1, z)));
            }
        }

        Assert.True(borders > 50, $"{borders} borders");
        Assert.InRange(steepest, 1, 6);
    }

    [Fact]
    public void EachColumnHasTheLayersOfItsBiomeAndNoHole()
    {
        using var world = new HeightmapWorld(content: s_solid);
        Area area = world.LoadArea(-4, -4, 8);
        var seen = new HashSet<string>();
        for (int z = 0; z < area.Size; z += 3)
        {
            for (int x = 0; x < area.Size; x += 3)
            {
                string biome = area.Biome(x, z);
                seen.Add(biome);
                int top = area.Top(x, z);
                for (int depth = 0; depth <= top; depth++)
                {
                    string expected = biome switch
                    {
                        "biome:example.worlds.plains" => depth < 1 ? "grass" : depth < 5 ? "dirt" : "stone",
                        "biome:example.worlds.desert" => depth < 5 ? "sand" : depth < 45 ? "sandstone" : "stone",
                        _ => depth < 2 ? "snow" : "stone",
                    };
                    Assert.Equal(world.Block("worlds." + expected), area[x, top - depth, z]);
                }
            }
        }

        Assert.Equal(3, seen.Count);
    }

    [Fact]
    public void TheGroundStaysInsideTheBand()
    {
        using var world = new HeightmapWorld(content: HeightmapWorld.Worlds(HeightmapWorld.NoCaves, ("<Band min=\"-64\" max=\"159\"/>", "<Band min=\"30\" max=\"70\"/>")));
        Area area = world.LoadArea(-4, -4, 8, minY: 0, maxY: 95);
        uint bedrock = world.Block("worlds.bedrock");
        bool hasHole = false;
        bool hasPlateau = false;
        for (int z = 0; z < area.Size; z++)
        {
            for (int x = 0; x < area.Size; x++)
            {
                int top = area.Top(x, z);
                Assert.InRange(top, 29, 70);
                Assert.Equal(bedrock, area[x, 29, z]);
                hasHole |= top == 29;

                // A mountain cut by the top of the band is still covered.
                if (top < 70) continue;
                hasPlateau = true;
                Assert.NotEqual(world.Block("worlds.stone"), area[x, top, z]);
            }
        }

        Assert.True(hasHole && hasPlateau);
    }

    [Fact]
    public void AnotherModuleAddsABiome()
    {
        CompiledModule worlds = HeightmapWorld.Worlds(HeightmapWorld.NoCaves);
        CompiledModule swamp = HeightmapWorld.Module("example.swamp", HeightmapWorld.Sample("swamp.nof"), worlds);
        using var before = new HeightmapWorld(content: worlds);
        using var after = new HeightmapWorld(content: [worlds, swamp]);
        Area old = before.LoadArea(-4, -4, 8);
        Area area = after.LoadArea(-4, -4, 8);
        uint mud = after.Block("swamp.mud");
        int swamps = 0;
        int unchanged = 0;
        bool[] near = NearSwamp(area);
        for (int z = 0; z < area.Size; z++)
        {
            for (int x = 0; x < area.Size; x++)
            {
                bool isSwamp = area.Biome(x, z) == "biome:example.swamp.swamp";
                Assert.Equal(isSwamp, area[x, area.Top(x, z), z] == mud);
                if (isSwamp) swamps++;
                if (near[(x >> 2) + (area.Size / 4 * (z >> 2))]) continue;
                Assert.Equal(old.Top(x, z), area.Top(x, z));
                unchanged++;
            }
        }

        // Farther than the blend radius, the ground is exactly the same.
        Assert.True(swamps > 1000, $"{swamps} columns of swamp");
        Assert.True(unchanged > 5_000, $"{unchanged} columns unchanged");
    }

    // The depth is read at the middle of a cell of 4 blocks: every place of its start in a cell counts.
    [Theory]
    [InlineData(40)]
    [InlineData(41)]
    [InlineData(42)]
    [InlineData(43)]
    [InlineData(-1)]
    public void ABiomeOfCavesHasNoPartInTheSurface(int from)
    {
        CompiledModule worlds = HeightmapWorld.Worlds(
            HeightmapWorld.NoCaves,
            ("</Selector>", "<Axis name=\"depth\"><Depth from=\"" + from + "\"/></Axis></Selector>"),
            ("<Axis name=\"humidity\" value=\"0.3\"/>", "<Axis name=\"humidity\" value=\"0.3\"/><Axis name=\"depth\" max=\"0\"/>"),
            ("<Axis name=\"humidity\" value=\"-0.3\"/>", "<Axis name=\"humidity\" value=\"-0.3\"/><Axis name=\"depth\" max=\"0\"/>"),
            ("<Axis name=\"temperature\" value=\"-0.4\"/><Axis name=\"humidity\" value=\"-0.1\"/>", "<Axis name=\"depth\" min=\"1\"/>"));
        using var world = new HeightmapWorld(content: worlds);
        Area area = world.LoadArea(-1, -1, 2);
        uint snow = world.Block("worlds.snow");
        for (int z = 0; z < area.Size; z++)
        {
            for (int x = 0; x < area.Size; x++)
            {
                for (int y = 0; y < area.Height; y++) Assert.NotEqual(snow, area[x, y, z]);
            }
        }

        BiomeSampler sampler = world.Generation.Biomes!;
        Assert.Equal("biome:example.worlds.mountains", sampler.Generator.Biomes[sampler.Select(new BlockCoordinate(0, -60, 0))].Biome.ObjectId);
    }

    [Fact]
    public void AStageBeforeTheSurfaceChangesTheGround()
    {
        using var world = new HeightmapWorld(initialize: InsertPit, content: s_solid);
        Area area = world.LoadArea(0, 0, 1);

        Assert.Equal(10, area.Y + area.Top(4, 4));
        Assert.NotEqual(world.Block("worlds.stone"), area[4, area.Top(4, 4), 4]);
        Assert.NotEqual(10, area.Y + area.Top(20, 20));

        // What the stage builds above the ground has no layer.
        Assert.Equal(world.Block("worlds.bedrock"), area[20, 150 - area.Y, 20]);
    }

    [Fact]
    public void AGeneratorWithoutBiomesTellsWhatItNeeds()
    {
        string nof = HeightmapWorld.Sample("worlds.nof");
        int start = nof.IndexOf("<HeightmapBiome>", StringComparison.Ordinal);
        CompiledModule empty = HeightmapWorld.Module("example.worlds", nof[..start] + "</Nobara>");

        Exception error = Assert.ThrowsAny<Exception>(() => new HeightmapWorld(content: empty));

        Assert.Contains("needs a <Selector> and at least one HeightmapBiome", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AClientLoadsTheResourcesAndGeneratesNothing()
    {
        using var world = new HeightmapWorld(side: Side.Client);
        world.Tick();
        Assert.True(world.Context.Resolve<IBiomeRegistry>().TryGet("biome:example.worlds.plains", out _));
    }

    // The cells of 4 × 4 blocks with a swamp up to the blend radius of the sample, 24 blocks, and one cell more.
    private static bool[] NearSwamp(Area area)
    {
        const int Reach = 7;
        int cells = area.Size / 4;
        var near = new bool[cells * cells];
        for (int z = -Reach; z < cells + Reach; z++)
        {
            for (int x = -Reach; x < cells + Reach; x++)
            {
                if (area.Biome(4 * x, 4 * z) != "biome:example.swamp.swamp") continue;
                for (int nz = Math.Max(0, z - Reach); nz <= Math.Min(cells - 1, z + Reach); nz++)
                {
                    for (int nx = Math.Max(0, x - Reach); nx <= Math.Min(cells - 1, x + Reach); nx++) near[nx + (cells * nz)] = true;
                }
            }
        }

        return near;
    }

    private static void InsertPit(ModuleContext context)
    {
        uint bedrock = context.Resolve<Nobara.Blocks.IBlockRegistry>().Get("block:example.worlds.bedrock").DefaultState;
        context.Resolve<IGeneratorRegistry>().InsertStages(context, stages => stages.InsertAfter(
            InsertionPoints.Terrain,
            "example.play.pit",
            new StageOptions { Reads = [HeightmapStages.Heights], Writes = [GenerationData.Blocks, HeightmapStages.Heights] },
            _ => new Pit(bedrock)));
    }

    private sealed class Pit(uint bedrock) : IGenerationStage
    {
        [HotPath]
        public void Run(in StageChunk chunk)
        {
            Span<uint> blocks = chunk.Blocks;
            Span<int> heights = chunk.Write(HeightmapStages.Heights);
            for (int z = 0; z < 8; z++)
            {
                for (int x = 0; x < 8; x++)
                {
                    heights[x + (32 * z)] = 10;
                    for (int y = 0; y < 32; y++)
                    {
                        if (chunk.Origin.Y + y > 10) blocks[x + (32 * (z + (32 * y)))] = 0;
                    }
                }
            }

            chunk.TrySetBlock(new BlockCoordinate(chunk.Origin.X + 20, 150, chunk.Origin.Z + 20), bedrock);
        }
    }
}
