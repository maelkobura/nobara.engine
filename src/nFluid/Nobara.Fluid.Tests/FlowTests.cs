// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.Fluid.Tests;

/// <summary>Where the fluids of the mode <c>Levels</c> run, and when.</summary>
public sealed class FlowTests
{
    private const string FlatLava = """
        ...1...
        ..121..
        .12321.
        123S321
        .12321.
        ..121..
        ...1...

        """;

    private static readonly (int, int)[] Sides = [(1, 0), (-1, 0), (0, 1), (0, -1)];

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(15, 0, -15)]
    [InlineData(1_000_000_000, 0, -1_000_000_000)]
    public void ASourceSpreadsOverFlatGroundAsFarAsItsFlowDistance(int x, int y, int z)
    {
        // The first origin is a corner of four chunks: the flow crosses their faces.
        using var world = new FluidWorld(origin: new BlockCoordinate(x, y, z));
        world.Pour("lava", 0, 0, 0);
        world.Settle();

        Assert.Equal(FlatLava.ReplaceLineEndings("\n"), world.Draw(0, -3, 3, -3, 3));
        Assert.Equal(25, world.Dump().Count);
    }

    [Fact]
    public void ALevelIsAShareOfTheRoomOfItsCell()
    {
        using var world = new FluidWorld();
        world.Pour("water", 0, 0, 0);
        world.Settle();

        Assert.Equal([255, 223, 191, 159, 127, 95, 63, 31, 0], Enumerable.Range(0, 9).Select(x => world.Get(x, 0, 0).Amount));
        Assert.Equal(1 + (2 * 7 * 8), world.Dump().Count);
        Assert.Single(world.Dump().Values, c => c.IsSource);
    }

    [Fact]
    public void AFallComesBeforeTheSpreadAndRunsAgainFromTheGround()
    {
        using var world = new FluidWorld();
        world.Pour("lava", 0, 20, 0);
        world.Settle();

        // The source runs aside as well, and each of its sides falls; a cell in the fall does not spread.
        for (int y = 1; y < 20; y++) Assert.Equal(".4.\n444\n.4.\n", world.Draw(y, -1, 1, -1, 1));
        Assert.Equal(".3.\n3S3\n.3.\n", world.Draw(20, -1, 1, -1, 1));
        Assert.Equal((4, 3, 2, 1, 0), (Level(world, 1), Level(world, 2), Level(world, 3), Level(world, 4), Level(world, 5)));
    }

    private static int Level(FluidWorld world, int x) => (int)Math.Ceiling(world.Get(x, 0, 0).Amount * 4 / 255.0);

    [Fact]
    public void AFluidRunsTowardTheNearestDropInItsReachOnly()
    {
        using var world = new FluidWorld();
        world.Set(null, (4, -1, 0), (-2, -1, 10), (5, -1, 20));

        // Water sees a drop at 4 blocks, on one side.
        world.Pour("water", 0, 0, 0);
        world.Settle();
        Assert.Equal(".....\nS7654\n.....\n", world.Draw(0, 0, 4, -1, 1));
        Assert.True(world.Get(-1, 0, 0).IsEmpty);
        Assert.Equal(255, world.Get(4, -1, 0).Amount);
        Assert.Equal(6, world.Dump().Count);

        // Lava sees one at 2 blocks, and water does not see one at 5: it runs everywhere, until a cell sees it.
        world.Pour("lava", 0, 0, 10);
        world.Pour("water", 0, 0, 20);
        world.Settle();
        Assert.Equal("....\n.23S\n....\n", world.Draw(0, -3, 0, 9, 11));
        Assert.All(Sides, side => Assert.Equal(223, world.Get(side.Item1, 0, 20 + side.Item2).Amount));
    }

    [Fact]
    public void TwoDropsAtTheSameDistanceShareTheFlow()
    {
        using var world = new FluidWorld();
        world.Set(null, (2, -1, 0), (0, -1, 2), (-3, -1, 0));
        world.Pour("water", 0, 0, 0);
        world.Settle();

        Assert.Equal("....\n.S76\n.7..\n.6..\n", world.Draw(0, -1, 2, -1, 2));
    }

    [Fact]
    public void AnObstacleLengthensTheWayToADrop()
    {
        using var world = new FluidWorld();

        // The drop to the east is behind a wall, 4 blocks away around it; the one to the west is 3 away.
        world.Set(null, (2, -1, 0), (-3, -1, 0));
        world.Set("stone", (1, 0, 0), (1, 0, 1), (1, 0, -1));
        world.Pour("water", 0, 0, 0);
        world.Settle();

        Assert.Equal("....#\n567S#\n....#\n", world.Draw(0, -3, 1, -1, 1));
    }

    [Fact]
    public void AFlowDriesUpWithoutItsSource()
    {
        using var world = new FluidWorld();
        world.Pour("water", 0, 10, 0);
        world.Settle();
        Assert.NotEmpty(world.Dump());

        world.Empty(0, 10, 0);
        world.Settle();

        Assert.Empty(world.Dump());
        Assert.Equal(0, world.Simulation.Tracked);
    }

    [Fact]
    public void AWallStopsAFlowAndItsRemovalBringsItBack()
    {
        using var world = new FluidWorld();
        world.Pour("water", 0, 0, 0);
        world.Settle();
        var before = world.Dump();
        (int, int, int)[] wall = [.. Enumerable.Range(-9, 19).Select(z => (3, 0, z))];

        world.Set("stone", wall);
        world.Settle();
        Assert.All(world.Dump().Keys, cell => Assert.True(cell.X < 3));

        world.Set(null, wall);
        world.Settle();
        Assert.Equal(before, world.Dump());

        world.Set("stone", wall);
        world.Settle();
        world.Set(null, wall[9]);
        world.Settle();
        Assert.Equal(159, world.Get(3, 0, 0).Amount);
        Assert.Equal(127, world.Get(4, 0, 0).Amount);
    }

    [Fact]
    public void ASlabAndStairsLetThroughWhatTheirOpeningsAllow()
    {
        using var world = new FluidWorld();

        // A corridor along X, closed on its sides, with a slab then stairs: their tall part is to the north, their steps to the south.
        world.Set("stone", [.. Enumerable.Range(-1, 12).SelectMany(x => new[] { (x, 0, -1), (x, 0, 1) }), (-1, 0, 0)]);
        world.Set("slab", (2, 0, 0));
        world.Set("stairs", (4, 0, 0));
        world.Pour("water", 0, 0, 0);
        world.Settle();

        // The levels go down by one per cell, each a share of the room of its own cell.
        Assert.Equal([255, 223, 128 * 6 / 8, 159, 64 * 4 / 8, 95, 63, 31, 0], Enumerable.Range(0, 9).Select(x => world.Get(x, 0, 0).Amount));

        // A slab closes the bottom of its cell: the water above it does not fall through.
        world.Set(null, (2, -1, 0));
        world.Settle();
        Assert.True(world.Get(2, -1, 0).IsEmpty);
        world.Set(null, (2, 0, 0));
        world.Settle();
        Assert.Equal(255, world.Get(2, -1, 0).Amount);
        Assert.True(world.Get(3, 0, 0).IsEmpty);
    }

    [Fact]
    public void ACellBetweenTwoSourcesBecomesOneOnAFloor()
    {
        using var world = new FluidWorld();
        world.Pour("water", 0, 0, 0);
        world.Pour("water", 2, 0, 0);
        world.Pour("lava", 0, 0, 15);
        world.Pour("lava", 2, 0, 15);
        world.Set("stone", (15, 5, 0), (17, 5, 0));
        world.Pour("water", 15, 6, 0);
        world.Pour("water", 17, 6, 0);
        world.Settle();

        Assert.True(world.Get(1, 0, 0).IsSource);
        Assert.False(world.Get(1, 0, 15).IsSource);
        Assert.False(world.Get(16, 6, 0).IsSource);

        // It stays when the others go.
        world.Empty(0, 0, 0);
        world.Empty(2, 0, 0);
        world.Settle();
        Assert.Equal(223, world.Get(2, 0, 0).Amount);
        Assert.True(world.Get(1, 0, 0).IsSource);
    }

    [Fact]
    public void AFluidIsUpdatedOnceForItsViscosity()
    {
        using var world = new FluidWorld();
        world.Pour("water", 0, 0, 0);
        world.Pour("lava", 0, 0, 15);
        (var water, var lava) = (new List<int>(), new List<int>());
        for (int tick = 0; tick < 60; tick++)
        {
            world.Harness.Tick();
            if (Reached(world, 0) > water.Count) water.Add(tick);
            if (Reached(world, 15) > lava.Count) lava.Add(tick);
        }

        Assert.Equal((7, 3), (water.Count, lava.Count));
        Assert.All(water.Zip(water.Skip(1)), t => Assert.Equal(5, t.Second - t.First));
        Assert.All(lava.Zip(lava.Skip(1)), t => Assert.Equal(10, t.Second - t.First));

        static int Reached(FluidWorld world, int z) => Enumerable.Range(1, 8).TakeWhile(x => !world.Get(x, 0, z).IsEmpty).Count();
    }

    [Fact]
    public void WhereTwoFluidsMeetTheHigherLevelWinsAndASourceStays()
    {
        using var world = new FluidWorld();
        world.Pour("water", 0, 0, 0);
        world.Pour("lava", 6, 0, 0);
        world.Settle();

        // The levels count the cells left to run: 8 for a source of water, 4 for one of lava.
        Assert.Equal("S76543S\n", world.Draw(0, 0, 6, 0, 0));
        Assert.True(world.Get(6, 0, 0).Holds(world.Harness.Fluid("lava")));
        Assert.True(world.Get(4, 0, 0).Holds(world.Harness.Fluid("water")));

        // At equal levels, the denser one.
        Assert.True(world.Get(5, 0, 0).Holds(world.Harness.Fluid("lava")));

        // What falls takes the cell of what runs there.
        world.Pour("lava", 2, 5, 0);
        world.Settle();
        Assert.Equal(new FluidCell(world.Harness.Fluid("lava"), 255), world.Get(2, 0, 0));
    }

    [Fact]
    public void AFluidOfAnotherModeStopsALevelAndAGridThatIsNotTheTerrainStaysAsItIs()
    {
        using var world = new FluidWorld(FluidHarness.Water + FluidHarness.Oil);
        FluidHarness harness = world.Harness;
        Grid ship = harness.CreateGrid();
        var cell = new BlockCoordinate(0, 0, 0);
        harness.Layer.Set(ship, cell, new FluidCell(harness.Fluid("water"), 255, isSource: true));
        harness.Layer.Set(ship, new BlockCoordinate(0, 0, 9), new FluidCell(harness.Fluid("oil"), 200));
        harness.Layer.Set(world.Terrain, new BlockCoordinate(3, 5, 0), new FluidCell(harness.Fluid("oil"), 200, isReservoir: true));
        world.Set("stone", (3, 4, 0), (2, 5, 0), (3, 5, -1), (3, 5, 1));
        world.Pour("water", 4, 5, 0);
        harness.Tick(60);
        world.Settle();

        Assert.True(harness.Layer.Get(ship, new BlockCoordinate(1, 0, 0)).IsEmpty);
        Assert.True(harness.Layer.Get(ship, new BlockCoordinate(0, -1, 0)).IsEmpty);
        Assert.Equal(200, harness.Layer.Get(ship, new BlockCoordinate(0, 0, 9)).Amount);
        Assert.Equal(200, world.Get(3, 5, 0).Amount);
        Assert.Equal(255, world.Get(4, 0, 0).Amount);
    }

    [Fact]
    public void AReservoirRunsAndKeepsItsLevel()
    {
        using var world = new FluidWorld();
        world.Harness.Layer.Set(world.Terrain, world.At(0, 0, 0), new FluidCell(world.Harness.Fluid("water"), 191, isReservoir: true));
        world.Settle();

        Assert.Equal([191, 159, 127, 95, 63, 31, 0], Enumerable.Range(0, 7).Select(x => world.Get(x, 0, 0).Amount));
        Assert.True(world.Get(0, 0, 0).IsReservoir);
        Assert.False(world.Get(1, 0, 0).IsReservoir);
    }

    [Fact]
    public void TheDirectionsOfACellAreThoseOfItsFlow()
    {
        using var world = new FluidWorld();
        IFluidSimulation simulation = world.Simulation;
        world.Set(null, (2, -1, 0));
        world.Pour("water", 0, 0, 0);
        world.Pour("lava", 0, 0, 15);
        world.Settle();

        Assert.Equal(1 << (int)BlockFace.East, simulation.GetDirections(world.Terrain, world.At(0, 0, 0)));
        Assert.Equal(1 << (int)BlockFace.Down, simulation.GetDirections(world.Terrain, world.At(2, 0, 0)));
        Assert.Equal(15, simulation.GetDirections(world.Terrain, world.At(0, 0, 15)));
        Assert.Equal(0, simulation.GetDirections(world.Terrain, world.At(3, 0, 15)));
        Assert.Equal(0, simulation.GetDirections(world.Terrain, world.At(0, 5, 0)));
        Assert.Equal(0, simulation.GetDirections(world.Terrain, world.At(500, 0, 0)));
    }

    [Fact]
    public void TheChangesOfAFlowAreTold()
    {
        using var world = new FluidWorld();
        var told = new HashSet<BlockCoordinate>();
        world.Harness.Layer.Subscribe(world.Harness.Context, (in FluidChanges changes) =>
        {
            foreach (int cell in changes) told.Add(VoxelCoordinates.ToBlock(changes.Chunk.Coordinate, new LocalBlockCoordinate(cell & 31, cell >> 10, (cell >> 5) & 31)));
        });
        world.Pour("lava", 0, 0, 0);
        world.Settle();

        Assert.Equal(world.Dump().Keys.Select(c => world.At(c.X, c.Y, c.Z)).ToHashSet(), told);
    }

    [Fact]
    public void AFrozenDimensionAndAChunkThatIsNotActiveWait()
    {
        using var world = new FluidWorld(holds: false);
        world.Hold(TicketLevel.Loaded, FluidWorld.Around(1));
        IGameTime time = world.Harness.Context.Resolve<IGameTime>();
        world.Pour("water", 0, 0, 0);
        world.Harness.Tick(60);
        Assert.Single(world.Dump());

        // nVoxel froze the dimension while nothing was active in it, and releases it at the next tick.
        world.Hold(1);
        world.Harness.Tick();
        Assert.False(time.IsFrozen(DimensionId.Default));
        time.SetFrozen(DimensionId.Default, true);
        world.Harness.Tick(60);
        Assert.Single(world.Dump());

        time.SetFrozen(DimensionId.Default, false);
        world.Settle();
        Assert.Equal(113, world.Dump().Count);
    }
}
