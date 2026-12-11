// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network.Entities.Tests.Support;

namespace Nobara.Network.Entities.Tests;

/// <summary>What a module asks about the replicated entities: their owner, who holds them, and where a client keeps them.</summary>
public sealed class QueryTests
{
    private static readonly WorldPosition Near = WorldPosition.FromBlocks(1, 0, 1);

    [Fact]
    public void A_server_tells_the_owner_of_an_entity_given_or_bound()
    {
        using var session = ReplicationSession.Start(clients: 2);
        NetworkConnection first = session.ConnectionOf(session.Clients[0]);
        NetworkConnection second = session.ConnectionOf(session.Clients[1]);
        EntityId pig = session.Spawn(ReplicationEngine.PigId, Near, owner: first);
        EntityId farmer = session.Spawn(ReplicationEngine.FarmerId, Near);
        EntityId loose = session.Spawn(ReplicationEngine.PigId, Near);

        Assert.True(session.Server.Entities.TryGetOwner(DimensionId.Default, pig, out NetworkConnection? owner));
        Assert.Same(first, owner);

        session.Server.Game.Players.Bind(session.PlayerOf(session.Clients[1]), DimensionId.Default, farmer);
        Assert.True(session.Server.Entities.TryGetOwner(DimensionId.Default, farmer, out owner));
        Assert.Same(second, owner);

        Assert.False(session.Server.Entities.TryGetOwner(DimensionId.Default, loose, out owner));
        Assert.Null(owner);
        Assert.False(session.Server.Entities.TryGetOwner(DimensionId.Default, default, out _));
        Assert.False(session.Client.Entities.TryGetOwner(DimensionId.Default, pig, out _));
    }

    [Fact]
    public void A_server_tells_whether_a_client_holds_an_entity_and_a_hidden_entity_is_not_held()
    {
        using var session = ReplicationSession.Start(clients: 2);
        NetworkConnection first = session.ConnectionOf(session.Clients[0]);
        NetworkConnection second = session.ConnectionOf(session.Clients[1]);
        EntityId pig = session.Spawn(ReplicationEngine.PigId, Near);
        Assert.True(session.Server.Entities.TryGetNetworkId(DimensionId.Default, pig, out NetworkEntityId id));
        Assert.False(session.Server.Entities.IsHeldBy(first, id));

        session.PumpUntil(() => session.Server.Entities.IsHeldBy(first, id) && session.Server.Entities.IsHeldBy(second, id), 30);
        Assert.False(session.Server.Entities.IsHeldBy(first, new NetworkEntityId(id.Index, (ushort)(id.Generation + 1))));
        Assert.False(session.Client.Entities.IsHeldBy(first, id));

        using VisibilityFilterHandle filter = session.Server.Entities.AddVisibilityFilter(session.Server.Game.Context, (client, dimension, entity) => client != second);
        session.PumpUntil(() => !session.Server.Entities.IsHeldBy(second, id), 30);
        Assert.True(session.Server.Entities.IsHeldBy(first, id));
    }

    [Fact]
    public void A_client_gives_the_world_and_the_entity_of_an_identifier()
    {
        using var session = ReplicationSession.Start();
        EntityId pig = session.Spawn(ReplicationEngine.PigId, Near);
        Assert.True(session.Server.Entities.TryGetNetworkId(DimensionId.Default, pig, out NetworkEntityId id));
        Assert.False(session.Client.Entities.TryGetEntity(id, out EntityWorld? world, out _));
        Assert.Null(world);

        session.PumpUntil(() => session.Client.Entities.TryGetEntity(id, out _), 30);
        Assert.True(session.Client.Entities.TryGetEntity(id, out world, out EntityId local));
        Assert.Same(session.Client.World, world);
        Assert.True(world.IsAlive(local));
        Assert.False(session.Server.Entities.TryGetEntity(id, out _, out _));
    }
}
