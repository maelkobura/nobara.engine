// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Blocks.Build;
using Nobara.Core;
using Nobara.Game;
using Nobara.Items;
using Nobara.Items.Build;
using Nobara.ResourceCompiler;
using Nobara.ResourceCompiler.Nof;
using Google.Protobuf;
using ItemBlockFace = Nobara.Items.BlockFace;

namespace Nobara.Voxel.Tests;

/// <summary>
/// The provisional changes of a client: a router stands for the network, and
/// technical batches for the changes its server sends.
/// </summary>
public sealed class ProvisionalTests : IDisposable
{
    private static readonly BlockActor Player = BlockActor.OfEntity(7);
    private static readonly BlockCause FromServer = new("network.diff");
    private static readonly BlockCoordinate Cell = new(0, 0, 0);

    private readonly VoxelHarness _harness = new();
    private readonly List<string> _hooks = [];
    private readonly List<VoxelBatchNotification> _notifications = [];
    private readonly FakeRouter _router = new();
    private Engine _engine = null!;
    private Grid _grid = null!;
    private uint _cube;
    private uint _air;

    public void Dispose()
    {
        _engine?.Dispose();
        _harness.Dispose();
    }

    private Probe Probe => _harness.Owner;

    private void Start(bool route = true)
    {
        _harness.OwnerResources = Bundle("""
            <Block><Name>Cube</Name><Content><Shape>shape:nobara.cube</Shape><CreateItem/></Content></Block>
            """);
        _harness.ConfigureOwner = probe =>
        {
            BlockType type = probe.Blocks.Get("block:example.provisional.cube");
            probe.Hooks.Subscribe(probe.Context, probe.Hooks.Placing, type, new Recorder(_hooks, "placing"));
            probe.Hooks.Subscribe(probe.Context, probe.Hooks.Placed, type, new Recorder(_hooks, "placed"));
            probe.Hooks.Subscribe(probe.Context, probe.Hooks.PlacePredicted, type, new Recorder(_hooks, "place-predicted"));
            probe.Hooks.Subscribe(probe.Context, probe.Hooks.BreakPredicted, type, new Recorder(_hooks, "break-predicted"));
            probe.Hooks.Subscribe(probe.Context, probe.Hooks.Interact, type, new Consumer(_hooks));
            probe.Batches.Subscribe(probe.Context, _notifications.Add);
        };
        _engine = _harness.Start();
        _harness.Tick(_engine, 2);
        _grid = Probe.CreatedGrids[0];
        _cube = Probe.Blocks.Get("block:example.provisional.cube").DefaultState;
        _air = Probe.Blocks.Air.DefaultState;
        if (route)
        {
            Probe.Provisional.Route(Probe.Context, _router);
        }
    }

    /// <summary>Writes a state as the server sends it: a technical batch.</summary>
    private void ServerWrites(BlockCoordinate position, uint state)
    {
        var batch = new BlockBatch(1) { Cause = FromServer };
        batch.Add(new BlockChange(new BlockPosition(_grid.Identifier, position.X, position.Y, position.Z), _grid.GetBlock(position), state));
        Probe.Batches.SubmitTechnical(batch);
    }

    private VoxelBatchHandle Place(BlockCoordinate position) =>
        Probe.Batches.Place(_grid, Player, BlockCause.Hand, [new BlockPlacement(position, _cube)]);

    [Fact]
    public void APlacementShowsAtTheNextTickAndSendsANumberedRequest()
    {
        Start();

        VoxelBatchHandle handle = Place(Cell);
        Assert.Equal(_air, _grid.GetBlock(Cell));
        _harness.Tick(_engine);

        Assert.True(handle.IsCompleted);
        Assert.NotEqual(0u, handle.Request);
        Assert.Equal(_cube, _grid.GetBlock(Cell));
        Assert.True(Probe.Provisional.IsProvisional(_grid, Cell));
        Assert.True(Probe.Provisional.TryGetAuthoritative(_grid, Cell, out uint authoritative));
        Assert.Equal(_air, authoritative);
        Assert.Equal(["place-predicted"], _hooks);
        (BlockRequestKind kind, uint number, int count) = Assert.Single(_router.Sent);
        Assert.Equal((BlockRequestKind.Place, handle.Request, 1), (kind, number, count));
        VoxelBatchNotification notification = Assert.Single(_notifications);
        Assert.False(notification.IsTechnical);
        Assert.Equal(Player, notification.Actor);
        Assert.Equal(1, Probe.Provisional.PendingRequests);
    }

    [Fact]
    public void AnAcceptedPlacementSettlesWithoutAnyChange()
    {
        Start();
        VoxelBatchHandle handle = Place(Cell);
        _harness.Tick(_engine);
        _notifications.Clear();

        ServerWrites(Cell, _cube);
        Probe.Provisional.Settle(handle.Request);
        _harness.Tick(_engine);

        Assert.Equal(_cube, _grid.GetBlock(Cell));
        Assert.Empty(_notifications);
        Assert.False(Probe.Provisional.IsProvisional(_grid, Cell));
        Assert.Equal(0, Probe.Provisional.Count);
        Assert.Equal(0, Probe.Provisional.PendingRequests);
        ProvisionalStatistics statistics = Probe.Provisional.Statistics;
        Assert.Equal((1L, 1L, 1L, 1L, 0L), (statistics.Requests, statistics.Settled, statistics.CellsKept, statistics.CellsAbsorbed, statistics.CellsReverted));
    }

    [Fact]
    public void ARefusedPlacementTurnsBackAndNotifiesItsChunk()
    {
        Start();
        VoxelBatchHandle handle = Place(Cell);
        _harness.Tick(_engine);
        _notifications.Clear();

        Probe.Provisional.Settle(handle.Request);
        _harness.Tick(_engine);

        Assert.Equal(_air, _grid.GetBlock(Cell));
        VoxelBatchNotification notification = Assert.Single(_notifications);
        Assert.Equal("voxel.settle", notification.Cause.Name);
        VoxelBlockChange change = Assert.Single(notification.Changes);
        Assert.Equal((_cube, _air), (change.OldState, change.NewState));
        Assert.Equal(1, Probe.Provisional.Statistics.CellsReverted);
    }

    [Fact]
    public void WhatTheServerSendsUnderAProvisionalCellShowsAtTheSettlement()
    {
        Start();
        Probe.Batches.SubmitTechnical(Single(new BlockCoordinate(1, 0, 0), _air, _cube));
        _harness.Tick(_engine);
        VoxelBatchHandle handle = Probe.Batches.Break(_grid, Player, BlockCause.Hand, [new BlockCoordinate(1, 0, 0)]);
        _harness.Tick(_engine);
        Assert.Equal(_air, _grid.GetBlock(new BlockCoordinate(1, 0, 0)));
        Assert.Equal(["break-predicted"], _hooks);

        // Another player placed the same cube again on the server: the cell still shows the breaking until it settles.
        ServerWrites(new BlockCoordinate(1, 0, 0), _air);
        _harness.Tick(_engine);
        ServerWrites(new BlockCoordinate(1, 0, 0), _cube);
        _harness.Tick(_engine);
        Assert.Equal(_air, _grid.GetBlock(new BlockCoordinate(1, 0, 0)));

        Probe.Provisional.Settle(handle.Request);
        _harness.Tick(_engine);

        Assert.Equal(_cube, _grid.GetBlock(new BlockCoordinate(1, 0, 0)));
    }

    [Fact]
    public void ARefusedBreakingShowsTheBlockAgainWithItsData()
    {
        var data = new BlockDataType<int>("example.provisional.value", static (value, writer) =>
        {
            BitConverter.TryWriteBytes(writer.GetSpan(sizeof(int)), value);
            writer.Advance(sizeof(int));
        }, static bytes => BitConverter.ToInt32(bytes));
        Start();
        Probe.Batches.SubmitTechnical(Single(Cell, _air, _cube));
        _harness.Tick(_engine);
        Chunk chunk = _grid.Storage.GetOrCreateChunk(new ChunkCoordinate(0, 0, 0));
        int index = VoxelCoordinates.ToIndex(Cell);
        chunk.SetBlockData(data, index, 42);

        VoxelBatchHandle refused = Probe.Batches.Break(_grid, Player, BlockCause.Hand, [Cell]);
        _harness.Tick(_engine);
        Assert.Equal(_air, _grid.GetBlock(Cell));
        Probe.Provisional.Settle(refused.Request);
        _harness.Tick(_engine);

        Assert.Equal(_cube, _grid.GetBlock(Cell));
        Assert.Equal(42, chunk.GetBlockData(data, index));

        // Accepted this time: the server writes air, which takes the data away with the block.
        VoxelBatchHandle accepted = Probe.Batches.Break(_grid, Player, BlockCause.Hand, [Cell]);
        _harness.Tick(_engine);
        ServerWrites(Cell, _air);
        Probe.Provisional.Settle(accepted.Request);
        _harness.Tick(_engine);

        Assert.Equal(_air, _grid.GetBlock(Cell));
        Assert.Equal(0, chunk.GetBlockData(data, index));
    }

    [Fact]
    public void ACellWrittenAgainWaitsForTheLaterRequest()
    {
        Start();
        VoxelBatchHandle placed = Place(Cell);
        _harness.Tick(_engine);
        VoxelBatchHandle broken = Probe.Batches.Break(_grid, Player, BlockCause.Hand, [Cell]);
        _harness.Tick(_engine);

        Probe.Provisional.Settle(placed.Request);
        _harness.Tick(_engine);
        Assert.True(Probe.Provisional.IsProvisional(_grid, Cell));
        Assert.Equal(_air, _grid.GetBlock(Cell));

        Probe.Provisional.Settle(broken.Request);
        Probe.Provisional.Settle(broken.Request);
        _harness.Tick(_engine);

        Assert.False(Probe.Provisional.IsProvisional(_grid, Cell));
        Assert.Equal(_air, _grid.GetBlock(Cell));
        Assert.Equal(2, Probe.Provisional.Statistics.Settled);
    }

    [Fact]
    public void SettlingEverythingTurnsEveryCellBack()
    {
        Start();
        Place(Cell);
        Place(new BlockCoordinate(1, 0, 0));
        _harness.Tick(_engine);

        Probe.Provisional.SettleAll();
        _harness.Tick(_engine);

        Assert.Equal(_air, _grid.GetBlock(Cell));
        Assert.Equal(_air, _grid.GetBlock(new BlockCoordinate(1, 0, 0)));
        Assert.Equal(0, Probe.Provisional.PendingRequests);
    }

    [Fact]
    public void TheEndOfTheSessionForgetsWhatIsShownAndWhatWaits()
    {
        Start();
        Place(Cell);
        _harness.Tick(_engine);
        Assert.Equal((1, 1), (Probe.Provisional.Count, Probe.Provisional.PendingRequests));

        // A second request still waits for its tick, and so does the settlement that the end of the connection asks.
        VoxelBatchHandle waiting = Place(new BlockCoordinate(1, 0, 0));
        Probe.Provisional.SettleAll();
        Probe.Sessions.End();
        _harness.Tick(_engine, 2);

        Assert.False(waiting.IsCompleted);
        Assert.Equal((0, 0), (Probe.Provisional.Count, Probe.Provisional.PendingRequests));
    }

    [Fact]
    public void ARouterThatCannotSendRefusesTheActionAtOnce()
    {
        Start();
        _router.CanSend = false;

        Assert.Throws<InvalidOperationException>(() => Place(Cell));
        ItemType item = Probe.Items.Get("item:example.provisional.cube");
        UseOutcome outcome = Probe.Usage.UseItem(new ItemActor(7, DimensionId.Default), new ItemStackView(item), Probe.Usage.UseOnBlock, UseTarget.OnBlock(_grid.Identifier, 0, -1, 0, ItemBlockFace.Up));

        Assert.Equal(UseOutcome.NotHandled, outcome);
        Assert.Empty(_router.Sent);
    }

    [Fact]
    public void AGridTheRouterLeavesIsDecidedByTheClient()
    {
        Start();
        _router.Routed = false;

        VoxelBatchHandle handle = Place(Cell);
        _harness.Tick(_engine);

        Assert.Equal(0u, handle.Request);
        Assert.Equal(["placing", "placed"], _hooks);
        Assert.False(Probe.Provisional.IsProvisional(_grid, Cell));
        Assert.Empty(_router.Sent);
    }

    [Fact]
    public void AUseIsSentAndTheClientSubscribersPredictWhetherItIsConsumed()
    {
        Start();
        Probe.Batches.SubmitTechnical(Single(Cell, _air, _cube));
        _harness.Tick(_engine);

        Assert.True(Probe.Batches.Interact(_grid, Player, Cell, ItemBlockFace.North));

        (BlockRequestKind kind, uint number, int _) = Assert.Single(_router.Sent);
        Assert.Equal((BlockRequestKind.Interact, 0u), (kind, number));
        Assert.Equal(["interact"], _hooks);
    }

    [Fact]
    public void ABlockItemUsedOnAConnectedClientIsAPredictedPlacement()
    {
        Start();
        Probe.Usage.GetType().GetProperty("Connected")!.SetValue(Probe.Usage, new Func<bool>(() => true));
        ItemType item = Probe.Items.Get("item:example.provisional.cube");

        UseOutcome outcome = Probe.Usage.UseItem(new ItemActor(7, DimensionId.Default), new ItemStackView(item), Probe.Usage.UseOnBlock, UseTarget.OnBlock(_grid.Identifier, 0, -1, 0, ItemBlockFace.Up));
        _harness.Tick(_engine);

        Assert.Equal(UseOutcome.Handled, outcome);
        Assert.Equal(_cube, _grid.GetBlock(Cell));
        Assert.True(Probe.Provisional.IsProvisional(_grid, Cell));
        Assert.Equal(["place-predicted"], _hooks);
    }

    [Fact]
    public void ReadingAProvisionalCellAllocatesNothing()
    {
        Start();
        Place(Cell);
        _harness.Tick(_engine);
        Probe.Provisional.IsProvisional(_grid, Cell);
        Probe.Provisional.TryGetAuthoritative(_grid, Cell, out _);

        // The runtime may allocate once in a while on its own: a round without allocation is enough, out of ten.
        long allocated = long.MaxValue;
        uint state = 0;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
            {
                state ^= _grid.GetBlock(Cell);
                Probe.Provisional.IsProvisional(_grid, Cell);
                Probe.Provisional.TryGetAuthoritative(_grid, Cell, out uint authoritative);
                state ^= authoritative;
            }

            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);
        Assert.Equal(0u, state);
    }

    private BlockBatch Single(BlockCoordinate position, uint oldState, uint newState)
    {
        var batch = new BlockBatch(1) { Cause = FromServer };
        batch.Add(new BlockChange(new BlockPosition(_grid.Identifier, position.X, position.Y, position.Z), oldState, newState));
        return batch;
    }

    private static byte[] Bundle(string body)
    {
        string root = Path.Combine(Path.GetTempPath(), "nobara-provisional-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "blocks.nof"), $"<Nobara version=\"1.0.0\" namespace=\"Example/Provisional\">{body}</Nobara>");
            var compiler = new ResourceCompiler.ResourceCompiler(new ResourceCompilerOptions
            {
                ModuleId = VoxelHarness.OwnerId,
                ResourcesDirectory = root,
                Dependencies = [CompiledModule.FromAssembly(typeof(ItemsModule).Assembly.Location)!, CompiledModule.FromAssembly(typeof(BlocksModule).Assembly.Location)!],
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

    /// <summary>A router that keeps what it is sent.</summary>
    private sealed class FakeRouter : IBlockRequestRouter
    {
        public List<(BlockRequestKind Kind, uint Number, int Count)> Sent { get; } = [];

        public bool CanSend { get; set; } = true;

        public bool Routed { get; set; } = true;

        public bool Routes(Grid grid) => Routed;

        public void Send(in BlockRequest request) =>
            Sent.Add((request.Kind, request.Number, request.Kind == BlockRequestKind.Break ? request.Positions.Count : request.Placements.Count));
    }

    private sealed class Recorder(List<string> calls, string name) : IBlockBatchHandler
    {
        public void Handle(BlockBatchView batch) => calls.Add(name);
    }

    private sealed class Consumer(List<string> calls) : IBlockHandler<BlockInteraction>
    {
        public bool Handle(in BlockInteraction args)
        {
            calls.Add("interact");
            return true;
        }
    }
}
