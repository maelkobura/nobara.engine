// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network.Entities;
using Nobara.Network.Voxel.Tests.Support;
using Nobara.Voxel;

namespace Nobara.Network.Voxel.Tests;

/// <summary>
/// The block requests of clients, between a server and clients in separate
/// engines linked in memory with a latency: what a client shows ahead, and
/// what its server makes of it.
/// </summary>
public sealed class BlockRequestTests
{
    /// <summary>A cell of air above the ground, in the chunk at the center of the area.</summary>
    private static readonly BlockCoordinate Cell = new(5, 6, 7);

    /// <summary>Where the entity of a player stands: within reach of both cells.</summary>
    private static readonly WorldPosition Feet = WorldPosition.FromBlocks(6, 2, 8);

    /// <summary>The frames each message waits on the way, in each direction.</summary>
    private const int Latency = 3;

    [Fact]
    public void Shows_a_placement_at_once_and_keeps_it_through_the_answer_of_the_server()
    {
        using var pair = new StreamPair();
        StreamEngine client = Join(pair);
        Delay(pair, client);
        var predicted = new Counter();
        IBlockHooks hooks = client.World.Context.Resolve<IBlockHooks>();
        using BlockHookHandle subscription = hooks.Subscribe(client.World.Context, hooks.PlacePredicted, client.World.Blocks.Get(StreamEngine.StoneId), predicted);

        Place(client, Cell);
        pair.Frame();

        // The client stands on the block before the server has heard of it.
        Assert.Equal(Stone(client), client.World.Terrain.GetBlock(Cell));
        Assert.Equal(Air(pair.Server), pair.Server.World.Terrain.GetBlock(Cell));
        Assert.Equal(1, client.Extension.Router!.WaitingCount);

        var shown = new List<uint>();
        pair.RunUntil(
            () =>
            {
                shown.Add(client.World.Terrain.GetBlock(Cell));
                return client.Extension.Router!.WaitingCount == 0;
            },
            "the answer of the server");

        Assert.All(shown, state => Assert.Equal(Stone(client), state));
        Assert.Equal(Stone(pair.Server), pair.Server.World.Terrain.GetBlock(Cell));
        Assert.Equal(1, predicted.Calls);
        Assert.Equal(0, client.World.Context.Resolve<IProvisionalBlocks>().Count);
        Assert.Equal(new BlockRequestStatistics(1, 0, 1, 0, 0, 0, 0), ClientStatistics(client));
        Assert.Equal(new BlockRequestStatistics(0, 1, 1, 0, 0, 0, 0), ServerStatistics(pair));
    }

    [Fact]
    public void Tells_the_client_of_a_player_that_a_change_is_its_own()
    {
        var factories = new Dictionary<World, PlayerFactory>();
        using var pair = new StreamPair(server: world => AddFactory(world, factories), client: world => AddFactory(world, factories));
        StreamEngine alice = Join(pair, "Alice");
        StreamEngine bob = Join(pair, "Bob");
        World server = pair.Server.World;
        Assert.True(server.Context.Resolve<IPlayerEntities>().TryGetEntity(pair.ServerConnection(alice).Player!, out DimensionId dimension, out EntityId entity));
        NetworkEntityId id = server.Context.Resolve<INetworkEntities>().Replicate(dimension, entity, factories[server].Handle!, []);
        pair.RunUntil(() => Holds(alice, id) && Holds(bob, id), "the entity of Alice on both clients");
        var seenByAlice = new List<ChunkDisplayEvent>();
        var seenByBob = new List<ChunkDisplayEvent>();
        using IDisposable aliceSubscription = alice.World.Chunks.SubscribeDisplayEvents(alice.World.Context, seenByAlice.Add);
        using IDisposable bobSubscription = bob.World.Chunks.SubscribeDisplayEvents(bob.World.Context, seenByBob.Add);

        Place(alice, Cell);
        pair.RunUntil(() => seenByAlice.Count != 0 && seenByBob.Count != 0, "the display events of the placement");

        ChunkDisplayEvent atAlice = Assert.Single(seenByAlice);
        ChunkDisplayEvent atBob = Assert.Single(seenByBob);
        Assert.Equal(id, atAlice.ActorNetworkId);
        Assert.Equal(id, atBob.ActorNetworkId);
        Assert.True(atAlice.IsLocalActor);
        Assert.False(atBob.IsLocalActor);

        // A change of the server, without the entity of a player, is no one's own.
        seenByAlice.Clear();
        var other = new BlockCoordinate(Cell.X + 1, Cell.Y, Cell.Z);
        server.Batches.Place(server.Terrain, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(other, Stone(pair.Server))]);
        pair.RunUntil(() => seenByAlice.Count != 0, "the display event of the server");

        ChunkDisplayEvent fromServer = Assert.Single(seenByAlice);
        Assert.Equal(default, fromServer.ActorNetworkId);
        Assert.False(fromServer.IsLocalActor);
    }

    [Fact]
    public void Takes_back_a_placement_a_hook_of_the_server_cancels()
    {
        using var pair = new StreamPair(server: world => world.Context.Resolve<IBlockHooks>().SubscribeAll(world.Context, world.Context.Resolve<IBlockHooks>().Placing, new Protection()));
        StreamEngine client = Join(pair);
        Delay(pair, client);

        Place(client, Cell);
        pair.Frame();
        Assert.Equal(Stone(client), client.World.Terrain.GetBlock(Cell));
        pair.RunUntil(() => client.Extension.Router!.WaitingCount == 0, "the answer of the server");

        // The answer comes in the frame it is read: the block of the server is there at once.
        pair.Frame();
        Assert.Equal(Air(client), client.World.Terrain.GetBlock(Cell));
        Assert.Equal(Air(pair.Server), pair.Server.World.Terrain.GetBlock(Cell));
        Assert.Equal(new BlockRequestStatistics(1, 0, 0, 1, 0, 0, 0), ClientStatistics(client));
        Assert.Equal(new BlockRequestStatistics(0, 1, 0, 1, 0, 0, 0), ServerStatistics(pair));
    }

    [Fact]
    public void Shows_a_breaking_at_once_and_the_server_confirms_it()
    {
        using var pair = new StreamPair();
        StreamEngine client = Join(pair);
        Delay(pair, client);

        BlockCoordinate ground = Ground(pair);
        client.World.Batches.Break(client.World.Terrain, BlockActor.OfCommand("test"), BlockCause.Hand, [ground]);
        pair.Frame();
        Assert.Equal(Air(client), client.World.Terrain.GetBlock(ground));

        var shown = new List<uint>();
        pair.RunUntil(
            () =>
            {
                shown.Add(client.World.Terrain.GetBlock(ground));
                return client.Extension.Router!.WaitingCount == 0;
            },
            "the answer of the server");

        Assert.All(shown, state => Assert.Equal(Air(client), state));
        Assert.Equal(Air(pair.Server), pair.Server.World.Terrain.GetBlock(ground));
        Assert.Equal(1, ClientStatistics(client).Accepted);
    }

    [Fact]
    public void Shows_the_blocks_of_the_server_again_when_a_request_is_lost()
    {
        using var pair = new StreamPair();
        StreamEngine client = Join(pair);
        client.World.Link.Drop = channel => channel == NetworkChannel.Messages;

        Place(client, Cell);
        pair.Frame();
        client.World.Link.Drop = null;
        Assert.Equal(Stone(client), client.World.Terrain.GetBlock(Cell));

        pair.RunUntil(() => client.Extension.Router!.WaitingCount == 0, "the expiry of the request");
        pair.Frame();

        Assert.Equal(Air(client), client.World.Terrain.GetBlock(Cell));
        Assert.Equal(Air(pair.Server), pair.Server.World.Terrain.GetBlock(Cell));
        Assert.Equal(new BlockRequestStatistics(1, 0, 0, 0, 1, 0, 0), ClientStatistics(client));
        Assert.Equal(0, ServerStatistics(pair).Received);
    }

    [Fact]
    public void Accepts_one_of_two_players_who_place_on_the_same_cell_at_once()
    {
        using var pair = new StreamPair();
        StreamEngine alice = Join(pair, "Alice");
        StreamEngine bob = Join(pair, "Bob");

        Place(alice, Cell);
        Place(bob, Cell);
        pair.RunUntil(() => alice.Extension.Router!.WaitingCount == 0 && bob.Extension.Router!.WaitingCount == 0, "the answers of the server");
        pair.Frame();

        // The one refused shows the block of the other.
        Assert.Equal(Stone(alice), alice.World.Terrain.GetBlock(Cell));
        Assert.Equal(Stone(bob), bob.World.Terrain.GetBlock(Cell));
        Assert.Equal(new BlockRequestStatistics(0, 2, 1, 1, 0, 0, 0), ServerStatistics(pair));
        Assert.Equal(1, ClientStatistics(alice).Accepted + ClientStatistics(bob).Accepted);
    }

    [Fact]
    public void Places_on_a_replicated_grid_through_its_server()
    {
        using var pair = new StreamPair();
        StreamEngine client = Join(pair);
        World server = pair.Server.World;
        var bounds = new GridBounds(default, new BlockCoordinate(7, 7, 7));
        Grid grid = server.Worlds.CreateGrid(server.Context, DimensionId.Default, new GridOptions { Bounds = bounds, Transform = new WorldTransform(Feet.Offset(new Vector3(1, 0, 1)), Quaternion.Identity, Vector3.One) });
        server.Batches.Place(grid, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(new BlockCoordinate(1, 1, 1), Stone(pair.Server))]);
        Grid? copy = null;
        pair.RunUntil(() => (copy = client.World.Worlds.Grids.FirstOrDefault(g => !g.IsTerrain && g.GetBlock(new BlockCoordinate(1, 1, 1)) == Stone(client))) is not null, "the grid on the client");
        var cell = new BlockCoordinate(1, 2, 1);

        client.World.Batches.Place(copy!, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(cell, Stone(client))]);
        pair.Frame();
        Assert.Equal(Stone(client), copy!.GetBlock(cell));
        pair.RunUntil(() => client.Extension.Router!.WaitingCount == 0, "the answer of the server");

        Assert.Equal(Stone(pair.Server), grid.GetBlock(cell));
        Assert.Equal(Stone(client), copy.GetBlock(cell));
        Assert.Equal(1, ClientStatistics(client).Accepted);
    }

    [Fact]
    public void Refuses_a_cell_out_of_the_reach_of_the_entity_of_the_player()
    {
        using var pair = new StreamPair();
        StreamEngine client = Join(pair);
        var far = new BlockCoordinate(25, 6, 7);

        Place(client, far);
        pair.RunUntil(() => client.Extension.Router!.WaitingCount == 0, "the answer of the server");
        pair.Frame();

        Assert.Equal(Air(client), client.World.Terrain.GetBlock(far));
        Assert.Equal(Air(pair.Server), pair.Server.World.Terrain.GetBlock(far));
        Assert.Equal(1, ServerStatistics(pair).Refused);
    }

    [Fact]
    public void Refuses_the_requests_of_a_player_without_an_entity()
    {
        using var pair = new StreamPair();
        StreamEngine client = Join(pair, embody: false);

        Place(client, Cell);
        pair.RunUntil(() => client.Extension.Router!.WaitingCount == 0, "the answer of the server");
        pair.Frame();

        Assert.Equal(Air(client), client.World.Terrain.GetBlock(Cell));
        Assert.Equal(1, ClientStatistics(client).Refused);
    }

    [Fact]
    public void Refuses_the_requests_above_the_rate_and_tells_the_client()
    {
        using var pair = new StreamPair(configure: server => server.Setting(NetworkVoxelSettings.RequestRate, "1"));
        StreamEngine client = Join(pair);

        // A bucket of two requests: the third is refused unread.
        Place(client, new BlockCoordinate(5, 6, 7));
        Place(client, new BlockCoordinate(6, 6, 7));
        Place(client, new BlockCoordinate(7, 6, 7));
        pair.RunUntil(() => client.Extension.Router!.WaitingCount == 0, "the answers of the server");

        Assert.Equal(new BlockRequestStatistics(0, 3, 2, 0, 0, 1, 0), ServerStatistics(pair));
        Assert.Equal(new BlockRequestStatistics(3, 0, 2, 1, 0, 0, 0), ClientStatistics(client));
    }

    [Fact]
    public void Rejects_a_malformed_request_unread()
    {
        using var pair = new StreamPair();
        StreamEngine client = Join(pair);

        client.World.Network.Send(client.World.Network.Connections[0], client.Extension.Wire!.Request, [7, 9, 0]);
        pair.Frame();
        pair.Frame();

        Assert.Equal(new BlockRequestStatistics(0, 1, 0, 0, 0, 1, 0), ServerStatistics(pair));
        Assert.Contains(pair.Server.Log.Entries, entry => entry.Message.Contains("its kind is unknown", StringComparison.Ordinal));
    }

    /// <summary>Connects a client, waits until it holds the chunks of its area, and gives its player an entity on the server.</summary>
    private static StreamEngine Join(StreamPair pair, string name = "Alice", bool embody = true)
    {
        // The player enters where its entity stands, so that the area holds the cells of the tests.
        pair.Server.Entry = new WorldEntry(DimensionId.Default, Feet);
        StreamEngine client = pair.Connect(name);
        pair.Settle();
        pair.RunUntil(
            () => client.World.Loading.PendingChunks == 0
                && client.World.Received.Held.All(c => client.World.Loading.GetStatus(client.World.Terrain, c).IsLoaded)
                && client.World.Terrain.GetBlock(Ground(pair)) == Stone(client),
            "the chunks of the client");
        if (embody)
        {
            World server = pair.Server.World;
            IEntityWorlds worlds = server.Context.Resolve<IEntityWorlds>();
            Assert.True(worlds.TryGet(DimensionId.Default, out EntityWorld? world));
            EntityId entity = world!.Create();
            world.Add(entity, worlds.WorldTransform, new WorldTransform(Feet, Quaternion.Identity, Vector3.One));
            server.Context.Resolve<IPlayerEntities>().Bind(pair.ServerConnection(client).Player!, DimensionId.Default, entity);
        }

        return client;
    }

    /// <summary>Finds a cell of stone under the feet of the entity: the ground is stone and air at random.</summary>
    private static BlockCoordinate Ground(StreamPair pair)
    {
        Grid terrain = pair.Server.World.Terrain;
        for (int x = 3; x <= 9; x++)
        {
            for (int z = 5; z <= 11; z++)
            {
                var cell = new BlockCoordinate(x, -1, z);
                if (terrain.GetBlock(cell) == Stone(pair.Server))
                {
                    return cell;
                }
            }
        }

        throw new InvalidOperationException("No stone under the feet of the entity.");
    }

    private static void Delay(StreamPair pair, StreamEngine client)
    {
        client.World.Link.Latency = Latency;
        pair.Server.World.Link.Latency = Latency;
    }

    private static void Place(StreamEngine client, BlockCoordinate cell) =>
        client.World.Batches.Place(client.World.Terrain, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(cell, Stone(client))]);

    private static uint Stone(StreamEngine engine) => engine.World.Blocks.Get(StreamEngine.StoneId).DefaultState;

    private static uint Air(StreamEngine engine) => engine.World.Blocks.Air.DefaultState;

    private static BlockRequestStatistics ClientStatistics(StreamEngine client)
    {
        Assert.True(client.World.Chunks.TryGetRequestStatistics(out BlockRequestStatistics statistics));
        return statistics;
    }

    private static BlockRequestStatistics ServerStatistics(StreamPair pair)
    {
        Assert.True(pair.Server.World.Chunks.TryGetRequestStatistics(out BlockRequestStatistics statistics));
        return statistics;
    }

    /// <summary>Adds the factory of the entities of the players, on both sides, while the module of the test initializes.</summary>
    private static void AddFactory(World world, Dictionary<World, PlayerFactory> factories)
    {
        var factory = new PlayerFactory();
        factory.Handle = world.Context.Resolve<INetworkEntities>().AddFactory(world.Context, "example.player", factory);
        factories.Add(world, factory);
    }

    /// <summary>Tells whether a client holds a replicated entity.</summary>
    private static bool Holds(StreamEngine client, NetworkEntityId id) =>
        client.World.Context.Resolve<INetworkEntities>().TryGetEntity(id, out EntityId _);

    /// <summary>Creates the entity of a player on a client: an entity with nothing of its own.</summary>
    private sealed class PlayerFactory : IReplicatedEntityFactory
    {
        public EntityFactory? Handle { get; set; }

        public bool TryCreate(DimensionId dimension, EntityWorld world, ReadOnlySpan<byte> data, out EntityId entity)
        {
            entity = world.Create();
            return true;
        }

        public void Destroy(DimensionId dimension, EntityWorld world, EntityId entity) => world.Destroy(entity);
    }

    private sealed class Counter : IBlockBatchHandler
    {
        public int Calls { get; private set; }

        public void Handle(BlockBatchView batch) => Calls++;
    }

    /// <summary>A protected area, as a module of the server would guard it: every placement is cancelled.</summary>
    private sealed class Protection : IBlockBatchHandler
    {
        public void Handle(BlockBatchView batch) => batch.Cancel();
    }
}
