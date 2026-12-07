// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Network.Voxel.Tests.Support;
using Nobara.Voxel;

namespace Nobara.Network.Voxel.Tests;

/// <summary>The client side of the streaming of chunks, between a server and clients in separate engines linked in memory.</summary>
public sealed class ChunkReceiverTests
{
    /// <summary>The simulation extent of the server in these tests.</summary>
    private static readonly AreaExtent Simulation = new(1, 1);

    [Fact]
    public void Loads_the_terrain_the_server_sends_and_ends_the_loading_once_the_simulation_extent_is_loaded()
    {
        using var pair = new StreamPair();
        StreamEngine client = pair.Connect();
        WorldSession session = client.Session!;
        pair.RunUntil(() => session.State == SessionState.Active, "the session of the client");

        // The session is active only once every chunk of the simulation extent is loaded on the client.
        LoadingTask task = Assert.Single(session.Loading.Tasks, t => t.Name == ChunkReceiver.LoadingTaskName);
        Assert.Equal(LoadingTaskState.Completed, task.State);
        AreaCell center = pair.Area.Center;
        Grid terrain = client.World.Terrain;
        Assert.All(Cells(center, Simulation), c => Assert.True(client.World.Loading.GetStatus(terrain, c).IsLoaded, $"The chunk {c} is not loaded."));

        pair.Settle();
        WaitLoaded(pair, client);
        AssertSameBlocks(pair.Server.World.Terrain, terrain, client.World.Received.Held);

        // The chunks of a client are held at the level Loaded: their blocks never tick.
        Assert.All(client.World.Received.Held, c => Assert.Equal(new ChunkStatus(ChunkLoadState.Loaded, TicketLevel.Loaded), client.World.Loading.GetStatus(terrain, c)));

        ChunkStreamStatistics sent = pair.Statistics(client);
        Assert.True(client.World.Chunks.TryGetReceiveStatistics(out ChunkReceiveStatistics received));
        Assert.Equal(sent.ChunksSent, received.ChunksReceived);
        Assert.Equal(sent.BytesSent, received.BytesReceived);
        Assert.Equal(0, received.RejectedRecords);
        Assert.NotNull(received.SimulationAreaLoadTime);
        Assert.True(received.SimulationAreaLoadTime > TimeSpan.Zero);

        // A server has no receiver.
        Assert.False(pair.Server.World.Chunks.TryGetReceiveStatistics(out _));
    }

    [Fact]
    public void Knows_the_heights_the_server_sends_above_the_chunks_it_holds()
    {
        // On the server, a block high above the ground, in a chunk the view of the client does not reach.
        using var pair = new StreamPair(server: w => w.Sessions.SubscribeStarted(w.Context, _ =>
            w.Loading.AddAreaTicket(w.Context, w.Terrain, WorldPosition.FromBlocks(16, 16, 16), new ChunkArea(4, 4), TicketLevel.Loaded)));
        World server = pair.Server.World;
        pair.RunUntil(() => server.Loading.PendingChunks == 0 && server.Loading.LoadedChunks > 0, "the preloaded chunks");
        uint stone = server.Blocks.Get(StreamEngine.StoneId).DefaultState;
        var batch = new BlockBatch { Cause = BlockCause.Command };
        batch.Add(new BlockChange(new BlockPosition(server.Terrain.Identifier, 3, 100, 4), 0, stone));
        server.Batches.SubmitTechnical(batch);
        pair.RunUntil(() => server.Terrain.GetBlock(new BlockCoordinate(3, 100, 4)) == stone, "the block");

        StreamEngine client = pair.Connect();
        pair.Settle();
        WaitLoaded(pair, client);

        Grid terrain = client.World.Terrain;
        Assert.False(client.World.Loading.GetStatus(terrain, new ChunkCoordinate(0, 3, 0)).IsLoaded);
        IHeightMaps heights = client.World.Context.Resolve<IHeightMaps>();
        Assert.True(heights.TryGetHeight(terrain, 3, 4, out int height));
        Assert.Equal(100, height);
    }

    [Fact]
    public void Releases_the_chunks_the_server_tells_it_to_forget()
    {
        using var pair = new StreamPair();
        StreamEngine client = pair.Connect();
        pair.Settle();
        WaitLoaded(pair, client);
        Grid terrain = client.World.Terrain;
        HashSet<ChunkCoordinate> before = [.. client.World.Received.Held];

        // Far along X: every chunk leaves the area, and others come.
        pair.Area.Move(WorldPosition.FromBlocks(16 + (32 * 10), 16, 16));
        pair.Settle();
        WaitLoaded(pair, client);

        Assert.All(before, c => Assert.Null(client.World.Loading.GetStatus(terrain, c).Level));
        Assert.Equal(client.World.Received.Held.Count, client.Extension.Receiver!.HeldChunks);
        Assert.Equal(pair.Area.CellCount, client.World.Received.Held.Count);
        AssertSameBlocks(pair.Server.World.Terrain, terrain, client.World.Received.Held);
    }

    [Fact]
    public void Forgets_every_chunk_when_the_area_moves_to_another_dimension()
    {
        // The client holds the terrain of the default dimension only: the chunks of the other one have nowhere to go.
        var other = new DimensionId(1);
        using var pair = new StreamPair(server: w => w.Worlds.AddDimension(other));
        StreamEngine client = pair.Connect();
        pair.Settle();
        WaitLoaded(pair, client);
        Grid terrain = client.World.Terrain;
        HashSet<ChunkCoordinate> before = [.. client.World.Received.Held];
        long received = Receipt(client).ChunksReceived;

        pair.Area.MoveTo(other, WorldPosition.FromBlocks(16, 16, 16));
        pair.Settle();
        pair.RunUntil(() => client.World.Loading.PendingChunks == 0, "the chunks released");

        Assert.True(Receipt(client).ChunksReceived > received, "The server sent nothing of the other dimension.");
        Assert.Equal(0, client.Extension.Receiver!.HeldChunks);
        Assert.All(before, c => Assert.Null(client.World.Loading.GetStatus(terrain, c).Level));
        Assert.Contains(client.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("has no terrain", StringComparison.Ordinal));
        Assert.Equal(ConnectionState.Connected, client.Network.Connections[0].State);
        Assert.Equal(SessionState.Active, client.Session!.State);
    }

    [Fact]
    public void Ends_the_loading_when_the_area_starts_in_a_dimension_the_client_does_not_hold()
    {
        var other = new DimensionId(1);
        using var pair = new StreamPair(s => s.Entry = new WorldEntry(other, WorldPosition.FromBlocks(16, 16, 16)), server: w => w.Worlds.AddDimension(other));
        StreamEngine client = pair.Connect();
        pair.RunUntil(() => client.Session!.State == SessionState.Active, "the session of the client");

        LoadingTask task = Assert.Single(client.Session!.Loading.Tasks, t => t.Name == ChunkReceiver.LoadingTaskName);
        Assert.Equal(LoadingTaskState.Completed, task.State);
        Assert.Contains(client.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("has no terrain", StringComparison.Ordinal));
        Assert.Equal(0, client.Extension.Receiver!.HeldChunks);
    }

    [Fact]
    public void Never_asks_a_local_generator_for_the_terrain_while_connected()
    {
        // A ticket of the client as its session starts, while it is still connecting, before the server tells its area.
        CountingProvider? local = null;
        ChunkTicket? early = null;
        var near = new ChunkCoordinate(0, -1, 0);
        using var pair = new StreamPair(client: w =>
        {
            local = new CountingProvider(() => w.Blocks.Get(StreamEngine.StoneId).DefaultState);
            w.Loading.AddProvider(w.Context, local);
            w.Sessions.SubscribeStarting(w.Context, _ => early = w.Loading.AddTicket(w.Context, w.Terrain, near, TicketLevel.Loaded));
        });
        StreamEngine client = pair.Connect();
        Assert.NotNull(early);
        pair.Settle();
        WaitLoaded(pair, client);

        // A ticket of the client on a chunk far beyond its area: the server never sends it, and the client does not generate it.
        Grid terrain = client.World.Terrain;
        AreaCell center = pair.Area.Center;
        var far = new ChunkCoordinate(center.X + 50, center.Y - 1, center.Z);
        using ChunkTicket ticket = client.World.Loading.AddTicket(client.World.Context, terrain, far, TicketLevel.Loaded);
        for (int frame = 0; frame < 30; frame++)
        {
            pair.Frame();
            Thread.Sleep(1);
        }

        Assert.Equal(ChunkLoadState.Loading, client.World.Loading.GetStatus(terrain, far).State);
        Assert.Equal(0, local!.Calls);

        // The chunk of the early ticket is the one the server sent.
        Assert.Contains(near, client.World.Received.Held);
        Assert.True(client.World.Loading.GetStatus(terrain, near).IsLoaded);
        early!.Dispose();
        AssertSameBlocks(pair.Server.World.Terrain, terrain, client.World.Received.Held);
    }

    [Fact]
    public void Leaves_the_terrain_to_the_local_providers_of_a_client_that_does_not_connect()
    {
        CountingProvider? local = null;
        using var client = new StreamEngine(Side.Client, new LinkHub())
        {
            Setup = w =>
            {
                local = new CountingProvider(() => w.Blocks.Get(StreamEngine.StoneId).DefaultState);
                w.Loading.AddProvider(w.Context, local);
            },
        };
        client.Start();
        WorldSession session = client.World.Sessions.Start();
        RunUntil(client, () => session.State == SessionState.Active, "the local session");

        Grid terrain = client.World.Terrain;
        var chunk = new ChunkCoordinate(0, -1, 0);
        using ChunkTicket ticket = client.World.Loading.AddTicket(client.World.Context, terrain, chunk, TicketLevel.Loaded);
        RunUntil(client, () => client.World.Loading.GetStatus(terrain, chunk).IsLoaded, "the local chunk");

        Assert.True(local!.Calls > 0);
        Assert.Equal(client.World.Blocks.Get(StreamEngine.StoneId).DefaultState, terrain.GetBlock(new BlockCoordinate(5, -5, 5)));
        Assert.DoesNotContain(session.Loading.Tasks, t => t.Name == ChunkReceiver.LoadingTaskName);
    }

    [Fact]
    public void Leaves_empty_the_chunk_of_a_record_that_does_not_read_counts_it_and_stays_connected()
    {
        using var pair = new StreamPair();
        StreamEngine client = pair.Connect();
        pair.Settle();
        WaitLoaded(pair, client);
        Grid terrain = client.World.Terrain;
        AreaCell center = pair.Area.Center;
        var chunk = new ChunkCoordinate(center.X, center.Y - 1, center.Z);
        Assert.NotEqual(0, Solid(terrain, chunk));

        // A record whose header holds, but whose serialized chunk is not one.
        client.World.Received.Strict = false;
        using var writer = new ChunkRecordWriter();
        Assert.True(writer.TryWrite(chunk, 7u, Enumerable.Repeat((byte)0xFF, 300).ToArray(), default, out _));
        SendFragments(pair, client, writer);
        pair.RunUntil(() => Receipt(client).RejectedRecords == 1 && Solid(terrain, chunk) == 0, "the empty chunk");
        Assert.Contains(client.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("does not read", StringComparison.Ordinal));

        // A fragment without a valid flag, then a truncated header: refused as they arrive.
        NetworkConnection connection = pair.ServerConnection(client);
        ByteMessageType type = pair.Server.Extension.Wire!.Chunk;
        Assert.True(pair.Server.Network.Send(connection, type, [7, 1, 2, 3]));
        Assert.True(pair.Server.Network.Send(connection, type, [0, 0x80]));
        pair.RunUntil(() => Receipt(client).RejectedRecords == 3, "the refused records");

        Assert.Equal(ConnectionState.Connected, client.Network.Connections[0].State);
        Assert.Equal(ConnectionState.Connected, connection.State);
        Assert.True(client.World.Loading.GetStatus(terrain, chunk).IsLoaded);
    }

    [Fact]
    public void Loads_an_area_one_billion_blocks_from_the_origin()
    {
        using var pair = new StreamPair(s => s.Entry = new WorldEntry(DimensionId.Default, WorldPosition.FromBlocks(-1_000_000_000, 16, 1_000_000_000)));
        StreamEngine client = pair.Connect();
        pair.RunUntil(() => client.Session!.State == SessionState.Active, "the session of the client");
        pair.Settle();
        WaitLoaded(pair, client);

        Assert.Equal(new AreaCell(-1_000_000_000 / 32, 0, 1_000_000_000 / 32), pair.Area.Center);
        AssertSameBlocks(pair.Server.World.Terrain, client.World.Terrain, client.World.Received.Held);
    }

    [Fact]
    public void Receives_chunks_without_allocating_once_the_traffic_is_steady()
    {
        using var pair = new StreamPair();
        StreamEngine client = pair.Connect();
        pair.Settle();
        WaitLoaded(pair, client);
        World server = pair.Server.World;
        IChunkSerialization serialization = server.Context.Resolve<IChunkSerialization>();
        var options = new ChunkWriteOptions(ChunkSections.Channels | ChunkSections.BlockData, ReplicatedOnly: true);
        ChunkCoordinate[] chunks = client.World.Received.Held.Take(8).ToArray();
        var buffer = new ChunkBuffer();
        using var writer = new ChunkRecordWriter();

        // The server sends again chunks the client holds: the client keeps their records and asks nVoxel to produce them again.
        void Round()
        {
            client.World.Received.Clear();
            foreach (ChunkCoordinate chunk in chunks)
            {
                Assert.True(server.Terrain.Storage.TryGetChunk(chunk, out Chunk? source));
                buffer.Clear();
                serialization.Write(server.Terrain, source!, buffer, options);
                Assert.True(writer.TryWrite(chunk, 7u, buffer.WrittenSpan, default, out _));
                SendFragments(pair, client, writer);
            }

            for (int frame = 0; frame < 4; frame++)
            {
                pair.Frame();
                Thread.Sleep(1);
            }
        }

        // The pools, the dictionaries, and the buffers grow to the traffic.
        for (int i = 0; i < 10; i++)
        {
            Round();
        }

        // The runtime may allocate now and then on this thread, such as while it compiles methods again: a round without allocation must come.
        long allocated = -1;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long before = Receipt(client).ChunksReceived;
            client.World.ReceiptAllocated = 0;
            client.World.Measuring = true;
            Round();
            client.World.Measuring = false;
            allocated = client.World.ReceiptAllocated;
            Assert.Equal(before + chunks.Length, Receipt(client).ChunksReceived);
        }

        Assert.Equal(0, allocated);
        Assert.Equal(0, Receipt(client).RejectedRecords);
    }

    /// <summary>Runs frames of an engine alone until a condition holds.</summary>
    private static void RunUntil(StreamEngine engine, Func<bool> condition, string what)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"Timed out waiting for {what}.");
            engine.Frame();
            Thread.Sleep(1);
        }
    }

    private static ChunkReceiveStatistics Receipt(StreamEngine client)
    {
        Assert.True(client.World.Chunks.TryGetReceiveStatistics(out ChunkReceiveStatistics statistics));
        return statistics;
    }

    /// <summary>Sends the fragments of the last record of a writer from the server to a client.</summary>
    private static void SendFragments(StreamPair pair, StreamEngine client, ChunkRecordWriter writer)
    {
        NetworkConnection connection = pair.ServerConnection(client);
        for (int i = 0; i < writer.FragmentCount; i++)
        {
            Assert.True(pair.Server.Network.Send(connection, pair.Server.Extension.Wire!.Chunk, writer.GetFragment(i)));
        }
    }

    /// <summary>Runs frames until every chunk the client holds is loaded in a terrain, the default one unless given.</summary>
    private static void WaitLoaded(StreamPair pair, StreamEngine client, Grid? terrain = null)
    {
        terrain ??= client.World.Terrain;
        pair.RunUntil(
            () => client.World.Loading.PendingChunks == 0 && client.World.Received.Held.All(c => client.World.Loading.GetStatus(terrain, c).IsLoaded),
            "the chunks of the client");
    }

    /// <summary>Checks that the chunks of the client hold the blocks of the server; the two sides have the same blocks, so the states agree once translated.</summary>
    private static void AssertSameBlocks(Grid server, Grid client, IEnumerable<ChunkCoordinate> chunks)
    {
        int count = 0;
        foreach (ChunkCoordinate chunk in chunks)
        {
            Assert.True(server.Storage.TryGetChunk(chunk, out Chunk? expected), $"The server lacks the chunk {chunk}.");
            bool loaded = client.Storage.TryGetChunk(chunk, out Chunk? actual);
            int different = 0;
            for (int i = 0; i < Chunk.Volume; i++)
            {
                different += expected!.GetState(i) == (loaded ? actual!.GetState(i) : 0) ? 0 : 1;
            }

            Assert.True(different == 0, $"{different} blocks of the chunk {chunk} differ.");
            count++;
        }

        Assert.True(count > 0, "No chunk to compare.");
    }

    /// <summary>Counts the blocks other than air in a chunk of the client.</summary>
    private static int Solid(Grid terrain, ChunkCoordinate chunk)
    {
        if (!terrain.Storage.TryGetChunk(chunk, out Chunk? loaded))
        {
            return 0;
        }

        int count = 0;
        for (int i = 0; i < Chunk.Volume; i++)
        {
            count += loaded!.GetState(i) == 0 ? 0 : 1;
        }

        return count;
    }

    /// <summary>The chunks of an extent around a cell.</summary>
    private static HashSet<ChunkCoordinate> Cells(AreaCell center, AreaExtent extent)
    {
        var cells = new HashSet<ChunkCoordinate>();
        for (int x = -extent.Radius; x <= extent.Radius; x++)
        {
            for (int z = -extent.Radius; z <= extent.Radius; z++)
            {
                for (int y = -extent.Height; y <= extent.Height; y++)
                {
                    if (extent.Contains(x, y, z))
                    {
                        cells.Add(new ChunkCoordinate(center.X + x, center.Y + y, center.Z + z));
                    }
                }
            }
        }

        return cells;
    }
}
