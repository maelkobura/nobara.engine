// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Voxel;

namespace Nobara.Physics;

/// <summary>
/// On a client, the bodies of the entities a server replicates: the server
/// gives their positions, which the replication writes in their world
/// transforms. nPhysics never simulates them. A dynamic body becomes
/// kinematic, and at each step it takes the transform of its entity as its
/// target: it pushes the dynamic bodies it moves into, and its velocities
/// follow from its targets. A body created static stays where it is. A
/// replicated grid other than a terrain gets a kinematic body of its voxels,
/// which follows its transform as any other: characters collide with it,
/// stand on it, and are pushed by it.
/// </summary>
internal sealed partial class PhysicsSimulation
{
    // How close a body must be to the pose of its entity to stay where it is: a thousandth of a block, and a turn of about a sixth of a degree,
    // above the rounding of a pose that goes from the world to a physics world and back.
    private const float ReachedDistance = 1e-3f;
    private const float ReachedAlignment = 1f - 1e-6f;

    // The longest move and turn of a replicated grid in one step that are a motion: past them, the replication made it jump, and it is seen at rest.
    private const float ShownJumpDistance = 2f;
    private const float ShownJumpAngle = 0.5f;

    private readonly Dictionary<Grid, PhysicsShape> _adoptedGrids = [];
    private readonly List<Grid> _adoptedGone = [];
    private ComponentType? _replicatedMarker;

    /// <summary>Gets the number of replicated grids that got a body; internal for the tests.</summary>
    internal int AdoptedGrids => _adoptedGrids.Count;

    /// <summary>Follows the entities that carry a component, on a client: the marker of the replicated entities. Called before <see cref="Initialize"/>, so that the step declares that it reads it.</summary>
    /// <param name="marker">The component.</param>
    public void FollowReplicatedEntities(ComponentType marker) => _replicatedMarker = marker;

    /// <summary>Stops following the replicated entities, when their module is disabled: their bodies stay kinematic where they are.</summary>
    public void StopFollowingReplicatedEntities() => _replicatedMarker = null;

    /// <summary>Tells whether a body is the body of a replicated entity, on a client.</summary>
    [HotPath]
    private bool IsReplicated(in BodyRecord body) => _replicatedMarker is { } marker && body.EntityWorld is { IsDestroyed: false } world && world.Has(body.Entity, marker);

    /// <summary>
    /// Gives a kinematic body of its voxels to each replicated grid that has
    /// none, and destroys the shapes of those that are gone. A grid whose body
    /// code removed keeps none.
    /// </summary>
    private void AdoptReplicatedGrids()
    {
        if (_replicatedMarker is not { } marker || _voxels is null)
        {
            return;
        }

        IReadOnlyList<Grid> grids = _voxels.Grids;
        for (int i = 0; i < grids.Count; i++)
        {
            Grid grid = grids[i];
            if (grid.IsTerrain || grid.IsDestroyed || _adoptedGrids.ContainsKey(grid))
            {
                continue;
            }

            if (!_entities!.TryGet(grid.Dimension, out EntityWorld? world) || !world.IsAlive(grid.Entity) || !world.Has(grid.Entity, marker) || world.Has(grid.Entity, _bodyComponent))
            {
                continue;
            }

            PhysicsShape shape = CreateVoxels(grid, Vector3.Zero);
            try
            {
                AddBody(grid.Dimension, grid.Entity, new BodyDescription { Kind = BodyKind.Kinematic, Shape = shape, Mass = 1 });
            }
            catch
            {
                DestroyShape(shape);
                throw;
            }

            _adoptedGrids.Add(grid, shape);
        }

        if (_adoptedGrids.Count == 0)
        {
            return;
        }

        foreach (KeyValuePair<Grid, PhysicsShape> pair in _adoptedGrids)
        {
            if (pair.Key.IsDestroyed)
            {
                _adoptedGone.Add(pair.Key);
            }
        }

        for (int i = 0; i < _adoptedGone.Count; i++)
        {
            // The body went with its grid, in the removal of the orphans before.
            if (_adoptedGrids.Remove(_adoptedGone[i], out PhysicsShape shape) && IsShapeAlive(shape) && _shapes[shape.Index].Users == 0)
            {
                DestroyShape(shape);
            }
        }

        _adoptedGone.Clear();
    }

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
            if (!body.Alive || (body.Kind == BodyKind.Static && !body.Followed) || !world!.Has(body.Entity, marker))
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
            if (body.Grid is not null && delta > 0)
            {
                Vector3 moved = center.RelativeTo(body.Position);
                Vector3 angular = AngularVelocity(body.Rotation, transform.Rotation, delta);
                bool jumped = moved.Length() > ShownJumpDistance || angular.Length() * delta > ShownJumpAngle;
                body.ShownLinear = jumped ? Vector3.Zero : moved / delta;
                body.ShownAngular = jumped ? Vector3.Zero : angular;
            }

            if (body.World is null)
            {
                // Frozen: it enters a region with the pose of its entity, which has that pose already.
                if (body.Grid is not null && (center.RelativeTo(body.Position).LengthSquared() > 0 || body.Rotation != transform.Rotation))
                {
                    // The replication wrote the transform of the grid itself: the writer keeps the grid where the spatial index finds it.
                    _gridWriter!.Set(body.Grid, transform);
                }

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
