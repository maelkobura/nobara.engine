// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.Fluid.Tests;

/// <summary>Where and when the reactions happen, and what they leave.</summary>
public sealed class ReactionTests
{
    private const string Oil = "<Fluid><Name>Oil</Name><Content><Mode>Volume</Mode><Viscosity>2</Viscosity></Content></Fluid>";
    private const string Acid = "<Fluid><Name>Acid</Name><Content><Mode>Volume</Mode><Viscosity>3</Viscosity><Density>1500</Density></Content></Fluid>";
    private const string Results = """
        <Block><Name>Red</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block>
        <Block><Name>Blue</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block>
        <Block><Name>Ice</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block>
        """;

    private const string Fluids = FluidHarness.Water + FluidWorld.Lava + Oil + Acid + Results;

    private static readonly string Volcano = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", "volcano.nof"));

    private static string Reaction(string name, string fluid, string with, string rest) =>
        $"<FluidReaction><Name>{name}</Name><Content><Fluid>fluid:example.game.{fluid}</Fluid>{(with.StartsWith('<') ? with : $"<WithFluid>fluid:example.game.{with}</WithFluid>")}{rest}</Content></FluidReaction>";

    private static string Becomes(string block) => $"<Result block=\"block:example.game.{block}\"/>";

    private static string WithBecomes(string block) => $"<WithResult block=\"block:example.game.{block}\"/>";

    private static string? Block(FluidWorld world, int x, int y, int z) =>
        world.Terrain.GetBlock(world.At(x, y, z)) is > 0 and var state ? world.Harness.Context.Resolve<IBlockRegistry>().TypeOf(state).ObjectId.Split('.')[^1] : null;

    private static void Volume(FluidWorld world, string fluid, int x, int y, int z, int amount = 255) =>
        Assert.Equal(amount, world.Harness.Layer.Fill(world.Terrain, world.At(x, y, z), world.Harness.Fluid(fluid), amount));

    private static void Put(FluidWorld world, string fluid, int x, int y, int z)
    {
        if (world.Harness.Fluid(fluid).Mode == FluidMode.Volume) Volume(world, fluid, x, y, z);
        else world.Pour(fluid, x, y, z);
    }

    // A trough of one cell in height along X, closed at both ends.
    private static void Trough(FluidWorld world, int fromX, int toX, int y = 0) =>
        world.Set("stone", [.. from x in Enumerable.Range(fromX, toX - fromX + 1) from z in new[] { -1, 1 } select (x, y, z), (fromX - 1, y, 0), (toX + 1, y, 0)]);

    [Fact]
    public void LavaThatFlowsAndASourceOfLavaCoolIntoTwoBlocks()
    {
        // The sample of the guide.
        using var world = new FluidWorld(addon: Volcano);
        Trough(world, 0, 7);
        world.Pour("lava", 0, 0, 0);
        world.Settle();
        world.Pour("water", 7, 0, 0);
        world.Settle();
        Assert.Equal("basalt", Block(world, 3, 0, 0));
        Assert.True(world.Get(3, 0, 0).IsEmpty);
        Assert.True(world.Get(0, 0, 0).IsSource);

        world.Pour("lava", 6, 0, 0);
        world.Settle();
        Assert.Equal("obsidian", Block(world, 6, 0, 0));

        // Lava above water: the water cools it, by the reaction of the higher priority.
        world.Pour("lava", 7, 1, 0);
        world.Settle();
        Assert.Equal("basalt", Block(world, 7, 0, 0));
        Assert.True(world.Get(7, 1, 0).IsSource);
    }

    [Theory]
    [InlineData("lava", "water", false)]
    [InlineData("lava", "water", true)]
    [InlineData("oil", "water", false)]
    [InlineData("oil", "water", true)]
    [InlineData("water", "oil", false)]
    [InlineData("water", "oil", true)]
    [InlineData("oil", "acid", false)]
    [InlineData("oil", "acid", true)]
    public void EachFluidOfAContactGetsItsResultWhoeverComesFirst(string fluid, string with, bool isOtherFirst)
    {
        using var world = new FluidWorld(Fluids + Reaction("R", fluid, with, Becomes("red") + WithBecomes("blue")));
        Trough(world, 0, 1);
        (string Fluid, int X)[] order = isOtherFirst ? [(with, 1), (fluid, 0)] : [(fluid, 0), (with, 1)];

        // A wall between the two while the first one comes to rest.
        world.Set("stone", (order[1].X, 0, 0));
        Put(world, order[0].Fluid, order[0].X, 0, 0);
        world.Settle();
        world.Set(null, (order[1].X, 0, 0));
        Put(world, order[1].Fluid, order[1].X, 0, 0);
        world.Settle();

        Assert.Equal(("red", "blue"), (Block(world, 0, 0, 0), Block(world, 1, 0, 0)));
        Assert.Empty(world.Dump());
        long volumes = new[] { fluid, with }.Count(f => world.Harness.Fluid(f).Mode == FluidMode.Volume) * 255;
        Assert.Equal(new FluidBalance(0, 0, 0, 0, 0, volumes), world.Simulation.Balance);
    }

    [Theory]
    [InlineData("water", 1, 0, 0, null)]
    [InlineData("water", 0, 1, 0, null)]
    [InlineData("water", 0, -1, 0, "red")]
    [InlineData("oil", 1, 0, 0, null)]
    [InlineData("oil", 0, 1, 0, null)]
    [InlineData("oil", 0, -1, 0, "red")]
    public void AReactionFromAboveNeedsTheFluidAbove(string with, int x, int y, int z, string? expected)
    {
        using var world = new FluidWorld(Fluids + Reaction("R", "lava", with, "<Above>true</Above>" + Becomes("red")));

        // Two cells in a cage: no other contact is possible.
        (int X, int Y, int Z)[] cells = [(0, 5, 0), (x, 5 + y, z)];
        (int, int, int)[] steps = [(1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1)];
        world.Set("stone", [.. cells.SelectMany(c => steps.Select(s => (c.X + s.Item1, c.Y + s.Item2, c.Z + s.Item3))).Distinct().Where(c => !cells.Contains(c))]);
        world.Pour("lava", 0, 5, 0);
        Put(world, with, x, 5 + y, z);
        world.Settle();

        Assert.Equal(expected, Block(world, 0, 5, 0));
    }

    [Fact]
    public void AFluidThatArrivesUnderAnotherAtRestReacts()
    {
        // The flow wakes no cell above it: the cell that gets the water looks up. The tar moves too seldom to fall first.
        const string Tar = "<Fluid><Name>Tar</Name><Content><Mode>Volume</Mode><Viscosity>1200</Viscosity></Content></Fluid>";
        foreach (int y in new[] { 0, 31 })
        {
            using var world = new FluidWorld(Fluids + Tar + Reaction("R", "tar", "water", Becomes("red")));
            Trough(world, 0, 3, y);
            Trough(world, 3, 3, y + 1);
            world.Set("stone", (0, y - 1, 0), (1, y - 1, 0), (2, y - 1, 0), (3, y - 1, 0), (3, y, 0));
            world.Harness.Context.Resolve<IGameTime>().SetClock(DimensionId.Default, 2400);
            Volume(world, "tar", 3, y + 1, 0);
            world.Pour("water", 0, y, 0);
            world.Harness.Tick(60);
            world.Set(null, (3, y, 0));
            world.Harness.Tick(60);

            Assert.Equal("red", Block(world, 3, y + 1, 0));
        }
    }

    [Theory]
    [InlineData(32, 0, 0)]
    [InlineData(0, 32, 0)]
    [InlineData(0, 0, 32)]
    [InlineData(-32, 0, 0)]
    public void AReactionCrossesTheFacesOfTheChunks(int x, int y, int z)
    {
        // The two cells are on both sides of a face, and so is the block of the second reaction.
        using var world = new FluidWorld(Fluids + Reaction("R", "lava", "water", Becomes("red") + WithBecomes("blue")) + Reaction("Melt", "lava", "<WithBlock>block:example.game.ice</WithBlock>", "<WithResult empty=\"true\"/>"));
        (int dx, int dy, int dz) = (Math.Sign(x), Math.Sign(y), Math.Sign(z));
        (int X, int Y, int Z) far = x < 0 ? (-1, 0, 0) : (x, y, z);
        (int X, int Y, int Z) near = x < 0 ? (0, 0, 0) : (x - dx, y - dy, z - dz);
        Assert.NotEqual(VoxelCoordinates.ToChunk(world.At(far.X, far.Y, far.Z)), VoxelCoordinates.ToChunk(world.At(near.X, near.Y, near.Z)));

        world.Set("ice", far);
        world.Pour("lava", near.X, near.Y, near.Z);
        world.Until(() => Block(world, far.X, far.Y, far.Z) is null);
        world.Empty(near.X, near.Y, near.Z);
        world.Settle();

        world.Pour("lava", near.X, near.Y, near.Z);
        world.Pour("water", far.X, far.Y, far.Z);
        world.Until(() => Block(world, near.X, near.Y, near.Z) is not null);
        Assert.Equal(("red", "blue"), (Block(world, near.X, near.Y, near.Z), Block(world, far.X, far.Y, far.Z)));
    }

    [Fact]
    public void ACellOfSeveralContactsTakesTheFirstReactionWhateverTheOrder()
    {
        // Lava between water and oil: the priority decides, then the identifier.
        foreach ((int priority, string expected) in new[] { (0, "red"), (1, "blue") })
        {
            foreach (bool isWaterFirst in new[] { false, true })
            {
                using var world = new FluidWorld(Fluids + Reaction("A", "lava", "water", Becomes("red")) + Reaction("B", "lava", "oil", $"<Priority>{priority}</Priority>" + Becomes("blue")));
                Trough(world, 0, 2);
                (string, int)[] order = isWaterFirst ? [("water", 0), ("oil", 2), ("lava", 1)] : [("lava", 1), ("oil", 2), ("water", 0)];
                foreach ((string fluid, int x) in order) Put(world, fluid, x, 0, 0);
                world.Settle();
                Assert.Equal(expected, Block(world, 1, 0, 0));
            }
        }
    }

    [Fact]
    public void TheFirstIdentifierWinsAContactThatTwoReactionsClaim()
    {
        // Neither the order of the resources nor the side from which each one is written counts.
        string first = Reaction("A", "water", "lava", WithBecomes("red"));
        string second = Reaction("B", "lava", "water", Becomes("blue"));
        foreach (string reactions in new[] { first + second, second + first })
        {
            using var world = new FluidWorld(Fluids + reactions);
            Trough(world, 0, 1);
            world.Pour("lava", 0, 0, 0);
            world.Pour("water", 1, 0, 0);
            world.Settle();
            Assert.Equal("red", Block(world, 0, 0, 0));
        }
    }

    [Theory]
    [InlineData("lava")]
    [InlineData("oil")]
    public void ABlockReactsWithWhatTouchesItAndIceLeavesWater(string fluid)
    {
        string melts = Reaction("Melt", fluid, "<WithBlock>block:example.game.ice</WithBlock>", "<WithResult fluid=\"fluid:example.game.water\" source=\"true\"/>");
        using var world = new FluidWorld(Fluids + melts);
        Trough(world, 0, 1);
        Put(world, fluid, 0, 0, 0);
        world.Set("ice", (1, 0, 0));
        world.Settle();

        Assert.Null(Block(world, 1, 0, 0));
        Assert.True(world.Get(1, 0, 0).IsSource);
        Assert.True(world.Get(1, 0, 0).Holds(world.Harness.Fluid("water")));
        Assert.Equal(default, world.Simulation.Balance);

        // The block may also come first.
        world.Set("ice", (0, 0, 10));
        Put(world, fluid, 1, 0, 10);
        world.Until(() => world.Get(0, 0, 10).Holds(world.Harness.Fluid("water")));
    }

    [Fact]
    public void AReactionOfVolumesKeepsTheAmountAndCountsBothSides()
    {
        using var world = new FluidWorld(Fluids + Reaction("R", "oil", "acid", "<Result fluid=\"fluid:example.game.acid\"/><WithResult empty=\"true\"/>"));
        Trough(world, 0, 1);
        Volume(world, "oil", 0, 0, 0, 200);
        world.Set("stone", (1, 0, 0));
        world.Settle();
        world.Set(null, (1, 0, 0));
        Volume(world, "acid", 1, 0, 0, 90);
        world.Settle();

        Fluid acid = world.Harness.Fluid("acid");
        Assert.All(world.Dump().Values, c => Assert.True(c.Holds(acid)));
        FluidBalance balance = world.Simulation.Balance;
        Assert.True(balance.ToReactions > 0 && balance.FromReactions > 0);
        Assert.Equal(290, world.Dump().Values.Sum(c => c.Amount) + balance.Residue + balance.ToReactions - balance.FromReactions);
    }

    [Fact]
    public void AFluidDoesNotTurnIntoABlockWhereThereIsOne()
    {
        // The lava in the slab stays there: the block of a player is not replaced.
        using var world = new FluidWorld(Fluids + Reaction("R", "lava", "water", Becomes("red")));
        Trough(world, 0, 1);
        world.Set("slab", (0, 0, 0));
        world.Pour("lava", 0, 0, 0);
        world.Pour("water", 1, 0, 0);
        world.Settle();

        Assert.Equal("slab", Block(world, 0, 0, 0));
        Assert.True(world.Get(0, 0, 0).IsSource);
        Assert.Equal(default, world.Simulation.Activity);
    }

    [Fact]
    public void AClosedFaceSeparatesTwoFluids()
    {
        // The slab holds water, closed at its bottom, above the lava.
        using var world = new FluidWorld(Fluids + Reaction("R", "lava", "water", Becomes("red")));
        world.Set("stone", [.. from y in new[] { 0, 1 } from s in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) } select (s.Item1, y, s.Item2)]);
        world.Set("slab", (0, 1, 0));
        world.Pour("lava", 0, 0, 0);
        world.Pour("water", 0, 1, 0);
        world.Settle();
        Assert.Null(Block(world, 0, 0, 0));

        world.Set(null, (0, 1, 0));
        world.Settle();
        Assert.Equal("red", Block(world, 0, 0, 0));
    }

    [Fact]
    public void AChainTakesATickAtLeastPerLinkAndACycleStaysInTheBudget()
    {
        // Oil and acid turn into each other without end: one reaction per cell and per step, and the rest of the world goes on.
        string cycle = Reaction("R", "oil", "acid", "<Result fluid=\"fluid:example.game.acid\"/><WithResult fluid=\"fluid:example.game.oil\"/>");
        using var world = new FluidWorld(Fluids + cycle);
        Trough(world, 0, 1);
        int changes = 0;
        world.Harness.Layer.Subscribe(world.Harness.Context, (in FluidChanges told) =>
        {
            foreach (int _ in told) changes++;
        });
        Volume(world, "oil", 0, 0, 0);
        Volume(world, "acid", 1, 0, 0);
        world.Harness.Tick(300);

        Assert.InRange(changes, 20, 2 * 151);
        Assert.InRange(world.Simulation.Backlog.LastTickOperations, 0, 400);
        Assert.Equal(510, world.Dump().Values.Sum(c => c.Amount));
    }

    [Fact]
    public void ABatchTellsTheCauseAndAReactionRunsNoHook()
    {
        using var world = new FluidWorld(Fluids + Reaction("R", "lava", "water", Becomes("red") + WithBecomes("blue")));
        Trough(world, 0, 1);
        var batches = new List<(string Cause, bool IsTechnical, int Count)>();
        world.Harness.Batches.Subscribe(world.Harness.Context, n => batches.Add((n.Cause.Name, n.IsTechnical, n.Changes.Count)));
        world.Pour("lava", 0, 0, 0);
        world.Pour("water", 1, 0, 0);
        world.Settle();

        // Both cells in one batch.
        Assert.Equal([("fluid", true, 2)], batches);
    }

    [Fact]
    public void AChunkThatLoadsWithAContactReacts()
    {
        using var world = new FluidWorld(Fluids + Reaction("R", "lava", "water", Becomes("red")) + Reaction("Melt", "lava", "<WithBlock>block:example.game.ice</WithBlock>", "<WithResult empty=\"true\"/>"), holds: false);

        // Loaded and not active: the contacts are written, and nothing happens yet.
        IDisposable all = world.Hold(TicketLevel.Loaded, FluidWorld.Around(1));
        Trough(world, 0, 1);
        world.Set("ice", (0, 0, 20), (32, 0, 20));
        world.Pour("lava", 0, 0, 0);
        world.Pour("water", 1, 0, 0);
        world.Pour("lava", 1, 0, 20);
        world.Pour("lava", 31, 0, 20);
        world.Harness.Tick(3);
        Assert.Null(Block(world, 0, 0, 0));
        all.Dispose();
        world.Until(() => world.Loading.LoadedChunks == 0);

        world.Hold(1);
        world.Until(() => Block(world, 0, 0, 0) == "red" && Block(world, 0, 0, 20) is null && Block(world, 32, 0, 20) is null);
    }

    [Fact]
    public void AContactThatEndsBeforeTheNextTickDoesNothing()
    {
        using var world = new FluidWorld(Fluids + Reaction("R", "lava", "water", Becomes("red")));
        Trough(world, 0, 1);
        world.Pour("lava", 0, 0, 0);
        world.Pour("water", 1, 0, 0);
        world.Until(() => world.Simulation.PendingReactions > 0);
        world.Empty(0, 0, 0);
        world.Harness.Tick();

        Assert.Null(Block(world, 0, 0, 0));
        Assert.Equal(0, world.Simulation.PendingReactions);
    }

    [Fact]
    public void ABlockThatReactsDoesNotBreakAsWell()
    {
        using var world = new FluidWorld(Fluids + Reaction("R", "water", "<WithBlock>block:example.game.torch</WithBlock>", WithBecomes("red")));
        IBlockHooks hooks = world.Harness.Context.Resolve<IBlockHooks>();
        int broken = 0;
        hooks.SubscribeAll(world.Harness.Context, hooks.Breaking, new Handler(() => broken++));
        world.Set("torch", (1, 0, 0));
        world.Pour("water", 0, 0, 0);
        world.Settle();

        Assert.Equal(("red", 0), (Block(world, 1, 0, 0), broken));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void EachTickOfReactionsIsTheSameWithOneWorkerAndWithTwelve(int seed)
    {
        string reactions = Reaction("A", "lava", "water", Becomes("red")) + Reaction("B", "oil", "lava", "<Result empty=\"true\"/>" + WithBecomes("blue")) + Reaction("C", "acid", "<WithBlock>block:example.game.stone</WithBlock>", "<WithResult empty=\"true\"/><Above>true</Above>");
        using var one = new FluidWorld(Fluids + reactions, workers: 1);
        using var twelve = new FluidWorld(Fluids + reactions, workers: 12);
        foreach (FluidWorld world in new[] { one, twelve })
        {
            world.Harness.Context.Resolve<IGameTime>().SetClock(DimensionId.Default, 1000);
            world.Simulation.Budget = 600;
            var random = new Random(seed);
            string[] fluids = ["water", "lava", "oil", "acid"];
            for (int i = 0; i < 60; i++)
            {
                (int x, int y, int z) = (random.Next(-9, 10), random.Next(12), random.Next(-9, 10));
                if (world.Get(x, y, z).IsEmpty) Put(world, fluids[i % 4], x, y, z);
            }
        }

        for (int step = 0; step < 30; step++)
        {
            one.Harness.Tick(4);
            twelve.Harness.Tick(4);
            Assert.Equal(one.Dump(), twelve.Dump());
            Assert.Equal(one.Simulation.Balance, twelve.Simulation.Balance);
        }

        Assert.True(one.Simulation.Balance.ToReactions > 0);
    }

    private sealed class Handler(Action heard) : IBlockBatchHandler
    {
        public void Handle(BlockBatchView view) => heard();
    }
}
