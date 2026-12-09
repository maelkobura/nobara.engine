// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network.Entities.Tests.Support;

namespace Nobara.Network.Entities.Tests;

/// <summary>The entities with a box in the world, which are in an area of interest when their box meets it.</summary>
public sealed class BoundsTests
{
    private const int Chunk = WorldPosition.ChunkSize;

    [Fact]
    public void An_entity_whose_small_box_reaches_the_area_is_seen_although_its_position_is_outside()
    {
        using var session = ReplicationSession.Start();
        WorldPosition center = AreaOf(session).Position;
        WorldPosition far = center.Offset(new System.Numerics.Vector3(20 * Chunk, 0, 0));
        EntityId pig = session.Spawn(ReplicationEngine.PigId, far);
        session.Frames(10);
        Assert.False(session.TryGetOnClient(session.Client, pig, out _));

        // One cell, inside the view: found through the index of the cells.
        WorldPosition near = center.Offset(new System.Numerics.Vector3(2 * Chunk, 0, 0));
        session.Server.Entities.SetBounds(DimensionId.Default, pig, near, near.Offset(new System.Numerics.Vector3(1, 1, 1)));
        session.PumpUntil(() => session.TryGetOnClient(session.Client, pig, out _), 30);

        session.Server.Entities.ClearBounds(DimensionId.Default, pig);
        session.PumpUntil(() => !session.TryGetOnClient(session.Client, pig, out _), 30);
    }

    [Fact]
    public void An_entity_whose_large_box_meets_the_area_is_seen_until_the_box_leaves_it()
    {
        using var session = ReplicationSession.Start();
        WorldPosition center = AreaOf(session).Position;
        WorldPosition far = center.Offset(new System.Numerics.Vector3(30 * Chunk, 0, 0));
        EntityId pig = session.Spawn(ReplicationEngine.PigId, far);

        // A box of many cells, from its position back to the edge of the view: found by asking the area.
        session.Server.Entities.SetBounds(DimensionId.Default, pig, center.Offset(new System.Numerics.Vector3(7 * Chunk, -Chunk, -Chunk)), far.Offset(new System.Numerics.Vector3(0, Chunk, Chunk)));
        session.PumpUntil(() => session.TryGetOnClient(session.Client, pig, out _), 30);

        // Moved beyond the view and its margin.
        session.Server.Entities.SetBounds(DimensionId.Default, pig, center.Offset(new System.Numerics.Vector3(12 * Chunk, 0, 0)), far);
        session.PumpUntil(() => !session.TryGetOnClient(session.Client, pig, out _), 30);
    }

    [Fact]
    public void The_box_of_an_entity_sets_its_distance_to_the_area()
    {
        using var session = ReplicationSession.Start();
        WorldPosition center = AreaOf(session).Position;
        EntityId pig = session.Spawn(ReplicationEngine.PigId, center.Offset(new System.Numerics.Vector3(40 * Chunk, 0, 0)));
        session.Server.Entities.SetBounds(DimensionId.Default, pig, center.Offset(new System.Numerics.Vector3(-3, -3, -3)), center.Offset(new System.Numerics.Vector3(40 * Chunk, 3, 3)));
        session.Frames(2);

        Assert.True(session.Server.Entities.TryGetNetworkId(DimensionId.Default, pig, out NetworkEntityId id));
        ServerEntity entity = session.Server.Extension.Replication.Server!.Get(id.Index);
        Assert.Equal(0f, entity.DistanceTo(center));
        Assert.Equal(5f, entity.DistanceTo(center.Offset(new System.Numerics.Vector3(-8, 0, 0))), 3);
    }

    [Fact]
    public void A_box_needs_a_replicated_entity_and_ordered_corners()
    {
        using var session = ReplicationSession.Start();
        EntityId pig = session.Spawn(ReplicationEngine.PigId, default(WorldPosition));
        EntityId other = session.Server.World.Create();

        Assert.Throws<ArgumentException>(() => session.Server.Entities.SetBounds(DimensionId.Default, other, default, default));
        Assert.Throws<ArgumentException>(() => session.Server.Entities.SetBounds(DimensionId.Default, pig, WorldPosition.FromBlocks(1, 0, 0), default));
        Assert.Throws<InvalidOperationException>(() => session.Client.Entities.SetBounds(DimensionId.Default, pig, default, default));
    }

    private static InterestArea AreaOf(ReplicationSession session)
    {
        Assert.True(session.Server.Network.Areas.TryGet(session.ConnectionOf(session.Client), out InterestArea? area));
        return area;
    }
}
