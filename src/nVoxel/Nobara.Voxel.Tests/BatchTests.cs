// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;
using System.Diagnostics;
using System.Numerics;
using Google.Protobuf;
using Nobara.Blocks;
using Nobara.Blocks.Build;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Items.Build;
using Nobara.Items;
using ItemBlockFace = Nobara.Items.BlockFace;
using Nobara.ResourceCompiler;
using Nobara.ResourceCompiler.Nof;
using F = Nobara.Formats;
using Xunit.Abstractions;

namespace Nobara.Voxel.Tests;

public sealed class BatchTests : IDisposable
{
    private const string ModuleId = VoxelHarness.OwnerId;
    private readonly VoxelHarness _harness = new();
    private readonly ITestOutputHelper _output;

    public BatchTests(ITestOutputHelper output) => _output = output;

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void PlaceAndBreakApplyOnTheWorldTickAndDetachData()
    {
        var data = new BlockDataType<int>("example.batches.value", static (value, writer) =>
        {
            BitConverter.TryWriteBytes(writer.GetSpan(sizeof(int)), value);
            writer.Advance(sizeof(int));
        }, static bytes => BitConverter.ToInt32(bytes));
        var other = new BlockDataType<int>("example.batches.other", static (_, _) => { }, static _ => 0);
        var hooks = new List<string>();
        var notifications = new List<VoxelBatchNotification>();
        var ofData = new List<VoxelBatchNotification>();
        var ofOther = new List<VoxelBatchNotification>();
        _harness.OwnerResources = Bundle("<Block><Name>Cube</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block>");
        _harness.ConfigureOwner = probe =>
        {
            BlockType type = probe.Blocks.Get("block:example.batches.cube");
            probe.Hooks.Subscribe(probe.Context, probe.Hooks.Placing, type, new BatchRecorder(hooks, "placing"));
            probe.Hooks.Subscribe(probe.Context, probe.Hooks.Placed, type, new BatchRecorder(hooks, "placed"));
            probe.Hooks.Subscribe(probe.Context, probe.Hooks.Breaking, type, new BatchRecorder(hooks, "breaking"));
            probe.Hooks.Subscribe(probe.Context, probe.Hooks.Broken, type, new BatchRecorder(hooks, "broken"));
            probe.Batches.Subscribe(probe.Context, notifications.Add);
            probe.Batches.Subscribe(probe.Context, ofData.Add, dataType: data);
            probe.Batches.Subscribe(probe.Context, ofOther.Add, dataType: other);
        };

        using Engine engine = _harness.Start();
        _harness.Tick(engine, 2);
        Grid grid = _harness.Owner.CreatedGrids[0];
        BlockType cube = _harness.Owner.Blocks.Get("block:example.batches.cube");
        var position = new BlockCoordinate(0, 0, 0);
        VoxelBatchHandle placement = _harness.Owner.Batches.Place(grid, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(position, cube.DefaultState)]);

        Assert.False(placement.IsCompleted);
        Assert.Equal(_harness.Owner.Blocks.Air.DefaultState, grid.GetBlock(position));

        _harness.Tick(engine);

        Assert.True(placement.IsCompleted);
        Assert.Equal(cube.DefaultState, grid.GetBlock(position));
        Assert.Equal(["placing", "placed"], hooks);

        Chunk chunk = grid.Storage.GetOrCreateChunk(new ChunkCoordinate(0, 0, 0));
        int localIndex = VoxelCoordinates.ToIndex(position);
        chunk.SetBlockData(data, localIndex, 42);
        VoxelBatchHandle breaking = _harness.Owner.Batches.Break(grid, BlockActor.OfCommand("test"), BlockCause.Damage, [position]);
        _harness.Tick(engine);

        Assert.True(breaking.IsCompleted);
        Assert.Equal(_harness.Owner.Blocks.Air.DefaultState, grid.GetBlock(position));
        Assert.Equal(0, chunk.GetBlockData(data, localIndex));
        Assert.Equal(["placing", "placed", "breaking", "broken"], hooks);
        Assert.Equal(2, notifications.Count);
        VoxelBlockChange change = Assert.Single(notifications[1].Changes);
        Assert.Equal(cube.DefaultState, change.OldState);
        Assert.Equal(_harness.Owner.Blocks.Air.DefaultState, change.NewState);
        Assert.NotNull(change.RemovedData);
        Assert.Equal(42, Assert.IsType<int>(Assert.Single(change.RemovedData!.Values).Value));
        Assert.Equal([false, true], notifications.Select(notification => notification.HasRemovedData));

        // A subscription that chooses a data type is told of the removals of that type only.
        Assert.Equal([false, true], ofData.Select(notification => notification.HasRemovedData));
        Assert.Equal([false, false], ofOther.Select(notification => notification.HasRemovedData));
    }

    [Fact]
    public void NeighborChangesRunOnTheFollowingTickWithoutCascading()
    {
        _harness.OwnerResources = Bundle("<Block><Name>Cube</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block>");
        CascadingNeighbor? neighbor = null;
        _harness.ConfigureOwner = probe =>
        {
            BlockType type = probe.Blocks.Get("block:example.batches.cube");
            neighbor = new CascadingNeighbor(probe.Batches, type.DefaultState);
            probe.Hooks.Subscribe(probe.Context, probe.Hooks.NeighborChanged, type, neighbor);
        };

        using Engine engine = _harness.Start();
        _harness.Tick(engine, 2);
        Grid grid = _harness.Owner.CreatedGrids[0];
        BlockType cube = _harness.Owner.Blocks.Get("block:example.batches.cube");
        neighbor!.Grid = grid;
        var first = new BlockCoordinate(0, 0, 0);
        var second = new BlockCoordinate(1, 0, 0);
        _harness.Owner.Batches.Place(grid, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(first, cube.DefaultState)]);
        _harness.Tick(engine);
        _harness.Owner.Batches.Place(grid, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(second, cube.DefaultState)]);
        _harness.Tick(engine);

        Assert.Equal(0, neighbor.Calls);

        _harness.Tick(engine);

        Assert.Equal(1, neighbor.Calls);
        Assert.Equal(cube.DefaultState, neighbor.State);
        Assert.Equal(_harness.Owner.Blocks.Air.DefaultState, grid.GetBlock(new BlockCoordinate(2, 0, 0)));

        _harness.Tick(engine);

        Assert.Equal(cube.DefaultState, grid.GetBlock(new BlockCoordinate(2, 0, 0)));
    }

    [Fact]
    public void MultiBlockPlacementAndBreakAreAtomic()
    {
        _harness.OwnerResources = Bundle("<Block><Name>Door</Name><Content><Shape>shape:nobara.cube</Shape><Footprint><Cell x=\"1\"/></Footprint></Content></Block>");
        _harness.ConfigureOwner = probe => { };
        using Engine engine = _harness.Start();
        _harness.Tick(engine, 2);
        Grid grid = _harness.Owner.CreatedGrids[0];
        BlockType door = _harness.Owner.Blocks.Get("block:example.batches.door");
        var origin = new BlockCoordinate(0, 0, 0);
        _harness.Owner.Batches.Place(grid, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(origin, door.DefaultState)]);
        _harness.Tick(engine);

        Assert.NotEqual(_harness.Owner.Blocks.Air.DefaultState, grid.GetBlock(origin));
        Assert.NotEqual(_harness.Owner.Blocks.Air.DefaultState, grid.GetBlock(new BlockCoordinate(1, 0, 0)));

        _harness.Owner.Batches.Break(grid, BlockActor.OfCommand("test"), BlockCause.Damage, [origin]);
        _harness.Tick(engine);

        Assert.Equal(_harness.Owner.Blocks.Air.DefaultState, grid.GetBlock(origin));
        Assert.Equal(_harness.Owner.Blocks.Air.DefaultState, grid.GetBlock(new BlockCoordinate(1, 0, 0)));
    }

    [Fact]
    public void ABeforeHookCanCancelTheWholeBatch()
    {
        _harness.OwnerResources = Bundle("<Block><Name>Cube</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block>");
        _harness.ConfigureOwner = probe =>
        {
            BlockType type = probe.Blocks.Get("block:example.batches.cube");
            probe.Hooks.Subscribe(probe.Context, probe.Hooks.Placing, type, new CancellingBatch());
        };
        using Engine engine = _harness.Start();
        _harness.Tick(engine, 2);
        Grid grid = _harness.Owner.CreatedGrids[0];
        BlockType cube = _harness.Owner.Blocks.Get("block:example.batches.cube");
        var position = new BlockCoordinate(0, 0, 0);

        VoxelBatchHandle handle = _harness.Owner.Batches.Place(grid, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(position, cube.DefaultState)]);
        _harness.Tick(engine);

        Assert.True(handle.IsCompleted);
        Assert.True(handle.IsCancelled);
        Assert.Equal(_harness.Owner.Blocks.Air.DefaultState, grid.GetBlock(position));
    }

    [Fact]
    public void ABatchWritesInTheGridOfItsIdentifierWhenAnotherGridHasThatEntityIndex()
    {
        _harness.OwnerResources = Bundle("<Block><Name>Cube</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block>");
        using Engine engine = _harness.Start();
        _harness.Tick(engine, 2);
        Probe owner = _harness.Owner;
        BlockType cube = owner.Blocks.Get("block:example.batches.cube");
        Assert.True(owner.Context.Resolve<IEntityWorlds>().TryGet(DimensionId.Default, out EntityWorld? world));

        // Entities that are not grids put the entity indices of the next grids ahead of their identifiers.
        for (int i = 0; i < 4; i++)
        {
            world!.Create();
        }

        Grid first = owner.Worlds.CreateGrid(owner.Context, DimensionId.Default);
        Grid? second = null;
        for (int i = 0; i < 16 && second is null; i++)
        {
            Grid grid = owner.Worlds.CreateGrid(owner.Context, DimensionId.Default);
            second = grid.Identifier == (ulong)first.Entity.Index ? grid : null;
        }

        Assert.NotNull(second);
        var position = new BlockCoordinate(0, 0, 0);
        VoxelBatchHandle handle = owner.Batches.Place(second, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(position, cube.DefaultState)]);
        _harness.Tick(engine);

        Assert.True(handle.IsCompleted);
        Assert.Equal(cube.DefaultState, second.GetBlock(position));
        Assert.Equal(owner.Blocks.Air.DefaultState, first.GetBlock(position));
    }

    [Fact]
    public void FiftyThousandCellsAcrossThirtyChunksProduceThirtyNotifications()
    {
        _harness.OwnerResources = Bundle("<Block><Name>Cube</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block>");
        var notifications = new List<VoxelBatchNotification>();
        _harness.ConfigureOwner = probe => probe.Batches.Subscribe(probe.Context, notifications.Add);
        using Engine engine = _harness.Start();
        _harness.Tick(engine, 2);
        Grid grid = _harness.Owner.Worlds.CreateGrid(_harness.Owner.Context, DimensionId.Default);
        BlockType cube = _harness.Owner.Blocks.Get("block:example.batches.cube");
        var placements = new BlockPlacement[50_000];
        for (int i = 0; i < placements.Length; i++)
        {
            int local = i / 30;
            int chunk = i % 30;
            placements[i] = new BlockPlacement(new BlockCoordinate(chunk * 32 + (local & 31), local >> 10, (local >> 5) & 31), cube.DefaultState);
        }

        VoxelBatchHandle handle = _harness.Owner.Batches.Place(grid, BlockActor.OfCommand("bulk"), BlockCause.Generation, placements);
        Stopwatch stopwatch = Stopwatch.StartNew();
        _harness.Tick(engine);
        stopwatch.Stop();
        _output.WriteLine($"Applied 50,000 cells across 30 chunks in {stopwatch.Elapsed.TotalMilliseconds:F2} ms.");

        Assert.True(handle.IsCompleted);
        Assert.Equal(30, notifications.Count);
        Assert.Equal(50_000, notifications.Sum(notification => notification.Changes.Count));
    }

    [Fact]
    public void SplitAndMergeKeepMetadataAndRotateItWithTheBlock()
    {
        var data = new BlockDataType<Vector2>("example.batches.vector", static (value, writer) =>
        {
            BitConverter.TryWriteBytes(writer.GetSpan(sizeof(float)), value.X);
            writer.Advance(sizeof(float));
        }, static bytes => new Vector2(BitConverter.ToSingle(bytes)), value => new Vector2(-value.Y, value.X));
        _harness.OwnerResources = Bundle("<Block><Name>Turnable</Name><Content><Shape>shape:nobara.cube</Shape><Orientations>horizontal</Orientations></Content></Block>");
        using Engine engine = _harness.Start();
        _harness.Tick(engine, 2);
        Grid source = _harness.Owner.Worlds.CreateGrid(_harness.Owner.Context, DimensionId.Default);
        Grid destination = _harness.Owner.Worlds.CreateGrid(_harness.Owner.Context, DimensionId.Default);
        BlockType type = _harness.Owner.Blocks.Get("block:example.batches.turnable");
        StateProperty orientation = type.GetProperty("orientation");
        uint state = _harness.Owner.Blocks.With(type.DefaultState, orientation, orientation.IndexOf("east"));
        var sourcePosition = new BlockCoordinate(1, 0, 0);
        _harness.Owner.Batches.Place(source, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(sourcePosition, state)]);
        _harness.Tick(engine);
        Chunk sourceChunk = source.Storage.GetOrCreateChunk(new ChunkCoordinate(0, 0, 0));
        sourceChunk.SetBlockData(data, VoxelCoordinates.ToIndex(sourcePosition), new Vector2(1, 0));

        Grid split = _harness.Owner.Worlds.Split(_harness.Owner.Context, source, [sourcePosition]);
        Assert.Equal((true, true, false), (_harness.Owner.Batches.HasPending(source), _harness.Owner.Batches.HasPending(split), _harness.Owner.Batches.HasPending(destination)));
        _harness.Tick(engine);
        Assert.Equal((false, false), (_harness.Owner.Batches.HasPending(source), _harness.Owner.Batches.HasPending(split)));
        Assert.Equal(_harness.Owner.Blocks.Air.DefaultState, source.GetBlock(sourcePosition));
        Assert.Equal(state, split.GetBlock(sourcePosition));
        Chunk splitChunk = split.Storage.GetOrCreateChunk(new ChunkCoordinate(0, 0, 0));
        Assert.Equal(new Vector2(1, 0), splitChunk.GetBlockData(data, VoxelCoordinates.ToIndex(sourcePosition)));

        _harness.Owner.Worlds.Merge(_harness.Owner.Context, destination, split, 1, new BlockCoordinate(2, 0, 3));
        _harness.Tick(engine);
        var destinationPosition = new BlockCoordinate(2, 0, 4);
        Assert.Equal(BlockRotation.RotateState(_harness.Owner.Blocks, state, 1), destination.GetBlock(destinationPosition));
        Chunk destinationChunk = destination.Storage.GetOrCreateChunk(new ChunkCoordinate(0, 0, 0));
        Assert.Equal(new Vector2(0, 1), destinationChunk.GetBlockData(data, VoxelCoordinates.ToIndex(destinationPosition)));
        Assert.DoesNotContain(split, _harness.Owner.Worlds.Grids);
    }

    [Fact]
    public void ARefusedMergeLeavesNoDataInTheTarget()
    {
        var data = new BlockDataType<object>("example.batches.box", static (_, _) => { }, static _ => new object());
        _harness.OwnerResources = Bundle("<Block><Name>Cube</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block>");
        using Engine engine = _harness.Start();
        _harness.Tick(engine, 2);
        ModuleContext context = _harness.Owner.Context;
        Grid target = _harness.Owner.Worlds.CreateGrid(context, DimensionId.Default);
        Grid absorbed = _harness.Owner.Worlds.CreateGrid(context, DimensionId.Default);
        uint cube = _harness.Owner.Blocks.Get("block:example.batches.cube").DefaultState;
        (BlockCoordinate free, BlockCoordinate taken) = (new(0, 0, 0), new(1, 0, 0));
        _harness.Owner.Batches.Place(target, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(taken, cube)]);
        _harness.Owner.Batches.Place(absorbed, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(free, cube), new BlockPlacement(taken, cube)]);
        _harness.Tick(engine);
        absorbed.Storage.GetOrCreateChunk(default).SetBlockData(data, VoxelCoordinates.ToIndex(free), new object());

        Assert.Throws<InvalidOperationException>(() => _harness.Owner.Worlds.Merge(context, target, absorbed, 0, default));

        Assert.False(target.Storage.GetOrCreateChunk(default).TryGetBlockDataValue(data, VoxelCoordinates.ToIndex(free), out _));
    }

    [Fact]
    public void SplitPreservesTheNaturalChannel()
    {
        _harness.OwnerResources = Bundle("<Block><Name>Cube</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block>");
        using Engine engine = _harness.Start();
        _harness.Tick(engine, 2);
        Grid source = _harness.Owner.Worlds.CreateGrid(_harness.Owner.Context, DimensionId.Default);
        BlockType type = _harness.Owner.Blocks.Get("block:example.batches.cube");
        var position = new BlockCoordinate(0, 0, 0);
        _harness.Owner.Batches.Place(source, BlockActor.OfCommand("generator"), BlockCause.Generation, [new BlockPlacement(position, type.DefaultState)]);
        _harness.Tick(engine);

        Chunk sourceChunk = source.Storage.GetOrCreateChunk(new ChunkCoordinate(0, 0, 0));
        int localIndex = VoxelCoordinates.ToIndex(position);
        Assert.True(sourceChunk.IsNatural(localIndex));

        Grid split = _harness.Owner.Worlds.Split(_harness.Owner.Context, source, [position]);
        _harness.Tick(engine);

        Chunk splitChunk = split.Storage.GetOrCreateChunk(new ChunkCoordinate(0, 0, 0));
        Assert.True(splitChunk.IsNatural(localIndex));
        Assert.False(sourceChunk.IsNatural(localIndex));
    }

    [Fact]
    public void PlaceableItemUsesTheTargetFaceForPositionAndOrientation()
    {
        _harness.OwnerResources = Bundle("<Block><Name>Orientable</Name><Content><Shape>shape:nobara.cube</Shape><Orientations>horizontal</Orientations><CreateItem/></Content></Block>");
        using Engine engine = _harness.Start();
        _harness.Tick(engine, 2);
        Grid grid = _harness.Owner.CreatedGrids[0];
        BlockType type = _harness.Owner.Blocks.Get("block:example.batches.orientable");
        ItemType item = _harness.Owner.Items.Get("item:example.batches.orientable");
        UseOutcome outcome = _harness.Owner.Usage.UseItem(
            new ItemActor(42, DimensionId.Default),
            new ItemStackView(item),
            _harness.Owner.Usage.UseOnBlock,
            UseTarget.OnBlock(grid.Identifier, 0, 0, 0, ItemBlockFace.East));

        Assert.Equal(UseOutcome.Handled, outcome);
        _harness.Tick(engine);

        StateProperty orientation = type.GetProperty("orientation");
        uint placed = grid.GetBlock(new BlockCoordinate(1, 0, 0));
        Assert.Equal(orientation.IndexOf("east"), _harness.Owner.Blocks.GetValue(placed, orientation));
    }

    [Theory]
    [InlineData(0, 0f, -1f, -1f, "south")]
    [InlineData(0, 1f, -1f, 0.2f, "west")]
    [InlineData(0, 0f, -1f, 0f, "north")]
    [InlineData(0, 0f, 0f, 0f, "north")]
    [InlineData(2, 0f, -1f, -1f, "south")]
    public void APlaceableHorizontalBlockOnATopFaceFacesTheActor(int gridIndex, float x, float y, float z, string expected)
    {
        // Grid 2 is turned by 30 degrees: the direction is given in the frame of the grid, then turned into the world.
        _harness.OwnerResources = Bundle("<Block><Name>Furnace</Name><Content><Shape>shape:nobara.cube</Shape><Orientations>horizontal</Orientations><CreateItem/></Content></Block>");
        using Engine engine = _harness.Start();
        _harness.Tick(engine, 2);
        Grid grid = _harness.Owner.CreatedGrids[gridIndex];
        BlockType type = _harness.Owner.Blocks.Get("block:example.batches.furnace");
        ItemType item = _harness.Owner.Items.Get("item:example.batches.furnace");
        Vector3 direction = Vector3.Transform(new Vector3(x, y, z), grid.Transform.Rotation);

        UseOutcome outcome = _harness.Owner.Usage.UseItem(new ItemActor(42, DimensionId.Default), new ItemStackView(item), _harness.Owner.Usage.UseOnBlock, UseTarget.OnBlock(grid.Identifier, 0, 0, 0, ItemBlockFace.Up, direction));
        _harness.Tick(engine);

        Assert.Equal(UseOutcome.Handled, outcome);
        StateProperty orientation = type.GetProperty("orientation");
        Assert.Equal(orientation.IndexOf(expected), _harness.Owner.Blocks.GetValue(grid.GetBlock(new BlockCoordinate(0, 1, 0)), orientation));
    }

    [Theory]
    [InlineData("horizontal", "east")]
    [InlineData("facing", "down")]
    public void APlaceableBlockOnABottomFaceUsesTheDirectionOnlyWhenHorizontal(string orientations, string expected)
    {
        // The ray goes up and toward -X: a horizontal block turns east, toward the actor; a facing block takes the face.
        _harness.OwnerResources = Bundle($"<Block><Name>Turned</Name><Content><Shape>shape:nobara.cube</Shape><Orientations>{orientations}</Orientations><CreateItem/></Content></Block>");
        using Engine engine = _harness.Start();
        _harness.Tick(engine, 2);
        Grid grid = _harness.Owner.CreatedGrids[0];
        BlockType type = _harness.Owner.Blocks.Get("block:example.batches.turned");
        ItemType item = _harness.Owner.Items.Get("item:example.batches.turned");

        _harness.Owner.Usage.UseItem(new ItemActor(42, DimensionId.Default), new ItemStackView(item), _harness.Owner.Usage.UseOnBlock, UseTarget.OnBlock(grid.Identifier, 0, 0, 0, ItemBlockFace.Down, new Vector3(-1, 1, 0)));
        _harness.Tick(engine);

        StateProperty orientation = type.GetProperty("orientation");
        Assert.Equal(orientation.IndexOf(expected), _harness.Owner.Blocks.GetValue(grid.GetBlock(new BlockCoordinate(0, -1, 0)), orientation));
    }

    [Theory]
    [InlineData(2, ItemBlockFace.East)]
    [InlineData(0, ItemBlockFace.Up)]
    public void PlaceableItemPassesOnACellThatCannotTakeTheBlock(int x, ItemBlockFace face)
    {
        // The grid spans -2 to 2: (3, 0, 0) is outside it; (0, 1, 0) is taken.
        _harness.OwnerResources = Bundle("<Block><Name>Cube</Name><Content><Shape>shape:nobara.cube</Shape><CreateItem/></Content></Block>");
        using Engine engine = _harness.Start();
        _harness.Tick(engine, 2);
        Grid grid = _harness.Owner.CreatedGrids[0];
        BlockType cube = _harness.Owner.Blocks.Get("block:example.batches.cube");
        ItemType item = _harness.Owner.Items.Get("item:example.batches.cube");
        _harness.Owner.Batches.Place(grid, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(new BlockCoordinate(x, 0, 0), cube.DefaultState), new BlockPlacement(new BlockCoordinate(0, 1, 0), cube.DefaultState)]);
        _harness.Tick(engine);

        UseOutcome outcome = _harness.Owner.Usage.UseItem(new ItemActor(42, DimensionId.Default), new ItemStackView(item), _harness.Owner.Usage.UseOnBlock, UseTarget.OnBlock(grid.Identifier, x, 0, 0, face));
        _harness.Tick(engine);

        Assert.Equal(UseOutcome.NotHandled, outcome);
        Assert.DoesNotContain(_harness.Log.Entries, e => e.Level >= Nobara.Core.Logging.LogLevel.Error);
    }

    [Fact]
    public void PlaceableItemPassesWhenAMultiBlockWouldLeaveTheGrid()
    {
        _harness.OwnerResources = Bundle("<Block><Name>Door</Name><Content><Shape>shape:nobara.cube</Shape><Footprint><Cell x=\"1\"/></Footprint><CreateItem/></Content></Block>");
        using Engine engine = _harness.Start();
        _harness.Tick(engine, 2);
        Grid grid = _harness.Owner.CreatedGrids[0];
        ItemType item = _harness.Owner.Items.Get("item:example.batches.door");

        // The origin (2, 1, 0) is in the grid, the second cell (3, 1, 0) is not.
        UseOutcome outcome = _harness.Owner.Usage.UseItem(new ItemActor(42, DimensionId.Default), new ItemStackView(item), _harness.Owner.Usage.UseOnBlock, UseTarget.OnBlock(grid.Identifier, 2, 0, 0, ItemBlockFace.Up));
        _harness.Tick(engine);

        Assert.Equal(UseOutcome.NotHandled, outcome);
        Assert.Equal(0u, grid.GetBlock(new BlockCoordinate(2, 1, 0)));
        Assert.DoesNotContain(_harness.Log.Entries, e => e.Level >= Nobara.Core.Logging.LogLevel.Error);
    }

    [Fact]
    public void ABatchThatWaitsWhenTheSessionEndsIsDroppedWithItsGrid()
    {
        var notifications = new List<VoxelBatchNotification>();
        _harness.OwnerResources = Bundle("<Block><Name>Cube</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block>");
        _harness.ConfigureOwner = probe => probe.Batches.Subscribe(probe.Context, notifications.Add);
        using Engine engine = _harness.Start();
        _harness.Tick(engine, 2);
        Probe probe = _harness.Owner;
        uint cube = probe.Blocks.Get("block:example.batches.cube").DefaultState;
        var position = new BlockCoordinate(0, 0, 0);

        // The end of the session applies at the start of the next frame, before its World tick.
        VoxelBatchHandle placed = probe.Batches.Place(probe.CreatedGrids[0], BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(position, cube)]);
        var batch = new BlockBatch(1) { Cause = BlockCause.Hand };
        batch.Add(new BlockChange(new BlockPosition(probe.CreatedGrids[1].Identifier, 0, 0, 0), 0, cube));
        VoxelBatchHandle technical = probe.Batches.SubmitTechnical(batch);
        probe.Sessions.End();
        _harness.Tick(engine, 3);

        Assert.Equal((false, false), (placed.IsCompleted, technical.IsCompleted));
        Assert.Empty(notifications);

        // The next session starts with nothing of the previous one, and its batches apply.
        probe.Sessions.Start();
        _harness.Tick(engine, 2);
        Assert.Empty(notifications);
        VoxelBatchHandle next = probe.Batches.Place(probe.CreatedGrids[0], BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(position, cube)]);
        _harness.Tick(engine);

        Assert.True(next.IsCompleted);
        Assert.Single(notifications);
        Assert.Equal(cube, probe.CreatedGrids[0].GetBlock(position));
    }

    private static byte[] Bundle(string body)
    {
        string root = Path.Combine(Path.GetTempPath(), "nobara-batch-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "blocks.nof"), $"<Nobara version=\"1.0.0\" namespace=\"Example/Batches\">{body}</Nobara>");
            var compiler = new ResourceCompiler.ResourceCompiler(new ResourceCompilerOptions
            {
                ModuleId = ModuleId,
                ResourcesDirectory = root,
                Dependencies = [CompiledModule.FromAssembly(typeof(Nobara.Items.ItemsModule).Assembly.Location)!, CompiledModule.FromAssembly(typeof(Nobara.Blocks.BlocksModule).Assembly.Location)!],
                Plugins = [new ItemPlugin(), new BlockPlugin()],
            });
            CompilationResult result = compiler.Compile(Directory.EnumerateFiles(root, "*.nof"));
            Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
            return result.Bundle!.ToByteArray();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class BatchRecorder(List<string> calls, string name) : IBlockBatchHandler
    {
        public void Handle(BlockBatchView batch) => calls.Add(name);
    }

    private sealed class CancellingBatch : IBlockBatchHandler
    {
        public void Handle(BlockBatchView batch) => batch.Cancel();
    }

    private sealed class CascadingNeighbor(IVoxelBatches batches, uint state) : IBlockHandler<NeighborChange>
    {
        private bool _queued;

        public Grid Grid { get; set; } = null!;

        public int Calls { get; private set; }

        public uint State { get; private set; }

        public bool Handle(in NeighborChange args)
        {
            Calls++;
            State = args.State;
            if (!_queued)
            {
                _queued = true;
                batches.Place(Grid, BlockActor.OfCommand("neighbor"), BlockCause.Command, [new BlockPlacement(new BlockCoordinate(2, 0, 0), state)]);
            }

            return false;
        }
    }
}
