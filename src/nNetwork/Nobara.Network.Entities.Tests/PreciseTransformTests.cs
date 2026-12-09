// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network.Entities.Tests.Support;

namespace Nobara.Network.Entities.Tests;

/// <summary>The precise form of the transform, for the entities that hold a component given to <see cref="INetworkEntities.MarkPreciseTransform"/>.</summary>
public sealed class PreciseTransformTests : IDisposable
{
    private readonly Dictionary<TestGame, ComponentType<Large>> _large = [];

    public PreciseTransformTests()
    {
        TestGame.Setup = game =>
        {
            ComponentType<Large> large = game.Worlds.RegisterComponent<Large>(game.Context, "example.game.large");
            game.Entities.MarkPreciseTransform(game.Context, large.Untyped);
            _large[game] = large;
        };
    }

    [Fact]
    public void An_entity_that_holds_the_marker_turns_with_the_precision_of_the_precise_form()
    {
        using var session = ReplicationSession.Start();
        var random = new Random(7);
        var precise = new List<(EntityId Entity, Quaternion Rotation)>();
        var standard = new List<(EntityId Entity, Quaternion Rotation)>();
        for (int i = 0; i < 24; i++)
        {
            Quaternion rotation = Quaternion.Normalize(new Quaternion((float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f));
            precise.Add((Spawn(session, rotation, large: true), rotation));
            standard.Add((Spawn(session, rotation, large: false), rotation));
        }

        session.PumpUntil(() => precise.Concat(standard).All(e => session.TryGetOnClient(session.Client, e.Entity, out _)));
        session.Frames(10);

        double preciseError = precise.Max(e => AngleError(session, e.Entity, e.Rotation));
        double standardError = standard.Max(e => AngleError(session, e.Entity, e.Rotation));
        Assert.True(preciseError < 5e-5, $"precise error {preciseError} rad");
        Assert.True(standardError > 1e-4, $"standard error {standardError} rad");
        Assert.True(session.Client.World.Has(Local(session, precise[0].Entity), session.Client.Game.Worlds.WorldTransform.Untyped));
    }

    [Fact]
    public void An_entity_that_gains_the_marker_keeps_its_transform_on_the_client()
    {
        using var session = ReplicationSession.Start();
        Quaternion turned = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.25f);
        EntityId pig = Spawn(session, turned, large: false);
        session.PumpUntil(() => session.TryGetOnClient(session.Client, pig, out _));
        session.Frames(5);

        session.Server.World.Add(pig, _large[session.Server.Game], default);
        session.Frames(10);
        Move(session, pig, WorldPosition.FromBlocks(3, 0, 0));
        session.Frames(10);

        EntityId local = Local(session, pig);
        WorldTransform transform = session.Client.World.Read(local, session.Client.Game.Worlds.WorldTransform);
        Assert.True(transform.Position.RelativeTo(WorldPosition.FromBlocks(3, 0, 0)).Length() < 1e-3f, transform.Position.ToString());
        Assert.True(AngleError(session, pig, turned) < 5e-5);
    }

    [Fact]
    public void The_marker_is_given_once_and_while_initializing()
    {
        using var session = ReplicationSession.Start();
        TestGame game = session.Server.Game;

        Assert.Throws<InvalidOperationException>(() => game.Entities.MarkPreciseTransform(game.Context, _large[game].Untyped));
    }

    public void Dispose() => TestGame.Setup = null;

    private EntityId Spawn(ReplicationSession session, Quaternion rotation, bool large)
    {
        EntityWorld world = session.Server.World;
        EntityDefinition definition = session.Server.Game.Worlds.GetDefinition(ReplicationEngine.PigId);
        EntityId entity = world.Instantiate(definition);
        world.Set(entity, session.Server.Game.Worlds.WorldTransform, new WorldTransform(WorldPosition.FromBlocks(1, 2, 3), rotation, Vector3.One));
        if (large)
        {
            world.Add(entity, _large[session.Server.Game], default);
        }

        session.Server.Entities.Replicate(DimensionId.Default, entity, definition);
        return entity;
    }

    private static void Move(ReplicationSession session, EntityId entity, WorldPosition position)
    {
        ref WorldTransform transform = ref session.Server.World.Write(entity, session.Server.Game.Worlds.WorldTransform);
        transform = transform with { Position = position };
    }

    private static EntityId Local(ReplicationSession session, EntityId serverEntity)
    {
        Assert.True(session.TryGetOnClient(session.Client, serverEntity, out EntityId local));
        return local;
    }

    private static double AngleError(ReplicationSession session, EntityId serverEntity, Quaternion expected)
    {
        Quaternion received = session.Client.World.Read(Local(session, serverEntity), session.Client.Game.Worlds.WorldTransform).Rotation;

        // The angle of the rotation from one to the other, in double: the arc cosine of a dot product in single
        // precision cannot see an angle below about 7e-4 rad.
        double rw = received.W, rx = received.X, ry = received.Y, rz = received.Z;
        double ew = expected.W, ex = -expected.X, ey = -expected.Y, ez = -expected.Z;
        double w = (ew * rw) - (ex * rx) - (ey * ry) - (ez * rz);
        double x = (ew * rx) + (ex * rw) + (ey * rz) - (ez * ry);
        double y = (ew * ry) - (ex * rz) + (ey * rw) + (ez * rx);
        double z = (ew * rz) + (ex * ry) - (ey * rx) + (ez * rw);
        return 2 * Math.Atan2(Math.Sqrt((x * x) + (y * y) + (z * z)), Math.Abs(w));
    }

    /// <summary>A component of the client and of the server that marks the entities whose transform travels in the precise form.</summary>
    private readonly record struct Large(int Size);
}
