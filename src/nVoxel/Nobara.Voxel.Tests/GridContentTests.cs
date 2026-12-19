// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;

namespace Nobara.Voxel.Tests;

/// <summary>A grid created with all of its chunks at once.</summary>
public sealed class GridContentTests : IDisposable
{
    private const string Blocks = """
        <Block><Name>Stone</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block>
        """;

    private static readonly DenseChannelDefinition Wetness = new("example.wetness", DenseChannelBits.Eight, 4);
    private static readonly BlockDataType<int> Label = new(
        "example.number",
        static (value, writer) =>
        {
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(writer.GetSpan(4), value);
            writer.Advance(4);
        },
        static source => System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(source));

    private readonly VoxelHarness _harness = new() { OwnerResources = LoadingTests.Bundle(Blocks) };

    private Probe Probe => _harness.Owner;

    private uint Stone => Probe.Blocks.Get("block:example.loading.stone").DefaultState;

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void AGridIsCreatedWithAllItsChunksBeforeAnyoneHearsOfIt()
    {
        var seen = new List<(string What, ChunkCoordinate Chunk, int Chunks, int Changes)>();
        _harness.ConfigureOwner = probe =>
        {
            probe.Batches.Subscribe(probe.Context, n => seen.Add((n.Cause.ToString()!, n.Chunk, n.Grid.Storage.ChunkCount, n.Changes.Count)));
            probe.Loading.SubscribeResidency(probe.Context, c => seen.Add((c.Kind.ToString(), c.Chunk, c.Grid.Storage.ChunkCount, 0)));
        };
        using Engine engine = Start();
        var left = new ChunkCoordinate(-1, 0, 0);
        var right = new ChunkCoordinate(3, 2, 1);
        var transform = new WorldTransform(WorldPosition.FromBlocks(1_000_000_000, 5, -1_000_000_000), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1), Vector3.One);

        // One content serves every chunk, in a job as here.
        using var chunks = new GridContent();
        var content = new ChunkContent { Version = 41 };
        content.States[7] = Stone;
        content.States[9] = Stone;
        content.SetChannel(Wetness, 7, 200);
        content.AddBlockData(Label, 9, 1234);
        content.AddScheduledTick(7, Probe.Time.GetClock(DimensionId.Default) + 50);
        chunks.Add(left, content);
        content.Clear();
        content.States.Fill(Stone);
        chunks.Add(right, content);
        Assert.Equal(2, chunks.ChunkCount);
        Assert.Throws<ArgumentException>(() => chunks.Add(right, content));
        seen.Clear();

        Grid grid = Probe.Worlds.CreateGrid(Probe.Context, DimensionId.Default, new GridOptions { Transform = transform }, chunks);

        Assert.Equal(transform, grid.Transform);
        Assert.Equal(GridResidency.Kept, grid.Residency);
        Assert.True(grid.Storage.TryGetChunk(left, out Chunk? first));
        Assert.Equal((41u, Stone, 0u), (first!.Version, first.GetState(7), first.GetState(8)));
        Assert.Equal((200u, 4u), (first.GetChannel(Wetness, 7), first.GetChannel(Wetness, 8)));
        Assert.Equal(1234, first.GetBlockData(Label, 9));
        Assert.Equal(1, Probe.Ticks.CountScheduled(grid, left));
        Assert.Equal(Stone, grid.GetBlock(VoxelCoordinates.ToBlock(right, new LocalBlockCoordinate(31, 31, 31))));
        Assert.Equal(
            [
                (BlockCause.Generation.ToString()!, left, 2, 2),
                ("Loaded", left, 2, 0),
                (BlockCause.Generation.ToString()!, right, 2, Chunk.Volume),
                ("Loaded", right, 2, 0),
            ],
            seen);

        // It lives as any other grid: its chunks change through batches, and leave with it.
        Probe.Batches.Break(grid, BlockActor.OfCommand("test"), BlockCause.Command, [VoxelCoordinates.ToBlock(left, new LocalBlockCoordinate(7, 0, 0))]);
        _harness.Tick(engine, 2);
        Assert.Equal((0u, 4u), (first.GetState(7), first.GetChannel(Wetness, 7)));
        seen.Clear();
        Probe.Worlds.Destroy(Probe.Context, grid);
        Assert.Equal(2, seen.Count(s => s.What == "Unloading"));
        Assert.Throws<InvalidOperationException>(() => Probe.Worlds.CreateGrid(Probe.Context, DimensionId.Default, new GridOptions(), chunks));

    }

    [Fact]
    public void AContentThatDoesNotFitLeavesNoGridBehind()
    {
        using Engine engine = Start();
        int grids = Probe.Worlds.Grids.Count;
        using var chunks = new GridContent();
        chunks.Add(new ChunkCoordinate(1, 0, 0), new ChunkContent());
        var bounds = new GridBounds(new BlockCoordinate(0, 0, 0), new BlockCoordinate(31, 31, 31));

        Assert.Throws<ArgumentException>(() => Create(new GridOptions { Bounds = bounds }));
        Assert.Throws<ArgumentException>(() => Create(new GridOptions { IsTerrain = true }));
        Assert.Throws<ArgumentException>(() => Create(new GridOptions { Residency = GridResidency.Tickets }));
        var refused = new ChunkContent();
        refused.Refuse("damaged");
        Assert.Throws<ArgumentException>(() => chunks.Add(new ChunkCoordinate(2, 0, 0), refused));
        Assert.Equal(grids, Probe.Worlds.Grids.Count);

        // The content is still whole: a grid that it fits takes it.
        Grid grid = Create(new GridOptions());
        Assert.Equal(1, grid.Storage.ChunkCount);
        Probe.Worlds.Destroy(Probe.Context, grid);

        Grid Create(GridOptions options) => Probe.Worlds.CreateGrid(Probe.Context, DimensionId.Default, options, chunks);
    }

    [Fact]
    public void AChunkTellsWhetherItHoldsSomething()
    {
        using var chunk = new Chunk(new ChunkCoordinate(0, 0, 0));
        Assert.Equal((false, true), (chunk.HasBlocks(), chunk.IsEmpty()));
        chunk.SetState(100, 3);
        Assert.Equal((true, false), (chunk.HasBlocks(), chunk.IsEmpty()));
        chunk.SetState(100, 0);
        Assert.Equal((false, true), (chunk.HasBlocks(), chunk.IsEmpty()));

        // A cell of air may hold a value of a channel, such as a fluid.
        chunk.SetChannel(Wetness, 5, 9);
        Assert.Equal((false, false), (chunk.HasBlocks(), chunk.IsEmpty()));
        chunk.SetChannel(Wetness, 5, Wetness.DefaultValue);
        Assert.True(chunk.IsEmpty());
        chunk.SetBlockData(Label, 5, 1);
        Assert.False(chunk.IsEmpty());
    }

    private Engine Start()
    {
        Engine engine = _harness.Start();
        _harness.Tick(engine, 2);
        return engine;
    }
}
