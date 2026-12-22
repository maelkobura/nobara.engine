// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity.Tests.Support;

namespace Nobara.Entity.Tests;

/// <summary>What a module hears of the entities that leave their world.</summary>
public sealed class RemovalTests : IDisposable
{
    private readonly EntityHarness _harness = new();
    private readonly List<(EntityId Entity, int Health, EntityRemovalReason Reason)> _removed = [];

    private FarmComponents _farm = null!;

    public RemovalTests() => _harness.Module("example.farm", m => m.OnInitialize = p => _farm = new FarmComponents(p));

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void An_entity_is_still_readable_when_its_destruction_is_told_and_the_others_are_not_told()
    {
        using Engine engine = _harness.StartSession();
        EntityWorld world = Follow();
        EntityId cow = Create(world, 7);
        EntityId stone = world.Create();

        world.Destroy(stone);
        world.Destroy(cow);

        Assert.Equal([(cow, 7, EntityRemovalReason.Destroyed)], _removed);
        Assert.False(world.IsAlive(cow));
    }

    [Fact]
    public void Every_way_to_destroy_an_entity_is_told_once_children_included()
    {
        using Engine engine = _harness.StartSession();
        EntityWorld world = Follow();
        EntityId herd = Create(world, 1);
        EntityId calf = Create(world, 2);
        world.SetParent(calf, herd, OrphanPolicy.Destroy);
        EntityId first = Create(world, 3);

        world.Destroy([herd, calf]);
        world.Destroy(world.Query(new QueryDescription { All = [_farm.Health] }));

        Assert.Equal([(herd, 1), (calf, 2), (first, 3)], _removed.Select(r => (r.Entity, r.Health)));
    }

    [Fact]
    public void An_entity_announced_as_unloading_is_not_told_again_when_it_is_destroyed()
    {
        using Engine engine = _harness.StartSession();
        EntityWorld world = Follow();
        EntityId cow = Create(world, 4);

        world.AnnounceUnloading(cow);
        world.AnnounceUnloading(cow);
        world.Destroy(cow);
        Assert.Equal([(cow, 4, EntityRemovalReason.Unloaded)], _removed);

        // The next entity in the same place starts afresh.
        EntityId other = Create(world, 5);
        Assert.Equal(cow.Index, other.Index);
        world.Destroy(other);
        Assert.Equal((other, 5, EntityRemovalReason.Destroyed), _removed[1]);
    }

    [Fact]
    public void A_handler_cannot_change_the_structure_of_the_world_and_a_disposed_one_hears_nothing()
    {
        using Engine engine = _harness.StartSession();
        EntityWorld world = _harness.Owner.World();
        Exception? thrown = null;
        EntityRemovalSubscription subscription = _harness.Owner.Worlds.SubscribeRemoving(
            _harness.Owner.Context,
            _farm.Health,
            r => thrown = Record.Exception(() => r.World.Create()));

        EntityId cow = Create(world, 1);
        world.Destroy(cow);
        Assert.IsType<InvalidOperationException>(thrown);
        Assert.False(world.IsLocked);

        thrown = null;
        subscription.Dispose();
        world.Destroy(Create(world, 1));
        Assert.True(subscription.IsRevoked);
        Assert.Null(thrown);
    }

    [Fact]
    public void The_end_of_a_world_tells_nothing()
    {
        using Engine engine = _harness.StartSession();
        Create(Follow(), 1);

        _harness.Owner.Sessions.End();
        _harness.Tick(engine);

        Assert.Empty(_removed);
    }

    private EntityWorld Follow()
    {
        _harness.Owner.Worlds.SubscribeRemoving(_harness.Owner.Context, _farm.Health, r => _removed.Add((r.Entity, r.World.Read(r.Entity, _farm.Health).Value, r.Reason)));
        return _harness.Owner.World();
    }

    private EntityId Create(EntityWorld world, int health)
    {
        EntityId entity = world.Create();
        world.Add(entity, _harness.Owner.Worlds.WorldTransform, WorldTransform.Identity);
        world.Add(entity, _farm.Health, new Health { Value = health });
        return entity;
    }
}
