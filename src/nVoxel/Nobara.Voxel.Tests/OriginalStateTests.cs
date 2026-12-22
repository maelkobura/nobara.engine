// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Game;

namespace Nobara.Voxel.Tests;

/// <summary>Cells that hold another state than the one they were saved with, since the context lacks it.</summary>
public sealed class OriginalStateTests : IDisposable
{
    private const string Blocks = """
        <Block><Name>Level</Name><Content><Shape>shape:nobara.cube</Shape><States><Int name="level" min="0" max="99"/></States></Content></Block>
        <Block><Name>Arrow</Name><Content><Orientations>horizontal</Orientations></Content></Block>
        """;

    private readonly VoxelHarness _harness = new() { OwnerResources = LoadingTests.Bundle(Blocks) };

    private IChunkSerialization _serialization = null!;

    public OriginalStateTests() => _harness.ConfigureOwner = probe => _serialization = probe.Context.Resolve<IChunkSerialization>();

    public void Dispose() => _harness.Dispose();

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(20)]
    public void AChunkOfUnknownStatesIsWrittenAgainByteForByte(int levels)
    {
        using Engine engine = Start();
        byte[] written = WriteWithModule(levels);

        using Chunk chunk = ReadWithoutModule(written);

        // Every level but the first is unknown here, and shown as the placeholder.
        Assert.Equal(Level(0), chunk.GetState(levels));
        Assert.Equal(0u, chunk.GetOriginalState(levels));
        Assert.Equal(levels > 1, chunk.HasOriginalStates);
        if (levels > 1)
        {
            Assert.Equal((Placeholder, 1u), (chunk.GetState(1), chunk.GetOriginalState(1)));
            Assert.Equal(2, chunk.Palette.Count - 1);
        }

        Assert.Equal(written, Write(chunk, new AbsentMap(Placeholder)));
    }

    [Fact]
    public void AUniformChunkOfAnUnknownStateIsWrittenAgainByteForByte()
    {
        using Engine engine = Start();
        using var chunk = new Chunk(new ChunkCoordinate(0, 0, 0));
        uint[] states = new uint[Chunk.Volume];
        Array.Fill(states, Level(4));
        chunk.Fill(states, null);
        byte[] written = Write(chunk, new ModuleMap(Level(0)));

        using Chunk read = ReadWithoutModule(written);

        Assert.True(read.Palette.IsUniform);
        Assert.Equal((Placeholder, 4u), (read.GetState(Chunk.Volume - 1), read.GetOriginalState(Chunk.Volume - 1)));
        Assert.Equal(written, Write(read, new AbsentMap(Placeholder)));
    }

    [Fact]
    public void ReplacingTheBlockForgetsItsOriginalState()
    {
        using Engine engine = Start();
        using Chunk chunk = ReadWithoutModule(WriteWithModule(3));

        Assert.True(chunk.SetState(1, 0));
        Assert.True(chunk.SetState(2, Level(0)));
        Assert.True(chunk.SetState(1, Placeholder));

        // A placeholder that somebody places stands for nothing.
        Assert.Equal((0u, 0u), (chunk.GetOriginalState(1), chunk.GetOriginalState(2)));
        Assert.Equal(1u, chunk.GetOriginalState(4));
        using Chunk again = ReadWithoutModule(Write(chunk, new AbsentMap(Placeholder)));
        Assert.Equal((Placeholder, 0u), (again.GetState(1), again.GetOriginalState(1)));
        Assert.Equal((Placeholder, 1u), (again.GetState(4), again.GetOriginalState(4)));
    }

    [Fact]
    public void ClientsReceiveThePlaceholderAlone()
    {
        using Engine engine = Start();
        using Chunk chunk = ReadWithoutModule(WriteWithModule(3));
        var buffer = new ChunkBuffer();

        _serialization.Write(Grid, chunk, buffer, new ChunkWriteOptions(ChunkSections.Channels | ChunkSections.BlockData, ReplicatedOnly: true, States: new AbsentMap(Placeholder)));
        var content = new ChunkContent();

        Assert.True(_serialization.TryRead(buffer.WrittenSpan, content, new ChunkReadOptions(ReplicatedOnly: true), out string? error), error);
        Assert.Equal(Placeholder, content.States[1]);
        Assert.False(content.HasOriginalStates);
        Assert.Empty(content.ChannelList);
    }

    [Fact]
    public void SplitAndMergeMoveTheOriginalStateWithItsBlock()
    {
        using Engine engine = Start();
        ModuleContext context = _harness.Owner.Context;
        Grid source = _harness.Owner.Worlds.CreateGrid(context, DimensionId.Default);
        Grid destination = _harness.Owner.Worlds.CreateGrid(context, DimensionId.Default);
        var position = new BlockCoordinate(1, 0, 0);
        _harness.Owner.Batches.Place(source, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(position, Placeholder)]);
        _harness.Tick(engine);
        Chunk chunk = source.Storage.GetOrCreateChunk(new ChunkCoordinate(0, 0, 0));
        chunk.ReplaceMetadata(ContentWithOriginal(VoxelCoordinates.ToIndex(position), 7));
        Assert.Equal(7u, chunk.GetOriginalState(VoxelCoordinates.ToIndex(position)));

        Grid split = _harness.Owner.Worlds.Split(context, source, [position]);
        _harness.Tick(engine);
        Assert.Equal(0u, chunk.GetOriginalState(VoxelCoordinates.ToIndex(position)));
        Assert.Equal(7u, OriginalAt(split, position));

        _harness.Owner.Worlds.Merge(context, destination, split, 1, new BlockCoordinate(2, 0, 3));
        _harness.Tick(engine);
        Assert.Equal(7u, OriginalAt(destination, new BlockCoordinate(2, 0, 4)));
    }

    [Fact]
    public void WritingOriginalStatesAllocatesNothing()
    {
        using Engine engine = Start();
        using Chunk chunk = ReadWithoutModule(WriteWithModule(20));
        var buffer = new ChunkBuffer();
        var options = new ChunkWriteOptions(ChunkSections.All, States: new AbsentMap(Placeholder));
        _serialization.Write(Grid, chunk, buffer, options);

        // The runtime may allocate now and then on this thread, such as while it compiles methods again: a round without allocation must come.
        long allocated = -1;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 20; i++)
            {
                buffer.Clear();
                _serialization.Write(Grid, chunk, buffer, options);
            }

            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);
    }

    [Fact]
    public void ReadingAndBreakingPlaceholdersAllocatesNothing()
    {
        using Engine engine = Start();
        byte[] written = WriteWithModule(20);
        long allocated = -1;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            using Chunk chunk = ReadWithoutModule(written);
            int found = 0;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int cell = 0; cell < 1000; cell++)
            {
                if (chunk.GetState(cell) != Placeholder || chunk.GetOriginalState(cell) == 0) continue;
                found++;
                chunk.ApplyState(cell, 0, natural: null);
            }

            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(950, found);
        }

        Assert.Equal(0, allocated);
    }

    [Fact]
    public void AMergeThatTurnsTheBlockForgetsItsOriginalState()
    {
        using Engine engine = Start();
        ModuleContext context = _harness.Owner.Context;
        Grid absorbed = _harness.Owner.Worlds.CreateGrid(context, DimensionId.Default);
        Grid target = _harness.Owner.Worlds.CreateGrid(context, DimensionId.Default);
        Assert.True(_harness.Owner.Blocks.TryParseState("block:example.loading.arrow[orientation=north]", out uint north));
        _harness.Owner.Batches.Place(absorbed, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(new BlockCoordinate(0, 0, 0), north)]);
        _harness.Tick(engine);
        absorbed.Storage.GetOrCreateChunk(new ChunkCoordinate(0, 0, 0)).ReplaceMetadata(ContentWithOriginal(0, 7));

        _harness.Owner.Worlds.Merge(context, target, absorbed, 1, new BlockCoordinate(0, 0, 0));
        _harness.Tick(engine);

        uint turned = target.GetBlock(new BlockCoordinate(0, 0, 0));
        Assert.NotEqual(north, turned);
        Assert.NotEqual(0u, turned);
        Assert.Equal(0u, OriginalAt(target, new BlockCoordinate(0, 0, 0)));
    }

    [Fact]
    public void AnIdentifierKeepsItsNumberUntilTheNumbersRunOut()
    {
        var originals = new OriginalStates();
        Assert.True(originals.TryAdd("block:example.gone.lamp[lit=true]", out uint lamp));
        Assert.True(originals.TryAdd("block:example.gone.anvil", out uint anvil));
        Assert.True(originals.TryAdd("block:example.gone.lamp[lit=true]", out uint again));

        Assert.Equal((1u, 2u, 1u), (lamp, anvil, again));
        Assert.Equal("block:example.gone.anvil", originals.GetIdentifier(anvil));
        Assert.Throws<ArgumentOutOfRangeException>(() => originals.GetIdentifier(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => originals.GetIdentifier(3));

        for (int i = 3; i <= ushort.MaxValue; i++) Assert.True(originals.TryAdd($"block:example.gone.b{i}", out _));
        Assert.False(originals.TryAdd("block:example.gone.last", out uint none));
        Assert.Equal(0u, none);
        Assert.True(originals.TryAdd("block:example.gone.anvil", out _));
    }

    private Grid Grid => _harness.Owner.CreatedGrids[0];

    private uint Placeholder => _harness.Owner.Blocks.Placeholder.DefaultState;

    private Engine Start()
    {
        Engine engine = _harness.Start();
        _harness.Tick(engine, 2);
        return engine;
    }

    private uint Level(uint level) => _harness.Owner.Blocks.Get("block:example.loading.level").FirstState + level;

    // Cells that take each level in turn, in the order that a save gives back.
    private byte[] WriteWithModule(int levels)
    {
        using var chunk = new Chunk(new ChunkCoordinate(0, 0, 0));
        uint[] states = new uint[Chunk.Volume];
        for (int i = 0; i < 1000; i++) states[i] = Level((uint)(i % levels));
        chunk.Fill(states, null);
        return Write(chunk, new ModuleMap(Level(0)));
    }

    private byte[] Write(Chunk chunk, IChunkStateMap states)
    {
        var buffer = new ChunkBuffer();
        _serialization.Write(Grid, chunk, buffer, new ChunkWriteOptions(ChunkSections.Natural | ChunkSections.Channels | ChunkSections.BlockData, States: states));
        return buffer.WrittenSpan.ToArray();
    }

    private Chunk ReadWithoutModule(byte[] written)
    {
        var content = new ChunkContent();
        Assert.True(_serialization.TryRead(written, content, new ChunkReadOptions(States: new AbsentMap(Placeholder), KeepUnknown: true), out string? error), error);
        var chunk = new Chunk(new ChunkCoordinate(0, 0, 0));
        chunk.Fill(content.States, null);
        chunk.ReplaceMetadata(content);
        chunk.SetVersion(content.Version ?? 0);
        return chunk;
    }

    private static ChunkContent ContentWithOriginal(int cell, uint original)
    {
        var content = new ChunkContent();
        content.GetOriginalWords()[cell >> 2] |= (ulong)original << ((cell & 3) * 16);
        Assert.Equal(original, content.GetOriginalState(cell));
        return content;
    }

    private static uint OriginalAt(Grid grid, BlockCoordinate position)
    {
        Assert.True(grid.Storage.TryGetChunk(new ChunkCoordinate(0, 0, 0), out Chunk? chunk));
        return chunk!.GetOriginalState(VoxelCoordinates.ToIndex(position));
    }

    private const uint Written = 1_000_000;

    /// <summary>The identities where the module is there: each level above 0 has a written value of its own.</summary>
    private sealed class ModuleMap(uint firstLevel) : IChunkStateMap
    {
        public uint ToStored(uint state) => state > firstLevel ? Written + (state - firstLevel) : state;

        public bool TryToLocal(uint stored, out uint state) => throw new NotSupportedException();
    }

    /// <summary>The identities where the levels above 0 do not exist.</summary>
    private sealed class AbsentMap(uint placeholder) : IChunkStateMap
    {
        public uint ToStored(uint state) => state;

        public uint ToStoredOriginal(uint original, uint state) => Written + original;

        public bool TryToLocal(uint stored, out uint state)
        {
            state = stored > Written ? placeholder : stored;
            return true;
        }

        public uint GetOriginal(uint stored) => stored > Written ? stored - Written : 0;
    }
}
