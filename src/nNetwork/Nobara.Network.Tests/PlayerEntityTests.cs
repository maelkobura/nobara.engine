// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Context;
using Nobara.Core;
using Nobara.Entity;
using Nobara.Event;
using Nobara.Game;
using Nobara.Network.Entities;
using Nobara.Network.Tests.Support;

namespace Nobara.Network.Tests;

public sealed class PlayerEntityTests
{
    [Fact]
    public void Removes_the_entity_of_a_player_who_leaves()
    {
        using Session session = Session.Start(withEvents: false);
        EntityId farmer = session.SpawnFor(session.Pair.ServerConnection.Player!);

        session.Pair.Client.Network.Disconnect(session.Pair.ClientConnection!);
        session.Pair.PumpUntil(() => session.Pair.Server.Network.Players.Players.Count == 0);

        Assert.False(session.World.IsAlive(farmer));
        Assert.Equal(0, session.Entities.KeptCount);
    }

    [Fact]
    public void Keeps_the_entity_a_module_keeps_and_gives_it_back_at_the_reconnection()
    {
        var released = new List<PlayerEntityReleasing>();
        using Session session = Session.Start(withEvents: true, onRelease: (ref PlayerEntityReleasing e) =>
        {
            released.Add(e);
            e.KeepEntity = true;
        });
        EntityId farmer = session.SpawnFor(session.Pair.ServerConnection.Player!);

        session.Pair.Client.Network.Disconnect(session.Pair.ClientConnection!);
        session.Pair.PumpUntil(() => session.Pair.Server.Network.Players.Players.Count == 0);

        PlayerEntityReleasing e = Assert.Single(released);
        Assert.Equal(new PlayerIdentity(OfflineIdentity.DeriveUuid("Player"), "Player"), e.Player);
        Assert.Equal(farmer, e.Entity);
        Assert.Equal(DisconnectReason.ClosedByPeer, e.Reason);
        Assert.True(session.World.IsAlive(farmer));
        Assert.Equal(1, session.Entities.KeptCount);
        Assert.Equal([new PlayerEntityLink(e.Player, DimensionId.Default, farmer, IsKept: true)], Links(session));

        session.Pair.Client.Network.Stop();
        session.Pair.Client.Network.Connect(session.Pair.Address);
        session.Pair.PumpUntil(() => session.Pair.ClientConnection?.State == ConnectionState.Connected);

        Assert.True(session.Entities.TryGetEntity(session.Pair.ServerConnection.Player!, out DimensionId dimension, out EntityId back));
        Assert.Equal(farmer, back);
        Assert.Equal(DimensionId.Default, dimension);
        Assert.Equal(0, session.Entities.KeptCount);
        Assert.Equal([new PlayerEntityLink(e.Player, DimensionId.Default, farmer, IsKept: false)], Links(session));
    }

    private static List<PlayerEntityLink> Links(Session session)
    {
        var links = new List<PlayerEntityLink>();
        session.Entities.GetLinks(links);
        return links;
    }

    [Fact]
    public void Removes_the_entity_when_no_module_keeps_it()
    {
        var released = new List<PlayerEntityReleasing>();
        using Session session = Session.Start(withEvents: true, onRelease: (ref PlayerEntityReleasing e) => released.Add(e));
        EntityId farmer = session.SpawnFor(session.Pair.ServerConnection.Player!);

        session.Pair.Server.Network.Disconnect(session.Pair.ServerConnection);
        session.Pair.PumpUntil(() => released.Count == 1);

        Assert.Equal(DisconnectReason.Closed, released[0].Reason);
        Assert.False(session.World.IsAlive(farmer));
    }

    [Fact]
    public void Announces_the_removal_of_an_entity_while_it_is_alive_and_only_when_it_goes()
    {
        bool keep = true;
        var removed = new List<(PlayerEntityLink Link, bool Alive)>();
        using Session session = Session.Start(withEvents: true, onRelease: (ref PlayerEntityReleasing e) => e.KeepEntity = keep);
        session.Entities.SubscribeRemoving(session.Pair.Server.Probe.Context, _ => throw new InvalidOperationException("Never called.")).Dispose();
        session.Entities.SubscribeRemoving(session.Pair.Server.Probe.Context, link => removed.Add((link, session.World.IsAlive(link.Entity))));
        EntityId farmer = session.SpawnFor(session.Pair.ServerConnection.Player!);
        PlayerIdentity player = session.Pair.ServerConnection.Player!.Identity;

        Leave();
        Assert.Empty(removed);

        session.Pair.Client.Network.Stop();
        session.Pair.Client.Network.Connect(session.Pair.Address);
        session.Pair.PumpUntil(() => session.Pair.ClientConnection?.State == ConnectionState.Connected);
        keep = false;
        Leave();

        Assert.Equal([(new PlayerEntityLink(player, DimensionId.Default, farmer, IsKept: false), true)], removed);
        Assert.False(session.World.IsAlive(farmer));

        void Leave()
        {
            session.Pair.Client.Network.Disconnect(session.Pair.ClientConnection!);
            session.Pair.PumpUntil(() => session.Pair.Server.Network.Players.Players.Count == 0);
        }
    }

    [Fact]
    public void Hands_the_entity_to_the_new_connection_of_the_same_player()
    {
        var released = new List<PlayerEntityReleasing>();
        using Session session = Session.Start(withEvents: true, onRelease: (ref PlayerEntityReleasing e) => released.Add(e));
        EntityId farmer = session.SpawnFor(session.Pair.ServerConnection.Player!);

        using var again = new NetworkHarness(Side.Client) { WithEntities = true, WithEvents = true }.Start();
        again.Network.Connect(session.Pair.Address);
        session.Pair.PumpUntil(() =>
        {
            again.Frame();
            return again.Network.Connections[0].State == ConnectionState.Connected && session.Pair.ClientConnection is null;
        });

        Assert.Empty(released);
        NetworkPlayer player = Assert.Single(session.Pair.Server.Network.Players.Players);
        Assert.True(session.Entities.TryGetEntity(player, out _, out EntityId back));
        Assert.Equal(farmer, back);
        Assert.True(session.World.IsAlive(farmer));
    }

    [Fact]
    public void Forgets_kept_entities_when_the_world_of_the_server_ends()
    {
        using Session session = Session.Start(withEvents: true, onRelease: (ref PlayerEntityReleasing e) => e.KeepEntity = true);
        session.SpawnFor(session.Pair.ServerConnection.Player!);
        session.Pair.Client.Network.Disconnect(session.Pair.ClientConnection!);
        session.Pair.PumpUntil(() => session.Entities.KeptCount == 1);

        session.Pair.Server.Probe.Sessions.End();
        session.Pair.Server.Frame();

        Assert.Equal(0, session.Entities.KeptCount);
    }

    [Fact]
    public void Sends_the_table_of_entity_definitions()
    {
        using Session session = Session.Start(withEvents: false);
        IPlayerEntities atClient = session.Pair.Client.Probe.Context.Resolve<IPlayerEntities>();

        Assert.NotNull(session.Entities.Definitions.GetTable(session.Pair.ServerConnection));
        Assert.NotNull(atClient.Definitions.GetTable(session.Pair.ClientConnection!));
        Assert.Equal(IPlayerEntities.DefinitionsTable, atClient.Definitions.Name);
    }

    [Fact]
    public void Links_entities_on_the_server_only()
    {
        using Session session = Session.Start(withEvents: false);
        IPlayerEntities atClient = session.Pair.Client.Probe.Context.Resolve<IPlayerEntities>();

        Assert.Throws<InvalidOperationException>(() => atClient.Bind(session.Pair.ClientConnection!.Player!, DimensionId.Default, default));
    }

    private delegate void Release(ref PlayerEntityReleasing e);

    /// <summary>A server whose world has an entity world for dimension 0, and a connected client.</summary>
    private sealed class Session : IDisposable
    {
        private Session(Pair pair, IEntityWorlds worlds)
        {
            Pair = pair;
            Worlds = worlds;
        }

        public Pair Pair { get; }

        public IEntityWorlds Worlds { get; }

        public EntityWorld World => Worlds.TryGet(DimensionId.Default, out EntityWorld? world) ? world : throw new InvalidOperationException("No world.");

        public IPlayerEntities Entities => Pair.Server.Probe.Context.Resolve<IPlayerEntities>();

        public static Session Start(bool withEvents, Release? onRelease = null)
        {
            IEntityWorlds? worlds = null;
            Pair pair = Pair.Udp(
                server: p =>
                {
                    worlds = p.Context.Resolve<IEntityWorlds>();
                    p.Sessions.SubscribeStarting(p.Context, _ => worlds.Create(p.Context, DimensionId.Default));
                    p.Sessions.SubscribeEnded(p.Context, _ => worlds.Destroy(p.Context, DimensionId.Default));
                    if (onRelease is not null)
                    {
                        p.Context.Resolve<IEventBus>().Subscribe(p.Context, (ref PlayerEntityReleasing e) => onRelease(ref e));
                    }
                },
                configure: h =>
                {
                    h.WithEntities = true;
                    h.WithEvents = withEvents;
                },
                configureClient: h =>
                {
                    h.WithEntities = true;
                    h.WithEvents = withEvents;
                });
            return new Session(pair, worlds!);
        }

        public EntityId SpawnFor(NetworkPlayer player)
        {
            EntityWorld world = World;
            EntityId entity = world.Create(world.GetArchetype(Worlds.WorldTransform));
            Entities.Bind(player, DimensionId.Default, entity);
            return entity;
        }

        public void Dispose() => Pair.Dispose();
    }
}
