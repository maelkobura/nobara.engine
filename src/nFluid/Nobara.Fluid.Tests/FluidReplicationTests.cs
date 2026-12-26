// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Network;
using Nobara.Network.Voxel;
using Nobara.Voxel;

namespace Nobara.Fluid.Tests;

/// <summary>The fluids of a server as its clients see them.</summary>
public sealed class FluidReplicationTests
{
    /// <summary>Water and lava leave a stone where they meet.</summary>
    private const string Cools = "<FluidReaction><Name>Cools</Name><Content><Fluid>fluid:example.game.lava</Fluid><WithFluid>fluid:example.game.water</WithFluid><Result block=\"block:example.game.stone\"/></Content></FluidReaction>";

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    public void AClientHoldsTheFluidsOfItsServerOnceARandomFlowSettles(int seed, bool slowNetwork)
    {
        using var pair = new FluidPair(FluidHarness.Water + FluidWorld.Lava + FluidHarness.Oil + Cools);
        FluidHarness client = pair.Connect();
        var random = new Random(seed);
        if (slowNetwork)
        {
            // A packet of a hundred is lost and sent again: those that follow wait behind it.
            var losses = new Random(seed);
            pair.Server.Harness.Link.ReliableDelay = _ => losses.Next(100) == 0 ? 12 : 3;
            client.Link.ReliableDelay = _ => 3;
        }

        ChunkStreamStatistics before = pair.Stream(client);
        FluidWorld world = pair.Server;
        (string? Block, int Weight)[] blocks = [("stone", 4), (null, 4), ("slab", 2), ("torch", 1)];
        for (int step = 0; step < 60; step++)
        {
            (int x, int y, int z) = (random.Next(-20, 50), random.Next(0, 6), random.Next(-20, 50));
            switch (random.Next(4))
            {
                case 0:
                    if (world.Terrain.GetBlock(world.At(x, y, z)) == 0) world.Pour(random.Next(3) == 0 ? "lava" : "water", x, y, z);
                    break;
                case 1:
                    world.Harness.Layer.Fill(world.Terrain, world.At(x, y, z), world.Harness.Fluid("oil"), 200);
                    break;
                case 2:
                    world.Harness.Layer.Set(world.Terrain, world.At(x, y, z), FluidCell.Empty);
                    break;
                default:
                    // In a batch, the blocks and the fluids of the same cells change together.
                    string? block = blocks[random.Next(blocks.Length)].Block;
                    world.Set(block, [.. from dx in Enumerable.Range(0, 5) from dz in Enumerable.Range(0, 5) select (x + dx, y - 1, z + dz)]);
                    break;
            }

            pair.Frame(random.Next(1, 12));
        }

        pair.Settle();
        Assert.True(pair.AssertSame(client) > 1000);
        ChunkStreamStatistics after = pair.Stream(client);
        Assert.Equal((before.ChunksSent, 0L), (after.ChunksSent, after.Diffs.Resends));
        Assert.True(FluidPair.Received(client).Rejected == 0, string.Join(Environment.NewLine, client.Log.Entries.Where(e => e.Level >= Nobara.Core.Logging.LogLevel.Warning).Select(e => e.Message)));
        Assert.Equal(pair.Sent(client).Messages, FluidPair.Received(client).Messages);

        // A batch may send a chunk whole. Its record is newer than the updates that still wait for the chunk, which are dropped.
        if (after.Diffs.FullDiffs == before.Diffs.FullDiffs) Assert.Equal(FluidPair.Received(client).Messages, FluidPair.Received(client).Applied);
    }

    [Fact]
    public void AClientThatEntersWhileTheFluidsRunHoldsTheSameInTheEnd()
    {
        using var pair = new FluidPair();
        FluidHarness first = pair.Connect();
        for (int x = 0; x < 20; x += 4) pair.Server.Pour("water", x, 5, 3);
        pair.Frame(20);
        FluidHarness late = pair.Connect("Bob");
        Assert.NotEqual(0, pair.Server.Simulation.Activity.ActiveCells);

        // The record of a chunk holds its fluid, whatever the version of its blocks.
        Assert.Equal(pair.Server.Get(0, 5, 3), late.Layer.Get(FluidPair.TerrainOf(late), new BlockCoordinate(0, 5, 3)));
        pair.Settle();
        Assert.True(pair.AssertSame(first) > 100);
        Assert.True(pair.AssertSame(late) > 100);
    }

    [Theory]
    [InlineData(24)]
    [InlineData(28)]
    [InlineData(30)]
    public void AChunkLeftThenTakenAgainComesWithItsFluid(int ticks)
    {
        using var pair = new FluidPair();
        FluidHarness client = pair.Connect();
        pair.Server.Pour("water", 3, 0, 3);
        pair.Frame(12);
        InterestArea area = pair.Area(client);
        area.Move(WorldPosition.FromBlocks(16 + (32 * 12), 4, 16));
        pair.RunUntil(() => !FluidPair.TerrainOf(client).Storage.TryGetChunk(default, out _), "the chunk left");
        pair.Server.Pour("water", 20, 0, 20);
        pair.Server.Empty(3, 0, 3);
        pair.Frame(ticks);
        area.Move(WorldPosition.FromBlocks(16, 4, 16));
        pair.RunUntil(() => FluidPair.TerrainOf(client).Storage.TryGetChunk(default, out _), "the chunk again");
        pair.RunUntil(() => pair.Stream(client).PendingChunks == 0, "every chunk");
        pair.Settle();
        Assert.True(pair.AssertSame(client) > 50);
    }

    [Fact]
    public void WithoutAClientNothingIsRemembered()
    {
        using var pair = new FluidPair();
        pair.Server.Pour("water", 3, 0, 3);
        pair.Frame(20);
        Assert.Equal(0, pair.Replication.Tracked);
        FluidHarness client = pair.Connect();
        pair.Server.Pour("water", 13, 0, 13);
        pair.RunUntil(() => pair.Replication.Tracked > 0, "a change to send");
        INetwork network = client.Context.Resolve<INetwork>();
        network.Disconnect(network.Connections[0]);
        pair.RunUntil(() => pair.Network.Connections.Count == 0, "the departure");
        pair.Frame(20);
        Assert.Equal((0, 0), (pair.Replication.Tracked, pair.Replication.Deferred));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ABlockPlacedInWaterShowsAtOnceWithoutItsWater(bool accepted)
    {
        using var pair = new FluidPair();
        FluidHarness client = pair.Connect(embody: true);
        FluidWorld world = pair.Server;
        world.Pour("water", 16, 0, 17);
        pair.Settle();
        var cell = new BlockCoordinate(15, 0, 16);
        Grid terrain = FluidPair.TerrainOf(client);
        Assert.False(client.Layer.Get(terrain, cell).IsEmpty);
        Dictionary<BlockCoordinate, FluidCell> told = Follow(client);
        if (!accepted)
        {
            IBlockHooks hooks = world.Harness.Context.Resolve<IBlockHooks>();
            hooks.SubscribeAll(world.Harness.Context, hooks.Placing, new Refusal());
        }

        pair.Server.Harness.Link.ReliableDelay = client.Link.ReliableDelay = _ => 6;
        client.Batches.Place(terrain, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(cell, client.State("stone"))]);
        pair.Frame();
        IProvisionalBlocks provisional = client.Context.Resolve<IProvisionalBlocks>();
        Assert.Equal(client.State("stone"), terrain.GetBlock(cell));
        Assert.True(client.Layer.Get(terrain, cell).IsEmpty);
        Assert.Equal(1, ((FluidReplication)client.Module.Replication!).CoveredCells);

        // Until the server answers, no cell shows its water in the stone, though the water around moves.
        world.Pour("water", 14, 0, 16);
        for (int i = 0; i < 300 && provisional.IsProvisional(terrain, cell); i++)
        {
            Assert.True(client.Layer.Get(terrain, cell).IsEmpty);
            pair.Frame();
        }

        Assert.False(provisional.IsProvisional(terrain, cell));
        pair.Frame();
        Assert.Equal(accepted, terrain.GetBlock(cell) != 0);
        Assert.Equal(accepted, client.Layer.Get(terrain, cell).IsEmpty);
        pair.Settle();
        Assert.Equal(0, ((FluidReplication)client.Module.Replication!).CoveredCells);
        Assert.True(pair.AssertSame(client) > 5);
        Assert.All(told, entry => Assert.Equal(client.Layer.Get(terrain, entry.Key), entry.Value));
    }

    [Fact]
    public void ASlabPlacedInOilShowsTheOilItLeavesUntilTheServerRefusesIt()
    {
        using var pair = new FluidPair(FluidHarness.Oil);
        FluidHarness client = pair.Connect(embody: true);
        FluidWorld world = pair.Server;
        IBlockHooks hooks = world.Harness.Context.Resolve<IBlockHooks>();
        hooks.SubscribeAll(world.Harness.Context, hooks.Placing, new Refusal());
        var cell = new BlockCoordinate(15, 0, 16);
        world.Set("stone", (14, 0, 16), (16, 0, 16), (15, 0, 15), (15, 0, 17));
        world.Harness.Layer.Fill(world.Terrain, cell, world.Harness.Fluid("oil"), 255);
        pair.Settle();
        Grid terrain = FluidPair.TerrainOf(client);
        pair.Server.Harness.Link.ReliableDelay = client.Link.ReliableDelay = _ => 6;
        client.Batches.Place(terrain, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(cell, client.State("slab"))]);
        pair.Frame();
        Assert.Equal(client.Layer.GetCapacity(client.State("slab")).Amount, client.Layer.Get(terrain, cell).Amount);
        Assert.InRange(client.Layer.Get(terrain, cell).Amount, 1, 254);
        IProvisionalBlocks provisional = client.Context.Resolve<IProvisionalBlocks>();
        pair.RunUntil(() => provisional.Count == 0, "the refusal");
        pair.Frame();
        Assert.Equal(255, client.Layer.Get(terrain, cell).Amount);
        pair.Settle();
        pair.AssertSame(client);
    }

    [Fact]
    public void ACellEmptiedUnderAPredictedBreakingIsTold()
    {
        using var pair = new FluidPair(FluidHarness.Oil, (FluidSettings.UpdatesPerSecond, "1"));
        FluidHarness client = pair.Connect(embody: true);
        FluidWorld world = pair.Server;
        var cell = new BlockCoordinate(15, 0, 16);
        world.Set("stone", (14, 0, 16), (16, 0, 16), (15, 0, 15), (15, 0, 17));
        world.Set("slab", (15, 0, 16));
        world.Harness.Layer.Fill(world.Terrain, cell, world.Harness.Fluid("oil"), 100);
        Grid terrain = FluidPair.TerrainOf(client);
        pair.Settle();
        pair.RunUntil(() => !client.Layer.Get(terrain, cell).IsEmpty, "the oil");
        Dictionary<BlockCoordinate, FluidCell> told = Follow(client);
        told[cell] = client.Layer.Get(terrain, cell);
        client.Batches.Break(terrain, BlockActor.OfCommand("test"), BlockCause.Hand, [cell]);
        world.Empty(15, 0, 16);
        IProvisionalBlocks provisional = client.Context.Resolve<IProvisionalBlocks>();
        pair.RunUntil(() => provisional.Count == 0 && pair.Server.Terrain.GetBlock(cell) == 0, "the answer");
        pair.Frame(60);
        pair.AssertSame(client);
        Assert.True(told[cell].IsEmpty);
    }

    /// <summary>Keeps the cells as a subscriber of the layer hears them.</summary>
    private static Dictionary<BlockCoordinate, FluidCell> Follow(FluidHarness client)
    {
        var told = new Dictionary<BlockCoordinate, FluidCell>();
        client.Layer.Subscribe(client.Context, (in FluidChanges changes) =>
        {
            foreach (int index in changes) told[FluidLayer.ToGrid(changes.Chunk, index)] = client.Layer.Get(changes.Chunk, index);
        });
        return told;
    }

    [Fact]
    public void WhenTheRateIsShortTheNearestChunksComeFirstAndTheOthersComeInTheEnd()
    {
        using var pair = new FluidPair(settings: (FluidSettings.UpdateRate, "1"));
        FluidHarness client = pair.Connect();
        FluidWorld world = pair.Server;
        var random = new Random(4);

        // Amounts that do not compress, in every chunk above the ground.
        foreach (ChunkCoordinate chunk in FluidWorld.Around(2).Where(c => c.Y == 0))
        {
            for (int i = 0; i < 400; i++)
            {
                BlockCoordinate at = VoxelCoordinates.ToBlock(chunk, new LocalBlockCoordinate(random.Next(32), 0, random.Next(32)));
                world.Harness.Layer.Set(world.Terrain, at, new FluidCell(world.Harness.Fluid("water"), random.Next(1, 256), isSource: true, isReservoir: true));
            }
        }

        pair.RunUntil(() => pair.Replication.Deferred > 10, "chunks that wait");
        var arrivals = new List<ChunkCoordinate>();
        client.Layer.Subscribe(client.Context, (in FluidChanges changes) =>
        {
            if (!arrivals.Contains(changes.Chunk.Coordinate)) arrivals.Add(changes.Chunk.Coordinate);
        });
        pair.Settle();
        Assert.Equal(0, pair.Replication.Deferred);
        pair.AssertSame(client);
        Assert.True(arrivals.Count > 10);
        double[] distances = [.. arrivals.Select(c => Math.Sqrt((c.X * c.X) + (c.Z * c.Z)))];
        Assert.True(distances.Take(5).Average() < distances.TakeLast(5).Average(), string.Join(' ', arrivals));
    }

    [Fact]
    public void AClientHearsTheChangesOfItsLayer()
    {
        using var pair = new FluidPair();
        FluidHarness client = pair.Connect();
        var heard = new HashSet<BlockCoordinate>();
        int calls = 0;
        client.Layer.Subscribe(client.Context, (in FluidChanges changes) =>
        {
            calls++;
            foreach (int index in changes) heard.Add(FluidLayer.ToGrid(changes.Chunk, index));
        });
        pair.Server.Pour("water", 3, 0, 3);
        ChunkStreamStatistics before = pair.Stream(client);
        pair.Settle();
        int wet = pair.AssertSame(client);
        ChunkStreamStatistics after = pair.Stream(client);
        Assert.Equal((before.ChunksSent, before.Diffs), (after.ChunksSent, after.Diffs));
        Assert.Equal(wet, heard.Count);
        Assert.InRange(calls, 2, 40);

        // A block that empties its cell comes with the difference of the blocks.
        heard.Clear();
        pair.Server.Set("stone", (3, 0, 3));
        pair.Frame(4);
        Assert.Contains(new BlockCoordinate(3, 0, 3), heard);
        pair.Settle();
        Assert.Equal(0, pair.AssertSame(client));
        Assert.Throws<InvalidOperationException>(() => client.Layer.Set(FluidPair.TerrainOf(client), default, FluidCell.Empty));
    }

    [Fact]
    public void ASmallChangeWaitsUntilTheCellStops()
    {
        using var pair = new FluidPair(FluidHarness.Oil, (FluidSettings.UpdateThreshold, "50"));
        FluidHarness client = pair.Connect();
        FluidWorld world = pair.Server;
        Grid terrain = FluidPair.TerrainOf(client);
        world.Set("stone", (2, 0, 3), (4, 0, 3), (3, 0, 2), (3, 0, 4));
        world.Harness.Layer.Fill(world.Terrain, new BlockCoordinate(3, 0, 3), world.Harness.Fluid("oil"), 100);
        pair.Settle();
        long messages = pair.Sent(client).Messages;

        // One more each tick: the client is told each time the difference is worth it, then of the last amount.
        for (int i = 0; i < 90; i++)
        {
            Assert.Equal(1, world.Harness.Layer.Fill(world.Terrain, new BlockCoordinate(3, 0, 3), world.Harness.Fluid("oil"), 1));
            pair.Frame();
            Assert.InRange(world.Get(3, 0, 3).Amount - client.Layer.Get(terrain, new BlockCoordinate(3, 0, 3)).Amount, 0, 60);
        }

        pair.Settle();
        Assert.Equal(190, client.Layer.Get(terrain, new BlockCoordinate(3, 0, 3)).Amount);
        Assert.InRange(pair.Sent(client).Messages - messages, 2, 4);
    }

    [Fact]
    public void SendingAndApplyingTheChangesAllocatesNothingOnceWarm()
    {
        using var pair = new FluidPair(FluidHarness.Oil);
        FluidHarness client = pair.Connect();
        FluidWorld world = pair.Server;
        Fluid oil = world.Harness.Fluid("oil");
        int turn = 0;
        for (int i = 0; i < 300; i++) Round();

        // The runtime may allocate now and then on this thread: a round without allocation must come.
        long allocated = -1;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long before = FluidPair.Received(client).Applied;
            pair.Allocated = 0;
            for (int i = 0; i < 30; i++) Round();
            allocated = pair.Allocated;
            Assert.True(FluidPair.Received(client).Applied >= before + 8);
        }

        Assert.Equal(0, allocated);

        // Two chunks of which some hundreds of cells change in every tick.
        void Round()
        {
            turn++;
            for (int x = -10; x < 10; x++)
            {
                for (int z = 0; z < 20; z++) world.Harness.Layer.Set(world.Terrain, new BlockCoordinate(x, 0, z), new FluidCell(oil, 1 + (((x * x) + (z * 7) + (turn * 11)) % 200), isReservoir: true));
            }

            pair.Frame();
        }
    }

    private sealed class Refusal : IBlockBatchHandler
    {
        public void Handle(BlockBatchView batch) => batch.Cancel();
    }
}
