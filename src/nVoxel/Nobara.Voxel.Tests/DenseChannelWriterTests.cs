// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Mathematics;
using Nobara.Game;

namespace Nobara.Voxel.Tests;

/// <summary>The writes that a module makes in place in the channel it declared, without a batch.</summary>
public sealed class DenseChannelWriterTests : IDisposable
{
    private readonly VoxelHarness _harness = new();

    private readonly DenseChannelDefinition _wet = new("example.wet", DenseChannelBits.Sixteen);

    private readonly List<(BlockCause Cause, bool WasReset, ReplacedChannelCell[] Cells)> _replaced = [];

    private readonly List<string> _order = [];

    private DenseChannelWriter _writer = null!;

    public DenseChannelWriterTests()
    {
        _harness.OwnerResources = LoadingTests.Bundle("""
            <Block><Name>Level</Name><Content><Shape>shape:nobara.cube</Shape><States><Int name="level" min="0" max="9"/></States></Content></Block>
            """);
        _harness.ConfigureOwner = probe =>
        {
            IChunkSerialization serialization = probe.Context.Resolve<IChunkSerialization>();
            serialization.Declare(probe.Context, _wet);
            _writer = serialization.ClaimWriter(probe.Context, _wet);
            Assert.Same(_writer, serialization.ClaimWriter(probe.Context, _wet));
            Assert.Throws<InvalidOperationException>(() => serialization.ClaimWriter(probe.Context, new DenseChannelDefinition("example.other", DenseChannelBits.Eight)));
            probe.Batches.Subscribe(probe.Context, _ => _order.Add("notified"));
        };
    }

    private Grid Grid => _harness.Owner.CreatedGrids[0];

    private uint Level(uint level) => _harness.Owner.Blocks.Get("block:example.loading.level").FirstState + level;

    public void Dispose() => _harness.Dispose();

    [Theory]
    [InlineData(DenseChannelBits.One, 0u)]
    [InlineData(DenseChannelBits.Eight, 3u)]
    [InlineData(DenseChannelBits.Sixteen, 0u)]
    [InlineData(DenseChannelBits.Sixteen, 700u)]
    [InlineData(DenseChannelBits.ThirtyTwo, 9u)]
    public void WritesInBulkMatchTheOnesOfSingleCells(DenseChannelBits bits, uint defaultValue)
    {
        var definition = new DenseChannelDefinition("example.any", bits, defaultValue);
        var writer = new DenseChannelWriter("example", definition);
        using var chunk = new Chunk(new ChunkCoordinate(0, 0, 0));
        var random = new Random(7);
        uint max = bits == DenseChannelBits.ThirtyTwo ? uint.MaxValue : (1u << (int)bits) - 1;
        uint[] expected = new uint[Chunk.Volume];
        Array.Fill(expected, defaultValue);
        uint[] read = new uint[Chunk.Volume];
        Assert.False(chunk.CopyChannel(definition, read));
        Assert.Equal(expected, read);
        (LocalBlockCoordinate from, LocalBlockCoordinate to) = (new(3, 5, 7), new(31, 9, 8));
        uint[] box = new uint[1000];
        chunk.CopyChannel(definition, from, to, box, 40, 100);
        CheckBox();
        for (int round = 0; round < 3; round++)
        {
            uint[] next = [.. expected];
            for (int i = 0; i < 5000; i++) next[random.Next(Chunk.Volume)] = (uint)random.NextInt64(max + 1L);
            ulong[] changed = new ulong[512];
            int count = round == 1
                ? writer.Write(chunk, [.. Enumerable.Range(0, Chunk.Volume).Where(i => next[i] != expected[i]).Select(i => new DenseChannelWrite(i, next[i]))], changed)
                : writer.WriteAll(chunk, next, changed);

            Assert.Equal(Enumerable.Range(0, Chunk.Volume).Count(i => next[i] != expected[i]), count);
            Assert.All(Enumerable.Range(0, Chunk.Volume), i => Assert.Equal(next[i] != expected[i], (changed[i >> 6] >> (i & 63) & 1) != 0));
            Assert.True(chunk.CopyChannel(definition, read));
            Assert.Equal(next, read);
            Assert.Equal(next[1234], chunk.GetChannel(definition, 1234));
            ushort[] narrow = new ushort[Chunk.Volume];
            if (bits == DenseChannelBits.ThirtyTwo)
            {
                Assert.Throws<ArgumentException>(() => chunk.CopyChannel(definition, narrow));
            }
            else
            {
                Assert.True(chunk.CopyChannel(definition, narrow));
                Assert.Equal(next, narrow.Select(v => (uint)v));
            }

            expected = next;
            Array.Clear(box);
            chunk.CopyChannel(definition, from, to, box, 40, 100);
            CheckBox();
        }

        void CheckBox() => Assert.All(Enumerable.Range(0, box.Length), i =>
        {
            (int x, int z, int y) = (i % 100 % 40, i % 100 / 40, i / 100);
            bool inside = x < 29 && z < 2 && y < 5;
            Assert.Equal(inside ? expected[VoxelCoordinates.ToIndex(new LocalBlockCoordinate(3 + x, 5 + y, 7 + z))] : 0, box[i]);
        });
    }

    [Fact]
    public void AWriteCountsInTheChannelVersionOnlyWhenAValueChanges()
    {
        var writer = new DenseChannelWriter("example", _wet);
        using var chunk = new Chunk(new ChunkCoordinate(0, 0, 0));
        chunk.SetState(0, 1);
        uint version = chunk.Version;

        Assert.False(writer.Set(chunk, 5, 0));
        Assert.Equal(0, writer.WriteAll(chunk, new uint[Chunk.Volume]));
        Assert.False(chunk.HasChannel(_wet));
        Assert.Equal(0u, chunk.ChannelVersion);

        Assert.True(writer.Set(chunk, 5, 40_000));
        Assert.False(writer.Set(chunk, 5, 40_000));
        Assert.True(chunk.HasChannel(_wet));
        Assert.Equal(1u, chunk.ChannelVersion);
        Assert.Equal(version, chunk.Version);
        Assert.False(writer.Release(chunk));

        Assert.True(writer.Set(chunk, 5, 0));
        Assert.True(writer.Release(chunk));
        Assert.False(chunk.HasChannel(_wet));
        Assert.Equal(2u, chunk.ChannelVersion);
        Assert.Equal(version, chunk.Version);
    }

    [Fact]
    public void AWriteOutsideTheChunkOrTheWidthIsRefused()
    {
        var writer = new DenseChannelWriter("example", _wet);
        using var chunk = new Chunk(new ChunkCoordinate(0, 0, 0));

        Assert.Throws<ArgumentOutOfRangeException>(() => writer.Set(chunk, Chunk.Volume, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => writer.Set(chunk, -1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => writer.Set(chunk, 0, 65_536));
        Assert.Throws<ArgumentException>(() => writer.WriteAll(chunk, new uint[10]));
        Assert.Throws<ArgumentException>(() => writer.WriteAll(chunk, new uint[Chunk.Volume], new ulong[1]));
        Assert.Throws<ArgumentException>(() => chunk.CopyChannel(_wet, new uint[1]));
        Assert.Throws<ArgumentException>(() => chunk.CopyChannel(_wet, new LocalBlockCoordinate(2, 0, 0), new LocalBlockCoordinate(1, 0, 0), new uint[10], 10, 10));
        Assert.Throws<ArgumentException>(() => chunk.CopyChannel(_wet, default, new LocalBlockCoordinate(1, 1, 1), new uint[7], 2, 4));
        Assert.Throws<ArgumentException>(() => chunk.CopyChannel(_wet, default, new LocalBlockCoordinate(1, 1, 1), new uint[8], 1, 4));
    }

    [Fact]
    public void JobsWriteTheirOwnChunksWithoutAllocating()
    {
        using Engine engine = Start();
        Chunk[] chunks = [.. Enumerable.Range(0, 8).Select(x => Grid.Storage.GetOrCreateChunk(new ChunkCoordinate(x, 0, 0)))];
        uint[][] values = [.. Enumerable.Range(0, 2).Select(round => Enumerable.Range(0, Chunk.Volume).Select(i => (uint)(1 + ((i + round) % 60_000))).ToArray())];
        var access = new JobAccess([], [_harness.Owner.Worlds.ChunkAccess]);
        for (int round = 0; round < 2; round++)
        {
            _harness.Owner.Context.Jobs.ScheduleFor(new WriteJob(_writer, chunks, values[round]), chunks.Length, 1, access).Complete();
        }

        foreach (Chunk chunk in chunks) Assert.Equal(values[1][777], chunk.GetChannel(_wet, 777));

        long allocated = -1;
        ulong[] changed = new ulong[512];
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 20; i++) _writer.WriteAll(chunks[0], values[i & 1], changed);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);
    }

    [Fact]
    public void AReplacedBlockTellsTheWriterWhatItsCellHeldBeforeTheNotifications()
    {
        using Engine engine = Start();
        Chunk chunk = Grid.Storage.GetOrCreateChunk(new ChunkCoordinate(0, 0, 0));
        var cell = new BlockCoordinate(1, 0, 0);
        var dry = new BlockCoordinate(2, 0, 0);
        _writer.Set(chunk, 1, 500);

        _harness.Owner.Batches.Place(Grid, default, BlockCause.Hand, [new BlockPlacement(dry, Level(1)), new BlockPlacement(cell, Level(2))]);
        _harness.Tick(engine);

        (BlockCause cause, bool wasReset, ReplacedChannelCell[] cells) = Assert.Single(_replaced);
        Assert.Equal(BlockCause.Hand, cause);
        Assert.True(wasReset);
        Assert.Equal([new ReplacedChannelCell(1, 0, Level(2), 500)], cells);
        Assert.Equal(["replaced", "notified"], _order);

        // What the writer puts back stays.
        Assert.Equal(7u, chunk.GetChannel(_wet, 1));
    }

    [Fact]
    public void ABlockThatChangesStateKeepsTheValueAndTellsTheWriter()
    {
        using Engine engine = Start();
        Chunk chunk = Grid.Storage.GetOrCreateChunk(new ChunkCoordinate(0, 0, 0));
        chunk.SetState(1, Level(1));
        _writer.Set(chunk, 1, 500);
        _writer.Replaced = Note;

        var batch = new BlockBatch { Cause = BlockCause.Command, PreserveData = true };
        batch.Add(new BlockChange(new BlockPosition(Grid.Identifier, 1, 0, 0), Level(1), Level(2)));
        _harness.Owner.Batches.Submit(batch);
        _harness.Tick(engine);

        (_, bool wasReset, ReplacedChannelCell[] cells) = Assert.Single(_replaced);
        Assert.False(wasReset);
        Assert.Equal([new ReplacedChannelCell(1, Level(1), Level(2), 500)], cells);
        Assert.Equal(500u, chunk.GetChannel(_wet, 1));
    }

    [Fact]
    public void AValueWithoutABlockMovesWithASplitAndAMerge()
    {
        using Engine engine = Start();
        ModuleContext context = _harness.Owner.Context;
        IVoxelWorlds worlds = _harness.Owner.Worlds;
        Grid source = worlds.CreateGrid(context, DimensionId.Default);
        Chunk chunk = source.Storage.GetOrCreateChunk(new ChunkCoordinate(0, 0, 0));
        (BlockCoordinate block, BlockCoordinate air, BlockCoordinate left) = (new(1, 0, 0), new(2, 0, 0), new(3, 0, 0));
        chunk.SetState(VoxelCoordinates.ToIndex(block), Level(1));
        foreach (BlockCoordinate cell in new[] { block, air, left }) _writer.Set(chunk, VoxelCoordinates.ToIndex(cell), 100 + (uint)cell.X);
        _writer.Replaced = null;
        var moved = new List<(Grid Grid, int Index)>();
        _writer.Moved = (grid, _, index) => moved.Add((grid, index));

        Grid split = worlds.Split(context, source, [block, air]);
        _harness.Tick(engine);

        Assert.Equal([0u, 0u, 103u], new[] { block, air, left }.Select(cell => Wet(source, cell)));
        Assert.Equal([101u, 102u, 0u], new[] { block, air, left }.Select(cell => Wet(split, cell)));
        Assert.Equal([(source, 2), (split, 2)], moved);

        // The value meets another one, then a free cell.
        Grid target = worlds.CreateGrid(context, DimensionId.Default);
        _writer.Set(split.Storage.GetOrCreateChunk(default), 5, 105);
        _writer.Set(target.Storage.GetOrCreateChunk(default), 6, 9);
        _writer.Set(target.Storage.GetOrCreateChunk(default), 2, 7);
        var lost = new List<(Grid Grid, int Index, uint Value)>();
        _writer.Lost = (grid, _, index, value) => lost.Add((grid, index, value));
        worlds.Merge(context, target, split, 0, new BlockCoordinate(1, 0, 0));
        _harness.Tick(engine);

        Assert.Equal(101u, Wet(target, new BlockCoordinate(2, 0, 0)));
        Assert.Equal(102u, Wet(target, new BlockCoordinate(3, 0, 0)));
        Assert.Equal(9u, Wet(target, new BlockCoordinate(6, 0, 0)));
        Assert.Equal([(target, 2, 7u), (target, 6, 105u)], lost);
        Assert.DoesNotContain(split, worlds.Grids);
    }

    private uint Wet(Grid grid, BlockCoordinate cell) => grid.Storage.GetOrCreateChunk(VoxelCoordinates.ToChunk(cell)).GetChannel(_wet, VoxelCoordinates.ToIndex(cell));

    private Engine Start()
    {
        Engine engine = _harness.Start();
        _harness.Tick(engine, 2);
        _order.Clear();
        _writer.Replaced = (in ReplacedChannelCells cells) =>
        {
            Note(cells);
            Assert.Equal(0u, cells.Chunk.GetChannel(_wet, cells.Cells[0].LocalIndex));
            _writer.Set(cells.Chunk, cells.Cells[0].LocalIndex, 7);
        };
        return engine;
    }

    private void Note(in ReplacedChannelCells cells)
    {
        _order.Add("replaced");
        _replaced.Add((cells.Cause, cells.WasReset, cells.Cells.ToArray()));
    }

    private readonly struct WriteJob(DenseChannelWriter writer, Chunk[] chunks, uint[] values) : IJobFor
    {
        [HotPath]
        public void Execute(int index) => writer.WriteAll(chunks[index], values);
    }
}
