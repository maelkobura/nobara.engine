// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network.Entities;
using Nobara.Network.Tests.Support;

namespace Nobara.Network.Tests;

public sealed class PlayerAreaTests
{
    private static readonly DimensionId Overworld = DimensionId.Default;
    private static readonly DimensionId Caves = new(3);
    private static readonly WorldPosition Origin = new(0, 0, 0, Vector3.Zero);

    [Fact]
    public void Follows_the_entity_of_the_player_into_another_chunk_at_the_next_tick()
    {
        using Session session = Session.Start(Origin);
        InterestArea area = session.Area;
        EntityId farmer = session.SpawnFor(Overworld, Origin);
        session.Pair.Server.Frame();

        var position = new WorldPosition(3, 0, -2, new Vector3(5, 6, 7));
        session.Place(Overworld, farmer, position);

        Assert.Equal(new AreaCell(0, 0, 0), area.Center);

        session.Pair.Server.Frame();

        var center = new AreaCell(3, 0, -2);
        Assert.Equal(center, area.Center);
        Assert.Equal(position, area.Position);
        Assert.True(area.Contains(center with { X = center.X + 8 }));
        Assert.Equal(1, session.Pair.Server.Network.Areas.CountAreas(Overworld, center with { Z = center.Z - 8 }));
    }

    [Fact]
    public void Moves_the_area_to_the_dimension_of_a_new_link()
    {
        using Session session = Session.Start(Origin);
        InterestArea area = session.Area;
        session.SpawnFor(Overworld, Origin);
        session.Pair.Server.Frame();

        var deep = new WorldPosition(1, -4, 1, Vector3.Zero);
        session.SpawnFor(Caves, deep);
        session.Pair.Server.Frame();

        Assert.Equal(Caves, area.Dimension);
        Assert.Equal(new AreaCell(1, -4, 1), area.Center);
        Assert.Equal(0, session.Pair.Server.Network.Areas.CountAreas(Overworld, default));
        Assert.Equal(1, session.Pair.Server.Network.Areas.CountAreas(Caves, new AreaCell(1, -4, 1)));
    }

    [Fact]
    public void Leaves_the_area_where_it_is_when_the_entity_is_gone_or_has_no_transform()
    {
        using Session session = Session.Start(Origin);
        InterestArea area = session.Area;
        EntityId farmer = session.SpawnFor(Overworld, WorldPosition.FromBlocks(64, 0, 0));
        session.Pair.Server.Frame();
        Assert.Equal(new AreaCell(2, 0, 0), area.Center);

        session.World(Overworld).Destroy(farmer);
        area.Move(WorldPosition.FromBlocks(-64, 0, 0));
        session.Pair.Server.Frame();

        Assert.Equal(new AreaCell(-2, 0, 0), area.Center);

        EntityWorld world = session.World(Overworld);
        session.Entities.Bind(session.Pair.ServerConnection.Player!, Overworld, world.Create());
        session.Pair.Server.Frame();

        Assert.Equal(new AreaCell(-2, 0, 0), area.Center);
    }

    [Fact]
    public void Lets_the_game_move_the_area_of_a_player_without_an_entity()
    {
        using Session session = Session.Start(Origin);
        InterestArea area = session.Area;

        area.MoveTo(Caves, WorldPosition.FromBlocks(100, 0, 100));
        session.Pair.Server.Frame();
        session.Pair.Server.Frame();

        Assert.Equal(Caves, area.Dimension);
        Assert.Equal(new AreaCell(3, 0, 3), area.Center);
    }

    [Theory]
    [InlineData(1e9)]
    [InlineData(-1e9)]
    public void Follows_the_entity_a_billion_blocks_away_from_the_origin(double blocks)
    {
        var start = WorldPosition.FromBlocks(blocks, blocks, -blocks);
        using Session session = Session.Start(start);
        InterestArea area = session.Area;
        EntityId farmer = session.SpawnFor(Overworld, start);
        var center = new AreaCell((int)Math.Floor(blocks / 32), (int)Math.Floor(blocks / 32), (int)Math.Floor(-blocks / 32));

        session.Place(Overworld, farmer, WorldPosition.FromBlocks(blocks + (32 * 3), blocks, -blocks - 32));
        session.Pair.Server.Frame();

        Assert.Equal(new AreaCell(center.X + 3, center.Y, center.Z - 1), area.Center);
        Assert.Equal(1, session.Pair.Server.Network.Areas.CountAreas(Overworld, new AreaCell(center.X + 11, center.Y, center.Z - 1)));
    }

    [Fact]
    public void Following_the_entities_allocates_nothing()
    {
        using Session session = Session.Start(Origin);
        InterestArea area = session.Area;
        EntityId farmer = session.SpawnFor(Overworld, Origin);
        var system = (ITickSystem)((NetworkEntitiesModule.Holder)session.Entities).Inner!;
        var first = new WorldPosition(0, 0, 0, new Vector3(1, 2, 3));
        var second = new WorldPosition(0, 0, 0, new Vector3(30, 2, 3));
        session.Place(Overworld, farmer, first);
        system.Run(default);

        // The runtime may allocate now and then on this thread, such as while it compiles methods again: a round without allocation must come.
        long allocated = -1;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++)
            {
                session.Place(Overworld, farmer, (i & 1) == 0 ? second : first);
                system.Run(default);
            }

            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);
        Assert.Equal(first, area.Position);
    }

    /// <summary>A server with an entity world in two dimensions, and a client in its world.</summary>
    private sealed class Session : IDisposable
    {
        private Session(Pair pair, IEntityWorlds worlds)
        {
            Pair = pair;
            Worlds = worlds;
        }

        public Pair Pair { get; }

        public IEntityWorlds Worlds { get; }

        public IPlayerEntities Entities => Pair.Server.Probe.Context.Resolve<IPlayerEntities>();

        public InterestArea Area => Pair.Server.Network.Areas.TryGet(Pair.ServerConnection, out InterestArea? area) ? area : throw new InvalidOperationException("No area.");

        public static Session Start(WorldPosition entry)
        {
            IEntityWorlds? worlds = null;
            Pair pair = MessageTests.Link(
                new LinkHub(),
                server: p =>
                {
                    worlds = p.Context.Resolve<IEntityWorlds>();
                    IGameTime time = p.Context.Resolve<IGameTime>();
                    p.Network.Players.SetWorldEntryProvider(p.Context, new FixedEntry(new WorldEntry(Overworld, entry)));
                    p.Sessions.SubscribeStarting(p.Context, _ =>
                    {
                        if (!time.HasDimension(Caves))
                        {
                            time.AddDimension(Caves);
                        }

                        worlds.Create(p.Context, Overworld);
                        worlds.Create(p.Context, Caves);
                    });
                    p.Sessions.SubscribeEnded(p.Context, _ =>
                    {
                        worlds.Destroy(p.Context, Overworld);
                        worlds.Destroy(p.Context, Caves);
                    });
                },
                configure: h => h.WithEntities = true,
                configureClient: h => h.WithEntities = true,
                encrypt: false);
            return new Session(pair, worlds!);
        }

        public EntityWorld World(DimensionId dimension) => Worlds.TryGet(dimension, out EntityWorld? world) ? world : throw new InvalidOperationException("No world.");

        public EntityId SpawnFor(DimensionId dimension, in WorldPosition position)
        {
            EntityWorld world = World(dimension);
            EntityId entity = world.Create(world.GetArchetype(Worlds.WorldTransform));
            world.Set(entity, Worlds.WorldTransform, WorldTransform.At(position));
            Entities.Bind(Pair.ServerConnection.Player!, dimension, entity);
            return entity;
        }

        public void Place(DimensionId dimension, EntityId entity, in WorldPosition position) =>
            World(dimension).Set(entity, Worlds.WorldTransform, WorldTransform.At(position));

        public void Dispose() => Pair.Dispose();
    }

    private sealed class FixedEntry(WorldEntry entry) : IWorldEntryProvider
    {
        public ValueTask<WorldEntry> GetEntryAsync(NetworkConnection connection, PlayerIdentity player, CancellationToken cancellation) => ValueTask.FromResult(entry);
    }
}
