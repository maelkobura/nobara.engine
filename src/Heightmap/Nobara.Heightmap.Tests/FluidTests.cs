// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Logging;
using Nobara.Core.Mathematics;
using Nobara.Fluid;
using Nobara.Fluid.World;
using Nobara.Game;
using Nobara.Heightmap.Tests.Support;
using Nobara.ResourceCompiler.Nof;
using Nobara.Voxel;

namespace Nobara.Heightmap.Tests;

/// <summary>The sea, the lakes, and the pockets, all at rest.</summary>
public sealed class FluidTests
{
    private const string Sea = "<Sea fluid=\"fluid:example.worlds.water\" level=\"28\"/>";
    private const string Lake = "<Lake fluid=\"fluid:example.worlds.water\" count=\"8\" depth=\"5\"/>";
    private const string Pocket = "<Pocket fluid=\"fluid:example.worlds.lava\" count=\"4\" depth=\"3\" max=\"-20\"/>";
    private const int Level = 28;

    private static int Index(HeightmapWorld world, string name) => world.Context.Resolve<IFluidRegistry>().Get("fluid:example.worlds." + name).Index;

    /// <summary>Goes through the cells whose sides are all in the area.</summary>
    private static void ForEach(Area area, Action<int, int, int> check)
    {
        for (int y = 1; y < area.Height - 1; y++)
        {
            for (int z = 1; z < area.Size - 1; z++)
            {
                for (int x = 1; x < area.Size - 1; x++) check(x, y, z);
            }
        }
    }

    /// <summary>Checks that no cell of fluid may flow, and that nothing woke in 1,000 ticks.</summary>
    private static void AssertRests(HeightmapWorld world, Area area)
    {
        ForEach(area, (x, y, z) =>
        {
            FluidCell cell = area.Fluid(x, y, z);
            if (cell.IsEmpty) return;
            foreach ((int dx, int dy, int dz) in new[] { (1, 0, 0), (-1, 0, 0), (0, 0, 1), (0, 0, -1), (0, -1, 0) })
            {
                Assert.True(area[x + dx, y + dy, z + dz] != 0 || area.Fluid(x + dx, y + dy, z + dz) == cell, $"The fluid at {area.X + x}, {area.Y + y}, {area.Z + z} is open.");
            }
        });
        for (int cy = HeightmapWorld.MinY >> 5; cy <= HeightmapWorld.MaxY >> 5; cy++)
        {
            for (int cz = area.Z >> 5; cz < (area.Z + area.Size) >> 5; cz++)
            {
                for (int cx = area.X >> 5; cx < (area.X + area.Size) >> 5; cx++) world.Loading.AddTicket(world.Context, world.Terrain, new ChunkCoordinate(cx, cy, cz), TicketLevel.Active);
            }
        }

        IFluidSimulation simulation = world.Context.Resolve<IFluidSimulation>();
        for (int i = 0; i < 1000; i++)
        {
            world.Tick();
            Assert.Equal(0, simulation.Activity.ActiveCells);
        }
    }

    [Fact]
    public void TheSeaTheLakesAndThePocketsSleep()
    {
        using var world = new HeightmapWorld();
        Area area = world.LoadArea(-3, -3, 6);
        (int water, int lava) = (Index(world, "water"), Index(world, "lava"));
        int sea = 0, lakes = 0, pockets = 0;
        ForEach(area, (x, y, z) =>
        {
            FluidCell cell = area.Fluid(x, y, z);
            if (cell.IsEmpty) return;
            Assert.Equal(0u, area[x, y, z]);
            if (cell.FluidIndex == lava)
            {
                // A pocket starts at -20 at most, and rises by 2 blocks more.
                Assert.InRange(area.Y + y, HeightmapWorld.MinY, -18);
                pockets++;
            }
            else
            {
                Assert.Equal(water, cell.FluidIndex);
                if (area.Y + y > Level) lakes++;
                else sea++;
            }
        });
        Assert.True(sea > 1000 && lakes > 0 && pockets > 0, $"{sea} cells of sea, {lakes} of lakes, {pockets} of pockets.");
        AssertRests(world, area);
    }

    [Fact]
    public void AWorldWithFeaturesSleepsToo()
    {
        CompiledModule worlds = HeightmapWorld.Worlds();
        using var world = new HeightmapWorld(content: [worlds, HeightmapWorld.Features(worlds)]);
        AssertRests(world, world.LoadArea(-3, -3, 6));
    }

    [Fact]
    public void TheCavesNearADrySeaKeepTheirWalls()
    {
        // Wide caves, that open on the ground everywhere.
        using var world = new HeightmapWorld(content: HeightmapWorld.Worlds(("<Caves threshold=\"0.08\"/>", "<Caves threshold=\"0.3\"/>"), (Lake, string.Empty), (Pocket, string.Empty)));
        Area area = world.LoadArea(-3, -3, 6);
        int dry = 0, wet = 0;
        ForEach(area, (x, y, z) =>
        {
            if (area.Y + y > Level || area[x, y, z] != 0) return;
            if (area.Fluid(x, y, z).IsEmpty) dry++;
            else wet++;
        });
        Assert.True(dry > 1000 && wet > 1000, $"{dry} dry cells, {wet} cells of sea.");
        AssertRests(world, area);
    }

    [Fact]
    public void TheSeaFloodsTheCavesWhenItIsAsked()
    {
        using var world = new HeightmapWorld(content: HeightmapWorld.Worlds((Sea, Sea.Replace("/>", " floodCaves=\"true\" reservoir=\"true\"/>")), (Lake, string.Empty), (Pocket, string.Empty)));
        Area area = world.LoadArea(-1, -1, 3);
        ForEach(area, (x, y, z) =>
        {
            FluidCell cell = area.Fluid(x, y, z);
            Assert.Equal(area.Y + y <= Level && area[x, y, z] == 0, !cell.IsEmpty);
            Assert.Equal(!cell.IsEmpty, cell.IsReservoir);
        });
        AssertRests(world, area);
    }

    [Fact]
    public void WithoutTheModuleOfTheFluidsTheBlocksAreTheSame()
    {
        using var wet = new HeightmapWorld();
        using var dry = new HeightmapWorld(without: [FluidWorldModule.ModuleId]);
        Area expected = wet.LoadArea(-1, -1, 2);
        Area actual = dry.LoadArea(-1, -1, 2);
        ForEach(actual, (x, y, z) =>
        {
            Assert.Equal(expected[x, y, z], actual[x, y, z]);
            Assert.True(actual.Fluid(x, y, z).IsEmpty);
        });
        Assert.Single(dry.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains(FluidWorldModule.ModuleId, StringComparison.Ordinal));
    }

    [Fact]
    public void AGeneratorWithoutFluidsNeedsNoModuleOfFluids()
    {
        using var world = new HeightmapWorld(
            without: [FluidWorldModule.ModuleId, FluidModule.ModuleId],
            content: HeightmapWorld.Module("example.worlds", WithoutFluids()));
        Area area = world.LoadArea(0, 0, 1);
        Assert.True(area.Top(3, 3) > 0);
        Assert.DoesNotContain(world.Log.Entries, e => e.Level >= LogLevel.Warning);
    }

    private static string WithoutFluids()
    {
        string nof = HeightmapWorld.Sample("worlds.nof", (Sea, string.Empty), (Lake, string.Empty), (Pocket, string.Empty));
        int start = nof.IndexOf("<Fluid>", StringComparison.Ordinal);
        return nof.Remove(start, nof.LastIndexOf("</Fluid>", StringComparison.Ordinal) + "</Fluid>".Length - start);
    }

    [Fact]
    public void ALakeLeaksOnlyWhenItIsAsked()
    {
        using var world = new HeightmapWorld(content: HeightmapWorld.Worlds((Lake, Lake.Replace("/>", " canLeak=\"true\"/>"))));
        var settings = Assert.IsType<HeightmapSettings>(world.Generation.Generator.Settings);
        Assert.True(Assert.Single(settings.Lakes).CanLeak);
        Assert.False(Assert.Single(settings.Pockets).CanLeak);
    }

    [Fact]
    public void AModuleTurnsTheFluidsOffByTheirStages()
    {
        using var world = new HeightmapWorld(content: HeightmapWorld.Worlds(("</Selector>", $"</Selector><Stage name=\"{HeightmapStages.Sea}\" enabled=\"false\"/><Stage name=\"{HeightmapStages.Pools}\" enabled=\"false\"/>")));
        Area area = world.LoadArea(-1, -1, 2);
        ForEach(area, (x, y, z) => Assert.True(area.Fluid(x, y, z).IsEmpty));
    }
}
