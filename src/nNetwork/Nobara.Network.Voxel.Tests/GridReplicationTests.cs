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

/// <summary>The grids other than the terrain, replicated as entities with their blocks.</summary>
[Collection(nameof(GridReplicationTests))]
public sealed class GridReplicationTests
{
    private static readonly WorldPosition Origin = WorldPosition.FromBlocks(16, 16, 16);

    [Fact]
    public void A_grid_reaches_a_client_with_its_bounds_and_its_blocks()
    {
        using var pair = new StreamPair();
        StreamEngine client = Ready(pair);
        World server = pair.Server.World;
        var bounds = new GridBounds(new BlockCoordinate(0, 0, 0), new BlockCoordinate(63, 31, 31));
        Grid grid = server.Worlds.CreateGrid(server.Context, DimensionId.Default, new GridOptions { Bounds = bounds, Transform = At(Origin) });
        Place(server, grid, new BlockCoordinate(1, 1, 1), new BlockCoordinate(40, 2, 3));

        Grid copy = WaitForGrid(pair, client, g => g.GetBlock(new BlockCoordinate(40, 2, 3)) == Stone(client.World));
        Assert.Equal(Stone(client.World), copy.GetBlock(new BlockCoordinate(1, 1, 1)));
        Assert.Equal(0u, copy.GetBlock(new BlockCoordinate(2, 1, 1)));
        Assert.Equal(bounds, copy.Bounds);
        Assert.Equal(GridResidency.Kept, copy.Residency);
        Assert.True(Distance(copy.Transform.Position, Origin) < 1e-3, "The grid is not where the server put it.");
        Assert.All(client.World.Received.Diffs, d => Assert.True(d.Header.IsOnGrid && d.Header.IsFresh));
        Assert.Equal(1, pair.Server.Extension.Grids!.TrackedGrids);
        Assert.Equal(1, pair.Server.Extension.Streamer!.HeldGrids);
    }

    [Fact]
    public void A_block_changed_on_a_held_grid_reaches_the_client_as_a_difference()
    {
        using var pair = new StreamPair();
        StreamEngine client = Ready(pair);
        World server = pair.Server.World;
        Grid grid = server.Worlds.CreateGrid(server.Context, DimensionId.Default, new GridOptions { Bounds = new GridBounds(default, new BlockCoordinate(31, 31, 31)), Transform = At(Origin) });
        Place(server, grid, new BlockCoordinate(1, 1, 1));
        Grid copy = WaitForGrid(pair, client, g => g.GetBlock(new BlockCoordinate(1, 1, 1)) != 0);
        client.World.Received.Diffs.Clear();

        server.Batches.Break(grid, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockCoordinate(1, 1, 1)]);
        Place(server, grid, new BlockCoordinate(5, 6, 7));
        pair.RunUntil(() => copy.GetBlock(new BlockCoordinate(1, 1, 1)) == 0 && copy.GetBlock(new BlockCoordinate(5, 6, 7)) != 0, "the changes of the grid");

        Assert.NotEmpty(client.World.Received.Diffs);
        Assert.All(client.World.Received.Diffs, d => Assert.True(d.Header.IsOnGrid && !d.Header.IsFresh && !d.IsFull));
        Assert.Equal(0, pair.Statistics(client).Diffs.Resends);
    }

    [Fact]
    public void A_chunk_a_held_grid_gains_reaches_the_client_fresh()
    {
        using var pair = new StreamPair();
        StreamEngine client = Ready(pair);
        World server = pair.Server.World;
        Grid grid = server.Worlds.CreateGrid(server.Context, DimensionId.Default, new GridOptions { Transform = At(Origin) });
        Place(server, grid, new BlockCoordinate(1, 1, 1));
        Grid copy = WaitForGrid(pair, client, g => g.GetBlock(new BlockCoordinate(1, 1, 1)) != 0);
        client.World.Received.Diffs.Clear();

        Place(server, grid, new BlockCoordinate(-20, 40, 3));
        pair.RunUntil(() => copy.GetBlock(new BlockCoordinate(-20, 40, 3)) != 0, "the new chunk of the grid");

        DiffSeen record = Assert.Single(client.World.Received.Diffs);
        Assert.True(record.Header.IsFresh);
        Assert.Equal(new ChunkCoordinate(-1, 1, 0), record.Header.Chunk);
    }

    [Fact]
    public void A_moving_grid_follows_the_server_on_the_client()
    {
        using var pair = new StreamPair();
        StreamEngine client = Ready(pair);
        World server = pair.Server.World;
        Grid grid = server.Worlds.CreateGrid(server.Context, DimensionId.Default, new GridOptions { Bounds = new GridBounds(default, new BlockCoordinate(3, 3, 3)), Transform = At(Origin) });
        Place(server, grid, new BlockCoordinate(1, 1, 1));
        Grid copy = WaitForGrid(pair, client, g => g.GetBlock(new BlockCoordinate(1, 1, 1)) != 0);

        // The grid falls while it turns: the client follows, behind the server.
        for (int frame = 1; frame <= 45; frame++)
        {
            var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, frame * 0.02f);
            Move(server, grid, new WorldTransform(Origin.Offset(new Vector3(0, -0.2f * frame, 0)), rotation, Vector3.One));
            pair.Frame();
            Assert.True(copy.Transform.Position.RelativeTo(grid.Transform.Position).Y >= -1e-3f, "The client is ahead of the server.");
        }

        Assert.True(Distance(copy.Transform.Position, Origin) > 1, "The client did not follow the fall.");
        pair.RunUntil(() => Distance(copy.Transform.Position, grid.Transform.Position) < 1e-3, "the grid at rest on the client", seconds: 10);
        Assert.True(Angle(copy.Transform.Rotation, grid.Transform.Rotation) < 5e-5, "The rotation at rest is off.");
    }

    [Fact]
    public void A_grid_destroyed_on_the_server_is_destroyed_on_the_client()
    {
        using var pair = new StreamPair();
        StreamEngine client = Ready(pair);
        World server = pair.Server.World;
        Grid grid = server.Worlds.CreateGrid(server.Context, DimensionId.Default, new GridOptions { Transform = At(Origin) });
        Place(server, grid, new BlockCoordinate(1, 1, 1));
        Grid copy = WaitForGrid(pair, client, g => g.GetBlock(new BlockCoordinate(1, 1, 1)) != 0);

        server.Worlds.Destroy(server.Context, grid);
        pair.RunUntil(() => copy.IsDestroyed, "the destruction of the grid on the client");
        pair.Frame();

        Assert.Equal(0, pair.Server.Extension.Grids!.TrackedGrids);
        Assert.Equal(0, pair.Server.Extension.Streamer!.HeldGrids);
        Assert.Equal(0, client.Extension.Receiver!.GridChunksHeld);
    }

    [Fact]
    public void A_grid_of_the_server_goes_with_the_world_session_of_the_client()
    {
        using var pair = new StreamPair();
        StreamEngine client = Ready(pair);
        World server = pair.Server.World;
        Grid grid = server.Worlds.CreateGrid(server.Context, DimensionId.Default, new GridOptions { Transform = At(Origin) });
        Place(server, grid, new BlockCoordinate(1, 1, 1));
        Grid copy = WaitForGrid(pair, client, g => g.GetBlock(new BlockCoordinate(1, 1, 1)) != 0);

        client.World.Sessions.End();
        pair.Frame();

        // The session ended while the client is still connected: its copy went with it, entity and grid.
        Assert.True(copy.IsDestroyed);
        AssertEveryGridHasItsEntity(client);

        client.Network.Disconnect(client.Network.Connections[0]);
        pair.Frame();
        AssertEveryGridHasItsEntity(client);
    }

    [Fact]
    public void A_grid_of_the_server_goes_when_the_client_disconnects_before_its_session_ends()
    {
        using var pair = new StreamPair();
        StreamEngine client = Ready(pair);
        World server = pair.Server.World;
        Grid grid = server.Worlds.CreateGrid(server.Context, DimensionId.Default, new GridOptions { Transform = At(Origin) });
        Place(server, grid, new BlockCoordinate(1, 1, 1));
        Grid copy = WaitForGrid(pair, client, g => g.GetBlock(new BlockCoordinate(1, 1, 1)) != 0);

        client.World.Sessions.End();
        client.Network.Disconnect(client.Network.Connections[0]);
        AssertEveryGridHasItsEntity(client);
        pair.Frame();

        Assert.True(copy.IsDestroyed);
        AssertEveryGridHasItsEntity(client);
    }

    [Fact]
    public void A_grid_enters_and_leaves_the_area_of_a_client_by_its_box()
    {
        using var pair = new StreamPair();
        StreamEngine client = Ready(pair);
        World server = pair.Server.World;

        // Both start ten chunks away along X, beyond the view; the long one reaches back to the client.
        WorldPosition far = Origin.Offset(new Vector3(320, 0, 0));
        Grid small = server.Worlds.CreateGrid(server.Context, DimensionId.Default, new GridOptions { Bounds = new GridBounds(default, new BlockCoordinate(3, 3, 3)), Transform = At(far) });
        Grid along = server.Worlds.CreateGrid(server.Context, DimensionId.Default, new GridOptions { Bounds = new GridBounds(new BlockCoordinate(-320, 0, 0), new BlockCoordinate(3, 3, 3)), Transform = At(far) });
        Place(server, small, new BlockCoordinate(1, 1, 1));
        Place(server, along, new BlockCoordinate(-310, 1, 1));

        Grid copy = WaitForGrid(pair, client, g => g.GetBlock(new BlockCoordinate(-310, 1, 1)) != 0);
        Assert.Equal(along.Bounds, copy.Bounds);
        for (int i = 0; i < 30; i++)
        {
            pair.Frame();
        }

        Assert.Single(ClientGrids(client));

        // The long grid goes away: its box leaves the area, and the client forgets it.
        Move(server, along, At(far.Offset(new Vector3(640, 0, 0))));
        pair.RunUntil(() => copy.IsDestroyed, "the grid out of the area");
        Assert.Empty(ClientGrids(client));
    }

    [Fact]
    public void Grids_at_rest_send_nothing_once_their_clients_hold_them()
    {
        const int Count = 500;
        using var pair = new StreamPair();
        StreamEngine client = Ready(pair);
        World server = pair.Server.World;
        uint stone = Stone(server);
        for (int i = 0; i < Count; i++)
        {
            WorldPosition position = Origin.Offset(new Vector3((i % 25) * 4 - 48, i / 25 * 4 - 40, 0));
            Grid grid = server.Worlds.CreateGrid(server.Context, DimensionId.Default, new GridOptions { Bounds = new GridBounds(default, new BlockCoordinate(1, 1, 1)), Transform = At(position) });
            server.Batches.Place(grid, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(default, stone)]);
        }

        pair.RunUntil(() => ClientGrids(client).Count(g => g.GetBlock(default) != 0) == Count, "every grid on the client", seconds: 60);
        for (int i = 0; i < 30; i++)
        {
            pair.Frame();
        }

        INetworkEntities entities = pair.Server.World.Context.Resolve<INetworkEntities>();
        NetworkConnection connection = pair.ServerConnection(client);
        Assert.True(entities.TryGetStatistics(connection, out EntityReplicationStatistics before));
        client.World.Received.Diffs.Clear();
        for (int i = 0; i < 60; i++)
        {
            pair.Frame();
        }

        Assert.True(entities.TryGetStatistics(connection, out EntityReplicationStatistics after));
        Assert.Equal(before.EntitiesSent, after.EntitiesSent);
        Assert.Empty(client.World.Received.Diffs);
        Assert.Equal(Count, after.VisibleEntities);
    }

    [Fact]
    public void A_grid_one_billion_blocks_away_keeps_the_announced_precision()
    {
        WorldPosition entry = WorldPosition.FromBlocks(1_000_000_016, 16, -1_000_000_016);
        using var pair = new StreamPair(configure: engine => engine.Entry = new WorldEntry(DimensionId.Default, entry));
        StreamEngine client = Ready(pair);
        World server = pair.Server.World;
        var transform = new WorldTransform(entry.Offset(new Vector3(5.3f, 2.1f, 7.7f)), Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(1, 2, 3)), 0.7f), Vector3.One);
        Grid grid = server.Worlds.CreateGrid(server.Context, DimensionId.Default, new GridOptions { Bounds = new GridBounds(default, new BlockCoordinate(7, 7, 7)), Transform = transform });
        Place(server, grid, new BlockCoordinate(2, 3, 4));

        Grid copy = WaitForGrid(pair, client, g => g.GetBlock(new BlockCoordinate(2, 3, 4)) != 0);
        pair.RunUntil(() => Distance(copy.Transform.Position, transform.Position) < 1.0 / 1024, "the grid in place", seconds: 10);

        // A position to 1/1024 of a block on each axis, and a rotation to 5e-5 radian.
        Vector3 error = copy.Transform.Position.RelativeTo(transform.Position);
        Assert.True(MathF.Abs(error.X) <= 1f / 2048 && MathF.Abs(error.Y) <= 1f / 2048 && MathF.Abs(error.Z) <= 1f / 2048, $"position off by {error}");
        Assert.True(Angle(copy.Transform.Rotation, transform.Rotation) < 5e-5, "The rotation is off.");
    }

    [Fact]
    public void Replicating_grids_allocates_nothing_once_steady()
    {
        long start = 0;
        long allocated = 0;
        bool measuring = false;
        using var pair = new StreamPair(server: world =>
        {
            ITickSchedule schedule = world.Context.Resolve<ITickSchedule>();
            schedule.AddSystem(world.Context, StreamEngine.GameId + ".grids.before", TickStages.Late, new Mark(() => start = GC.GetAllocatedBytesForCurrentThread()), new TickSystemOptions { Before = [GridReplication.SystemName], Side = Side.Server });
            schedule.AddSystem(world.Context, StreamEngine.GameId + ".grids.after", TickStages.Late, new Mark(() =>
            {
                if (measuring)
                {
                    allocated += GC.GetAllocatedBytesForCurrentThread() - start;
                }
            }), new TickSystemOptions { After = [GridReplication.SystemName], Side = Side.Server });
        });
        StreamEngine client = Ready(pair);
        World server = pair.Server.World;
        uint stone = Stone(server);
        var grids = new Grid[40];
        for (int i = 0; i < grids.Length; i++)
        {
            grids[i] = server.Worlds.CreateGrid(server.Context, DimensionId.Default, new GridOptions { Transform = At(Origin.Offset(new Vector3((i % 8) * 6 - 24, (i / 8) * 6 - 12, 0))) });
            server.Batches.Place(grids[i], BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockPlacement(default, stone)]);
        }

        pair.RunUntil(() => ClientGrids(client).Count(g => g.GetBlock(default) != 0) == grids.Length, "every grid on the client");
        int step = 0;
        void Steps(int count)
        {
            for (int i = 0; i < count; i++)
            {
                // One grid moves and one changes a block: the others rest.
                step++;
                Grid moving = grids[step % grids.Length];
                Move(server, moving, At(moving.Transform.Position.Offset(new Vector3(0, 0, step % 2 == 0 ? 0.25f : -0.25f))));
                BlockCoordinate cell = new(1 + (step % 4), 0, 0);
                bool place = step % 8 < 4;
                var batch = new BlockBatch(1) { Cause = BlockCause.Hand };
                batch.Add(new BlockChange(new BlockPosition(grids[0].Identifier, cell.X, cell.Y, cell.Z), place ? 0 : stone, place ? stone : 0));
                server.Batches.SubmitTechnical(batch);
                pair.Frame();
            }
        }

        Steps(240);
        long streamer = -1;
        for (int round = 0; round < 10 && (streamer != 0 || allocated != 0); round++)
        {
            allocated = 0;
            server.Allocated = 0;
            measuring = true;
            server.Measuring = true;
            Steps(30);
            measuring = false;
            server.Measuring = false;
            streamer = server.Allocated;
        }

        Assert.True(streamer == 0 && allocated == 0, $"streamer {streamer}, grids {allocated}");
    }

    private static StreamEngine Ready(StreamPair pair)
    {
        StreamEngine client = pair.Connect();
        pair.Settle();
        client.World.Received.Diffs.Clear();
        return client;
    }

    private static uint Stone(World world) => world.Blocks.Get(StreamEngine.StoneId).DefaultState;

    private static WorldTransform At(WorldPosition position) => new(position, Quaternion.Identity, Vector3.One);

    private static void Place(World server, Grid grid, params BlockCoordinate[] cells)
    {
        uint stone = Stone(server);
        server.Batches.Place(grid, BlockActor.OfCommand("test"), BlockCause.Hand, cells.Select(c => new BlockPlacement(c, stone)).ToArray());
    }

    /// <summary>Moves a grid as a physics module would, through the entity of the grid.</summary>
    private static void Move(World server, Grid grid, in WorldTransform transform)
    {
        IEntityWorlds worlds = server.Context.Resolve<IEntityWorlds>();
        Assert.True(worlds.TryGet(grid.Dimension, out EntityWorld? world));
        world.Write(grid.Entity, worlds.WorldTransform) = transform;
    }

    /// <summary>A grid that is not destroyed has an entity alive: the physics and the rendering read its transform there.</summary>
    private static void AssertEveryGridHasItsEntity(StreamEngine client)
    {
        IEntityWorlds worlds = client.World.Context.Resolve<IEntityWorlds>();
        foreach (Grid grid in ClientGrids(client))
        {
            Assert.True(worlds.TryGet(grid.Dimension, out EntityWorld? world) && world.IsAlive(grid.Entity), $"Grid {grid.Identifier} is not destroyed, but its entity is gone.");
        }
    }

    private static List<Grid> ClientGrids(StreamEngine client) => client.World.Worlds.Grids.Where(g => !g.IsTerrain && !g.IsDestroyed).ToList();

    private static Grid WaitForGrid(StreamPair pair, StreamEngine client, Func<Grid, bool> condition)
    {
        Grid? found = null;
        pair.RunUntil(() => (found = ClientGrids(client).FirstOrDefault(condition)) is not null, "the grid on the client");
        return found!;
    }

    private static double Distance(in WorldPosition a, in WorldPosition b) => a.RelativeTo(b).Length();

    /// <summary>The angle between two rotations, computed in double precision.</summary>
    private static double Angle(Quaternion a, Quaternion b)
    {
        double w = ((double)a.W * b.W) + ((double)a.X * b.X) + ((double)a.Y * b.Y) + ((double)a.Z * b.Z);
        double x = ((double)a.W * b.X) - ((double)a.X * b.W) - ((double)a.Y * b.Z) + ((double)a.Z * b.Y);
        double y = ((double)a.W * b.Y) + ((double)a.X * b.Z) - ((double)a.Y * b.W) - ((double)a.Z * b.X);
        double z = ((double)a.W * b.Z) - ((double)a.X * b.Y) + ((double)a.Y * b.X) - ((double)a.Z * b.W);
        return 2 * Math.Atan2(Math.Sqrt((x * x) + (y * y) + (z * z)), Math.Abs(w));
    }

    private sealed class Mark(Action action) : ITickSystem
    {
        public void Run(in TickTime time) => action();
    }
}
