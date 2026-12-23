// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Game;

namespace Nobara.Voxel.Tests;

public sealed class MetadataBatchTests : IDisposable
{
    private readonly VoxelHarness _harness = new();

    private readonly BlockDataType<int> _counter = new(
        "example.counter",
        static (value, writer) =>
        {
            BinaryPrimitives.WriteInt32LittleEndian(writer.GetSpan(sizeof(int)), value);
            writer.Advance(sizeof(int));
        },
        static source => BinaryPrimitives.ReadInt32LittleEndian(source)) { IsReplicated = true };

    private readonly DenseChannelDefinition _crack = new("example.crack", DenseChannelBits.Eight) { IsReplicated = true };

    private readonly List<VoxelBatchNotification> _notifications = [];

    public MetadataBatchTests()
    {
        _harness.OwnerResources = LoadingTests.Bundle("<Block><Name>Level</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block>");
        _harness.ConfigureOwner = probe =>
        {
            IChunkSerialization serialization = probe.Context.Resolve<IChunkSerialization>();
            serialization.Declare(probe.Context, _counter);
            serialization.Declare(probe.Context, _crack);
            probe.Batches.Subscribe(probe.Context, _notifications.Add);
        };
    }

    public void Dispose() => _harness.Dispose();

    private Grid Grid => _harness.Owner.CreatedGrids[0];

    private IVoxelBatches Batches => _harness.Owner.Batches;

    private Engine Start()
    {
        Engine engine = _harness.Start();
        _harness.Tick(engine, 2);
        _notifications.Clear();
        return engine;
    }

    [Fact]
    public void WritesApplyOnTheNextWorldTickAndNotifyOncePerChunk()
    {
        using Engine engine = Start();
        var first = new BlockCoordinate(1, 2, 0);
        var second = new BlockCoordinate(2, 1, 2);
        Chunk chunk = Grid.Storage.GetOrCreateChunk(new ChunkCoordinate(0, 0, 0));

        VoxelBatchHandle handle = Batches.WriteMetadata(Grid, BlockActor.OfCommand("test"), BlockCause.Command,
        [
            CellMetadataWrite.SetData(first, _counter, 7),
            CellMetadataWrite.SetChannel(first, _crack, 3),
            CellMetadataWrite.SetChannel(second, _crack, 9),
        ]);

        Assert.False(handle.IsCompleted);
        Assert.Equal(0, chunk.GetBlockData(_counter, VoxelCoordinates.ToIndex(first)));

        _harness.Tick(engine);

        Assert.True(handle.IsCompleted);
        Assert.Equal(7, chunk.GetBlockData(_counter, VoxelCoordinates.ToIndex(first)));
        Assert.Equal(3u, chunk.GetChannel(_crack, VoxelCoordinates.ToIndex(first)));
        Assert.Equal(9u, chunk.GetChannel(_crack, VoxelCoordinates.ToIndex(second)));
        VoxelBatchNotification notification = Assert.Single(_notifications);
        Assert.Equal(BlockCause.Command, notification.Cause);
        Assert.Equal(BlockActor.OfCommand("test"), notification.Actor);
        Assert.True(notification.IsTechnical);
        Assert.False(notification.HasRemovedData);
        Assert.Equal(2, notification.Changes.Count);
        Assert.True(notification.Changes[0].LocalIndex < notification.Changes[1].LocalIndex);
        Assert.All(notification.Changes, change =>
        {
            Assert.True(change.DataChanged);
            Assert.Equal(change.OldState, change.NewState);
        });
    }

    [Fact]
    public void AWriteThatLeavesTheValueAsItWasDoesNotNotify()
    {
        using Engine engine = Start();
        var cell = new BlockCoordinate(0, 0, 0);
        Chunk chunk = Grid.Storage.GetOrCreateChunk(new ChunkCoordinate(0, 0, 0));
        Batches.WriteMetadata(Grid, default, BlockCause.Command, [CellMetadataWrite.SetData(cell, _counter, 5), CellMetadataWrite.SetChannel(cell, _crack, 2)]);
        Assert.True(Batches.HasPending(Grid));
        _harness.Tick(engine);
        _notifications.Clear();
        uint version = chunk.Version;

        Batches.WriteMetadata(Grid, default, BlockCause.Command, [CellMetadataWrite.SetData(cell, _counter, 5), CellMetadataWrite.SetChannel(cell, _crack, 2), CellMetadataWrite.RemoveData(new BlockCoordinate(1, 0, 0), _counter)]);
        _harness.Tick(engine);

        Assert.Empty(_notifications);
        Assert.Equal(version, chunk.Version);
    }

    [Fact]
    public void RemovingDataHandsTheValueToTheSubscribers()
    {
        using Engine engine = Start();
        var cell = new BlockCoordinate(2, 0, 2);
        Chunk chunk = Grid.Storage.GetOrCreateChunk(new ChunkCoordinate(0, 0, 0));
        Batches.WriteMetadata(Grid, default, BlockCause.Command, [CellMetadataWrite.SetData(cell, _counter, 11)]);
        _harness.Tick(engine);
        _notifications.Clear();

        Batches.WriteMetadata(Grid, default, BlockCause.Command, [CellMetadataWrite.RemoveData(cell, _counter)]);
        _harness.Tick(engine);

        Assert.Equal(0, chunk.GetBlockData(_counter, VoxelCoordinates.ToIndex(cell)));
        VoxelBlockChange change = Assert.Single(Assert.Single(_notifications).Changes);
        Assert.True(_notifications[0].HasRemovedData);
        BlockDataEntry removed = Assert.Single(change.RemovedData!.Values);
        Assert.Same(_counter, removed.Type);
        Assert.Equal(11, Assert.IsType<int>(removed.Value));
    }

    [Fact]
    public void TheLastWriteToAValueWins()
    {
        using Engine engine = Start();
        var cell = new BlockCoordinate(1, 1, 1);
        Chunk chunk = Grid.Storage.GetOrCreateChunk(new ChunkCoordinate(0, 0, 0));

        Batches.WriteMetadata(Grid, default, BlockCause.Command, [CellMetadataWrite.SetChannel(cell, _crack, 1), CellMetadataWrite.SetChannel(cell, _crack, 4)]);
        _harness.Tick(engine);

        Assert.Equal(4u, chunk.GetChannel(_crack, VoxelCoordinates.ToIndex(cell)));
        Assert.Single(Assert.Single(_notifications).Changes);
    }

    [Fact]
    public void AWriteToAChunkThatIsNotInMemoryIsDropped()
    {
        using Engine engine = Start();
        var far = new BlockCoordinate(-1, 0, 0);

        Batches.WriteMetadata(Grid, default, BlockCause.Command, [CellMetadataWrite.SetChannel(far, _crack, 1)]);
        _harness.Tick(engine);

        Assert.Empty(_notifications);
        Assert.False(Grid.Storage.TryGetChunk(VoxelCoordinates.ToChunk(far), out _));
    }

    [Fact]
    public void ABlockChangeResetsTheMetadataAndAWriteAfterItSetsItAgain()
    {
        using Engine engine = Start();
        var cell = new BlockCoordinate(0, 0, 0);
        Chunk chunk = Grid.Storage.GetOrCreateChunk(new ChunkCoordinate(0, 0, 0));
        uint cube = _harness.Owner.Blocks.Get("block:example.loading.level").DefaultState;
        Batches.WriteMetadata(Grid, default, BlockCause.Command, [CellMetadataWrite.SetData(cell, _counter, 8), CellMetadataWrite.SetChannel(cell, _crack, 6)]);
        _harness.Tick(engine);

        var replacement = new BlockBatch { Cause = BlockCause.Command };
        replacement.Add(new BlockChange(new BlockPosition(Grid.Identifier, 0, 0, 0), 0, cube));
        Batches.SubmitTechnical(replacement);
        Batches.WriteMetadata(Grid, default, BlockCause.Command, [CellMetadataWrite.SetChannel(cell, _crack, 2)]);
        _harness.Tick(engine);

        int index = VoxelCoordinates.ToIndex(cell);
        Assert.Equal(cube, chunk.GetState(index));
        Assert.Equal(0, chunk.GetBlockData(_counter, index));
        Assert.Equal(2u, chunk.GetChannel(_crack, index));
    }

    [Fact]
    public void InvalidWritesAreRefusedWhenTheyAreBuilt()
    {
        var cell = new BlockCoordinate(0, 0, 0);

        Assert.Throws<ArgumentException>(() => CellMetadataWrite.SetData(cell, _counter, "not an integer"));
        Assert.Throws<ArgumentNullException>(() => CellMetadataWrite.SetData(cell, _counter, null!));
        Assert.Throws<ArgumentException>(() => CellMetadataWrite.SetChannel(cell, Chunk.NaturalChannel, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => CellMetadataWrite.SetChannel(cell, _crack, 256));
    }

    [Fact]
    public void ACellOutsideTheBoundsOfTheGridIsRefused()
    {
        using Engine engine = Start();
        Grid bounded = _harness.Owner.Worlds.CreateGrid(_harness.Owner.Context, DimensionId.Default, new GridOptions { Bounds = new GridBounds(new BlockCoordinate(0, 0, 0), new BlockCoordinate(31, 31, 31)) });

        Assert.Throws<ArgumentOutOfRangeException>(() => Batches.WriteMetadata(bounded, default, BlockCause.Command, [CellMetadataWrite.SetChannel(new BlockCoordinate(40, 0, 0), _crack, 1)]));
    }

    [Fact]
    public void BlockDataIsReadByItsUntypedType()
    {
        using Engine engine = Start();
        var cell = new BlockCoordinate(1, 1, 1);
        Chunk chunk = Grid.Storage.GetOrCreateChunk(new ChunkCoordinate(0, 0, 0));
        int index = VoxelCoordinates.ToIndex(cell);
        Assert.False(chunk.TryGetBlockDataValue(_counter, index, out _));

        Batches.WriteMetadata(Grid, default, BlockCause.Command, [CellMetadataWrite.SetData(cell, _counter, 12)]);
        _harness.Tick(engine);

        Assert.True(chunk.TryGetBlockDataValue(_counter, index, out object? value));
        Assert.Equal(12, Assert.IsType<int>(value));
    }

    [Fact]
    public void TheSerializationListsTheDeclaredTypesAndChannels()
    {
        using Engine engine = Start();
        IChunkSerialization serialization = _harness.Owner.Context.Resolve<IChunkSerialization>();

        Assert.Same(_counter, Assert.Single(serialization.BlockDataTypes));
        Assert.Same(_crack, Assert.Single(serialization.Channels));
    }
}
