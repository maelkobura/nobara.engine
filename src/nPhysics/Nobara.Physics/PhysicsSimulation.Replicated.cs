// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;

namespace Nobara.Physics;

/// <summary>
/// On a client, the bodies of the entities a server replicates: the server
/// gives their positions, which the replication writes in their world
/// transforms. nPhysics never simulates them. A dynamic body becomes
/// kinematic, and at each step it takes the transform of its entity as its
/// target: it pushes the dynamic bodies it moves into, and its velocities
/// follow from its targets. A body created static stays where it is. A grid is
/// left alone.
/// </summary>
internal sealed partial class PhysicsSimulation
{
    // How close a body must be to the pose of its entity to stay where it is: a thousandth of a block, and a turn of about a sixth of a degree,
    // above the rounding of a pose that goes from the world to a physics world and back.
    private const float ReachedDistance = 1e-3f;
    private const float ReachedAlignment = 1f - 1e-6f;

    private ComponentType? _replicatedMarker;

    /// <summary>Follows the entities that carry a component, on a client: the marker of the replicated entities. Called before <see cref="Initialize"/>, so that the step declares that it reads it.</summary>
    /// <param name="marker">The component.</param>
    public void FollowReplicatedEntities(ComponentType marker) => _replicatedMarker = marker;

    /// <summary>Stops following the replicated entities, when their module is disabled: their bodies stay kinematic where they are.</summary>
    public void StopFollowingReplicatedEntities() => _replicatedMarker = null;

    /// <summary>Makes the bodies of the replicated entities kinematic, and gives each the transform of its entity as its target.</summary>
    [HotPath]
    private void FollowReplicated(float delta, ulong tick)
    {
        if (_replicatedMarker is not { } marker)
        {
            return;
        }

        for (int i = 0; i < _bodyHigh; i++)
        {
            ref BodyRecord body = ref _bodies[i];
            EntityWorld? world = body.EntityWorld;
            if (!body.Alive || body.Grid is not null || (body.Kind == BodyKind.Static && !body.Followed) || !world!.Has(body.Entity, marker))
            {
                continue;
            }

            body.Followed = true;
            if (body.Kind != BodyKind.Kinematic)
            {
                ChangeKind(ref body, BodyKind.Kinematic);   // made so, or changed by a command of this step
            }

            WorldTransform transform = world.Read(body.Entity, _transform);
            WorldPosition center = transform.Position.Offset(Vector3.Transform(body.Center, transform.Rotation));
            if (body.World is null)
            {
                // Frozen: it enters a region with the pose of its entity. Its entity has that pose already, so nothing is written.
                body.Position = center;
                body.Rotation = transform.Rotation;
                body.Linear = body.Angular = Vector3.Zero;
            }
            else if (center.RelativeTo(body.Position).LengthSquared() > ReachedDistance * ReachedDistance || MathF.Abs(Quaternion.Dot(transform.Rotation, body.Rotation)) < ReachedAlignment)
            {
                FollowTarget(ref body, transform.Position, transform.Rotation, delta, tick);
            }
            else if (body.Linear != Vector3.Zero || body.Angular != Vector3.Zero || body.TargetPending)
            {
                // At the pose of its entity: it stops now, whatever velocities or target code gave it. A body at rest gets no call, and may sleep.
                body.World.Backend.SetVelocity(body.BackendId, Vector3.Zero, Vector3.Zero);
                body.Linear = body.Angular = Vector3.Zero;
                body.TargetPending = false;
            }
        }
    }
}
