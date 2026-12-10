// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Network.Entities.Tests.Support;

namespace Nobara.Network.Entities.Tests;

/// <summary>On a client, the entity the local player owns, which a prediction may place itself.</summary>
public sealed class PredictedEntityTests
{
    [Fact]
    public void A_client_finds_the_entity_its_player_owns_that_holds_a_component()
    {
        using var session = ReplicationSession.Start(clients: 2);
        ReplicationEngine owner = session.Clients[0];
        ReplicationEngine other = session.Clients[1];
        EntityId farmer = session.Spawn(ReplicationEngine.FarmerId, default(WorldPosition), session.ConnectionOf(owner));
        EntityId mine = default;
        session.PumpUntil(() => session.TryGetOnClient(owner, farmer, out mine) && session.TryGetOnClient(other, farmer, out _));

        Assert.True(owner.Entities.TryGetOwned(owner.Game.Health.Untyped, out EntityWorld? world, out EntityId found));
        Assert.Same(owner.World, world);
        Assert.Equal(mine, found);
        Assert.False(owner.Entities.TryGetOwned(owner.Game.Sprite.Untyped, out _, out _));   // the farmer has no sprite
        Assert.False(other.Entities.TryGetOwned(other.Game.Health.Untyped, out _, out _));
        Assert.False(session.Server.Entities.TryGetOwned(session.Server.Game.Health.Untyped, out _, out _));
    }

    [Fact]
    public void The_snapshots_leave_the_transform_of_a_predicted_entity_to_its_prediction()
    {
        using var session = ReplicationSession.Start(clients: 1);
        ReplicationEngine owner = session.Clients[0];
        EntityId farmer = session.Spawn(ReplicationEngine.FarmerId, WorldPosition.FromBlocks(0, 0, 0), session.ConnectionOf(owner));
        EntityId mine = default;
        session.PumpUntil(() => session.TryGetOnClient(owner, farmer, out mine));
        ComponentType<WorldTransform> transform = owner.Game.Worlds.WorldTransform;

        Assert.True(owner.Entities.SetPredicted(owner.World, mine, predicted: true));
        owner.World.Set(mine, transform, WorldTransform.At(WorldPosition.FromBlocks(9, 0, 0)));   // where the prediction put it
        session.Server.World.Set(farmer, session.Server.Game.Worlds.WorldTransform, WorldTransform.At(WorldPosition.FromBlocks(3, 0, 0)));
        session.Server.World.Write(farmer, session.Server.Game.Health).Value = 77;
        session.PumpUntil(() => owner.World.Read(mine, owner.Game.Health).Value == 77);

        // Its other components still come from the server; its transform stays where the prediction put it.
        Assert.Equal(WorldPosition.FromBlocks(9, 0, 0), owner.World.Read(mine, transform).Position);

        Assert.True(owner.Entities.SetPredicted(owner.World, mine, predicted: false));
        session.Server.World.Set(farmer, session.Server.Game.Worlds.WorldTransform, WorldTransform.At(WorldPosition.FromBlocks(4, 0, 0)));
        session.PumpUntil(() => owner.World.Read(mine, transform).Position == WorldPosition.FromBlocks(4, 0, 0));
    }

    [Fact]
    public void Only_an_entity_the_local_player_owns_can_be_predicted()
    {
        using var session = ReplicationSession.Start(clients: 2);
        ReplicationEngine owner = session.Clients[0];
        ReplicationEngine other = session.Clients[1];
        EntityId farmer = session.Spawn(ReplicationEngine.FarmerId, default(WorldPosition), session.ConnectionOf(owner));
        EntityId pig = session.Spawn(ReplicationEngine.PigId, default(WorldPosition));
        EntityId theirs = default;
        EntityId localPig = default;
        session.PumpUntil(() => session.TryGetOnClient(other, farmer, out theirs) && session.TryGetOnClient(owner, pig, out localPig));

        Assert.False(other.Entities.SetPredicted(other.World, theirs, predicted: true));
        Assert.False(owner.Entities.SetPredicted(owner.World, localPig, predicted: true));
        Assert.False(owner.Entities.SetPredicted(owner.World, owner.World.Create(), predicted: true));   // not replicated
        Assert.False(session.Server.Entities.SetPredicted(session.Server.World, farmer, predicted: true));
    }
}
