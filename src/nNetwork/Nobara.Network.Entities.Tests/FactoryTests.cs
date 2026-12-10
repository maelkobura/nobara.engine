// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network.Entities.Tests.Support;

namespace Nobara.Network.Entities.Tests;

/// <summary>The entities a module makes itself, which a client creates and destroys through a factory.</summary>
public sealed class FactoryTests : IDisposable
{
    private readonly Dictionary<TestGame, CrateFactory> _factories = [];

    public FactoryTests()
    {
        TestGame.Setup = game =>
        {
            var factory = new CrateFactory(game);
            factory.Handle = game.Entities.AddFactory(game.Context, "example.crates", factory);
            _factories[game] = factory;
        };
    }

    [Fact]
    public void The_client_creates_the_entity_through_the_factory_with_the_data_of_the_server()
    {
        using var session = ReplicationSession.Start();
        EntityId crate = Spawn(session, [7, 9, 11]);
        EntityId local = default;
        session.PumpUntil(() => session.TryGetOnClient(session.Client, crate, out local));
        session.Frames(5);

        CrateFactory factory = _factories[session.Client.Game];
        Assert.Equal([7, 9, 11], Assert.Single(factory.Data));
        Assert.Equal(new Sprite(7).Frame, session.Client.World.Read(local, session.Client.Game.Sprite).Frame);
        Assert.Equal(42, session.Client.World.Read(local, session.Client.Game.Health).Value);
        Assert.Equal(WorldPosition.FromBlocks(1, 2, 3), session.Client.World.Read(local, session.Client.Game.Worlds.WorldTransform).Position);

        session.Server.World.Write(crate, session.Server.Game.Health).Value = 43;
        session.PumpUntil(() => session.Client.World.Read(local, session.Client.Game.Health).Value == 43, 30);
        Assert.Single(factory.Data);   // an update creates nothing
    }

    [Fact]
    public void The_client_destroys_the_entity_through_the_factory()
    {
        using var session = ReplicationSession.Start();
        EntityId crate = Spawn(session, [1]);
        EntityId local = default;
        session.PumpUntil(() => session.TryGetOnClient(session.Client, crate, out local));

        session.Server.World.Destroy(crate);
        session.PumpUntil(() => !session.Client.World.IsAlive(local), 60);

        Assert.Equal([local], _factories[session.Client.Game].Destroyed);
    }

    [Fact]
    public void Closing_the_connection_destroys_the_entities_through_their_factory()
    {
        using var session = ReplicationSession.Start();
        EntityId crate = Spawn(session, [1]);
        EntityId local = default;
        session.PumpUntil(() => session.TryGetOnClient(session.Client, crate, out local));

        session.Client.Network.Disconnect(session.Client.Network.Connections[0]);
        session.Frames(5);

        Assert.Equal([local], _factories[session.Client.Game].Destroyed);
    }

    [Fact]
    public void A_factory_that_refuses_the_data_drops_the_snapshot_until_it_accepts()
    {
        using var session = ReplicationSession.Start();
        CrateFactory factory = _factories[session.Client.Game];
        factory.Refuse = true;
        EntityId crate = Spawn(session, [3]);
        session.Frames(10);

        Assert.False(session.TryGetOnClient(session.Client, crate, out _));
        Assert.True(session.Client.Entities.TryGetReceiveStatistics(out EntityReceiveStatistics refused));
        Assert.True(refused.Rejected > 0);

        factory.Refuse = false;
        session.PumpUntil(() => session.TryGetOnClient(session.Client, crate, out _), 30);
    }

    [Fact]
    public void The_data_of_a_factory_is_bounded()
    {
        using var session = ReplicationSession.Start();
        EntityWorld world = session.Server.World;
        EntityId crate = world.Create();
        world.Add(crate, session.Server.Game.Worlds.WorldTransform, WorldTransform.Identity);
        EntityFactory handle = _factories[session.Server.Game].Handle!;

        Assert.Throws<ArgumentException>(() => session.Server.Entities.Replicate(DimensionId.Default, crate, handle, new byte[INetworkEntities.MaxFactoryData + 1]));
        Assert.Throws<InvalidOperationException>(() => session.Server.Entities.AddFactory(session.Server.Game.Context, "example.late", _factories[session.Server.Game]));
    }

    public void Dispose() => TestGame.Setup = null;

    private EntityId Spawn(ReplicationSession session, byte[] data)
    {
        EntityWorld world = session.Server.World;
        EntityId crate = world.Create();
        world.Add(crate, session.Server.Game.Worlds.WorldTransform, WorldTransform.At(WorldPosition.FromBlocks(1, 2, 3)));
        world.Add(crate, session.Server.Game.Health, new Health { Value = 42 });
        session.Server.Entities.Replicate(DimensionId.Default, crate, _factories[session.Server.Game].Handle!, data);
        return crate;
    }

    /// <summary>Creates a crate on the client: an entity with a sprite whose frame is the first byte of the data.</summary>
    private sealed class CrateFactory(TestGame game) : IReplicatedEntityFactory
    {
        public EntityFactory? Handle { get; set; }

        public List<byte[]> Data { get; } = [];

        public List<EntityId> Destroyed { get; } = [];

        public bool Refuse { get; set; }

        public bool TryCreate(DimensionId dimension, EntityWorld world, ReadOnlySpan<byte> data, out EntityId entity)
        {
            entity = default;
            if (Refuse)
            {
                return false;
            }

            Data.Add(data.ToArray());
            entity = world.Create();
            world.Add(entity, game.Sprite, new Sprite(data[0]));
            return true;
        }

        public void Destroy(DimensionId dimension, EntityWorld world, EntityId entity)
        {
            Destroyed.Add(entity);
            world.Destroy(entity);
        }
    }
}
