// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Mathematics;
using Nobara.Voxel;
using Nobara.World;

namespace Nobara.Fluid.World.Tests;

/// <summary>The lakes and the pockets: closed, at rest, and the same whatever the order of the chunks.</summary>
public sealed class FluidPoolTests
{
    private const int Ground = 10;

    private static readonly GenerationSeed Draws = new(7);

    private static void Pools(BasinWorld world, StageList stages, params Func<BasinWorld, FluidPool>[] pools) =>
        stages.Add("example.game.pools", FluidPools.Options(BasinWorld.Heights), stage =>
        {
            FluidPools tool = world.Tools.CreatePools(stage.Dimension, [.. pools.Select(p => p(world))], BasinWorld.Heights);
            return new ActionStage((in StageChunk chunk) => tool.Run(chunk));
        });

    // Enough attempts for one to fall in the middle of each hollow.
    private static FluidPool Lake(BasinWorld world, string fluid = "water") => new(world.Fluid(fluid), Draws.Derive(fluid)) { IsOnSurface = true, Count = 400, Depth = 16 };

    /// <summary>A plain with a bowl around a column: round, and as deep as half its radius.</summary>
    private static Ground Bowl(BasinWorld world, int centerX, int centerZ, int radius, Func<int, int, int, bool>? hole = null)
    {
        uint stone = world.State("stone");
        return (x, y, z) =>
        {
            long square = (((long)x - centerX) * ((long)x - centerX)) + (((long)z - centerZ) * ((long)z - centerZ));
            int top = square >= radius * radius ? Ground : Ground - 1 - (int)((radius - Math.Sqrt(square)) / 2);
            return y <= top && hole?.Invoke(x, y, z) != true ? stone : 0;
        };
    }

    /// <summary>Hills with caves, whose hollows have any shape.</summary>
    private static Ground Hills(BasinWorld world)
    {
        uint stone = world.State("stone");
        var relief = new Noise(new NoiseSettings { Frequency = 0.05, Octaves = 2, Amplitude = 14 }, new GenerationSeed(3));
        var caves = new Noise(new NoiseSettings { Frequency = 0.06, Amplitude = 1 }, new GenerationSeed(4));
        return (x, y, z) => y <= 12 + relief.Evaluate(x, z) && caves.Evaluate(x, y, z) < 0.25 ? stone : 0;
    }

    private static void HillPools(BasinWorld world, StageList stages) => Pools(
        world,
        stages,
        w => Lake(w) with { Count = 12, Depth = 6 },
        w => new FluidPool(w.Fluid("lava"), Draws.Derive("lava")) { Count = 20, Depth = 3, MaxY = -10, IsReservoir = true },
        w => new FluidPool(w.Fluid("oil"), Draws.Derive("oil")) { Count = 20, Depth = 5, Radius = 9 });

    /// <summary>Checks that every cell of fluid is closed under it and on its sides, by a block or by the same fluid.</summary>
    private static void AssertClosed(BasinWorld world, Dictionary<BlockCoordinate, FluidCell> cells, ChunkCoordinate[] area)
    {
        HashSet<ChunkCoordinate> loaded = [.. area];
        foreach ((BlockCoordinate at, FluidCell cell) in cells)
        {
            foreach ((int x, int y, int z) in new[] { (1, 0, 0), (-1, 0, 0), (0, 0, 1), (0, 0, -1), (0, -1, 0) })
            {
                var near = new BlockCoordinate(at.X + x, at.Y + y, at.Z + z);
                if (!loaded.Contains(VoxelCoordinates.ToChunk(near)) || world.Block(near.X, near.Y, near.Z) != 0) continue;
                Assert.True(cells.TryGetValue(near, out FluidCell other) && other.FluidIndex == cell.FluidIndex && other.Amount == 255, $"{at} is open to {near}.");
            }
        }
    }

    [Theory]
    [InlineData("water")]
    [InlineData("oil")]
    public void ALakeOnFourChunksIsWholeAndSleeps(string fluid)
    {
        // The chunk borders cross in the middle of the bowl, on the three axes: its bottom is under 0.
        using var world = new BasinWorld(w => Bowl(w, 0, 0, 14, (x, y, z) => y >= -3 && x is >= -2 and <= 1 && z is >= -2 and <= 1), (w, stages) => Pools(w, stages, b => Lake(b, fluid)));
        ChunkCoordinate[] area = BasinWorld.Area(-1, 0, -1, 0);
        world.Hold(area);
        Dictionary<BlockCoordinate, FluidCell> cells = world.Dump(area);

        int level = cells.Keys.Max(c => c.Y);
        Assert.InRange(level, 7, Ground);
        Assert.Equal(-3, cells.Keys.Min(c => c.Y));
        Assert.Equal(4, cells.Keys.Select(c => (c.X >= 0, c.Z >= 0)).Distinct().Count());
        for (int y = -3; y <= level; y++)
        {
            for (int z = -20; z < 20; z++)
            {
                for (int x = -20; x < 20; x++) Assert.Equal(world.Block(x, y, z) == 0, cells.ContainsKey(new BlockCoordinate(x, y, z)));
            }
        }

        FluidFillTests.AssertSleeps(world);
        Assert.Equal(cells, world.Dump(area));
    }

    [Fact]
    public void TheSampleOfTheGuideSleeps()
    {
        // Hills without caves: the sample has a dry sea, which nothing may open.
        using var world = new BasinWorld(
            w =>
            {
                uint stone = w.State("stone");
                var relief = new Noise(new NoiseSettings { Frequency = 0.05, Octaves = 2, Amplitude = 14 }, new GenerationSeed(3));
                return (x, y, z) => y <= 8 + relief.Evaluate(x, z) || y is > -20 and < -16 && (x & 63) > 20 ? stone : 0;
            },
            (w, stages) => Samples.Marsh.AddFluids(stages, w.Context, BasinWorld.Heights));
        ChunkCoordinate[] area = BasinWorld.Area(-2, 1, -2, 1);
        world.Hold(area);
        Dictionary<BlockCoordinate, FluidCell> cells = world.Dump(area);
        Assert.Contains(cells, c => c.Key.Y <= 4);
        Assert.Contains(cells, c => c.Key.Y > 4);
        AssertClosed(world, cells, area);
        FluidFillTests.AssertSleeps(world);
    }

    [Fact]
    public void WhenTheWallOfALakeBreaksItsFluidRuns()
    {
        // A dry pit beside the lake, one block of wall away.
        using var world = new BasinWorld(w => Bowl(w, 0, 0, 8, (x, y, z) => y >= -20 && x is >= 9 and <= 10 && z == 0), (w, stages) => Pools(w, stages, b => Lake(b)));
        world.Hold(BasinWorld.Area(-1, 0, -1, 0));
        int level = Enumerable.Range(0, Ground + 1).Last(y => !world.Get(7, y, 0).IsEmpty);
        Assert.True(world.Get(9, level, 0).IsEmpty);
        FluidFillTests.AssertSleeps(world);

        world.Break(8, level, 0);
        world.Until(() => !world.Get(9, -20, 0).IsEmpty);
    }

    [Fact]
    public void AHollowThatIsNotClosedStaysDry()
    {
        // A well under the lake, down to a cave that is too deep, then too wide, for a pool.
        using var world = new BasinWorld(w => Bowl(w, 0, 0, 8, (x, y, z) => (y >= -30 && x == 0 && z == 0) || y == -30), (w, stages) => Pools(w, stages, b => Lake(b)));
        ChunkCoordinate[] area = BasinWorld.Area(-1, 0, -1, 0);
        world.Hold(area);
        Assert.Empty(world.Dump(area));
    }

    [Fact]
    public void ALakeThatMayLeakRunsIntoTheCaveUnderIt()
    {
        // The well of the test above. The chunks find the same lake in any order.
        ChunkCoordinate[] area = BasinWorld.Area(-1, 0, -1, 0);
        string? expected = null;
        foreach (bool isReversed in new[] { false, true })
        {
            using var world = new BasinWorld(w => Bowl(w, 0, 0, 8, (x, y, z) => (y >= -30 && x == 0 && z == 0) || y == -30), (w, stages) => Pools(w, stages, b => Lake(b) with { CanLeak = true }), isReversed ? 6 : 1);

            // Loaded and not active: nothing runs yet.
            ChunkCoordinate[] order = [.. area];
            if (isReversed) Array.Reverse(order);
            world.Hold(TicketLevel.Loaded, order);
            Dictionary<BlockCoordinate, FluidCell> cells = world.Dump(area);
            Assert.NotEmpty(cells);
            Assert.All(cells, c => Assert.True(c.Value.IsSource && c.Key.Y is >= 5 and <= Ground && Math.Abs(c.Key.X) < 8 && Math.Abs(c.Key.Z) < 8));
            Assert.Equal(expected ??= world.Fingerprint(area), world.Fingerprint(area));

            world.Hold(area);
            world.Until(() => !world.Get(0, -30, 0).IsEmpty);
        }
    }

    [Fact]
    public void APoolThatMayLeakIsTheSameInAClosedHollow()
    {
        ChunkCoordinate[] area = BasinWorld.Area(-1, 0, -1, 0);
        string[] worlds = [.. new[] { false, true }.Select(canLeak =>
        {
            using var world = new BasinWorld(w => Bowl(w, 0, 0, 10), (w, stages) => Pools(w, stages, b => Lake(b) with { CanLeak = canLeak }));
            world.Hold(area);
            Assert.NotEmpty(world.Dump(area));
            FluidFillTests.AssertSleeps(world);
            return world.Fingerprint(area);
        })];
        Assert.Equal(worlds[0], worlds[1]);
    }

    [Fact]
    public void ALakeStopsUnderTheLowestPointOfItsRim()
    {
        // A trench as high as 8 leaves the bowl.
        using var world = new BasinWorld(w => Bowl(w, 0, 0, 10, (x, y, z) => y >= 8 && z == 0 && x > 0), (w, stages) => Pools(w, stages, b => Lake(b)));
        ChunkCoordinate[] area = BasinWorld.Area(-1, 0, -1, 0);
        world.Hold(area);
        Dictionary<BlockCoordinate, FluidCell> cells = world.Dump(area);
        Assert.Equal(7, cells.Keys.Max(c => c.Y));
        AssertClosed(world, cells, area);
    }

    [Fact]
    public void NeitherTheOrderNorTheWorkersChangeThePools()
    {
        ChunkCoordinate[] area = BasinWorld.Area(-1, 1, -1, 1);
        string? expected = null;
        foreach ((int workers, int shuffle) in new[] { (1, 0), (6, 1), (6, 2) })
        {
            using var world = new BasinWorld(Hills, HillPools, workers);
            ChunkCoordinate[] order = [.. area];
            if (shuffle > 0) new Random(shuffle).Shuffle(order);
            foreach (ChunkCoordinate[] wave in order.Chunk(shuffle > 0 ? 5 : order.Length)) world.Hold(wave);
            string actual = world.Fingerprint(area);
            Assert.Equal(expected ?? actual, actual);
            if (expected is null)
            {
                Dictionary<BlockCoordinate, FluidCell> cells = world.Dump(area);
                foreach (string fluid in new[] { "water", "lava", "oil" }) Assert.Contains(cells.Values, c => c.FluidIndex == world.Fluid(fluid).Index);
                Assert.All(cells, c => Assert.Equal(c.Value.FluidIndex == world.Fluid("lava").Index, c.Value.IsReservoir));
                AssertClosed(world, cells, area);
                FluidFillTests.AssertSleeps(world);
            }

            expected = actual;
        }
    }

    [Fact]
    public void WherePoolsMeetTheHighestTakesAll()
    {
        // The lava asks for one layer only: the water covers it.
        using var world = new BasinWorld(w => Bowl(w, 0, 0, 10), (w, stages) => Pools(w, stages, b => Lake(b, "lava") with { Depth = 1 }, b => Lake(b)));
        ChunkCoordinate[] area = BasinWorld.Area(-1, 0, -1, 0);
        world.Hold(area);
        Assert.All(world.Dump(area).Values, c => Assert.Equal(world.Fluid("water").Index, c.FluidIndex));
        FluidFillTests.AssertSleeps(world);
    }

    [Fact]
    public void APoolLeavesTheFluidsOfTheStagesBeforeIt()
    {
        using var world = new BasinWorld(w => Bowl(w, 0, 0, 10), (w, stages) =>
        {
            stages.Add("example.game.sea", new StageOptions { Writes = [GenerationData.Blocks, FluidGeneration.Cells] }, stage =>
            {
                FluidFill fill = w.Tools.CreateFill(stage.Dimension, w.Fluid("lava"));
                return new ActionStage((in StageChunk chunk) => fill.FillUnder(chunk, 6));
            });
            Pools(w, stages, b => Lake(b));
        });
        ChunkCoordinate[] area = BasinWorld.Area(-1, 0, -1, 0);
        world.Hold(area);

        // Water that starts on the slope beside the lava touches it: no pool is closed there.
        Dictionary<BlockCoordinate, FluidCell> cells = world.Dump(area);
        Assert.All(cells.Values, c => Assert.Equal(world.Fluid("lava").Index, c.FluidIndex));
        Assert.Equal(6, cells.Keys.Max(c => c.Y));
    }

    [Fact]
    public void ThePoolsFollowTheirSettings()
    {
        using var world = new BasinWorld(Hills, (w, stages) => Pools(w, stages, b => new FluidPool(b.Fluid("water"), Draws) { Count = 200, Depth = 2, MinY = -40, MaxY = -5, Radius = 3 }));
        ChunkCoordinate[] area = BasinWorld.Area(-1, 1, -1, 1);
        world.Hold(area);
        Dictionary<BlockCoordinate, FluidCell> cells = world.Dump(area);
        Assert.NotEmpty(cells);
        Assert.All(cells.Keys, c => Assert.InRange(c.Y, -40, -4));
        AssertClosed(world, cells, area);
    }

    [Theory]
    [InlineData(1_000_000_000, -1_000_000_000)]
    [InlineData(int.MaxValue - 32, int.MinValue + 32)]
    public void PoolsAreClosedFarFromTheOrigin(int x, int z)
    {
        using var world = new BasinWorld(w => Bowl(w, x, z, 8), (w, stages) => Pools(w, stages, b => Lake(b)));
        ChunkCoordinate center = VoxelCoordinates.ToChunk(new BlockCoordinate(x, 0, z));
        ChunkCoordinate[] area = [.. BasinWorld.Area(center.X - 1, center.X + 1, center.Z - 1, center.Z + 1).Where(c => IsInWorld(c.X) && IsInWorld(c.Z))];
        world.Hold(area);
        Dictionary<BlockCoordinate, FluidCell> cells = world.Dump(area);
        Assert.NotEmpty(cells);
        AssertClosed(world, cells, area);
    }

    private static bool IsInWorld(int chunk) => chunk is >= int.MinValue / 32 and <= int.MaxValue / 32;

    [Fact]
    public void SettingsOutOfRangeAreRefused()
    {
        using var world = new BasinWorld(w => Bowl(w, 0, 0, 8), null);
        Assert.True(world.Context.Resolve<IWorldGeneration>().TryGet(Nobara.Game.DimensionId.Default, out DimensionGeneration? dimension));
        FluidPool good = Lake(world);
        _ = world.Tools.CreatePools(dimension, [good], BasinWorld.Heights);
        FluidPool[] bad = [good with { Count = 0 }, good with { Count = double.NaN }, good with { Count = 1025 }, good with { Radius = 0 }, good with { Radius = 16 }, good with { Depth = 0 }, good with { Depth = 17 }];
        Assert.All(bad, p => Assert.Throws<ArgumentException>(() => world.Tools.CreatePools(dimension, [p], BasinWorld.Heights)));
        Assert.Throws<ArgumentException>(() => world.Tools.CreatePools(dimension, [good]));
        Assert.Throws<ArgumentException>(() => world.Tools.CreatePools(dimension, [good], new GenerationData<int>("example.game.short", 4)));
    }
}
