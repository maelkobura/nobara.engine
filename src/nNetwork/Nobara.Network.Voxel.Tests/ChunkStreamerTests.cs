// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using Nobara.Blocks;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Network.Voxel.Tests.Support;
using Nobara.Voxel;

namespace Nobara.Network.Voxel.Tests;

/// <summary>The server side of the streaming of chunks, between a server and clients in separate engines linked in memory.</summary>
public sealed class ChunkStreamerTests
{
    /// <summary>The view of the server in these tests (<c>voxel.viewRadius</c>, <c>voxel.viewHeight</c>).</summary>
    private static readonly AreaExtent View = new(3, 1);

    /// <summary>The simulation extent of the server in these tests.</summary>
    private static readonly AreaExtent Simulation = new(1, 1);

    [Fact]
    public void Gives_the_areas_the_extents_of_the_voxel_world_of_the_server()
    {
        using var pair = new StreamPair();
        pair.Connect();

        Assert.Equal(View, pair.Server.Network.Areas.DefaultView);
        Assert.Equal(Simulation, pair.Server.Network.Areas.DefaultSimulation);
        Assert.Equal(View, pair.Area.View);

        // A client has no streamer, so no measurement.
        Assert.False(pair.Client.World.Chunks.TryGetStatistics(pair.Client.Network.Connections[0], out _));
    }

    [Fact]
    public void Places_the_tickets_of_a_client_and_releases_them_when_it_leaves()
    {
        using var pair = new StreamPair();
        StreamEngine client = pair.Connect();
        IChunkLoading loading = pair.Server.World.Loading;
        AreaCell center = pair.Area.Center;

        AreaTicketView[] tickets = loading.AreaTickets.Where(t => t.OwnerId == NetworkVoxelModule.ModuleId).ToArray();
        Assert.Equal(2, tickets.Length);
        Assert.Contains(tickets, t => t.Level == TicketLevel.Active && t.Area == new ChunkArea(Simulation.Radius, Simulation.Height));
        Assert.Contains(tickets, t => t.Level == TicketLevel.Loaded && t.Area == new ChunkArea(View.Radius, View.Height));
        Assert.All(tickets, t => Assert.Equal(new ChunkCoordinate(center.X, center.Y, center.Z), t.Center));

        NetworkConnection connection = pair.ServerConnection(client);
        client.Network.Disconnect(client.Network.Connections[0]);
        pair.RunUntil(() => connection.State == ConnectionState.Disconnected, "the disconnection");

        Assert.DoesNotContain(loading.AreaTickets, t => t.OwnerId == NetworkVoxelModule.ModuleId);
        Assert.False(pair.Server.World.Chunks.TryGetStatistics(connection, out _));
    }

    [Fact]
    public void Sends_the_area_then_the_simulation_extent_then_the_rest_by_distance_and_says_when_the_simulation_is_sent()
    {
        using var pair = new StreamPair(server: Preload);
        pair.RunUntil(() => pair.Server.World.Loading.PendingChunks == 0 && pair.Server.World.Loading.LoadedChunks > 0, "the preloaded chunks");
        pair.Connect();
        pair.Settle();

        Received received = pair.Client.World.Received;
        InterestArea area = pair.Area;
        AreaCell center = area.Center;
        HashSet<ChunkCoordinate> expected = Cells(center, View);
        Assert.Equal(expected, received.Held);
        Assert.Equal(expected.Count, received.Records.Count);

        // The area comes first, without the simulation; then again once the simulation is sent.
        Assert.Equal(('a', 0), received.Order[0]);
        AreaMessage first = received.Areas[0];
        Assert.Equal(new AreaMessage { Dimension = 0, CenterX = center.X, CenterY = center.Y, CenterZ = center.Z, ViewRadius = 3, ViewHeight = 1, SimulationRadius = 1, SimulationHeight = 1 }, first);
        AreaMessage sent = Assert.Single(received.Areas, a => a.SimulationSent);
        Assert.Equal(first with { SimulationSent = true }, sent);

        int simulation = Cells(center, Simulation).Count;
        Assert.Equal(Cells(center, Simulation), received.Records.Take(simulation).Select(r => r.Chunk).ToHashSet());
        long[] keys = received.Records.Skip(simulation).Select(r => Key(center, r.Chunk)).ToArray();
        Assert.Equal(keys.Order(), keys);
        long[] inner = received.Records.Take(simulation).Select(r => Key(center, r.Chunk)).ToArray();
        Assert.Equal(inner.Order(), inner);

        // The area that says the simulation is sent follows its last chunk.
        int lastSimulation = received.Order.IndexOf(('c', simulation - 1));
        Assert.True(received.Order.IndexOf(('a', received.Areas.IndexOf(sent))) > lastSimulation);

        ChunkStreamStatistics statistics = pair.Statistics(pair.Client);
        Assert.Equal(expected.Count, statistics.ChunksSent);
        Assert.Equal(0, statistics.PendingChunks);
        Assert.NotNull(statistics.SimulationAreaTime);
        Assert.True(statistics.SimulationAreaTime > TimeSpan.Zero);
        Assert.Null(statistics.ViewLimit);
        Assert.True(statistics.RawBytes > statistics.BytesSent / 2);
    }

    [Fact]
    public void Sends_every_chunk_of_a_view_wider_than_the_cells_a_tick_passes_while_they_load()
    {
        // More cells than the selection passes in a tick while their chunks load: the farther ones come at later ticks, none twice.
        var view = new AreaExtent(7, 2);
        using var pair = new StreamPair(s => s
            .Setting(VoxelSettings.ViewRadius, view.Radius.ToString(System.Globalization.CultureInfo.InvariantCulture), distribution: false)
            .Setting(VoxelSettings.ViewHeight, view.Height.ToString(System.Globalization.CultureInfo.InvariantCulture), distribution: false));
        pair.Connect();
        HashSet<ChunkCoordinate> expected = Cells(pair.Area.Center, view);
        Assert.True(expected.Count > ChunkStreamer.MaxUnloadedPerTick);
        pair.RunUntil(() => pair.Statistics(pair.Client).ChunksSent >= expected.Count && pair.Statistics(pair.Client).PendingChunks == 0, "the view", seconds: 60);
        pair.Settle();

        Received received = pair.Client.World.Received;
        Assert.Equal(expected, received.Held);
        Assert.Equal(expected.Count, received.Records.Count);
    }

    [Fact]
    public void Moving_the_area_sends_the_chunks_that_enter_and_forgets_only_those_beyond_the_margin()
    {
        using var pair = new StreamPair();
        pair.Connect();
        pair.Settle();
        Received received = pair.Client.World.Received;
        InterestArea area = pair.Area;
        AreaCell start = area.Center;
        received.Clear();

        // One cell along X: the cells that enter come; those that left the view stay, within the margin.
        area.Move(Blocks(1, 0));
        pair.Settle();
        HashSet<ChunkCoordinate> entered = Cells(start with { X = start.X + 1 }, View);
        entered.ExceptWith(Cells(start, View));
        Assert.NotEmpty(entered);
        Assert.Equal(entered, received.Records.Select(r => r.Chunk).ToHashSet());
        Assert.Equal(entered.Count, received.Records.Count);
        Assert.Empty(received.Unloads);

        // Back over the edge of the cell: nothing comes and nothing goes.
        received.Clear();
        area.Move(Blocks(0, 0));
        pair.Settle();
        Assert.Empty(received.Records);
        Assert.Empty(received.Unloads);

        // Four cells along X: the cells beyond the margin are forgotten, and the client holds what the area holds.
        area.Move(Blocks(4, 0));
        pair.Settle();
        Assert.NotEmpty(received.Unloads);
        Assert.All(received.Unloads, c => Assert.False(area.Contains(Cell(c))));
        Assert.Equal(area.CellCount, received.Held.Count);
        Assert.All(received.Held, c => Assert.True(area.Contains(Cell(c))));
        Assert.Equal(received.Held.Count, pair.Statistics(pair.Client).ChunksSent - received.Unloads.Count);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(0, 1)]
    public void Going_back_and_forth_over_the_edge_of_a_chunk_unloads_and_loads_nothing_on_the_server(int x, int y)
    {
        using var pair = new StreamPair(ShortDelay);
        pair.Connect();
        pair.Settle();
        IChunkLoading loading = pair.Server.World.Loading;
        InterestArea area = pair.Area;
        AreaCell start = area.Center;
        var changes = new List<ChunkResidencyChange>();
        using ChunkResidencySubscription subscription = loading.SubscribeResidency(pair.Server.World.Context, changes.Add);

        // The first step loads the chunks that enter the view, and nothing else.
        area.Move(Blocks(x, y));
        pair.Settle();
        PassDelay(pair);
        HashSet<ChunkCoordinate> entered = Cells(new AreaCell(start.X + x, start.Y + y, start.Z), View);
        entered.ExceptWith(Cells(start, View));
        Assert.All(changes, c => Assert.Equal(ChunkResidencyKind.Loaded, c.Kind));
        Assert.Equal(entered, changes.Select(c => c.Chunk).ToHashSet());
        Assert.Equal(entered.Count, changes.Count);

        changes.Clear();
        for (int i = 0; i < 3; i++)
        {
            area.Move(Blocks(0, 0));
            PassDelay(pair);
            area.Move(Blocks(x, y));
            PassDelay(pair);
        }

        Assert.Empty(changes);

        // Every chunk the client holds is in memory on the server.
        Assert.Equal(area.CellCount, loading.LoadedChunks);
        Assert.All(pair.Client.World.Received.Held, c => Assert.True(loading.GetStatus(pair.Server.World.Terrain, c).IsLoaded));
    }

    [Fact]
    public void Releases_the_chunks_of_the_margin_when_their_cells_leave_and_when_the_client_leaves()
    {
        using var pair = new StreamPair(ShortDelay);
        StreamEngine client = pair.Connect();
        pair.Settle();
        IChunkLoading loading = pair.Server.World.Loading;
        InterestArea area = pair.Area;

        // A client that does not move holds its view, without the margin.
        PassDelay(pair);
        Assert.Equal(View.Count, loading.LoadedChunks);

        area.Move(Blocks(1, 0));
        pair.Settle();
        PassDelay(pair);
        Assert.True(area.CellCount > View.Count);
        Assert.Equal(area.CellCount, loading.LoadedChunks);

        // Walking on, the margin follows: what leaves the area leaves memory.
        area.Move(Blocks(2, 0));
        pair.Settle();
        area.Move(Blocks(3, 0));
        pair.Settle();
        PassDelay(pair);
        Assert.All(Cells(Cell(new ChunkCoordinate(0, 0, 0)), new AreaExtent(View.Radius + 3, View.Height)), c =>
            Assert.True(area.Contains(Cell(c)) || !loading.GetStatus(pair.Server.World.Terrain, c).IsLoaded, $"{c} is still in memory."));

        // Far away, nothing of the old place stays.
        area.Move(Blocks(100, 0));
        pair.Settle();
        PassDelay(pair);
        Assert.Equal(View.Count, loading.LoadedChunks);

        area.Move(Blocks(101, 0));
        pair.Settle();
        client.Network.Disconnect(client.Network.Connections[0]);
        pair.RunUntil(() => loading.LoadedChunks == 0, "the unloading of every chunk");
    }

    [Fact]
    public void Releases_the_chunks_of_the_margin_when_the_area_moves_to_another_dimension()
    {
        var other = new DimensionId(1);
        using var pair = new StreamPair(ShortDelay, w => w.Worlds.AddDimension(other));
        pair.Connect();
        pair.Settle();
        IChunkLoading loading = pair.Server.World.Loading;
        pair.Area.Move(Blocks(1, 0));
        pair.Settle();
        Assert.True(pair.Area.CellCount > View.Count);

        pair.Area.MoveTo(other, Blocks(0, 0));
        pair.Settle();
        PassDelay(pair);

        // Only the view of the other dimension is left.
        Assert.Equal(View.Count, loading.LoadedChunks);
    }

    [Fact]
    public void A_view_that_shrinks_frees_its_chunks_without_a_margin()
    {
        var smaller = new AreaExtent(View.Radius - 1, View.Height);
        using var pair = new StreamPair(ShortDelay);
        pair.Connect();
        pair.Settle();
        IChunkLoading loading = pair.Server.World.Loading;

        // Not LimitView: on a server with little load, the reducer of views lifts the caps.
        pair.Area.SetView(smaller);
        PassDelay(pair);

        Assert.Equal(smaller.Count, loading.LoadedChunks);

        // After a move, the chunks of the margin are held; a smaller view still holds no more.
        pair.Area.SetView(View);
        pair.Settle();
        pair.Area.Move(Blocks(1, 0));
        pair.Settle();
        PassDelay(pair);
        int before = loading.LoadedChunks;
        Assert.True(before > View.Count);
        pair.Area.SetView(smaller);
        PassDelay(pair);
        Assert.True(loading.LoadedChunks < before);
        Assert.All(Cells(Cell(new ChunkCoordinate(0, 0, 0)), new AreaExtent(View.Radius + 2, View.Height)), c =>
            Assert.True(pair.Area.Contains(Cell(c)) || !loading.GetStatus(pair.Server.World.Terrain, c).IsLoaded, $"{c} is still in memory."));
    }

    [Fact]
    public void Keeps_to_the_rate_of_a_client_over_several_seconds()
    {
        const int rate = 16;
        using var pair = new StreamPair(s => s.Setting(NetworkVoxelSettings.Rate, rate.ToString(System.Globalization.CultureInfo.InvariantCulture)), Preload);
        pair.RunUntil(() => pair.Server.World.Loading.PendingChunks == 0 && pair.Server.World.Loading.LoadedChunks > 0, "the preloaded chunks");
        pair.Connect();
        long start = pair.Statistics(pair.Client).BytesSent;

        const int seconds = 2;
        for (int i = 0; i < seconds * 30; i++)
        {
            pair.Frame();
        }

        // The bucket holds a burst at most; the last record of a tick may take the tokens below zero.
        ChunkStreamStatistics statistics = pair.Statistics(pair.Client);
        long sent = statistics.BytesSent - start;
        long allowed = (rate * 1024 * seconds) + ChunkStreamer.MinimumBurst + (8 * 1024);
        Assert.InRange(sent, rate * 1024 * seconds / 2, allowed);
        Assert.True(statistics.PendingChunks > 0, "The rate did not hold the chunks back.");
    }

    [Fact]
    public void Clients_in_the_same_place_share_the_tickets_and_the_compressed_chunks()
    {
        using var pair = new StreamPair();
        StreamEngine alice = pair.Connect("Alice", wait: false);
        StreamEngine bob = pair.Connect("Bob", wait: false);
        pair.Settle();

        int count = View.Count;
        Assert.Equal(count, pair.Server.World.Loading.LoadedChunks);
        Assert.Equal(count, pair.Statistics(alice).ChunksSent);
        Assert.Equal(count, pair.Statistics(bob).ChunksSent);
        Assert.Equal(count, pair.Server.Extension.Streamer!.EncodedChunks);
        Assert.Equal(alice.World.Received.Held, bob.World.Received.Held);
        Assert.Equal(count, alice.World.Received.Held.Count);
    }

    [Fact]
    public void Joins_the_heights_of_a_column_once_and_again_when_they_change_or_the_client_held_none_of_its_chunks()
    {
        // The chunks of the columns are all in memory before the client comes: their heights no longer change as they load.
        using var pair = new StreamPair(server: Preload);
        pair.RunUntil(() => pair.Server.World.Loading.PendingChunks == 0 && pair.Server.World.Loading.LoadedChunks > 0, "the preloaded chunks");
        pair.Connect();
        pair.Settle();
        Received received = pair.Client.World.Received;
        InterestArea area = pair.Area;

        // The first record of each column carries its heights, and no other.
        foreach (IGrouping<(int, int), ChunkRecordHeader> column in received.Records.GroupBy(r => (r.Chunk.X, r.Chunk.Z)))
        {
            Assert.True(column.First().HasHeights);
            Assert.Single(column, r => r.HasHeights);
        }

        // A block above the ground of the column (0, 0) changes its heights.
        World server = pair.Server.World;
        uint stone = server.Blocks.Get(StreamEngine.StoneId).DefaultState;
        var batch = new BlockBatch { Cause = BlockCause.Command };
        batch.Add(new BlockChange(new BlockPosition(server.Terrain.Identifier, 3, 40, 4), 0, stone));
        server.Batches.SubmitTechnical(batch);
        pair.RunUntil(() => server.Terrain.GetBlock(new BlockCoordinate(3, 40, 4)) == stone, "the block");

        // One cell up: a new layer of chunks comes, and only the record of the changed column carries heights.
        received.Clear();
        area.Move(Blocks(0, 1));
        pair.Settle();
        Assert.Equal(new AreaExtent(View.Radius, 0).Count, received.Records.Count);
        ChunkRecordHeader joined = Assert.Single(received.Records, r => r.HasHeights);
        Assert.Equal((0, 0), (joined.Chunk.X, joined.Chunk.Z));

        // Far away, then back: the client held no chunk of the columns meanwhile, so each column carries its heights again.
        area.Move(Blocks(20, 1));
        pair.Settle();
        received.Clear();
        area.Move(Blocks(0, 1));
        pair.Settle();
        Assert.Equal(View.Count, received.Records.Count);
        Assert.Equal(new AreaExtent(View.Radius, 0).Count, received.Records.Count(r => r.HasHeights));
    }

    [Fact]
    public void Grants_the_view_a_client_asks_for_within_the_view_of_the_server()
    {
        using var pair = new StreamPair();
        StreamEngine client = pair.Connect();
        pair.Settle();
        NetworkConnection connection = client.Network.Connections[0];
        ChunkWire wire = client.Extension.Wire!;

        Assert.True(client.Network.Send(connection, wire.View, new ViewRequestMessage { Radius = 2, Height = 1 }));
        pair.RunUntil(() => pair.Area.View == new AreaExtent(2, 1), "the smaller view");
        pair.Settle();
        Assert.Equal(2, client.World.Received.Areas[^1].ViewRadius);
        Assert.Equal(1, client.World.Received.Areas[^1].ViewHeight);

        Assert.True(client.Network.Send(connection, wire.View, new ViewRequestMessage { Radius = 40, Height = 64 }));
        pair.RunUntil(() => pair.Area.View == View, "the view of the server");
        pair.Settle();
        Assert.Equal(View.Radius, client.World.Received.Areas[^1].ViewRadius);
        Assert.Equal(View.Height, client.World.Received.Areas[^1].ViewHeight);
    }

    [Theory]
    [InlineData("out of range")]
    [InlineData("truncated")]
    [InlineData("trailing bytes")]
    public void Rejects_a_malformed_view_request(string fault)
    {
        using var pair = new StreamPair();
        StreamEngine client = pair.Connect();
        pair.Settle();
        byte[] payload = fault switch
        {
            "out of range" => Bits((100, 7), (1, 7)),
            "truncated" => [2],
            _ => [.. Bits((2, 7), (1, 7)), 0],
        };

        client.World.Link.SendRaw(client.World.Link.LastPeer, NetworkChannel.Messages, Record(client.Extension.Wire!.View.Id, payload));
        pair.Frame();
        pair.Frame();

        NetworkConnection connection = pair.ServerConnection(client);
        Assert.Equal(1, connection.RejectedMessages);
        Assert.Equal(View, pair.Area.View);
        Assert.Equal(ConnectionState.Connected, connection.State);
    }

    [Fact]
    public void Streams_an_area_one_billion_blocks_from_the_origin()
    {
        using var pair = new StreamPair(s => s.Entry = new WorldEntry(DimensionId.Default, WorldPosition.FromBlocks(1_000_000_000, 16, -1_000_000_000)));
        pair.Connect();
        pair.Settle();

        AreaCell center = pair.Area.Center;
        Assert.Equal(new AreaCell(1_000_000_000 / 32, 0, -1_000_000_000 / 32), center);
        Received received = pair.Client.World.Received;
        Assert.Equal(Cells(center, View), received.Held);
        Assert.Contains(received.Areas, a => a.SimulationSent && a.CenterX == center.X && a.CenterZ == center.Z);
    }

    [Fact]
    public void Sends_chunks_without_allocating_once_the_traffic_is_steady()
    {
        using var pair = new StreamPair();
        pair.Connect();
        pair.Settle();
        InterestArea area = pair.Area;
        World server = pair.Server.World;
        int cell = 0;
        void Walk(int moves)
        {
            for (int move = 0; move < moves; move++)
            {
                area.Move(Blocks(++cell, 0));
                for (int frame = 0; frame < 6; frame++)
                {
                    pair.Frame();
                    Thread.Sleep(1);
                }
            }
        }

        // The pools, the cache, the sets, and the buffers grow to the traffic of a client that walks.
        Walk(40);

        // The runtime may allocate now and then on this thread, such as while it compiles methods again: a round without allocation must come.
        long allocated = -1;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long sent = pair.Statistics(pair.Client).ChunksSent;
            server.Allocated = 0;
            server.Measuring = true;
            Walk(5);
            server.Measuring = false;
            allocated = server.Allocated;
            Assert.True(pair.Statistics(pair.Client).ChunksSent > sent, "No chunk was sent during the round.");
        }

        Assert.Equal(0, allocated);
    }

    /// <summary>Holds the chunks around the entry loaded before a client comes, so that the order of the records depends on the streamer only.</summary>
    private static void Preload(World world) => world.Sessions.SubscribeStarted(world.Context, _ =>
        world.Loading.AddAreaTicket(world.Context, world.Terrain, WorldPosition.FromBlocks(16, 16, 16), new ChunkArea(6, 2), TicketLevel.Loaded));

    /// <summary>Unloads the chunks of the server a few ticks after their last ticket.</summary>
    private static void ShortDelay(StreamEngine server) => server.Setting(VoxelSettings.UnloadDelay, "3");

    /// <summary>Runs long enough for the chunks that no ticket holds to be unloaded, under <see cref="ShortDelay"/>.</summary>
    private static void PassDelay(StreamPair pair)
    {
        for (int i = 0; i < 10; i++)
        {
            pair.Frame();
        }
    }

    /// <summary>The position of the entry moved by whole cells along X and Y.</summary>
    private static WorldPosition Blocks(int cellsX, int cellsY) => WorldPosition.FromBlocks(16 + (32 * cellsX), 16 + (32 * cellsY), 16);

    private static AreaCell Cell(ChunkCoordinate chunk) => new(chunk.X, chunk.Y, chunk.Z);

    /// <summary>Writes fields on given numbers of bits, as a client that does not follow the declaration would.</summary>
    private static byte[] Bits(params (ulong Value, int Count)[] fields)
    {
        Span<byte> buffer = stackalloc byte[16];
        var writer = new BitWriter(buffer);
        foreach ((ulong value, int count) in fields)
        {
            writer.WriteBits(value, count);
        }

        return writer.WrittenSpan.ToArray();
    }

    /// <summary>A record of a packet: the identifier of the type, the length, then the message.</summary>
    private static byte[] Record(uint type, byte[] payload)
    {
        var record = new byte[4 + 1 + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(record, type);
        record[4] = (byte)payload.Length;
        payload.CopyTo(record, 5);
        return record;
    }

    /// <summary>The order of the streamer outside the simulation: the squared distance, a step along Y counting twice.</summary>
    private static long Key(AreaCell center, ChunkCoordinate chunk)
    {
        long dx = (long)chunk.X - center.X;
        long dy = (long)chunk.Y - center.Y;
        long dz = (long)chunk.Z - center.Z;
        return (dx * dx) + (dz * dz) + (4 * dy * dy);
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
