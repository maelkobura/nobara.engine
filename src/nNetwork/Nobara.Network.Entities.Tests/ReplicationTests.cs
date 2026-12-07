// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Network.Entities.Tests.Support;

namespace Nobara.Network.Entities.Tests;

public sealed class ReplicationTests
{
    [Fact]
    public void A_replicated_entity_is_created_on_the_client_with_its_components_of_the_client()
    {
        using var session = ReplicationSession.Start();
        EntityId pig = session.Spawn(ReplicationEngine.PigId, WorldPosition.FromBlocks(3, 0, 4));
        session.Server.World.Write(pig, session.Server.Game.Health).Value = 42;

        EntityId local = default;
        session.PumpUntil(() => session.TryGetOnClient(session.Client, pig, out local));

        EntityWorld world = session.Client.World;
        Assert.Equal(42, world.Read(local, session.Client.Game.Health).Value);
        Assert.Equal(7, world.Read(local, session.Client.Game.Sprite).Frame);
        Assert.Equal(WorldPosition.FromBlocks(3, 0, 4), world.Read(local, session.Client.Game.Worlds.WorldTransform).Position);
        Assert.False(world.Has(local, session.Client.Game.Purse.Untyped));
    }

    [Fact]
    public void A_change_of_one_field_travels_as_a_difference_and_is_applied()
    {
        using var session = ReplicationSession.Start();
        EntityId pig = session.Spawn(ReplicationEngine.PigId, default(WorldPosition));

        // A value that takes five bytes in full: a difference of the other field leaves it out.
        session.Server.World.Write(pig, session.Server.Game.Health).Value = 1_000_000_000;
        EntityId local = default;
        session.PumpUntil(() => session.TryGetOnClient(session.Client, pig, out local) && session.Client.World.Read(local, session.Client.Game.Health).Value == 1_000_000_000);
        session.Frames(5);

        // The same number of ticks, without and then with the change: what differs is the record of the change.
        long start = SnapshotBytes(session);
        session.Frames(10);
        long idle = SnapshotBytes(session) - start;
        session.Server.World.Write(pig, session.Server.Game.Health).Mood = 55;
        start = SnapshotBytes(session);
        session.Frames(10);
        long changed = SnapshotBytes(session) - start;

        Assert.Equal(55, session.Client.World.Read(local, session.Client.Game.Health).Mood);
        Assert.Equal(1_000_000_000, session.Client.World.Read(local, session.Client.Game.Health).Value);
        Assert.InRange(changed - idle, 1, 5);
    }

    [Fact]
    public void Removing_a_component_that_is_not_marked_does_not_create_the_entity_again()
    {
        using var session = ReplicationSession.Start();
        EntityId pig = session.Spawn(ReplicationEngine.PigId, default(WorldPosition));
        session.PumpUntil(() => session.TryGetOnClient(session.Client, pig, out _));

        // Another archetype, with the same marked components.
        session.Server.World.Remove(pig, session.Server.Game.Sprite.Untyped);
        session.Server.World.Write(pig, session.Server.Game.Health).Value = 33;
        session.PumpUntil(() => session.TryGetOnClient(session.Client, pig, out EntityId local) && session.Client.World.Read(local, session.Client.Game.Health).Value == 33, 30);

        Assert.True(session.Client.Entities.TryGetReceiveStatistics(out EntityReceiveStatistics statistics));
        Assert.Equal(1, statistics.Created);
        Assert.True(session.Server.Entities.TryGetStatistics(session.ConnectionOf(session.Client), out EntityReplicationStatistics sent));
        Assert.Equal(1, sent.Creations);
    }

    [Fact]
    public void A_component_for_the_owner_reaches_only_the_owner()
    {
        using var session = ReplicationSession.Start(clients: 2);
        ReplicationEngine owner = session.Clients[0];
        ReplicationEngine other = session.Clients[1];
        EntityId farmer = session.Spawn(ReplicationEngine.FarmerId, default(WorldPosition), session.ConnectionOf(owner));
        session.Server.World.Write(farmer, session.Server.Game.Purse).Coins = 9;

        EntityId mine = default;
        EntityId theirs = default;
        session.PumpUntil(() => session.TryGetOnClient(owner, farmer, out mine) && session.TryGetOnClient(other, farmer, out theirs));
        session.Frames(5);

        Assert.Equal(9, owner.World.Read(mine, owner.Game.Purse).Coins);
        Assert.True(owner.World.Read(mine, owner.Entities.Replicated).OwnedLocally);
        Assert.False(other.World.Read(theirs, other.Entities.Replicated).OwnedLocally);
        Assert.Equal(0, other.World.Read(theirs, other.Game.Purse).Coins);
    }

    [Fact]
    public void A_destroyed_entity_is_destroyed_on_the_client()
    {
        using var session = ReplicationSession.Start();
        EntityId pig = session.Spawn(ReplicationEngine.PigId, default(WorldPosition));
        EntityId local = default;
        session.PumpUntil(() => session.TryGetOnClient(session.Client, pig, out local));

        session.Server.World.Destroy(pig);
        session.PumpUntil(() => !session.Client.World.IsAlive(local), 60);

        Assert.True(session.Client.Entities.TryGetReceiveStatistics(out EntityReceiveStatistics statistics));
        Assert.Equal(0, statistics.Entities);
    }

    private static long SnapshotBytes(ReplicationSession session)
    {
        Assert.True(session.Server.Entities.TryGetStatistics(session.ConnectionOf(session.Client), out EntityReplicationStatistics statistics));
        return statistics.SnapshotBytes;
    }
}
