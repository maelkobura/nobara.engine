// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.Fluid.Tests;

/// <summary>What the simulation costs, and that neither the budget, nor the workers, nor the chunks that come and go change where the fluids end.</summary>
public sealed class FlowExecutionTests
{
    private const string Water = "<Fluid><Name>Water</Name><Content><Mode>Levels</Mode><FormsSources>false</FormsSources></Content></Fluid>";

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 0)]
    [InlineData(3, 0)]
    [InlineData(4, 0)]
    [InlineData(5, 97)]
    [InlineData(6, 97)]
    public void EditsEndWhereTheSameBlocksPouredAtOnceDo(int seed, int budget)
    {
        // Rough ground, sources, then edits while everything runs: only the blocks and the sources of the end count.
        var random = new Random(seed);
        var blocks = new Dictionary<(int X, int Y, int Z), string?>();
        var sources = new Dictionary<(int X, int Y, int Z), string>();
        for (int i = 0; i < 700; i++) blocks[Place(random, -3, 6)] = Block(random);
        for (int i = 0; i < 6; i++) sources[Place(random, 2, 9)] = i % 3 == 0 ? "lava" : "water";

        using var edited = new FluidWorld(Water + FluidWorld.Lava);
        if (budget > 0) edited.Simulation.Budget = budget;
        Apply(edited, blocks, sources);
        for (int round = 0; round < 12; round++)
        {
            edited.Harness.Tick(random.Next(25));
            var changed = new Dictionary<(int X, int Y, int Z), string?>();
            for (int i = 0; i < 25; i++) changed[Place(random, -3, 6)] = Block(random);
            foreach (var cell in changed.Keys.Where(sources.ContainsKey).ToArray()) changed.Remove(cell);
            foreach (var pair in changed) blocks[pair.Key] = pair.Value;
            var gone = sources.Keys.ElementAt(random.Next(sources.Count));
            string fluid = sources[gone];
            sources.Remove(gone);
            edited.Empty(gone.X, gone.Y, gone.Z);
            var added = Place(random, 2, 9);
            sources[added] = fluid;
            Apply(edited, changed, new() { [added] = fluid }, blocks);
        }

        edited.Settle();
        using var direct = new FluidWorld(Water + FluidWorld.Lava);
        Apply(direct, blocks, sources);
        direct.Settle();

        Assert.True(direct.Dump().Count > 200);
        Assert.Equal(direct.Dump(), edited.Dump());
    }

    private static (int X, int Y, int Z) Place(Random random, int low, int high) => (random.Next(-12, 13), random.Next(low, high), random.Next(-12, 13));

    private static string? Block(Random random) => random.Next(5) switch { 0 => "slab", 1 => "stairs", 2 => "stone", _ => null };

    // A source stands in air: its cell loses its block first.
    private static void Apply(FluidWorld world, Dictionary<(int X, int Y, int Z), string?> blocks, Dictionary<(int X, int Y, int Z), string> sources, Dictionary<(int X, int Y, int Z), string?>? all = null)
    {
        foreach (var source in sources.Keys)
        {
            blocks[source] = null;
            if (all is not null) all[source] = null;
        }

        foreach (var group in blocks.GroupBy(b => b.Value)) world.Set(group.Key, [.. group.Select(b => b.Key)]);
        foreach (var pair in sources) world.Pour(pair.Value, pair.Key.X, pair.Key.Y, pair.Key.Z);
    }

    [Fact]
    public void AFlowAtRestCostsNothing()
    {
        using var world = new FluidWorld();
        world.Pour("water", 0, 12, 0);
        world.Settle();
        Assert.True(world.Dump().Count > 200);

        world.Harness.Tick(10);

        Assert.Equal(default, world.Simulation.Activity);
        Assert.Equal(0, world.Simulation.Tracked);
        Assert.Equal((0, 0L, 0UL, 0L, TimeSpan.Zero), Told(world.Simulation.Backlog));

        static (int, long, ulong, long, TimeSpan) Told(FluidBacklog backlog) => (backlog.Chunks, backlog.Cells, backlog.OldestTicks, backlog.LastTickOperations, backlog.LastTickDuration);
    }

    [Fact]
    public void ABudgetDelaysAFlowAndChangesNothingElse()
    {
        using var free = new FluidWorld();
        Pour(free);
        int fast = free.Settle();
        using var limited = new FluidWorld();
        limited.Simulation.Budget = 40;
        Pour(limited);
        bool wasLate = false;
        for (int tick = 0; tick < 200; tick++)
        {
            limited.Harness.Tick();
            FluidBacklog backlog = limited.Simulation.Backlog;
            Assert.InRange(backlog.LastTickOperations, 0, 40);
            Assert.Equal(40, backlog.Budget);
            wasLate |= backlog is { Chunks: > 0, Cells: > 0, OldestTicks: > 0 };
        }

        Assert.True(wasLate);
        Assert.True(200 + limited.Settle() > 2 * fast, "The budget did not delay the flow.");
        Assert.Equal(free.Dump(), limited.Dump());

        static void Pour(FluidWorld world)
        {
            foreach (int x in new[] { -20, -5, 0, 14, 21 }) world.Pour("water", x, 8, x / 2);
        }
    }

    [Fact]
    public void TheNearestChunksToAPlayerGoFirst()
    {
        using var world = new FluidWorld(radius: 3);
        using AreaTicket player = world.Loading.AddAreaTicket(world.Harness.Context, world.Terrain, WorldPosition.FromBlocks(80, 0, 80), new ChunkArea(0, 0), TicketLevel.Active);
        world.Pour("water", -80, 0, -80);
        world.Pour("water", 80, 0, 80);
        world.Simulation.Budget = 30;
        world.Harness.Tick(20);

        long near = world.Dump().Keys.Count(c => c.X > 0);
        long far = world.Dump().Keys.Count(c => c.X < 0);
        Assert.True(near > far, $"{near} cells near the player, {far} far from it.");
    }

    [Fact]
    public void EachTickIsTheSameWithOneWorkerAndWithTwelve()
    {
        using var one = new FluidWorld(workers: 1);
        using var twelve = new FluidWorld(workers: 12);
        foreach (FluidWorld world in new[] { one, twelve })
        {
            world.Simulation.Budget = 500;
            for (int i = 0; i < 40; i++) world.Pour(i % 3 == 0 ? "lava" : "water", (i * 7 % 50) - 25, i % 20, (i * 11 % 50) - 25);
        }

        // The chunks load in jobs: the clocks may differ, and so the ticks to the first step.
        Align(one, twelve);
        for (int step = 0; step < 40; step++)
        {
            one.Harness.Tick(5);
            twelve.Harness.Tick(5);
            Assert.Equal(one.Dump(), twelve.Dump());
        }

        one.Settle();
        twelve.Settle();
        Assert.Equal(one.Dump(), twelve.Dump());

        static void Align(FluidWorld a, FluidWorld b)
        {
            foreach (FluidWorld world in new[] { a, b })
            {
                var time = world.Harness.Context.Resolve<IGameTime>();
                time.SetClock(DimensionId.Default, 1000);
            }
        }
    }

    [Fact]
    public void AFrontWaitsForTheChunkItRunsInto()
    {
        using var whole = new FluidWorld();
        Pour(whole);
        whole.Settle();

        // Without the chunks to the east, what depends on them waits, at no cost.
        using var half = new FluidWorld(holds: false);
        half.Hold(TicketLevel.Active, [.. FluidWorld.Around(1).Where(c => c.X < 0)]);
        Pour(half);
        half.Settle();
        Assert.True(half.Simulation.Activity.WaitingCells > 0);
        half.Harness.Tick();
        Assert.Equal(0, half.Simulation.Backlog.LastTickOperations);

        half.Hold(1);
        half.Settle();
        Assert.Equal(whole.Dump(), half.Dump());
        Assert.Equal(0, half.Simulation.Activity.WaitingCells);

        static void Pour(FluidWorld world)
        {
            world.Pour("water", -3, 6, 2);
            world.Pour("lava", -2, 0, 14);
        }
    }

    [Theory]
    [InlineData(6)]
    [InlineData(23)]
    [InlineData(41)]
    public void AChunkThatLeavesDuringAFlowGoesOnWhenItComesBack(int ticks)
    {
        using var whole = new FluidWorld();
        Pour(whole);
        whole.Settle();

        using var world = new FluidWorld(holds: false);
        world.Hold(TicketLevel.Active, [.. FluidWorld.Around(1).Where(c => c.X < 0)]);
        IDisposable east = world.Hold(TicketLevel.Active, [.. FluidWorld.Around(1).Where(c => c.X >= 0)]);
        Pour(world);
        world.Harness.Tick(ticks);
        east.Dispose();
        world.Until(() => !world.Terrain.Storage.TryGetChunk(default, out _));
        world.Settle();
        Assert.All(world.Dump().Keys, cell => Assert.True(cell.X < 0));

        world.Hold(1);
        world.Settle();
        Assert.Equal(whole.Dump(), world.Dump());

        static void Pour(FluidWorld world)
        {
            world.Pour("water", -2, 5, 0);
            world.Pour("water", 4, 9, 3);
        }
    }

    [Fact]
    public void AMassOfSourcesLoadsAsleep()
    {
        using var world = new FluidWorld(holds: false);
        IDisposable all = world.Hold(TicketLevel.Active, FluidWorld.Around(1));
        FluidCell water = new(world.Harness.Fluid("water"), 255, isSource: true);
        (int X, int Y, int Z)[] lake = [.. from x in Enumerable.Range(-10, 30) from y in Enumerable.Range(-4, 4) from z in Enumerable.Range(-10, 30) select (x, y, z)];
        world.Set(null, lake);
        foreach ((int x, int y, int z) in lake) world.Harness.Layer.Set(world.Terrain, world.At(x, y, z), water);
        world.Settle();
        var before = world.Dump();
        all.Dispose();
        world.Until(() => world.Loading.LoadedChunks == 0);

        // Loaded and not active: the chunks are searched, and the cells that wake stay to be counted.
        world.Hold(TicketLevel.Loaded, FluidWorld.Around(1));
        world.Harness.Tick(2);
        Assert.Equal(default, world.Simulation.Activity);
        Assert.Equal(before, world.Dump());

        world.Empty(0, -1, 0);
        world.Harness.Tick();
        Assert.True(world.Simulation.Activity.ActiveCells > 0);
    }

    [Fact]
    public void ACellThatWaitedForAChunkIsForgottenWhenItsFluidGoes()
    {
        using var world = new FluidWorld(holds: false);
        world.Hold(TicketLevel.Active, [.. FluidWorld.Around(1).Where(c => c.X < 0)]);
        world.Pour("water", -3, 0, 0);
        world.Settle();
        Assert.True(world.Simulation.Activity.WaitingCells > 0);

        world.Empty(-3, 0, 0);
        world.Settle();
        Assert.Equal(default, world.Simulation.Activity);
        Assert.Equal(0, world.Simulation.Tracked);
    }

    [Theory]
    [InlineData("")]
    [InlineData(FluidWorld.Lava + """
        <FluidReaction><Name>Cools</Name><Content><Fluid>fluid:example.game.lava</Fluid><WithFluid>fluid:example.game.water</WithFluid><Result empty="true"/></Content></FluidReaction>
        <FluidReaction><Name>Soaks</Name><Content><Fluid>fluid:example.game.water</Fluid><WithBlock>block:example.game.sponge</WithBlock><WithResult empty="true"/></Content></FluidReaction>
        """)]
    public void AFlowAllocatesNothingOnceWarm(string reactions)
    {
        // The reactions of the second case are looked for, and none happens.
        using var world = new FluidWorld(FluidHarness.Water + reactions, developmentMode: false);
        FluidCell water = new(world.Harness.Fluid("water"), 255, isSource: true);

        // A chunk that empties gives its memory back, and takes it again: a source walled in stays in each.
        foreach ((int x, int z) in new[] { (-20, -20), (-20, 20), (20, -20), (20, 20) })
        {
            world.Set("stone", (x - 1, 0, z), (x + 1, 0, z), (x, 0, z - 1), (x, 0, z + 1));
            world.Pour("water", x, 0, z);
        }

        IFluidLayer layer = world.Harness.Layer;
        BlockCoordinate source = world.At(0, 6, 0);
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
            layer.Set(world.Terrain, source, water);
            world.Harness.Tick(80);
            layer.Set(world.Terrain, source, FluidCell.Empty);
            world.Harness.Tick(200);
        }
    }
}
