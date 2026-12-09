// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Network.Entities;
using Nobara.Physics.Tests.Support;
using Nobara.Voxel;

namespace Nobara.Physics.Tests;

/// <summary>
/// On a client, the bodies of the entities a server replicates: kinematic,
/// following the transform the replication writes, never simulated. The
/// tests mark the entities and write their transforms as the replication
/// does.
/// </summary>
public sealed class ReplicatedBodyTests : IDisposable
{
    private readonly PhysicsHarness _harness = new() { Client = true };

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void MakesTheBodyOfAReplicatedEntityKinematic()
    {
        using Engine engine = _harness.Start();
        PhysicsProbe probe = _harness.Probe;
        BodyHandle body = probe.CreateBody(WorldPosition.FromBlocks(0, 10, 0));
        EntityId entity = probe.Physics.GetState(body).Entity;
        MarkReplicated(entity);

        _harness.Tick(engine);

        Assert.Equal(BodyKind.Kinematic, probe.World.Read(entity, ComponentOf<PhysicsBody>()).Kind);
        Assert.Equal(BodyKind.Kinematic, Assert.Single(Assert.Single(_harness.Backend.Worlds).Bodies).Kind);
        Assert.Equal(1, probe.Physics.Statistics.KinematicBodies);
        Assert.Equal(0, probe.Physics.Statistics.DynamicBodies);

        _harness.Tick(engine, 10);

        Assert.Equal(WorldPosition.FromBlocks(0, 10, 0), probe.TransformOf(body).Position);   // gravity does not move it
    }

    [Fact]
    public void FollowsTheTransformOfAReplicatedEntity()
    {
        using Engine engine = _harness.Start();
        PhysicsProbe probe = _harness.Probe;
        BodyHandle body = probe.CreateBody(WorldPosition.FromBlocks(0, 10, 0));
        EntityId entity = probe.Physics.GetState(body).Entity;
        MarkReplicated(entity);
        _harness.Tick(engine);
        Quaternion turned = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.3f);

        probe.World.Set(entity, probe.Entities.WorldTransform, new WorldTransform(WorldPosition.FromBlocks(3, 10, 0), turned, Vector3.One));
        _harness.Tick(engine);

        BodyState state = probe.Physics.GetState(body);
        AssertNear(new Vector3(3, 10, 0), state.Transform.Position.RelativeTo(default));
        Assert.True(MathF.Abs(Quaternion.Dot(turned, state.Transform.Rotation)) > 0.99999f);
        AssertNear(new Vector3(90, 0, 0), state.LinearVelocity);   // three blocks in a thirtieth of a second
        AssertNear(new Vector3(0, 9, 0), state.AngularVelocity);
        AssertNear(new Vector3(90, 0, 0), probe.World.Read(entity, ComponentOf<BodyVelocity>()).Linear);

        _harness.Tick(engine, 2);   // no new transform: it stops where it is

        state = probe.Physics.GetState(body);
        AssertNear(new Vector3(3, 10, 0), state.Transform.Position.RelativeTo(default));
        Assert.Equal(Vector3.Zero, state.LinearVelocity);
        Assert.Equal(Vector3.Zero, state.AngularVelocity);
    }

    [Fact]
    public void OverridesWhatCodeAsksOfAReplicatedBody()
    {
        using Engine engine = _harness.Start();
        PhysicsProbe probe = _harness.Probe;
        BodyHandle body = probe.CreateBody(WorldPosition.FromBlocks(0, 10, 0));
        EntityId entity = probe.Physics.GetState(body).Entity;
        MarkReplicated(entity);
        _harness.Tick(engine);

        probe.Physics.SetKind(body, BodyKind.Dynamic);
        probe.Physics.SetVelocity(body, new Vector3(5, 0, 0), Vector3.Zero);
        probe.World.Set(entity, probe.Entities.WorldTransform, WorldTransform.At(WorldPosition.FromBlocks(0, 11, 0)));
        _harness.Tick(engine);

        BodyState state = probe.Physics.GetState(body);
        Assert.Equal(BodyKind.Kinematic, state.Kind);
        AssertNear(new Vector3(0, 11, 0), state.Transform.Position.RelativeTo(default));
        AssertNear(new Vector3(0, 30, 0), state.LinearVelocity);
    }

    [Fact]
    public void LeavesStaticBodiesAndEntitiesTheServerDoesNotReplicate()
    {
        using Engine engine = _harness.Start();
        PhysicsProbe probe = _harness.Probe;
        BodyHandle local = probe.CreateBody(WorldPosition.FromBlocks(0, 10, 0));
        BodyHandle wall = probe.CreateBody(WorldPosition.FromBlocks(4, 10, 0), BodyKind.Static);
        MarkReplicated(probe.Physics.GetState(wall).Entity);

        _harness.Tick(engine, 3);

        Assert.Equal(BodyKind.Dynamic, probe.Physics.GetState(local).Kind);
        Assert.True(probe.TransformOf(local).Position.RelativeTo(default).Y < 10);   // it falls
        Assert.Equal(BodyKind.Static, probe.Physics.GetState(wall).Kind);
    }

    [Fact]
    public void LeavesReplicatedBodiesSimulatedOnAServer()
    {
        using var harness = new PhysicsHarness { Replication = true };
        using Engine engine = harness.Start();
        PhysicsProbe probe = harness.Probe;
        BodyHandle body = probe.CreateBody(WorldPosition.FromBlocks(0, 10, 0));
        Assert.True(probe.Entities.TryGetComponent(out ComponentType<ReplicatedEntity> replicated));
        probe.World.Add(probe.Physics.GetState(body).Entity, replicated, new ReplicatedEntity { Id = new NetworkEntityId(1, 1) });

        harness.Tick(engine, 3);

        Assert.Equal(BodyKind.Dynamic, probe.Physics.GetState(body).Kind);
        Assert.True(probe.TransformOf(body).Position.RelativeTo(default).Y < 10);   // it falls
    }

    [Fact]
    public void KeepsFollowingABodyCodeMakesStatic()
    {
        using Engine engine = _harness.Start();
        PhysicsProbe probe = _harness.Probe;
        BodyHandle body = probe.CreateBody(WorldPosition.FromBlocks(0, 10, 0));
        EntityId entity = probe.Physics.GetState(body).Entity;
        MarkReplicated(entity);
        _harness.Tick(engine);

        probe.Physics.SetKind(body, BodyKind.Static);
        _harness.Tick(engine);
        probe.World.Set(entity, probe.Entities.WorldTransform, WorldTransform.At(WorldPosition.FromBlocks(2, 10, 0)));
        _harness.Tick(engine);

        Assert.Equal(BodyKind.Kinematic, probe.Physics.GetState(body).Kind);
        AssertNear(new Vector3(2, 10, 0), probe.TransformOf(body).Position.RelativeTo(default));
    }

    [Fact]
    public void StopsABodyAtThePoseOfItsEntityWhateverCodeAsks()
    {
        using Engine engine = _harness.Start();
        PhysicsProbe probe = _harness.Probe;
        BodyHandle body = probe.CreateBody(WorldPosition.FromBlocks(0, 10, 0));
        EntityId entity = probe.Physics.GetState(body).Entity;
        MarkReplicated(entity);
        _harness.Tick(engine);

        probe.Physics.SetVelocity(body, new Vector3(5, 0, 0), Vector3.Zero);
        _harness.Tick(engine);
        probe.Physics.SetKinematicTarget(body, WorldPosition.FromBlocks(0, 12, 0), Quaternion.Identity);
        _harness.Tick(engine);

        BodyState state = probe.Physics.GetState(body);
        AssertNear(new Vector3(0, 10, 0), state.Transform.Position.RelativeTo(default));
        Assert.Equal(Vector3.Zero, state.LinearVelocity);
    }

    [Fact]
    public void MovesAFrozenReplicatedBodyWithItsEntity()
    {
        _harness.ActiveArea = null;
        using Engine engine = _harness.Start();
        PhysicsProbe probe = _harness.Probe;
        BodyHandle body = probe.CreateBody(WorldPosition.FromBlocks(0, 10, 0));
        EntityId entity = probe.Physics.GetState(body).Entity;
        MarkReplicated(entity);

        probe.World.Set(entity, probe.Entities.WorldTransform, WorldTransform.At(WorldPosition.FromBlocks(6, 10, 0)));
        _harness.Tick(engine);
        probe.Activate(WorldPosition.FromBlocks(16, 16, 16), new ChunkArea(4, 2));
        _harness.Tick(engine);

        Assert.Equal(BodyFlags.None, probe.World.Read(entity, ComponentOf<PhysicsBody>()).Flags & BodyFlags.Frozen);
        AssertNear(new Vector3(6, 10, 0), probe.TransformOf(body).Position.RelativeTo(default));
        AssertNear(new Vector3(6, 10, 0), Assert.Single(Assert.Single(_harness.Backend.Worlds).Bodies).Position);
    }

    private void MarkReplicated(EntityId entity)
    {
        Assert.True(_harness.Probe.Entities.TryGetComponent(out ComponentType<ReplicatedEntity> replicated));
        _harness.Probe.World.Add(entity, replicated, new ReplicatedEntity { Id = new NetworkEntityId(1, 1) });
    }

    private ComponentType<T> ComponentOf<T>()
        where T : unmanaged
    {
        Assert.True(_harness.Probe.Entities.TryGetComponent(out ComponentType<T> component));
        return component;
    }

    private static void AssertNear(Vector3 expected, Vector3 actual) =>
        Assert.True(Vector3.Distance(expected, actual) < 1e-3f, $"Expected {expected}, got {actual}.");
}
