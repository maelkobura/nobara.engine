// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.Fluid.Tests;

/// <summary>What the cells hold, how it changes, and who is told.</summary>
public sealed class FluidLayerTests
{
    private static readonly BlockCoordinate Cell = new(1, 2, 3);

    private sealed record Told(ChunkCoordinate Chunk, int[] Cells, DisplacedFluid[] Displaced);

    private static List<Told> Follow(FluidHarness harness)
    {
        var told = new List<Told>();
        harness.Layer.Subscribe(harness.Context, (in FluidChanges changes) =>
        {
            var cells = new List<int>();
            foreach (int cell in changes) cells.Add(cell);
            Assert.Equal(cells.Count, changes.Count());
            foreach (int cell in cells) Assert.True(changes.Contains(cell));
            told.Add(new Told(changes.Chunk.Coordinate, [.. cells], changes.Displaced.ToArray()));
        });
        return told;
    }

    [Fact]
    public void ACellTakesWhatItsCapacityAllows()
    {
        using FluidHarness harness = FluidHarness.Start();
        Grid grid = harness.CreateGrid();
        (Fluid water, Fluid oil) = (harness.Fluid("water"), harness.Fluid("oil"));
        IFluidLayer layer = harness.Layer;
        harness.Place(grid, Cell, harness.State("slab"));

        Assert.False(layer.Set(grid, Cell, new FluidCell(water, 129)));
        Assert.True(layer.Get(grid, Cell).IsEmpty);
        Assert.True(layer.Set(grid, Cell, new FluidCell(water, 128, isSource: true)));
        Assert.Equal(0, layer.Fill(grid, Cell, water, 10));
        Assert.Equal(0, layer.Fill(grid, Cell, oil, 10));
        Assert.True(layer.Set(grid, Cell, new FluidCell(oil, 100)));
        Assert.Equal(28, layer.Fill(grid, Cell, oil, 200));
        Assert.Equal(new FluidCell(oil, 128), layer.Get(grid, Cell));

        Assert.Equal(100, layer.Drain(grid, Cell, 100, out Fluid? taken));
        Assert.Same(oil, taken);
        Assert.Equal(28, layer.Drain(grid, Cell, 100, out _));
        Assert.Equal(0, layer.Drain(grid, Cell, 100, out taken));
        Assert.Null(taken);
        Assert.True(layer.Get(grid, Cell).IsEmpty);
        Assert.Throws<ArgumentOutOfRangeException>(() => layer.Fill(grid, Cell, oil, -1));
    }

    [Fact]
    public void ASourceThatLosesFluidIsNoLongerOneAndAReservoirKeepsItsOwn()
    {
        using FluidHarness harness = FluidHarness.Start();
        Grid grid = harness.CreateGrid();
        Fluid water = harness.Fluid("water");
        var other = new BlockCoordinate(5, 2, 3);
        harness.Layer.Set(grid, Cell, new FluidCell(water, 255, isSource: true));
        harness.Layer.Set(grid, other, new FluidCell(water, 255, isSource: true, isReservoir: true));

        Assert.Equal(55, harness.Layer.Drain(grid, Cell, 55, out _));
        Assert.Equal(255, harness.Layer.Drain(grid, other, 1000, out _));

        Assert.Equal(new FluidCell(water, 200), harness.Layer.Get(grid, Cell));
        Assert.Equal(new FluidCell(water, 255, isSource: true, isReservoir: true), harness.Layer.Get(grid, other));
    }

    [Fact]
    public void AVolumeSpreadsOverCellsAndComesBackWhole()
    {
        using FluidHarness harness = FluidHarness.Start();
        Grid grid = harness.CreateGrid();
        (Fluid water, Fluid oil) = (harness.Fluid("water"), harness.Fluid("oil"));
        BlockCoordinate[] cells = [.. Enumerable.Range(30, 5).Select(x => new BlockCoordinate(x, 0, 0))];
        harness.Place(grid, cells[1], harness.State("stone"));
        Assert.Equal(1, harness.Layer.Set(grid, [new FluidWrite(cells[2], new FluidCell(water, 9)), new FluidWrite(cells[1], new FluidCell(water, 9))]));

        // Air, a stone, a cell of water, then air on both sides of the edge of a chunk.
        Assert.Equal(600, harness.Layer.Fill(grid, cells, oil, 600));
        var read = new FluidCell[5];
        harness.Layer.Get(grid, cells, read);
        Assert.Equal([new FluidCell(oil, 255), default, new FluidCell(water, 9), new FluidCell(oil, 255), new FluidCell(oil, 90)], read);
        Assert.Equal(165, harness.Layer.Fill(grid, cells, oil, 1000));

        Assert.Equal(300, harness.Layer.Drain(grid, cells, oil, 300));
        Assert.Equal(465, harness.Layer.Drain(grid, cells, oil, 1000));
        harness.Layer.Get(grid, cells, read);
        Assert.Equal([default, default, new FluidCell(water, 9), default, default], read);
        Assert.Throws<ArgumentException>(() => harness.Layer.Get(grid, cells, new FluidCell[1]));
    }

    [Fact]
    public void AGridKeepsAFluidInAChunkWithoutBlocksButNotOutsideItsBounds()
    {
        using FluidHarness harness = FluidHarness.Start();
        Grid grid = harness.CreateGrid(new GridBounds(new BlockCoordinate(0, 0, 0), new BlockCoordinate(40, 9, 9)));
        Fluid water = harness.Fluid("water");

        Assert.True(harness.Layer.Set(grid, new BlockCoordinate(40, 0, 0), FluidCell.Empty) is false);
        Assert.Equal(0, grid.Storage.ChunkCount);
        Assert.True(harness.Layer.Set(grid, new BlockCoordinate(40, 0, 0), new FluidCell(water, 1)));
        Assert.False(harness.Layer.Set(grid, new BlockCoordinate(41, 0, 0), new FluidCell(water, 1)));

        // The chunks of a terrain load: nothing creates one here.
        Assert.True(harness.Worlds.TryGetTerrain(DimensionId.Default, out Grid? terrain));
        Assert.False(harness.Layer.Set(terrain!, Cell, new FluidCell(water, 1)));
        Assert.Equal(0, harness.Layer.Fill(terrain!, Cell, water, 1));
        Assert.True(harness.Layer.Get(terrain!, Cell).IsEmpty);
    }

    [Theory]
    [InlineData(1_000_000_000)]
    [InlineData(-1_000_000_000)]
    public void CellsFarFromTheOriginHoldFluidToo(int far)
    {
        using FluidHarness harness = FluidHarness.Start();
        Grid grid = harness.CreateGrid();
        Fluid oil = harness.Fluid("oil");
        List<Told> told = Follow(harness);
        BlockCoordinate[] cells = [.. Enumerable.Range(0, 40).Select(x => new BlockCoordinate(far + x, 5, far - x))];

        Assert.Equal(40 * 255, harness.Layer.Fill(grid, cells, oil, long.MaxValue));
        harness.Tick();

        Assert.All(cells, cell => Assert.Equal(new FluidCell(oil, 255), harness.Layer.Get(grid, cell)));
        Assert.True(harness.Layer.Get(grid, new BlockCoordinate(far - 1, 5, far)).IsEmpty);
        Assert.Equal(40, told.Sum(t => t.Cells.Length));
        Assert.Equal(cells.Select(VoxelCoordinates.ToChunk).ToHashSet(), told.Select(t => t.Chunk).ToHashSet());
        harness.Place(grid, cells[0], harness.State("slab"));
        Assert.Equal(new FluidCell(oil, 128), harness.Layer.Get(grid, cells[0]));
    }

    [Fact]
    public void TheChangesOfATickAreToldOncePerChunk()
    {
        using FluidHarness harness = FluidHarness.Start();
        Grid grid = harness.CreateGrid();
        Fluid water = harness.Fluid("water");
        List<Told> told = Follow(harness);
        for (int amount = 1; amount <= 10; amount++) harness.Layer.Set(grid, Cell, new FluidCell(water, amount));
        harness.Layer.Set(grid, new BlockCoordinate(31, 31, 31), new FluidCell(water, 3));
        harness.Layer.Set(grid, new BlockCoordinate(32, 0, 0), new FluidCell(water, 3));
        Assert.Empty(told);

        harness.Tick();

        Assert.Equal(2, told.Count);
        Told first = Assert.Single(told, t => t.Chunk == default);
        Assert.Equal([VoxelCoordinates.ToIndex(Cell), Chunk.Volume - 1], first.Cells);
        Assert.Empty(first.Displaced);
        told.Clear();
        harness.Layer.Set(grid, Cell, new FluidCell(water, 10));
        harness.Tick(2);
        Assert.Empty(told);
    }

    [Fact]
    public void WhatAHandlerWritesIsToldOnTheNextTickAndASubscriptionEnds()
    {
        using FluidHarness harness = FluidHarness.Start();
        Grid grid = harness.CreateGrid();
        Fluid water = harness.Fluid("water");
        int calls = 0;
        IDisposable subscription = null!;
        subscription = harness.Layer.Subscribe(harness.Context, (in FluidChanges changes) =>
        {
            calls++;
            if (calls == 3) subscription.Dispose();
            harness.Layer.Set(changes.Grid, new BlockCoordinate(calls, 0, 0), new FluidCell(water, 1));
        });
        harness.Layer.Set(grid, Cell, new FluidCell(water, 1));

        harness.Tick();
        Assert.Equal(1, calls);
        harness.Tick(5);
        Assert.Equal(3, calls);
    }

    [Fact]
    public void ABlockPlacedInAFluidPushesOutWhatNoLongerFits()
    {
        using FluidHarness harness = FluidHarness.Start();
        Grid grid = harness.CreateGrid();
        (Fluid water, Fluid oil) = (harness.Fluid("water"), harness.Fluid("oil"));
        (BlockCoordinate a, BlockCoordinate b, BlockCoordinate c) = (new(0, 0, 0), new(1, 0, 0), new(2, 0, 0));
        harness.Layer.Set(grid, a, new FluidCell(oil, 255));
        harness.Layer.Set(grid, b, new FluidCell(oil, 100));
        harness.Layer.Set(grid, c, new FluidCell(water, 255, isSource: true));
        harness.Tick();
        List<Told> told = Follow(harness);

        // A slab in each: the oil that no longer fits is told, the water is lost.
        uint slab = harness.State("slab");
        harness.Batches.Place(grid, default, BlockCause.Hand, [new BlockPlacement(a, slab), new BlockPlacement(b, slab), new BlockPlacement(c, slab)]);
        harness.Tick();
        Assert.Equal(new FluidCell(oil, 128), harness.Layer.Get(grid, a));
        Assert.Equal(new FluidCell(oil, 100), harness.Layer.Get(grid, b));
        Assert.Equal(new FluidCell(water, 128, isSource: true), harness.Layer.Get(grid, c));
        Told change = Assert.Single(told);
        Assert.Equal([0, 2], change.Cells);
        Assert.Equal([new DisplacedFluid(0, oil, 127)], change.Displaced);
        told.Clear();

        // The slab breaks: its cell keeps what it held.
        harness.Place(grid, a, 0);
        Assert.Equal(new FluidCell(oil, 128), harness.Layer.Get(grid, a));
        Assert.Empty(told);

        harness.Place(grid, a, harness.State("stone"));
        Assert.True(harness.Layer.Get(grid, a).IsEmpty);
        Assert.Equal([new DisplacedFluid(0, oil, 128)], Assert.Single(told).Displaced);
    }

    [Fact]
    public void ABlockThatChangesStateKeepsWhatStillFits()
    {
        using FluidHarness harness = FluidHarness.Start();
        Grid grid = harness.CreateGrid();
        Fluid oil = harness.Fluid("oil");
        uint open = harness.State("door");
        harness.Place(grid, Cell, open);
        harness.Layer.Set(grid, Cell, new FluidCell(oil, 191));
        harness.Tick();
        List<Told> told = Follow(harness);

        Change(open, open + 1);
        Assert.Equal(new FluidCell(oil, 64), harness.Layer.Get(grid, Cell));
        Assert.Equal([new DisplacedFluid(VoxelCoordinates.ToIndex(Cell), oil, 127)], Assert.Single(told).Displaced);
        Change(open + 1, open);
        Assert.Equal(new FluidCell(oil, 64), harness.Layer.Get(grid, Cell));

        void Change(uint from, uint to)
        {
            var batch = new BlockBatch { Cause = BlockCause.Hand, PreserveData = true };
            batch.Add(new BlockChange(new BlockPosition(grid.Identifier, Cell.X, Cell.Y, Cell.Z), from, to));
            harness.Batches.Submit(batch);
            harness.Tick();
        }
    }

    [Fact]
    public void ASplitAndAMergeMoveTheFluidWithoutMakingAny()
    {
        using FluidHarness harness = FluidHarness.Start();
        Grid source = harness.CreateGrid();
        Fluid oil = harness.Fluid("oil");
        (BlockCoordinate slab, BlockCoordinate air, BlockCoordinate left) = (new(0, 0, 0), new(1, 0, 0), new(2, 0, 0));
        harness.Place(source, slab, harness.State("slab"));
        harness.Layer.Fill(source, [slab, air, left], oil, 128 + 255 + 77);
        harness.Tick();
        List<Told> told = Follow(harness);

        Grid split = harness.Worlds.Split(harness.Context, source, [slab, air]);
        harness.Tick();
        Assert.Equal((77L, 383L), (Volume(harness, source), Volume(harness, split)));
        Assert.Equal(new FluidCell(oil, 128), harness.Layer.Get(split, slab));
        Assert.Equal(2, told.Count);
        Assert.All(told, t => Assert.Equal([0, 1], t.Cells));
        Assert.All(told, t => Assert.Empty(t.Displaced));

        harness.Worlds.Merge(harness.Context, source, split, 1, new BlockCoordinate(10, 0, 0));
        harness.Tick(2);
        Assert.DoesNotContain(split, harness.Worlds.Grids);
        Assert.Equal(460, Volume(harness, source));
        Assert.Equal(new FluidCell(oil, 128), harness.Layer.Get(source, new BlockCoordinate(10, 0, 0)));
        Assert.Equal(new FluidCell(oil, 255), harness.Layer.Get(source, new BlockCoordinate(10, 0, 1)));
    }

    [Fact]
    public void AMergeTellsTheVolumesThatFindNoCell()
    {
        using FluidHarness harness = FluidHarness.Start();
        (Grid target, Grid absorbed) = (harness.CreateGrid(), harness.CreateGrid());
        (Fluid water, Fluid oil) = (harness.Fluid("water"), harness.Fluid("oil"));
        BlockCoordinate[] cells = [.. Enumerable.Range(0, 5).Select(x => new BlockCoordinate(x, 0, 0))];

        // A slab of oil on air that holds oil, on air that holds water, and an empty one; then oil on a stone and on oil.
        foreach (int i in new[] { 0, 1, 2 }) harness.Place(absorbed, cells[i], harness.State("slab"));
        harness.Place(target, cells[3], harness.State("stone"));
        foreach (int i in new[] { 0, 1, 3, 4 }) Assert.True(harness.Layer.Set(absorbed, cells[i], new FluidCell(oil, 50 + i)));
        Assert.True(harness.Layer.Set(target, cells[0], new FluidCell(oil, 255)));
        Assert.True(harness.Layer.Set(target, cells[1], new FluidCell(water, 255)));
        Assert.True(harness.Layer.Set(target, cells[2], new FluidCell(oil, 200)));
        Assert.True(harness.Layer.Set(target, cells[4], new FluidCell(oil, 10)));
        harness.Tick();
        long before = Volume(harness, target) + Volume(harness, absorbed) - 255;
        List<Told> told = Follow(harness);

        harness.Worlds.Merge(harness.Context, target, absorbed, 0, default);
        harness.Tick(2);

        var read = new FluidCell[5];
        harness.Layer.Get(target, cells, read);
        Assert.Equal([new FluidCell(oil, 50), new FluidCell(oil, 51), new FluidCell(oil, 128), default, new FluidCell(oil, 10)], read);
        DisplacedFluid[] displaced = [.. told.SelectMany(t => t.Displaced)];
        Assert.Equal([(0, 255), (2, 72), (3, 53), (4, 54)], displaced.Select(d => (d.LocalIndex, d.Amount)).Order());
        Assert.Equal(before, Volume(harness, target) + displaced.Sum(d => (long)d.Amount));
    }

    [Fact]
    public void AChunkReadWithOtherFluidsHoldsTheSameOnesAndKeepsThoseItDoesNotKnow()
    {
        byte[] bytes;
        using (FluidHarness first = FluidHarness.Start())
        {
            Grid grid = first.CreateGrid();
            first.Layer.Set(grid, new BlockCoordinate(0, 0, 0), new FluidCell(first.Fluid("water"), 255, isSource: true));
            first.Layer.Set(grid, new BlockCoordinate(1, 0, 0), new FluidCell(first.Fluid("oil"), 40, isReservoir: true));
            Assert.Equal((1, 2), (first.Fluid("oil").Index, first.Fluid("water").Index));
            bytes = Write(first, grid);
        }

        // The oil is gone, and another fluid comes before the water.
        const string Acid = "<Fluid><Name>Acid</Name><Content><Mode>Levels</Mode></Content></Fluid>";
        const string Lava = "<Fluid><Name>Lava</Name><Content><Mode>Levels</Mode></Content></Fluid>";
        byte[] again;
        using (FluidHarness second = FluidHarness.Start(Acid + Lava + FluidHarness.Water))
        {
            Grid grid = Read(second, bytes);
            Assert.Equal(3, second.Fluid("water").Index);
            Assert.Equal(new FluidCell(second.Fluid("water"), 255, isSource: true), second.Layer.Get(grid, new BlockCoordinate(0, 0, 0)));
            FluidCell unknown = second.Layer.Get(grid, new BlockCoordinate(1, 0, 0));
            Fluid oil = second.Fluids.Get(unknown)!;
            Assert.Equal(("fluid:example.game.oil", true, 40, true), (oil.ObjectId, oil.IsUnknown, unknown.Amount, unknown.IsReservoir));
            Assert.Equal(3, second.Fluids.Fluids.Count);
            Assert.False(second.Fluids.TryGet("fluid:example.game.oil", out _));
            Assert.Single(second.Log.Entries, e => e.Message.Contains("fluid:example.game.oil", StringComparison.Ordinal));
            again = Write(second, grid);
        }

        using FluidHarness third = FluidHarness.Start();
        Grid back = Read(third, again);
        Assert.Equal(new FluidCell(third.Fluid("oil"), 40, isReservoir: true), third.Layer.Get(back, new BlockCoordinate(1, 0, 0)));
        Assert.Equal(new FluidCell(third.Fluid("water"), 255, isSource: true), third.Layer.Get(back, new BlockCoordinate(0, 0, 0)));
    }

    [Fact]
    public void AClientReadsTheLayerAndNeverWritesIt()
    {
        using FluidHarness harness = FluidHarness.Start(side: Side.Client);
        Grid grid = harness.CreateGrid();
        Fluid water = harness.Fluid("water");

        Assert.True(harness.Layer.Get(grid, Cell).IsEmpty);
        Assert.Throws<InvalidOperationException>(() => harness.Layer.Set(grid, Cell, new FluidCell(water, 1)));
        Assert.Throws<InvalidOperationException>(() => harness.Layer.Fill(grid, Cell, water, 1));
        Assert.Throws<InvalidOperationException>(() => harness.Layer.Drain(grid, Cell, 1, out _));
    }

    [Fact]
    public void AChunkCostsMemoryOnlyWhileItHoldsFluid()
    {
        using FluidHarness harness = FluidHarness.Start();
        Grid grid = harness.CreateGrid();
        harness.Place(grid, new BlockCoordinate(9, 9, 9), harness.State("stone"));
        Chunk chunk = grid.Storage.GetOrCreateChunk(default);
        DenseChannelDefinition channel = harness.Context.Resolve<IChunkSerialization>().Channels.Single(c => c.Name == FluidLayer.ChannelName);
        uint version = chunk.Version;
        Assert.True(channel.IsReplicated);
        Assert.False(chunk.HasChannel(channel));

        harness.Layer.Set(grid, Cell, new FluidCell(harness.Fluid("water"), 1));
        Assert.True(chunk.HasChannel(channel));
        harness.Layer.Set(grid, Cell, FluidCell.Empty);
        harness.Tick();

        Assert.False(chunk.HasChannel(channel));
        Assert.Equal(version, chunk.Version);
    }

    [Fact]
    public void WritesReadsAndNotificationsAllocateNothingOnceWarm()
    {
        using FluidHarness harness = FluidHarness.Start(developmentMode: false);
        Grid grid = harness.CreateGrid();
        Fluid oil = harness.Fluid("oil");
        BlockCoordinate[] cells = [.. Enumerable.Range(0, 200).Select(i => new BlockCoordinate(i, i % 7, i % 5))];
        var copy = new FluidCell[Chunk.Volume];
        long seen = 0;

        // A chunk that empties gives its memory back, and takes it again: a cell stays full in each.
        for (int x = 0; x < 200; x += 32) harness.Layer.Set(grid, new BlockCoordinate(x, 20, 0), new FluidCell(harness.Fluid("water"), 255));
        harness.Layer.Subscribe(harness.Context, (in FluidChanges changes) =>
        {
            foreach (int cell in changes) seen += cell;
        });
        var layer = (FluidLayer)harness.Layer;
        Chunk chunk = grid.Storage.GetOrCreateChunk(default);

        // The runtime may allocate now and then on this thread: a round without allocation must come.
        long allocated = -1;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 50; i++)
            {
                layer.Fill(grid, cells, oil, 40_000);
                layer.Copy(chunk, copy);
                layer.Drain(grid, cells, oil, 30_000);
                layer.Run(default);
            }

            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, seen);
    }

    [Fact]
    public void AJobWritesAWholeChunkWithoutAllocating()
    {
        using FluidHarness harness = FluidHarness.Start(developmentMode: false);
        Grid grid = harness.CreateGrid();
        Chunk chunk = grid.Storage.GetOrCreateChunk(default);
        var layer = (FluidLayer)harness.Layer;
        Fluid oil = harness.Fluid("oil");
        uint[][] values = [.. Enumerable.Range(0, 2).Select(r => Enumerable.Range(0, Chunk.Volume).Select(i => new FluidCell(oil, 1 + ((i + r) % 255)).Raw).ToArray())];
        var result = new long[1];
        for (int round = 0; round < 200; round++)
        {
            result[0] = -1;
            harness.Context.Jobs.Schedule(new WriteAll(layer.Writer, chunk, values[round & 1], new ulong[512], result), new JobAccess([], [harness.Worlds.ChunkAccess])).Complete();
            if (round > 100 && result[0] == 0) break;
        }

        Assert.Equal(0, result[0]);
        var cells = new FluidCell[Chunk.Volume];
        Assert.True(layer.Copy(chunk, cells));
        Assert.All(cells, cell => Assert.True(cell.Holds(oil)));
    }

    private static long Volume(FluidHarness harness, Grid grid)
    {
        long volume = 0;
        var chunks = new List<Chunk>();
        grid.Storage.GetResidentChunks(chunks);
        var cells = new FluidCell[Chunk.Volume];
        foreach (Chunk chunk in chunks)
        {
            harness.Layer.Copy(chunk, cells);
            volume += cells.Sum(c => (long)c.Amount);
        }

        return volume;
    }

    private static byte[] Write(FluidHarness harness, Grid grid)
    {
        var buffer = new ChunkBuffer();
        harness.Context.Resolve<IChunkSerialization>().Write(grid, grid.Storage.GetOrCreateChunk(default), buffer, new ChunkWriteOptions(ChunkSections.Channels));
        return buffer.WrittenSpan.ToArray();
    }

    private static Grid Read(FluidHarness harness, byte[] bytes)
    {
        var content = new ChunkContent();
        Assert.True(harness.Context.Resolve<IChunkSerialization>().TryRead(bytes, content, new ChunkReadOptions(KeepUnknown: true), out string? error), error);
        var chunks = new GridContent();
        chunks.Add(default, content);
        return harness.Worlds.CreateGrid(harness.Context, DimensionId.Default, new GridOptions(), chunks);
    }

    private readonly struct WriteAll(DenseChannelWriter writer, Chunk chunk, uint[] values, ulong[] changed, long[] result) : IJob
    {
        [HotPath]
        public void Execute()
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            writer.WriteAll(chunk, values, changed);
            result[0] = GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }
}
