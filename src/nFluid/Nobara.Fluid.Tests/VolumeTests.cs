// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.Fluid.Tests;

/// <summary>The mode <see cref="FluidMode.Volume"/>: every unit stays somewhere, and what is flat sleeps.</summary>
public sealed class VolumeTests
{
    private const string Oil = "<Fluid><Name>Oil</Name><Content><Mode>Volume</Mode><Viscosity>1</Viscosity></Content></Fluid>";
    private const string Mud = "<Fluid><Name>Mud</Name><Content><Mode>Volume</Mode><Viscosity>3</Viscosity><Density>1800</Density></Content></Fluid>";
    private const string Fluids = FluidHarness.Water + Oil + Mud;

    /// <summary>Everything that was poured is in a cell, or in the balance.</summary>
    private static void AssertKept(long poured, FluidWorld world, string fluids = "oil")
    {
        FluidBalance balance = world.Simulation.Balance;
        Assert.Equal(poured, VolumeOf(world, fluids) + balance.Residue + balance.Lost + balance.ToReservoirs - balance.FromReservoirs);
    }

    private static long VolumeOf(FluidWorld world, params string[] fluids)
    {
        int[] indices = [.. fluids.Select(f => world.Harness.Fluid(f).Index)];
        return world.Dump().Values.Where(c => !c.IsReservoir && indices.Contains(c.FluidIndex)).Sum(c => (long)c.Amount);
    }

    private static long Pour(FluidWorld world, string fluid, int x, int y, int z, int amount = 255) =>
        world.Harness.Layer.Fill(world.Terrain, world.At(x, y, z), world.Harness.Fluid(fluid), amount);

    private static (int X, int Y, int Z)[] Box(int fromX, int toX, int fromY, int toY, int fromZ, int toZ) =>
        [.. from y in Enumerable.Range(fromY, toY - fromY + 1) from z in Enumerable.Range(fromZ, toZ - fromZ + 1) from x in Enumerable.Range(fromX, toX - fromX + 1) select (x, y, z)];

    [Fact]
    public void AVolumeFallsAsOneThenSpreadsAndSleeps()
    {
        using var world = new FluidWorld(Fluids);
        long poured = 0;
        for (int y = 6; y < 10; y++) poured += Pour(world, "oil", 0, y, 0);
        world.Harness.Tick(2);

        // The column goes down whole: nothing leaves it on the way.
        Assert.Equal(4, world.Dump().Count);
        Assert.All(world.Dump(), c => Assert.Equal((0, 0, 255), (c.Key.X, c.Key.Z, c.Value.Amount)));

        int ticks = world.Settle(2000);
        Assert.InRange(ticks, 5, 400);
        AssertKept(poured, world);
        Assert.Equal(default, world.Simulation.Balance);
        var cells = world.Dump();
        Assert.All(cells.Keys, c => Assert.Equal(0, c.Y));

        // No endless film: each cell keeps a visible amount, and the puddle is as wide on each side.
        Assert.InRange(cells.Count, 40, 1020 / VolumeRule.Thin);
        Assert.All(cells.Values, c => Assert.True(c.Amount >= VolumeRule.Thin));
        Assert.InRange(cells.Keys.Max(c => c.X) + cells.Keys.Min(c => c.X), -2, 2);
        Assert.InRange(cells.Keys.Max(c => c.Z) + cells.Keys.Min(c => c.Z), -2, 2);
        Assert.Equal(0, world.Simulation.Tracked);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-1, 30)]
    [InlineData(1_000_000_000, -1_000_000_000)]
    public void AVolumeFallsThroughTheFacesOfChunksWithoutLeaving(int x, int z)
    {
        using var world = new FluidWorld(Fluids, origin: new BlockCoordinate(x & ~31, 0, z & ~31));
        (x, z) = (x & 31, z & 31);
        long poured = 0;
        for (int i = 0; i < 6; i++) poured += Pour(world, "oil", x, 40 + i, z);
        for (int tick = 0; tick < 30; tick++)
        {
            world.Harness.Tick();
            Assert.Equal(6, world.Dump().Count);
        }

        world.Settle(4000);
        AssertKept(poured, world);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void NothingIsMadeNorLostInTenThousandTicksOfBlocksPlacedAndRemoved(int seed)
    {
        var random = new Random(seed);
        using var world = new FluidWorld(Fluids);
        world.Simulation.Budget = seed == 3 ? 200 : 1_000_000;
        string?[] names = ["stone", "slab", "stairs", null, null, null];
        long oil = 0;
        long mud = 0;
        for (int tick = 0; tick < 10_000; tick++)
        {
            if (tick % 40 == 0)
            {
                foreach (var group in Enumerable.Range(0, 20).Select(_ => (Name: names[random.Next(names.Length)], At: Place(-4, 6))).DistinctBy(c => c.At).GroupBy(c => c.Name))
                {
                    world.Set(group.Key, [.. group.Select(c => c.At)]);
                }

                var at = Place(0, 12);
                if (tick % 80 == 0) oil += Pour(world, "oil", at.X, at.Y, at.Z, random.Next(1, 256));
                else mud += Pour(world, "mud", at.X, at.Y, at.Z, random.Next(1, 256));
                if (tick % 400 == 0)
                {
                    at = Place(-3, 1);
                    int taken = world.Harness.Layer.Drain(world.Terrain, world.At(at.X, at.Y, at.Z), 255, out Fluid? fluid);
                    if (fluid == world.Harness.Fluid("oil")) oil -= taken;
                    else mud -= taken;
                }
            }

            world.Harness.Tick();
            if (tick % 500 == 0) AssertKeptBoth();
        }

        world.Settle();
        AssertKeptBoth();
        Assert.True(VolumeOf(world, "oil") > 1000 && VolumeOf(world, "mud") > 1000);

        void AssertKeptBoth()
        {
            FluidBalance balance = world.Simulation.Balance;
            Assert.Equal(oil + mud, VolumeOf(world, "oil", "mud") + balance.Residue + balance.Lost);
        }

        (int X, int Y, int Z) Place(int low, int high) => (random.Next(-10, 11), random.Next(low, high), random.Next(-10, 11));
    }

    [Fact]
    public void AVatEmptiesThroughAHole()
    {
        using var world = new FluidWorld(Fluids);

        // A floor at 10 with walls, over a drop to the ground.
        world.Set("stone", [.. Box(-5, 5, 10, 14, -5, 5).Except(Box(-4, 4, 11, 14, -4, 4))]);
        long poured = 0;
        foreach (var cell in Box(-4, 4, 11, 13, -4, 4)) poured += Pour(world, "oil", cell.X, cell.Y, cell.Z);
        world.Settle();
        Assert.Equal(poured, world.Dump().Where(c => c.Key.Y >= 11).Sum(c => c.Value.Amount));

        world.Set(null, (0, 10, 0));
        world.Settle();

        AssertKept(poured, world);
        var left = world.Dump().Where(c => c.Key.Y >= 10).ToArray();
        Assert.All(left, c => Assert.InRange(c.Value.Amount, 1, 3 * VolumeRule.Thin));
        Assert.True(left.Sum(c => c.Value.Amount) < poured / 25, $"{left.Sum(c => c.Value.Amount)} of {poured} left.");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("slab")]
    [InlineData("stairs")]
    public void TwoBasinsLevelThroughAPassageAtTheFloor(string? passage)
    {
        using var world = new FluidWorld(Fluids);
        world.Set("stone", Box(-9, 9, 0, 6, -4, 4));
        world.Set(null, [.. Box(-8, -2, 0, 6, -3, 3), .. Box(2, 8, 0, 6, -3, 3)]);
        long poured = 0;
        foreach (var cell in Box(-8, -2, 0, 0, -3, 3)) poured += Pour(world, "oil", cell.X, cell.Y, cell.Z, 240);
        world.Settle();
        world.Set(passage, Box(-1, 1, 0, 0, 0, 0));
        world.Settle();

        AssertKept(poured, world);
        long west = world.Dump().Where(c => c.Key.X < -1).Sum(c => c.Value.Amount);
        long east = world.Dump().Where(c => c.Key.X > 1).Sum(c => c.Value.Amount);
        Assert.InRange(Math.Abs(west - east), 0, poured / 8);
    }

    [Fact]
    public void ACaveOfTenThousandCellsSettlesThenSleeps()
    {
        using var world = new FluidWorld(Fluids, radius: 2);
        world.Set(null, Box(-50, 49, -4, -4, -50, 49));
        world.Set(null, Box(0, 0, -3, 5, 0, 0));
        world.Set(null, Box(-8, 8, -16, -5, -8, 8));
        long poured = 0;
        int ticks = 0;
        for (; ticks < 60_000; ticks++)
        {
            if (ticks < 4000) poured += Pour(world, "oil", 0, 5, 0);
            world.Harness.Tick();
            if (ticks > 4000 && world.Simulation.Activity.Chunks == 0) break;
        }

        AssertKept(poured, world);
        Assert.Equal(default, world.Simulation.Activity);
        world.Harness.Tick(5);
        Assert.Equal(0, world.Simulation.Backlog.LastTickOperations);
    }

    [Fact]
    public void AReservoirGivesWithoutEmptyingNorWakingItsMass()
    {
        using var world = new FluidWorld(Fluids);
        (int X, int Y, int Z)[] sea = Box(-14, -3, -6, -1, -8, 8);
        world.Set(null, sea);
        var full = new FluidCell(world.Harness.Fluid("oil"), 255, isReservoir: true);
        foreach (var (x, y, z) in sea) world.Harness.Layer.Set(world.Terrain, world.At(x, y, z), full);
        world.Settle();
        Assert.Equal(default, world.Simulation.Balance);

        // A pit beside it, then the wall between them goes.
        world.Set(null, Box(-1, 6, -6, -1, -2, 2));
        world.Set(null, (-2, -5, 0));
        long most = 0;
        for (int tick = 0; tick < 3000 && world.Simulation.Activity.Chunks > 0; tick++)
        {
            world.Harness.Tick();
            most = Math.Max(most, world.Simulation.Backlog.LastTickOperations);
        }

        Assert.Equal(default, world.Simulation.Activity);
        Assert.All(sea, c => Assert.Equal(full, world.Get(c.X, c.Y, c.Z)));
        AssertKept(0, world);

        // Without pressure, the fluid rises to the top of the passage and no higher.
        Assert.True(VolumeOf(world, "oil") > 8 * 5 * 255);
        Assert.InRange(most, 1, 1200);

        // Drained, it does not change, and nothing wakes.
        Assert.Equal(255, world.Harness.Layer.Drain(world.Terrain, world.At(-10, -1, 0), 255, out _));
        world.Harness.Tick(2);
        Assert.Equal(default, world.Simulation.Activity);
    }

    [Fact]
    public void AReservoirTakesWhatFallsIntoItAndEndsWithItsMark()
    {
        using var world = new FluidWorld(Fluids);
        (int X, int Y, int Z)[] sea = Box(-3, 3, -1, -1, -3, 3);
        world.Set(null, sea);
        var cell = new FluidCell(world.Harness.Fluid("oil"), 200, isReservoir: true);
        foreach (var (x, y, z) in sea) world.Harness.Layer.Set(world.Terrain, world.At(x, y, z), cell);
        long poured = Pour(world, "oil", 0, 5, 0) + Pour(world, "oil", 0, 6, 0);
        world.Settle();

        Assert.Equal((510, 510L), ((int)poured, world.Simulation.Balance.ToReservoirs));
        Assert.All(sea, c => Assert.Equal(cell, world.Get(c.X, c.Y, c.Z)));

        // Without the mark, the same cells are a volume like any other.
        world.Harness.Layer.Set(world.Terrain, [.. sea.Select(c => new FluidWrite(world.At(c.X, c.Y, c.Z), cell.WithReservoir(false)))]);
        world.Set(null, (0, -2, 0));
        world.Settle();
        Assert.Equal(sea.Length * 200, VolumeOf(world, "oil") + world.Simulation.Balance.Residue);
        Assert.Equal(255, world.Get(0, -2, 0).Amount);
    }

    [Fact]
    public void ABlockPushesTheVolumeOutToTheSurface()
    {
        using var world = new FluidWorld(Fluids);
        (int X, int Y, int Z)[] basin = Box(-2, 2, -6, -1, -2, 2);
        world.Set(null, basin);
        long poured = 0;
        foreach (var (x, y, z) in basin.Where(c => c.Y < -1)) poured += Pour(world, "oil", x, y, z);
        world.Settle();

        world.Set("stone", (0, -5, 0));
        world.Settle();

        AssertKept(poured, world);
        Assert.Equal(default, world.Simulation.Balance);
        Assert.Equal(255, world.Dump().Where(c => c.Key.Y == -1).Sum(c => c.Value.Amount));
    }

    [Theory]
    [InlineData(1_000_000)]
    [InlineData(50)]
    public void ALargeBlockOfBlocksPushesAllOfItsVolumeOut(int budget)
    {
        using var world = new FluidWorld(Fluids);
        (int X, int Y, int Z)[] basin = Box(-6, 6, -9, -1, -6, 6);
        world.Set(null, basin);
        long poured = 0;
        foreach (var (x, y, z) in basin.Where(c => c.Y < -2)) poured += Pour(world, "oil", x, y, z);
        world.Settle();

        // 125 cells, those of the middle far from any fluid.
        world.Simulation.Budget = budget;
        world.Set("stone", Box(-2, 2, -9, -5, -2, 2));
        Assert.InRange(world.Simulation.Backlog.LastTickOperations, 1, budget + DisplacedVolumes.MaximumCells);
        world.Settle();

        AssertKept(poured, world);
        Assert.Equal(default, world.Simulation.Balance);
    }

    [Fact]
    public void AReservoirTakesTheVolumeThatABlockPushesOut()
    {
        using var world = new FluidWorld(Fluids);
        world.Set(null, (0, -5, 0), (1, -5, 0));
        Pour(world, "oil", 0, -5, 0);
        world.Harness.Layer.Set(world.Terrain, world.At(1, -5, 0), new FluidCell(world.Harness.Fluid("oil"), 255, isReservoir: true));
        world.Settle();

        world.Set("stone", (0, -5, 0));
        world.Settle();
        Assert.Equal(new FluidBalance(0, 0, 0, 255), world.Simulation.Balance);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AVolumePushedAgainstAMissingChunkWaitsForIt(bool loads)
    {
        using var world = new FluidWorld(Fluids, holds: false);
        IDisposable west = world.Hold(TicketLevel.Active, new ChunkCoordinate(-1, -1, 0));
        world.Set(null, (-1, -5, 5));
        Pour(world, "oil", -1, -5, 5);
        world.Settle();
        world.Set("stone", (-1, -5, 5));
        world.Settle();
        Assert.Equal((0, 1L), (VolumeOf(world, "oil"), world.Simulation.Activity.WaitingCells));
        Assert.Equal(default, world.Simulation.Balance);

        // Loaded, the chunk is stone: there was no room after all. When the chunk of the block leaves instead, the volume goes with it.
        if (loads) world.Hold(1);
        else west.Dispose();
        world.Until(() => world.Simulation.Balance.Lost > 0);
        Assert.Equal(new FluidBalance(0, 255, 0, 0), world.Simulation.Balance);
        Assert.Equal(0, world.Simulation.Activity.WaitingCells);
    }

    [Fact]
    public void ALargeBlockOfBlocksThatWaitsForAChunkPushesAllOfItsVolumeIntoIt()
    {
        using var world = new FluidWorld(Fluids, holds: false);
        world.Hold(TicketLevel.Active, [.. FluidWorld.Around(1).Where(c => c.X < 0)]);
        (int X, int Y, int Z)[] pocket = Box(-3, -1, 1, 3, 1, 3);
        world.Set("stone", [.. Box(-4, -1, 0, 4, 0, 4).Except(pocket)]);
        long poured = 0;
        foreach (var (x, y, z) in pocket) poured += Pour(world, "oil", x, y, z);
        world.Set("stone", pocket);
        world.Settle();
        Assert.Equal((0, 27L), (VolumeOf(world, "oil"), world.Simulation.Activity.WaitingCells));

        world.Hold(1);
        world.Settle();
        AssertKept(poured, world);
        Assert.Equal(0, world.Simulation.Balance.Lost);
    }

    [Fact]
    public void AFilmBesideAPoolThatGoesDownFallsIntoIt()
    {
        using var world = new FluidWorld(Fluids);
        world.Set(null, Box(0, 0, -3, -1, 0, 0));
        for (int y = -3; y < 0; y++) Pour(world, "oil", 0, y, 0);
        Pour(world, "oil", 1, 0, 0, 12);
        world.Settle();
        Assert.Equal(12, world.Dump().Where(c => c.Key.Y == 0).Sum(c => c.Value.Amount));

        world.Set(null, Box(0, 0, -5, -4, 0, 0));
        world.Settle();
        Assert.DoesNotContain(world.Dump().Keys, c => c.Y == 0);
        AssertKept(777, world);
    }

    [Fact]
    public void AVolumeWithoutRoomIsLostAndTold()
    {
        using var world = new FluidWorld(Fluids);
        world.Set(null, (0, -5, 0), (1, -5, 0));
        long poured = Pour(world, "oil", 0, -5, 0) + Pour(world, "oil", 1, -5, 0, 200);
        world.Settle();
        var told = new List<DisplacedFluid>();
        using IDisposable follow = world.Harness.Layer.Subscribe(world.Harness.Context, (in FluidChanges changes) => told.AddRange(changes.Displaced));

        world.Set("stone", (0, -5, 0));
        world.Settle();

        Assert.Equal(new FluidBalance(0, poured - 255, 0, 0), world.Simulation.Balance);
        Assert.Equal(poured - 255, Assert.Single(told).Amount);
        AssertKept(poured, world);
    }

    [Fact]
    public void ResidueGathersOrGoesAwayAndIsCounted()
    {
        using var world = new FluidWorld(Fluids);
        Pour(world, "oil", 0, 0, 0, 5);
        Pour(world, "oil", 1, 0, 0, 6);
        Pour(world, "oil", 10, 0, 0, 7);
        Pour(world, "oil", -10, 0, 0, 8);
        world.Settle();

        Assert.Equal([8, 11], world.Dump().Values.Select(c => c.Amount));
        Assert.Equal(new FluidBalance(7, 0, 0, 0), world.Simulation.Balance);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(20)]
    [InlineData(60)]
    public void AVolumeWaitsForTheChunksAndGoesOnWhenTheyComeBack(int ticks)
    {
        using var world = new FluidWorld(Fluids, holds: false);
        world.Hold(TicketLevel.Active, [.. FluidWorld.Around(1).Where(c => c.X < 0)]);
        IDisposable east = world.Hold(TicketLevel.Active, [.. FluidWorld.Around(1).Where(c => c.X >= 0)]);
        long poured = 0;
        foreach (var (x, y, z) in Box(-4, 3, 2, 5, -2, 2)) poured += Pour(world, "oil", x, y, z);
        world.Harness.Tick(ticks);
        east.Dispose();
        world.Until(() => !world.Terrain.Storage.TryGetChunk(default, out _));
        world.Settle();
        Assert.All(world.Dump().Keys, c => Assert.True(c.X < 0));
        Assert.True(world.Simulation.Activity.WaitingCells > 0);

        world.Hold(1);
        world.Settle();
        AssertKept(poured, world);
        Assert.Equal(0, world.Simulation.Activity.WaitingCells);
        long west = world.Dump().Where(c => c.Key.X < 0).Sum(c => c.Value.Amount);
        Assert.InRange(west, poured / 3, poured * 2 / 3);
    }

    [Fact]
    public void AVolumeAboveAChunkThatIsNotThereDoesNotMove()
    {
        using var world = new FluidWorld(Fluids, holds: false);
        world.Hold(TicketLevel.Active, new ChunkCoordinate(0, 1, 0));
        Pour(world, "oil", 5, 32, 5);
        world.Settle();
        Assert.Equal(255, Assert.Single(world.Dump()).Value.Amount);
        Assert.Equal(1, world.Simulation.Activity.WaitingCells);

        world.Hold(1);
        world.Settle();
        Assert.All(world.Dump().Keys, c => Assert.Equal(0, c.Y));
        AssertKept(255, world);
    }

    [Fact]
    public void AMassAtRestLoadsAsleep()
    {
        using var world = new FluidWorld(Fluids, holds: false);
        IDisposable all = world.Hold(TicketLevel.Active, FluidWorld.Around(1));
        (int X, int Y, int Z)[] lake = Box(-10, 20, -5, -1, -10, 20);
        world.Set(null, lake);
        foreach (var (x, y, z) in lake) Pour(world, "oil", x, y, z, y == -1 ? 120 : 255);
        world.Settle();
        var before = world.Dump();
        all.Dispose();
        world.Until(() => world.Loading.LoadedChunks == 0);

        world.Hold(TicketLevel.Loaded, FluidWorld.Around(1));
        world.Harness.Tick(2);
        Assert.Equal(default, world.Simulation.Activity);
        Assert.Equal(before, world.Dump());
    }

    [Fact]
    public void EachTickIsTheSameWithOneWorkerAndWithTwelve()
    {
        using var one = new FluidWorld(Fluids, workers: 1);
        using var twelve = new FluidWorld(Fluids, workers: 12);
        foreach (FluidWorld world in new[] { one, twelve })
        {
            world.Simulation.Budget = 700;
            world.Harness.Context.Resolve<IGameTime>().SetClock(DimensionId.Default, 1000);
            for (int i = 0; i < 90; i++) Pour(world, i % 3 == 0 ? "mud" : "oil", (i * 7 % 50) - 25, i % 20, (i * 11 % 50) - 25);
            world.Pour("water", 3, 9, 3);
        }

        for (int step = 0; step < 60; step++)
        {
            one.Harness.Tick(3);
            twelve.Harness.Tick(3);
            Assert.Equal(one.Dump(), twelve.Dump());
            Assert.Equal(one.Simulation.Balance, twelve.Simulation.Balance);
        }
    }

    [Fact]
    public void TheTwoModesShareAChunkWithoutMixing()
    {
        using var world = new FluidWorld(Fluids);
        long poured = 0;
        for (int i = 0; i < 12; i++) poured += Pour(world, "oil", 2, 3 + i, 0);
        world.Pour("water", -3, 0, 0);
        world.Settle();
        AssertKept(poured, world);
        int water = world.Harness.Fluid("water").Index;
        Assert.Contains(world.Dump().Values, c => c.FluidIndex == water && !c.IsSource);

        // The oil leaves: the water ends as if there had never been any.
        foreach (var cell in world.Dump().Where(c => c.Value.FluidIndex != water)) world.Empty(cell.Key.X, cell.Key.Y, cell.Key.Z);
        world.Settle();
        using var alone = new FluidWorld(Fluids);
        alone.Pour("water", -3, 0, 0);
        alone.Settle();
        Assert.Equal(alone.Dump(), world.Dump());
    }

    [Fact]
    public void AVolumeThatFallsAwayLeavesItsPlaceToALevel()
    {
        using var world = new FluidWorld(Fluids);

        // Oil at the end of a corridor full of water, then a hole opens under it.
        world.Set("stone", [.. Box(-6, 2, 5, 7, -1, 1)]);
        world.Set(null, Box(-3, 1, 6, 6, 0, 0));
        world.Pour("water", -3, 6, 0);
        world.Settle();
        Assert.True(world.Harness.Layer.Set(world.Terrain, world.At(1, 6, 0), new FluidCell(world.Harness.Fluid("oil"), 255)));
        world.Settle();
        Assert.Equal(255, world.Get(1, 6, 0).Amount);
        world.Set(null, (1, 5, 0));
        world.Settle();

        int water = world.Harness.Fluid("water").Index;
        Assert.Equal(water, world.Get(1, 6, 0).FluidIndex);
        Assert.Equal(water, world.Get(1, 4, 0).FluidIndex);
        Assert.Equal(255, VolumeOf(world, "oil") + world.Simulation.Balance.Residue);
    }

    [Fact]
    public void AVolumeAllocatesNothingOnceWarm()
    {
        using var world = new FluidWorld(Fluids, developmentMode: false);
        foreach ((int x, int z) in new[] { (-20, -20), (-20, 20), (20, -20), (20, 20) }) Assert.True(world.Harness.Layer.Set(world.Terrain, world.At(x, 40, z), new FluidCell(world.Harness.Fluid("oil"), 255, isReservoir: false)));
        world.Settle();
        Fluid oil = world.Harness.Fluid("oil");
        IFluidLayer layer = world.Harness.Layer;
        BlockCoordinate[] spring = [.. Enumerable.Range(6, 8).Select(y => world.At(0, y, 0))];
        BlockCoordinate[] ground = [.. Box(-12, 12, 0, 0, -12, 12).Select(c => world.At(c.X, c.Y, c.Z))];
        for (int i = 0; i < 3; i++) Cycle();

        // The runtime may allocate now and then on this thread: a round without allocation must come.
        long allocated = -1;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            Cycle();
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);

        void Cycle()
        {
            layer.Fill(world.Terrain, spring, oil, 8 * 255);
            world.Harness.Tick(80);
            layer.Drain(world.Terrain, ground, oil, long.MaxValue);
            world.Harness.Tick(80);
        }
    }

    [Fact]
    public void ChunksOfAColorShareNoNeighbor()
    {
        (int X, int Z)[] cross = [(0, 0), (1, 0), (-1, 0), (0, 1), (0, -1)];
        foreach ((int x, int z) in new[] { (0, 0), (-7, 3), (int.MaxValue / 32, int.MinValue / 32) })
        {
            Assert.Equal([0, 1, 2, 3, 4], cross.Select(c => VolumeRule.ColorOf(new ChunkCoordinate(x + c.X, 0, z + c.Z))).Order());
        }
    }

    [Fact]
    public void TwoCellsOfAirKeepTheirFluidFromTheThresholdOn()
    {
        Assert.True(VolumeRule.Compare(8, 255, 8, 255) > 0);
        Assert.True(VolumeRule.Compare(7, 255, 8, 255) < 0);
        Assert.True(VolumeRule.Compare(7, 255, 7, 255) < 0);
        Assert.True(VolumeRule.IsThin(7, 255));
        Assert.False(VolumeRule.IsThin(8, 255));
        Assert.True(VolumeRule.IsThin(2, 64));
        Assert.False(VolumeRule.IsThin(3, 64));
    }
}
