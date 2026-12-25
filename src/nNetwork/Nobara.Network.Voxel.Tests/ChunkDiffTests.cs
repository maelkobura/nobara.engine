// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Network.Voxel.Tests.Support;
using Nobara.Voxel;

namespace Nobara.Network.Voxel.Tests;

/// <summary>The changes of the chunks a client holds, between a server and clients in separate engines linked in memory.</summary>
public sealed class ChunkDiffTests
{
    private static readonly BlockDataType<int> Counter = new(
        "example.game.counter",
        static (value, writer) =>
        {
            BinaryPrimitives.WriteInt32LittleEndian(writer.GetSpan(sizeof(int)), value);
            writer.Advance(sizeof(int));
        },
        static source => BinaryPrimitives.ReadInt32LittleEndian(source)) { IsReplicated = true };

    private static readonly BlockDataType<int> Secret = new(
        "example.game.secret",
        static (value, writer) =>
        {
            BinaryPrimitives.WriteInt32LittleEndian(writer.GetSpan(sizeof(int)), value);
            writer.Advance(sizeof(int));
        },
        static source => BinaryPrimitives.ReadInt32LittleEndian(source));

    private static readonly DenseChannelDefinition Crack = new("example.game.crack", DenseChannelBits.Eight) { IsReplicated = true };

    private static readonly DenseChannelDefinition Heat = new("example.game.heat", DenseChannelBits.Eight);

    /// <summary>A cell in the chunk at the center of the area of the client: air above the ground.</summary>
    private static readonly BlockCoordinate Cell = new(5, 6, 7);

    private static void Declare(World world)
    {
        IChunkSerialization serialization = world.Context.Resolve<IChunkSerialization>();
        serialization.Declare(world.Context, Counter);
        serialization.Declare(world.Context, Secret);
        serialization.Declare(world.Context, Crack);
        serialization.Declare(world.Context, Heat);
    }

    [Fact]
    public void Sends_a_placed_block_as_a_list_with_its_display_event()
    {
        using var pair = new StreamPair(server: Declare, client: Declare);
        StreamEngine client = Ready(pair);
        World server = pair.Server.World;
        uint stone = server.Blocks.Get(StreamEngine.StoneId).DefaultState;
        var events = new List<ChunkDisplayEvent>();
        using IDisposable subscription = client.World.Chunks.SubscribeDisplayEvents(client.World.Context, events.Add);
        Assert.True(server.Terrain.Storage.TryGetChunk(new ChunkCoordinate(0, 0, 0), out Chunk? chunk));
        uint before = chunk!.Version;

        server.Batches.Place(server.Terrain, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(Cell, stone)]);
        pair.RunUntil(() => client.World.Terrain.GetBlock(Cell) == stone, "the block on the client");

        DiffSeen diff = Assert.Single(client.World.Received.Diffs);
        Assert.False(diff.IsFull);
        Assert.False(diff.IsCompressed);
        Assert.Equal(new ChunkCoordinate(0, 0, 0), diff.Header.Chunk);
        Assert.Equal(1, diff.CellCount());
        Assert.Equal(chunk.Version, diff.Header.After);
        Assert.NotEqual(diff.Header.Before, diff.Header.After);
        Assert.True(before <= diff.Header.Before);

        // The event is told before the blocks are applied, and carries what an effect needs.
        ChunkDisplayEvent shown = Assert.Single(events);
        Assert.Equal("hand", shown.Cause);
        Assert.Equal(BlockActorKind.Command, shown.ActorKind);
        Assert.Equal("test", shown.ActorName);
        Assert.Equal(new ChunkCoordinate(0, 0, 0), shown.Chunk);
        Assert.Equal(1, shown.CellCount);
        DisplayCell cell = Assert.Single(shown.Cells);
        Assert.Equal(VoxelCoordinates.ToIndex(Cell), cell.LocalIndex);
        Assert.Equal(0u, cell.OldState);
        Assert.Equal(stone, cell.NewState);

        ChunkStreamStatistics sent = pair.Statistics(client);
        Assert.Equal(1, sent.Diffs.ListDiffs);
        Assert.Equal(0, sent.Diffs.FullDiffs);
        Assert.True(client.World.Chunks.TryGetReceiveStatistics(out ChunkReceiveStatistics received));
        Assert.Equal(1, received.Diffs.DiffsReceived);
        Assert.Equal(1, received.Diffs.DiffsApplied);
        Assert.Equal(sent.Diffs.BytesSent, received.Diffs.BytesReceived);
        Assert.Equal(0, received.Diffs.VersionMismatches);
        Assert.Equal(0, received.Diffs.ResendsRequested);
    }

    [Fact]
    public void Breaks_blocks_for_the_clients_and_continues_from_the_version_of_each_difference()
    {
        using var pair = new StreamPair();
        StreamEngine client = Ready(pair);
        World server = pair.Server.World;
        uint stone = server.Blocks.Get(StreamEngine.StoneId).DefaultState;

        server.Batches.Place(server.Terrain, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(Cell, stone)]);
        pair.RunUntil(() => client.World.Terrain.GetBlock(Cell) == stone, "the placed block");
        server.Batches.Break(server.Terrain, BlockActor.OfCommand("test"), BlockCause.Damage, [Cell]);
        pair.RunUntil(() => client.World.Terrain.GetBlock(Cell) == 0, "the broken block");
        server.Batches.Place(server.Terrain, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(Cell, stone)]);
        pair.RunUntil(() => client.World.Terrain.GetBlock(Cell) == stone, "the block placed again");

        List<DiffSeen> diffs = client.World.Received.Diffs;
        Assert.Equal(3, diffs.Count);
        Assert.Equal(diffs[0].Header.After, diffs[1].Header.Before);
        Assert.Equal(diffs[1].Header.After, diffs[2].Header.Before);
        Assert.All(diffs, d => Assert.False(d.IsFull));
        Assert.Equal("damage", Assert.Single(diffs[1].Events()).Cause);
        Assert.True(client.World.Chunks.TryGetReceiveStatistics(out ChunkReceiveStatistics received));
        Assert.Equal(3, received.Diffs.DiffsApplied);
        Assert.Equal(0, received.Diffs.VersionMismatches);
    }

    [Fact]
    public void Sends_the_whole_chunk_when_a_destruction_makes_the_list_longer()
    {
        using var pair = new StreamPair();
        StreamEngine client = Ready(pair);
        World server = pair.Server.World;
        var chunk = new ChunkCoordinate(0, -1, 0);
        Assert.True(server.Terrain.Storage.TryGetChunk(chunk, out Chunk? source));
        var cells = new List<BlockCoordinate>();
        for (int i = 0; i < Chunk.Volume && cells.Count < 10_000; i++)
        {
            if (source!.GetState(i) != 0)
            {
                cells.Add(VoxelCoordinates.ToBlock(chunk, new LocalBlockCoordinate(i & 31, i >> 10, (i >> 5) & 31)));
            }
        }

        Assert.Equal(10_000, cells.Count);
        var events = new List<ChunkDisplayEvent>();
        using IDisposable subscription = client.World.Chunks.SubscribeDisplayEvents(client.World.Context, events.Add);

        server.Batches.Break(server.Terrain, BlockActor.OfCommand("test"), BlockCause.Explosion, cells);
        pair.RunUntil(() => cells.All(c => client.World.Terrain.GetBlock(c) == 0), "the destruction on the client");

        DiffSeen diff = Assert.Single(client.World.Received.Diffs);
        Assert.True(diff.IsFull);
        Assert.Equal(chunk, diff.Header.Chunk);
        ChunkDisplayEvent shown = Assert.Single(events);
        Assert.Equal("explosion", shown.Cause);
        Assert.Equal(10_000, shown.CellCount);
        Assert.Equal(ChunkDiffWire.MaxEventCells, shown.Cells.Count);
        Assert.Equal(1, pair.Statistics(client).Diffs.FullDiffs);
        pair.Settle();
        Assert.True(client.World.Terrain.Storage.TryGetChunk(chunk, out Chunk? held));
        for (int i = 0; i < Chunk.Volume; i++)
        {
            Assert.Equal(source!.GetState(i), held!.GetState(i));
        }

        // The version the client has is the one of the chunk, so the next difference is a list again.
        server.Batches.Place(server.Terrain, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(cells[0], server.Blocks.Get(StreamEngine.StoneId).DefaultState)]);
        pair.RunUntil(() => client.World.Terrain.GetBlock(cells[0]) != 0, "the block placed after the destruction");
        Assert.False(client.World.Received.Diffs[^1].IsFull);
        Assert.Equal(source!.Version, client.World.Received.Diffs[^1].Header.After);
        Assert.True(client.World.Chunks.TryGetReceiveStatistics(out ChunkReceiveStatistics received));
        Assert.Equal(0, received.Diffs.VersionMismatches);
    }

    [Fact]
    public void Sends_the_final_state_of_a_block_changed_three_times_in_a_tick()
    {
        using var pair = new StreamPair();
        StreamEngine client = Ready(pair);
        World server = pair.Server.World;
        uint stone = server.Blocks.Get(StreamEngine.StoneId).DefaultState;
        var events = new List<ChunkDisplayEvent>();
        using IDisposable subscription = client.World.Chunks.SubscribeDisplayEvents(client.World.Context, events.Add);

        foreach (uint state in new[] { stone, 0u, stone })
        {
            var batch = new BlockBatch { Cause = BlockCause.Hand, Actor = BlockActor.OfCommand("test") };
            batch.Add(new BlockChange(new BlockPosition(server.Terrain.Identifier, Cell.X, Cell.Y, Cell.Z), 0, state));
            server.Batches.SubmitTechnical(batch);
        }

        pair.RunUntil(() => client.World.Terrain.GetBlock(Cell) == stone, "the final state");
        pair.Settle();

        DiffSeen diff = Assert.Single(client.World.Received.Diffs);
        Assert.Equal(1, diff.CellCount());

        // The intermediate states are not sent; the events, which tell what happened, count them.
        Assert.Equal(3, Assert.Single(events).CellCount);
    }

    [Fact]
    public void Sends_several_display_events_in_the_message_of_a_chunk()
    {
        using var pair = new StreamPair();
        StreamEngine client = Ready(pair);
        World server = pair.Server.World;
        uint stone = server.Blocks.Get(StreamEngine.StoneId).DefaultState;
        var events = new List<ChunkDisplayEvent>();
        using IDisposable subscription = client.World.Chunks.SubscribeDisplayEvents(client.World.Context, events.Add);
        var other = new BlockCoordinate(Cell.X + 1, Cell.Y, Cell.Z);

        server.Batches.Place(server.Terrain, BlockActor.OfEntity(42), BlockCause.Hand, [new BlockPlacement(Cell, stone)]);
        server.Batches.Place(server.Terrain, BlockActor.OfPlugin("traps"), new BlockCause("example.traps.crusher"), [new BlockPlacement(other, stone)]);
        pair.RunUntil(() => client.World.Terrain.GetBlock(other) == stone, "the blocks");

        DiffSeen diff = Assert.Single(client.World.Received.Diffs);
        Assert.Equal(2, diff.CellCount());
        Assert.Equal(2, events.Count);
        Assert.Equal("hand", events[0].Cause);
        Assert.Equal(BlockActorKind.Entity, events[0].ActorKind);
        Assert.Equal(42ul, events[0].ActorEntity);
        Assert.Equal("example.traps.crusher", events[1].Cause);
        Assert.Equal(BlockActorKind.Plugin, events[1].ActorKind);
        Assert.Equal("traps", events[1].ActorName);

        // Neither actor is the entity of a player: the changes are not the local player's.
        Assert.All(events, e => Assert.False(e.ActorNetworkId.IsValid));
        Assert.All(events, e => Assert.False(e.IsLocalActor));
    }

    [Fact]
    public void Replicates_block_data_and_channels_only_when_their_type_is_marked()
    {
        using var pair = new StreamPair(server: Declare, client: Declare);
        StreamEngine client = Ready(pair);
        World server = pair.Server.World;
        // A chunk of terrain: the list is shorter than a whole chunk there.
        var cell = new BlockCoordinate(5, -20, 7);
        int index = VoxelCoordinates.ToIndex(cell);
        Assert.True(client.World.Terrain.Storage.TryGetChunk(new ChunkCoordinate(0, -1, 0), out Chunk? held));

        server.Batches.WriteMetadata(server.Terrain, BlockActor.OfCommand("test"), BlockCause.Damage,
        [
            CellMetadataWrite.SetData(cell, Counter, 5),
            CellMetadataWrite.SetData(cell, Secret, 9),
            CellMetadataWrite.SetChannel(cell, Crack, 4),
            CellMetadataWrite.SetChannel(cell, Heat, 7),
        ]);
        pair.RunUntil(() => held!.GetChannel(Crack, index) == 4, "the channel on the client");

        Assert.Equal(5, held!.GetBlockData(Counter, index));
        Assert.Equal(0, held.GetBlockData(Secret, index));
        Assert.Equal(0u, held.GetChannel(Heat, index));
        DiffSeen diff = Assert.Single(client.World.Received.Diffs);
        Assert.True(diff.Header.HasMetadata);
        Assert.Equal(1, diff.CellCount());

        // A value that is removed, or back to its default, is removed on the client too.
        server.Batches.WriteMetadata(server.Terrain, default, BlockCause.Damage, [CellMetadataWrite.RemoveData(cell, Counter), CellMetadataWrite.SetChannel(cell, Crack, 0)]);
        pair.RunUntil(() => held.GetChannel(Crack, index) == 0, "the channel reset on the client");
        pair.RunUntil(() => held.GetBlockData(Counter, index) == 0, "the data removed on the client");

        // The data of a cell that nothing replicated: no metadata in the difference.
        server.Batches.WriteMetadata(server.Terrain, default, BlockCause.Damage, [CellMetadataWrite.SetData(cell, Secret, 3), CellMetadataWrite.SetChannel(cell, Heat, 2)]);
        pair.RunUntil(() => client.World.Received.Diffs.Count == 3, "the third difference");
        Assert.False(client.World.Received.Diffs[2].Header.HasMetadata);
        Assert.Equal(0, held.GetBlockData(Secret, index));
        Assert.Equal(0u, held.GetChannel(Heat, index));
    }

    [Fact]
    public void Names_what_the_values_of_a_channel_stand_for_when_the_indices_of_the_client_differ()
    {
        var sent = new DenseChannelDefinition("example.game.liquid", DenseChannelBits.Sixteen) { IsReplicated = true, Identities = new Names("oil", "water") };
        var received = new DenseChannelDefinition("example.game.liquid", DenseChannelBits.Sixteen) { IsReplicated = true, Identities = new Names("acid", "lava", "water", "oil") };
        using var pair = new StreamPair(
            server: world => world.Context.Resolve<IChunkSerialization>().Declare(world.Context, sent),
            client: world => world.Context.Resolve<IChunkSerialization>().Declare(world.Context, received));
        StreamEngine client = Ready(pair);
        World server = pair.Server.World;
        (BlockCoordinate water, BlockCoordinate oil, BlockCoordinate none) = (new(5, -20, 7), new(6, -20, 7), new(7, -20, 7));
        Assert.True(client.World.Terrain.Storage.TryGetChunk(new ChunkCoordinate(0, -1, 0), out Chunk? held));

        server.Batches.WriteMetadata(server.Terrain, default, BlockCause.Command,
        [
            CellMetadataWrite.SetChannel(water, sent, 2 | (200 << 3)),
            CellMetadataWrite.SetChannel(oil, sent, 1 | (100 << 3)),
            CellMetadataWrite.SetChannel(none, sent, 50 << 3),
        ]);
        pair.RunUntil(() => held!.GetChannel(received, VoxelCoordinates.ToIndex(water)) != 0, "the channel on the client");

        Assert.Equal(3u | (200 << 3), held!.GetChannel(received, VoxelCoordinates.ToIndex(water)));
        Assert.Equal(4u | (100 << 3), held.GetChannel(received, VoxelCoordinates.ToIndex(oil)));
        Assert.Equal(50u << 3, held.GetChannel(received, VoxelCoordinates.ToIndex(none)));
        Assert.False(Assert.Single(client.World.Received.Diffs).IsFull);
    }

    [Fact]
    public void Sends_no_chunk_again_for_a_channel_written_in_place_yet_gives_it_to_the_next_client()
    {
        DenseChannelWriter writer = null!;
        using var pair = new StreamPair(
            server: world =>
            {
                Declare(world);
                writer = world.Context.Resolve<IChunkSerialization>().ClaimWriter(world.Context, Crack);
            },
            client: Declare);
        StreamEngine first = Ready(pair);
        World server = pair.Server.World;
        long chunks = pair.Statistics(first).ChunksSent;
        Assert.True(server.Terrain.Storage.TryGetChunk(new ChunkCoordinate(0, 0, 0), out Chunk? chunk));
        for (int round = 0; round < 5; round++)
        {
            writer.Set(chunk!, VoxelCoordinates.ToIndex(Cell), 10 + (uint)round);
            pair.Settle();
        }

        // A block next to the cell is a difference of one cell, not the chunk again.
        uint stone = server.Blocks.Get(StreamEngine.StoneId).DefaultState;
        var beside = new BlockCoordinate(Cell.X + 1, Cell.Y, Cell.Z);
        server.Batches.Place(server.Terrain, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(beside, stone)]);
        pair.RunUntil(() => first.World.Terrain.GetBlock(beside) == stone, "the block on the client");
        writer.Set(chunk!, VoxelCoordinates.ToIndex(Cell), 77);
        pair.Settle();

        DiffSeen diff = Assert.Single(first.World.Received.Diffs);
        Assert.False(diff.IsFull);
        Assert.Equal(1, diff.CellCount());
        Assert.Equal(chunks, pair.Statistics(first).ChunksSent);
        Assert.Equal(0, pair.Statistics(first).Diffs.Resends);

        // The record kept for the next client is encoded again, since the channel moved.
        StreamEngine second = pair.Connect("Bob");
        pair.Settle();
        pair.RunUntil(() => second.World.Terrain.Storage.TryGetChunk(new ChunkCoordinate(0, 0, 0), out Chunk? c) && c!.GetChannel(Crack, VoxelCoordinates.ToIndex(Cell)) == 77, "the channel on the second client");
    }

    [Fact]
    public void Sends_the_difference_to_the_clients_that_hold_the_chunk_only()
    {
        using var pair = new StreamPair();
        StreamEngine near = Ready(pair);
        pair.Server.Entry = new WorldEntry(DimensionId.Default, WorldPosition.FromBlocks(16 + (32 * 40), 16, 16));
        StreamEngine far = pair.Connect("Bob");
        pair.Settle();
        World server = pair.Server.World;
        uint stone = server.Blocks.Get(StreamEngine.StoneId).DefaultState;
        Assert.DoesNotContain(new ChunkCoordinate(0, 0, 0), far.World.Received.Held);

        server.Batches.Place(server.Terrain, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(Cell, stone)]);
        pair.RunUntil(() => near.World.Terrain.GetBlock(Cell) == stone, "the block");
        pair.Settle();

        Assert.Single(near.World.Received.Diffs);
        Assert.Empty(far.World.Received.Diffs);
        Assert.Equal(1, pair.Statistics(near).Diffs.Total);
        Assert.Equal(0, pair.Statistics(far).Diffs.Total);
    }

    [Fact]
    public void Sends_what_a_provider_changed_in_a_chunk_the_client_holds()
    {
        using var pair = new StreamPair();
        StreamEngine client = Ready(pair);
        World server = pair.Server.World;
        uint stone = server.Blocks.Get(StreamEngine.StoneId).DefaultState;
        server.Batches.Place(server.Terrain, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(Cell, stone)]);
        pair.RunUntil(() => client.World.Terrain.GetBlock(Cell) == stone, "the block");

        // The generator gives the chunk without the block: a chunk that loads is sent whole, this one is held already.
        Assert.True(server.Loading.Reload(server.Terrain, new ChunkCoordinate(0, 0, 0)));
        pair.RunUntil(() => client.World.Terrain.GetBlock(Cell) == 0, "the chunk as generated");
        Assert.Equal(2, client.World.Received.Diffs.Count);
        Assert.True(client.World.Chunks.TryGetReceiveStatistics(out ChunkReceiveStatistics received));
        Assert.Equal(0, received.Diffs.VersionMismatches);
    }

    [Fact]
    public void Sends_nothing_for_a_chunk_a_client_was_not_sent_yet()
    {
        using var pair = new StreamPair(client: null);
        StreamEngine client = pair.Connect(wait: true);
        World server = pair.Server.World;
        uint stone = server.Blocks.Get(StreamEngine.StoneId).DefaultState;

        // Right at the start nothing was sent: the change reaches the client in the chunk, whole.
        server.Batches.Place(server.Terrain, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(Cell, stone)]);
        pair.Settle();
        pair.RunUntil(() => client.World.Loading.PendingChunks == 0 && client.World.Received.Held.All(c => client.World.Loading.GetStatus(client.World.Terrain, c).IsLoaded), "the chunks of the client");

        Assert.Equal(stone, client.World.Terrain.GetBlock(Cell));
        Assert.True(client.World.Chunks.TryGetReceiveStatistics(out ChunkReceiveStatistics received));
        Assert.Equal(0, received.Diffs.VersionMismatches);
        Assert.Equal(0, received.Diffs.ResendsRequested);
    }

    [Fact]
    public void Compresses_a_payload_above_the_threshold_and_leaves_a_shorter_one()
    {
        using var pair = new StreamPair(server: Declare, client: Declare);
        StreamEngine client = Ready(pair);
        World server = pair.Server.World;
        uint stone = server.Blocks.Get(StreamEngine.StoneId).DefaultState;

        // One block: a few bytes, below the threshold of 256.
        server.Batches.Place(server.Terrain, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(Cell, stone)]);
        pair.RunUntil(() => client.World.Received.Diffs.Count == 1, "the first difference");

        // A hundred cells with a channel: about seven bytes each, which compress.
        var writes = new List<CellMetadataWrite>();
        for (int x = 0; x < 100; x++)
        {
            writes.Add(CellMetadataWrite.SetChannel(new BlockCoordinate(x % 32, 10 + (x / 32), 3), Crack, 3));
        }

        server.Batches.WriteMetadata(server.Terrain, default, BlockCause.Command, writes);
        pair.RunUntil(() => client.World.Received.Diffs.Count == 2, "the second difference");
        pair.Settle();

        Assert.False(client.World.Received.Diffs[0].IsCompressed);
        DiffSeen big = client.World.Received.Diffs[1];
        Assert.True(big.IsCompressed);
        Assert.False(big.IsFull);
        Assert.Equal(100, big.CellCount());
        Assert.True(big.Header.PayloadLength < big.Header.RawLength);
        DiffStreamStatistics sent = pair.Statistics(client).Diffs;
        Assert.Equal(1, sent.CompressedDiffs);
        Assert.True(sent.BytesSent < sent.RawBytes, $"{sent.BytesSent} bytes sent for {sent.RawBytes} bytes.");
        Assert.Equal(1.0 * sent.RawBytes, sent.RawBytes);
    }

    [Fact]
    public void Compresses_nothing_when_the_threshold_is_above_every_payload()
    {
        using var pair = new StreamPair(configure: s => s.Setting(NetworkVoxelSettings.DiffCompressionThreshold, "65536"), server: Declare, client: Declare);
        StreamEngine client = Ready(pair);
        World server = pair.Server.World;
        var writes = new List<CellMetadataWrite>();
        for (int x = 0; x < 100; x++)
        {
            writes.Add(CellMetadataWrite.SetChannel(new BlockCoordinate(x % 32, 10 + (x / 32), 3), Crack, 3));
        }

        server.Batches.WriteMetadata(server.Terrain, default, BlockCause.Command, writes);
        pair.RunUntil(() => client.World.Received.Diffs.Count == 1, "the difference");

        Assert.False(client.World.Received.Diffs[0].IsCompressed);
        Assert.Equal(0, pair.Statistics(client).Diffs.CompressedDiffs);
    }

    [Fact]
    public void Asks_for_the_chunk_again_when_a_difference_continues_from_another_version()
    {
        using var pair = new StreamPair();
        StreamEngine client = Ready(pair);
        World server = pair.Server.World;
        uint stone = server.Blocks.Get(StreamEngine.StoneId).DefaultState;
        var chunk = new ChunkCoordinate(0, 0, 0);
        long records = client.World.Received.Records.Count;

        // A difference from a version the client never had.
        uint known = client.World.Received.Records.Single(r => r.Chunk == chunk).Version;
        SendCrafted(pair, client, chunk, before: known + 1000, after: known + 1001, state: stone);
        pair.RunUntil(() => client.World.Received.Records.Count > records, "the chunk sent again");
        pair.Settle();

        Assert.True(client.World.Chunks.TryGetReceiveStatistics(out ChunkReceiveStatistics received));
        Assert.Equal(1, received.Diffs.VersionMismatches);
        Assert.Equal(1, received.Diffs.ResendsRequested);
        Assert.Equal(0, received.Diffs.DiffsApplied);
        Assert.Contains(client.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("again, whole", StringComparison.Ordinal));
        Assert.Equal(1, pair.Statistics(client).Diffs.Resends);
        Assert.Equal(0u, client.World.Terrain.GetBlock(Cell));

        // The record that came brings the chain back: a real change applies.
        server.Batches.Place(server.Terrain, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(Cell, stone)]);
        pair.RunUntil(() => client.World.Terrain.GetBlock(Cell) == stone, "the block after the new record");
        Assert.True(client.World.Chunks.TryGetReceiveStatistics(out received));
        Assert.Equal(1, received.Diffs.VersionMismatches);
        Assert.Equal(1, received.Diffs.DiffsApplied);
    }

    [Fact]
    public void Asks_for_the_chunk_again_when_a_difference_does_not_read()
    {
        using var pair = new StreamPair();
        StreamEngine client = Ready(pair);
        var chunk = new ChunkCoordinate(0, 0, 0);
        long records = client.World.Received.Records.Count;
        uint known = client.World.Received.Records.Single(r => r.Chunk == chunk).Version;

        // The right version, but a state the session table does not know.
        client.World.Received.Strict = false;
        SendCrafted(pair, client, chunk, before: known, after: known + 1, state: 60_000);
        pair.RunUntil(() => client.World.Received.Records.Count > records, "the chunk sent again");

        Assert.True(client.World.Chunks.TryGetReceiveStatistics(out ChunkReceiveStatistics received));
        Assert.Equal(1, received.Diffs.DiffsRejected);
        Assert.Equal(1, received.Diffs.ResendsRequested);
        Assert.Equal(ConnectionState.Connected, client.Network.Connections[0].State);
    }

    [Fact]
    public void Applies_a_difference_that_arrives_before_the_record_of_its_chunk_landed()
    {
        using var pair = new StreamPair();
        StreamEngine client = Ready(pair);
        World server = pair.Server.World;
        uint stone = server.Blocks.Get(StreamEngine.StoneId).DefaultState;
        var chunk = new ChunkCoordinate(0, 0, 0);
        Assert.True(server.Terrain.Storage.TryGetChunk(chunk, out Chunk? source));
        IChunkSerialization serialization = server.Context.Resolve<IChunkSerialization>();
        var buffer = new ChunkBuffer();
        serialization.Write(server.Terrain, source!, buffer, new ChunkWriteOptions(ChunkSections.Channels | ChunkSections.BlockData, ReplicatedOnly: true));

        // The record, and right behind it a difference from its version: the chunk is not reloaded yet when it arrives.
        using var writer = new ChunkRecordWriter();
        Assert.True(writer.TryWrite(chunk, 500u, buffer.WrittenSpan, default, out _));
        NetworkConnection connection = pair.ServerConnection(client);
        for (int i = 0; i < writer.FragmentCount; i++)
        {
            Assert.True(pair.Server.Network.Send(connection, pair.Server.Extension.Wire!.Chunk, writer.GetFragment(i)));
        }

        SendCrafted(pair, client, chunk, before: 500, after: 501, state: stone);
        pair.RunUntil(() => client.World.Terrain.GetBlock(Cell) == stone, "the difference after the record");

        Assert.True(client.World.Chunks.TryGetReceiveStatistics(out ChunkReceiveStatistics received));
        Assert.Equal(1, received.Diffs.DiffsApplied);
        Assert.Equal(0, received.Diffs.VersionMismatches);
        Assert.Equal(0, client.Extension.Receiver!.WaitingDiffs);
    }

    [Fact]
    public void Sends_differences_without_allocating_once_the_traffic_is_steady()
    {
        using var pair = new StreamPair();
        StreamEngine client = Ready(pair);
        World server = pair.Server.World;
        uint stone = server.Blocks.Get(StreamEngine.StoneId).DefaultState;
        bool placed = false;

        void Round()
        {
            // A change every tick: a block placed, then broken.
            for (int tick = 0; tick < 4; tick++)
            {
                var batch = new BlockBatch { Cause = BlockCause.Hand };
                batch.Add(new BlockChange(new BlockPosition(server.Terrain.Identifier, Cell.X, Cell.Y, Cell.Z), 0, placed ? 0u : stone));
                placed = !placed;
                server.Batches.SubmitTechnical(batch);
                pair.Frame();
            }

            pair.Frame();
            Thread.Sleep(1);
        }

        // The pools, the dictionaries, and the buffers grow to the traffic.
        for (int i = 0; i < 10; i++)
        {
            Round();
        }

        // The runtime may allocate now and then on this thread: a round without allocation must come.
        long allocated = -1;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long before = pair.Statistics(client).Diffs.Total;
            server.Allocated = 0;
            server.Measuring = true;
            Round();
            server.Measuring = false;
            allocated = server.Allocated;
            Assert.True(pair.Statistics(client).Diffs.Total > before);
        }

        Assert.Equal(0, allocated);
    }

    private sealed class Names(params string[] names) : IChannelIdentities
    {
        private readonly byte[][] _names = [.. names.Select(System.Text.Encoding.UTF8.GetBytes)];

        public int Bits { [HotPath] get; } = 3;

        [HotPath]
        public ReadOnlySpan<byte> GetName(uint identity) => _names[identity - 1];

        public bool TryGetIdentity(string name, out uint identity)
        {
            identity = (uint)(Array.IndexOf(names, name) + 1);
            return identity != 0;
        }
    }

    /// <summary>Readies a client with every chunk of its area held and loaded.</summary>
    private static StreamEngine Ready(StreamPair pair)
    {
        StreamEngine client = pair.Connect();
        pair.Settle();
        pair.RunUntil(
            () => client.World.Loading.PendingChunks == 0 && client.World.Received.Held.All(c => client.World.Loading.GetStatus(client.World.Terrain, c).IsLoaded),
            "the chunks of the client");
        client.World.Received.Diffs.Clear();
        return client;
    }

    /// <summary>Sends a client a difference of one cell, written by hand, as a server would.</summary>
    private static void SendCrafted(StreamPair pair, StreamEngine client, ChunkCoordinate chunk, uint before, uint after, uint state)
    {
        var payload = new DiffBuffer();
        payload.WriteVarUInt(0);
        payload.WriteVarUInt(1);
        payload.WriteUInt16((ushort)VoxelCoordinates.ToIndex(Cell));
        payload.WriteVarUInt(state);
        var record = new DiffBuffer();
        ChunkDiffWire.WriteHeader(record, new ChunkDiffHeader(chunk, before, after, 0, payload.Length, 0, payload.Length));
        record.WriteBytes(payload.Span);
        byte[] message = [0, .. record.Span];
        Assert.True(pair.Server.Network.Send(pair.ServerConnection(client), pair.Server.Extension.Wire!.Diff, message));
    }
}
