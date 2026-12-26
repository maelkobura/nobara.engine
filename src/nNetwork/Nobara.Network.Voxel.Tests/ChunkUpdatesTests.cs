// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Game;
using Nobara.Network.Voxel.Tests.Support;
using Nobara.Voxel;

namespace Nobara.Network.Voxel.Tests;

/// <summary>What modules send for the data that they write in the chunks without a batch of blocks.</summary>
public sealed class ChunkUpdatesTests
{
    private const string Name = "example.marks";

    private readonly Dictionary<World, Marks> _marks = [];

    [Fact]
    public void AnUpdateAppliesAfterTheDifferencesThatCameBeforeIt()
    {
        using StreamPair pair = Start();
        StreamEngine client = Connect(pair);
        World server = pair.Server.World;
        Marks sent = _marks[server];
        Marks received = _marks[client.World];
        ChunkCoordinate chunk = Near(pair);
        BlockCoordinate cell = VoxelCoordinates.ToBlock(chunk, new LocalBlockCoordinate(3, 4, 5));
        uint stone = server.Blocks.Get(StreamEngine.StoneId).DefaultState;
        received.Watched = cell;
        client.World.Link.Latency = pair.Server.World.Link.Latency = 3;

        // Each tick changes the block and sends the block it now holds: the client always finds the two together.
        for (int i = 0; i < 20; i++)
        {
            uint state = i % 2 == 0 ? stone : 0;
            var batch = new BlockBatch { Cause = BlockCause.Command };
            batch.Add(new BlockChange(new BlockPosition(server.Terrain.Identifier, cell.X, cell.Y, cell.Z), 0, state));
            server.Batches.SubmitTechnical(batch);
            sent.Queue.Enqueue((chunk, [state == 0 ? (byte)0 : (byte)1]));
            pair.Frame();
        }

        pair.RunUntil(() => received.Applied.Count == 20, "the updates");
        for (int i = 0; i < 20; i++) Assert.Equal((i % 2 == 0, i % 2 == 0 ? (byte)1 : (byte)0), (received.Applied[i].HasBlock, received.Applied[i].Content[0]));
        Assert.Equal(0, client.Extension.Receiver!.WaitingUpdates);
        ChunkUpdateStatistics statistics = Statistics(server, pair.ServerConnection(client));
        Assert.Equal((20L, 20L), (statistics.Messages, statistics.RawBytes));
        ChunkUpdateStatistics got = Statistics(client.World, client.Network.Connections[0]);
        Assert.Equal((20L, statistics.Bytes, 20L, 20L, 0L), (got.Messages, got.Bytes, got.RawBytes, got.Applied, got.Rejected));
    }

    [Fact]
    public void AnUpdateWaitsForTheRecordOfItsChunk()
    {
        using StreamPair pair = Start();
        StreamEngine client = Connect(pair);
        World server = pair.Server.World;
        Marks received = _marks[client.World];
        ChunkCoordinate chunk = Near(pair);
        Assert.Contains((chunk, false), received.Landed);

        // The server tells everything in the frame where the chunk goes whole: the client applies the update once the record is in memory.
        var batch = new BlockBatch { Cause = BlockCause.Command };
        uint stone = server.Blocks.Get(StreamEngine.StoneId).DefaultState;
        for (int i = 0; i < Chunk.Volume; i++)
        {
            LocalBlockCoordinate local = new(i & 31, i >> 10, (i >> 5) & 31);
            BlockCoordinate at = VoxelCoordinates.ToBlock(chunk, local);
            batch.Add(new BlockChange(new BlockPosition(server.Terrain.Identifier, at.X, at.Y, at.Z), 0, i % 3 == 0 ? stone : 0));
        }

        received.Landed.Clear();
        server.Batches.SubmitTechnical(batch);
        const int Count = 40;
        for (byte i = 0; i < Count; i++)
        {
            // One per frame, so that some come before the chunk lands, some as it lands, and some after.
            _marks[server].Queue.Enqueue((chunk, [i]));
            pair.Frame();
        }

        pair.RunUntil(() => received.Applied.Count == Count, "the updates");
        Assert.Equal(Enumerable.Range(0, Count), received.Applied.Select(a => (int)a.Content[0]));
        Assert.Equal(1, pair.Statistics(client).Diffs.FullDiffs);
        Assert.Equal((chunk, true), Assert.Single(received.Landed));
        Assert.All(received.Applied, a => Assert.True(a.AfterLanding));
    }

    [Fact]
    public void ALongUpdateIsCompressedAndOneThatDoesNotFitIsRefused()
    {
        using StreamPair pair = Start();
        StreamEngine client = Connect(pair);
        Marks sent = _marks[pair.Server.World];
        ChunkCoordinate chunk = Near(pair);
        byte[] regular = new byte[ChunkUpdates.MaxContentSize];
        Array.Fill(regular, (byte)9);
        byte[] random = new byte[60_000];
        new Random(5).NextBytes(random);
        sent.Queue.Enqueue((chunk, regular));
        sent.Queue.Enqueue((chunk, random));
        pair.RunUntil(() => _marks[client.World].Applied.Count == 2, "the updates");
        Assert.Equal(regular, _marks[client.World].Applied[0].Content);
        Assert.Equal(random, _marks[client.World].Applied[1].Content);
        Assert.InRange(sent.Lengths[0], 1, 1000);

        var message = new ChunkUpdateMessage();
        byte[] tooLong = new byte[ChunkUpdates.MaxContentSize];
        new Random(6).NextBytes(tooLong);
        Assert.False(sent.Updates.TryEncode(chunk, tooLong, message));
        Assert.Throws<ArgumentException>(() => sent.Updates.TryEncode(chunk, [], message));
        Assert.Throws<ArgumentException>(() => sent.Updates.TryEncode(chunk, new byte[ChunkUpdates.MaxContentSize + 1], message));
        Assert.Throws<InvalidOperationException>(() => _marks[client.World].Updates.TryEncode(chunk, [1], message));
    }

    [Fact]
    public void AnUpdateThatDoesNotReadAsksForTheChunkAgain()
    {
        using StreamPair pair = Start();
        StreamEngine client = Connect(pair);
        World server = pair.Server.World;
        Marks received = _marks[client.World];
        ChunkCoordinate chunk = Near(pair);
        NetworkConnection connection = pair.ServerConnection(client);
        ByteMessageType type = _marks[server].Updates.Type;

        // Headers that are not ones: no chunk to ask again.
        Assert.True(server.Network.Send(connection, type, [0x80]));
        Assert.True(server.Network.Send(connection, type, [0, 0, 0, 0]));
        Assert.True(server.Network.Send(connection, type, [0, 0, 0, 0xFF, 0xFF, 0xFF, 0x7F, 1]));
        Assert.True(server.Network.Send(connection, type, [0, 0, 0, 1, 1, 2]));
        pair.RunUntil(() => Rejected() == 4, "the refused headers");

        // A content that the module refuses, then one that would apply: the chunk comes again, and nothing of before is applied.
        long records = client.World.Received.Records.Count;
        _marks[server].Queue.Enqueue((chunk, [Marks.Malformed]));
        _marks[server].Queue.Enqueue((chunk, [1]));
        pair.RunUntil(() => client.World.Received.Records.Count == records + 1, "the chunk sent again");
        pair.RunUntil(() => client.World.Loading.PendingChunks == 0, "the chunk applied");
        Assert.Empty(received.Applied);
        Assert.Equal(5, Rejected());

        // Bytes that do not decompress.
        var message = new ChunkUpdateMessage();
        Assert.True(_marks[server].Updates.TryEncode(chunk, new byte[1000], message));
        byte[] broken = message.Bytes.AsSpan(0, message.Length).ToArray();
        broken.AsSpan(broken.Length - 6).Fill(0xFF);
        Assert.True(server.Network.Send(connection, type, broken));
        pair.RunUntil(() => client.World.Received.Records.Count == records + 2, "the chunk sent again");
        Assert.Equal(6, Rejected());

        _marks[server].Queue.Enqueue((chunk, [1]));
        pair.RunUntil(() => received.Applied.Count == 1, "an update after the chunk");
        Assert.Equal(ConnectionState.Connected, connection.State);
        Assert.Contains(client.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains(Name, StringComparison.Ordinal));

        long Rejected() => Statistics(client.World, client.Network.Connections[0]).Rejected;
    }

    [Fact]
    public void AnUpdateOfAChunkThatTheClientLeftIsIgnored()
    {
        using StreamPair pair = Start();
        StreamEngine client = Connect(pair);
        World server = pair.Server.World;
        var far = new ChunkCoordinate(1000, 0, 0);
        Assert.False(_marks[server].Updates.IsHeld(server.Terrain, far));
        Assert.True(_marks[server].Updates.IsHeld(server.Terrain, Near(pair)));
        Assert.False(_marks[client.World].Updates.IsHeld(client.World.Terrain, Near(pair)));
        var message = new ChunkUpdateMessage();
        Assert.True(_marks[server].Updates.TryEncode(far, [1], message));
        Assert.True(_marks[server].Updates.Send(pair.ServerConnection(client), message));
        pair.RunUntil(() => Statistics(client.World, client.Network.Connections[0]).Messages == 1, "the update");
        for (int i = 0; i < 5; i++) pair.Frame();
        Assert.Empty(_marks[client.World].Applied);
        Assert.Equal(0, client.Extension.Receiver!.WaitingUpdates);
        Assert.Equal(0, Statistics(client.World, client.Network.Connections[0]).Rejected);
    }

    [Fact]
    public void AnUpdateAllocatesNothingOnceWarm()
    {
        using StreamPair pair = Start();
        StreamEngine client = Connect(pair);
        World server = pair.Server.World;
        Marks sent = _marks[server];
        Marks received = _marks[client.World];
        byte[] content = new byte[3000];
        content[0] = 1;
        ChunkCoordinate chunk = Near(pair);
        sent.Repeated = (server.Terrain, chunk, content);
        received.Quiet = true;
        for (int i = 0; i < 100; i++) pair.Frame();

        // The runtime may allocate now and then on this thread: a round without allocation must come.
        (long Sent, long Received) allocated = (-1, -1);
        for (int round = 0; round < 10 && allocated != (0, 0); round++)
        {
            long before = Statistics(client.World, client.Network.Connections[0]).Applied;
            server.Allocated = client.World.ReceiptAllocated = 0;
            server.Measuring = client.World.Measuring = true;
            for (int i = 0; i < 10; i++) pair.Frame();
            server.Measuring = client.World.Measuring = false;
            allocated = (server.Allocated, client.World.ReceiptAllocated);
            Assert.InRange(Statistics(client.World, client.Network.Connections[0]).Applied - before, 9, 11);
        }

        Assert.Equal((0, 0), allocated);
    }

    [Fact]
    public void UpdatesAreAddedOnceWhileModulesInitialize()
    {
        using StreamPair pair = Start();
        World server = pair.Server.World;
        Assert.Throws<InvalidOperationException>(() => server.Chunks.AddUpdates(server.Context, "late", _marks[server]));
        StreamEngine client = Connect(pair);
        Assert.False(server.Chunks.TryGetUpdateStatistics("nobody", pair.ServerConnection(client), out _));
    }

    private static ChunkUpdateStatistics Statistics(World world, NetworkConnection connection)
    {
        Assert.True(world.Chunks.TryGetUpdateStatistics(Name, connection, out ChunkUpdateStatistics statistics));
        return statistics;
    }

    private static ChunkCoordinate Near(StreamPair pair) => new(pair.Area.Center.X, pair.Area.Center.Y - 1, pair.Area.Center.Z);

    private static StreamEngine Connect(StreamPair pair)
    {
        StreamEngine client = pair.Connect();
        pair.Settle();
        pair.RunUntil(() => client.World.Received.Held.All(c => client.World.Loading.GetStatus(client.World.Terrain, c).IsLoaded), "the chunks of the client");
        return client;
    }

    private StreamPair Start() => new(server: Add, client: Add);

    private void Add(World world) => _marks[world] = new Marks(world);

    /// <summary>Sends the contents that a test queues, one tick after the other, and keeps those applied.</summary>
    private sealed class Marks : IChunkUpdateHandler
    {
        public const byte Malformed = 0xEE;

        private readonly ChunkUpdateMessage _message = new();
        private readonly List<NetworkConnection> _holders = [];

        public Marks(World world) => Updates = world.Chunks.AddUpdates(world.Context, Name, this);

        public ChunkUpdates Updates { get; }

        public Queue<(ChunkCoordinate Chunk, byte[] Content)> Queue { get; } = [];

        public List<int> Lengths { get; } = [];

        public List<(byte[] Content, bool HasBlock, bool AfterLanding)> Applied { get; } = [];

        public List<(ChunkCoordinate Chunk, bool IsReload)> Landed { get; } = [];

        public BlockCoordinate Watched { get; set; }

        /// <summary>Gets or sets an update to send in every tick.</summary>
        public (Grid Terrain, ChunkCoordinate Chunk, byte[] Content)? Repeated { get; set; }

        /// <summary>Gets or sets whether the updates applied are not kept.</summary>
        public bool Quiet { [HotPath] get; set; }

        public void Send(in TickTime time)
        {
            if (Repeated is not { } repeated)
            {
                SendAll();
                return;
            }

            _holders.Clear();
            Updates.GetHolders(repeated.Terrain, repeated.Chunk, _holders);
            if (_holders.Count == 0 || !Updates.TryEncode(repeated.Chunk, repeated.Content, _message)) return;
            for (int i = 0; i < _holders.Count; i++) Updates.Send(_holders[i], _message);
        }

        public bool Apply(Grid terrain, Chunk chunk, ReadOnlySpan<byte> content)
        {
            if (content[0] == Malformed) return false;
            if (!Quiet) Keep(terrain, content);
            return true;
        }

        public void Land(Grid terrain, Chunk chunk, bool isReload) => Landed.Add((chunk.Coordinate, isReload));

        [AllocatingWork("The handler of a test.")]
        private void SendAll()
        {
            while (Queue.TryDequeue(out (ChunkCoordinate Chunk, byte[] Content) next))
            {
                Assert.True(Updates.TryEncode(next.Chunk, next.Content, _message));
                Lengths.Add(_message.Length);
                _holders.Clear();
                Updates.GetHolders(Terrain(), next.Chunk, _holders);
                foreach (NetworkConnection holder in _holders) Assert.True(Updates.Send(holder, _message));
            }

            Grid Terrain() => Updates.Module.Resolve<IVoxelWorlds>().TryGetTerrain(DimensionId.Default, out Grid? terrain) ? terrain! : throw new InvalidOperationException("No terrain.");
        }

        [AllocatingWork("The handler of a test.")]
        private void Keep(Grid terrain, ReadOnlySpan<byte> content) => Applied.Add((content.ToArray(), terrain.GetBlock(Watched) != 0, Landed.Count != 0));
    }
}
