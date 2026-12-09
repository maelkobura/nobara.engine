// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network.Entities.Tests.Support;

namespace Nobara.Network.Entities.Tests;

/// <summary>What the clients hold of the replicated entities, as a server hears it.</summary>
public sealed class HoldingTests
{
    private static readonly WorldPosition Far = WorldPosition.FromBlocks(100_000, 0, 0);
    private static readonly WorldPosition Near = WorldPosition.FromBlocks(1, 0, 1);

    [Fact]
    public void A_client_holds_an_entity_from_the_acknowledgment_of_its_creation_to_that_of_its_destruction()
    {
        using var session = ReplicationSession.Start();
        var heard = new List<EntityHolding>();
        using EntityHoldingSubscription subscription = session.Server.Entities.SubscribeHoldings(session.Server.Game.Context, (in EntityHolding holding) => heard.Add(holding));
        EntityId pig = session.Spawn(ReplicationEngine.PigId, Near);
        session.PumpUntil(() => heard.Count == 1, 30);

        EntityHolding held = heard[0];
        Assert.True(held.Held);
        Assert.Equal(session.ConnectionOf(session.Client), held.Client);
        Assert.Equal(pig, held.Entity);
        Assert.Equal(DimensionId.Default, held.Dimension);
        Assert.True(session.Server.Entities.TryGetNetworkId(DimensionId.Default, pig, out NetworkEntityId id));
        Assert.Equal(id, held.Id);

        session.Frames(10);   // updates change nothing
        Assert.Single(heard);

        session.Server.World.Destroy(pig);
        session.PumpUntil(() => heard.Count == 2, 30);
        Assert.False(heard[1].Held);
        Assert.Equal(id, heard[1].Id);
    }

    [Fact]
    public void An_entity_created_again_before_its_destruction_was_acknowledged_is_released_then_held_again()
    {
        using var session = ReplicationSession.Start();
        var heard = new List<bool>();
        using EntityHoldingSubscription subscription = session.Server.Entities.SubscribeHoldings(session.Server.Game.Context, (in EntityHolding holding) => heard.Add(holding.Held));
        EntityId pig = session.Spawn(ReplicationEngine.PigId, Near);
        session.PumpUntil(() => heard.Count == 1, 30);

        // The acknowledgments stop while the pig leaves and comes back: the client may have forgotten it.
        session.Client.Game.Link.Drop = (channel, _) => channel == NetworkChannel.UnreliableMessages;
        Move(session, pig, Far);
        session.Frames(3);
        Move(session, pig, Near);
        session.Frames(3);
        Assert.Equal([true, false], heard);

        session.Client.Game.Link.Drop = null;
        session.PumpUntil(() => heard.Count == 3, 30);
        Assert.Equal([true, false, true], heard);
        Assert.True(session.TryGetOnClient(session.Client, pig, out _));
    }

    [Fact]
    public void A_disposed_subscription_hears_nothing_and_a_client_hears_nothing()
    {
        using var session = ReplicationSession.Start();
        int heard = 0;
        session.Server.Entities.SubscribeHoldings(session.Server.Game.Context, (in EntityHolding _) => heard++).Dispose();
        session.Spawn(ReplicationEngine.PigId, Near);
        session.Frames(20);

        Assert.Equal(0, heard);
        Assert.Throws<InvalidOperationException>(() => session.Client.Entities.SubscribeHoldings(session.Client.Game.Context, (in EntityHolding _) => { }));
    }

    private static void Move(ReplicationSession session, EntityId entity, WorldPosition position)
    {
        ref WorldTransform transform = ref session.Server.World.Write(entity, session.Server.Game.Worlds.WorldTransform);
        transform = transform with { Position = position };
    }
}
