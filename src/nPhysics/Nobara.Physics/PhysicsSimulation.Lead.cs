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
/// On a client, the replicated grids as the predicted character meets them.
/// A replicated grid is shown in the past, at its interpolated pose, while
/// the character of the local player is predicted ahead of the server: on a
/// grid that moves, the two would not agree on where its voxels are, nor on
/// how a direction of the world reads on it. For that character alone, each
/// replicated grid that moves stands where its velocities take it by the
/// tick predicted: the lead, in seconds. It pushes the character from where
/// it stood a step earlier, as on the server. Every other reader, and the
/// transforms shown, keep the interpolated pose.
/// </summary>
internal sealed partial class PhysicsSimulation
{
    /// <summary>The longest lead, in seconds: past it, after a stall, a grid is not carried further.</summary>
    internal const float MaxGridLead = 1f;

    private float _gridLead;
    private float _gridLeadMargin;
    private EntityWorld? _leadWorld;
    private EntityId _leadEntity;
    private float _leadSeconds;

    /// <summary>Gets the lead of the character that moves now, in seconds; internal for the tests.</summary>
    internal float GridLead => _gridLead;

    /// <summary>
    /// Names the character the next step predicts, and how far ahead of the
    /// shown replicated grids it is; none with a lead of 0. The step pushes
    /// and moves it against the grids carried by the lead.
    /// </summary>
    /// <param name="world">Its entity world, or <see langword="null"/> for none.</param>
    /// <param name="entity">The character.</param>
    /// <param name="seconds">The lead, in seconds, clamped from 0 to <see cref="MaxGridLead"/>.</param>
    [HotPath]
    internal void LeadCharacter(EntityWorld? world, EntityId entity, float seconds)
    {
        _leadWorld = world;
        _leadEntity = entity;
        _leadSeconds = ClampLead(seconds);
    }

    /// <summary>Tells whether a character is the one the step predicts ahead of the replicated grids.</summary>
    [HotPath]
    private bool IsLeadCharacter(in CharacterRecord record) =>
        _leadSeconds > 0 && record.World == _leadWorld && record.Entity == _leadEntity;

    [HotPath]
    private static float ClampLead(float seconds) => float.IsFinite(seconds) ? Math.Clamp(seconds, 0f, MaxGridLead) : 0f;

    /// <summary>Carries the replicated grids by a lead until <see cref="EndLead"/>; also bounds how far they go, for the queries of the spatial index.</summary>
    [HotPath]
    private void BeginLead(float seconds)
    {
        _gridLead = ClampLead(seconds);
        _gridLeadMargin = 0;
        if (_gridLead == 0)
        {
            return;
        }

        foreach (Grid grid in _adoptedGrids.Keys)
        {
            if (TryGetLeadBody(grid, out int slot))
            {
                ref BodyRecord body = ref _bodies[slot];
                float reach = (body.ShownLinear.Length() + (body.ShownAngular.Length() * _shapes[body.Shape.Index].Radius)) * _gridLead;
                _gridLeadMargin = MathF.Max(_gridLeadMargin, reach);
            }
        }
    }

    [HotPath]
    private void EndLead()
    {
        _gridLead = 0;
        _gridLeadMargin = 0;
    }

    /// <summary>Gets the pose of a grid as the character that moves now meets it: carried by the lead when it is a replicated grid that moves.</summary>
    [HotPath]
    private WorldTransform PoseOf(Grid grid) =>
        _gridLead > 0 && TryGetLeadBody(grid, out int slot) ? Carry(grid, _bodies[slot], _gridLead) : grid.Transform;

    /// <summary>Finds the body of a replicated grid that moves: the grids the lead carries.</summary>
    [HotPath]
    private bool TryGetLeadBody(Grid grid, out int slot)
    {
        if (TryGetGridBody(grid, out slot))
        {
            ref BodyRecord body = ref _bodies[slot];
            if ((body.ShownLinear != Vector3.Zero || body.ShownAngular != Vector3.Zero) && IsReplicated(body))
            {
                return true;
            }
        }

        slot = -1;
        return false;
    }

    /// <summary>Gets where the velocities of the body of a grid take the grid from its shown pose in some time: about the center of the body, as it turns.</summary>
    [HotPath]
    private static WorldTransform Carry(Grid grid, in BodyRecord body, float seconds)
    {
        WorldTransform shown = grid.Transform;
        Quaternion rotation = Quaternion.Normalize(shown.Rotation);
        float speed = body.ShownAngular.Length();
        Quaternion turned = speed > 0 ? Quaternion.Normalize(Quaternion.CreateFromAxisAngle(body.ShownAngular / speed, speed * seconds) * rotation) : rotation;
        Vector3 shift = Vector3.Transform(body.Center, rotation) + (body.ShownLinear * seconds) - Vector3.Transform(body.Center, turned);
        return shown with { Position = shown.Position.Offset(shift), Rotation = turned };
    }

    /// <summary>Gets the center of the body of a grid, carried by the lead when the lead carries the grid.</summary>
    [HotPath]
    private WorldPosition CenterOf(in BodyRecord body) =>
        _gridLead > 0 && (body.ShownLinear != Vector3.Zero || body.ShownAngular != Vector3.Zero) && IsReplicated(body)
            ? body.Position.Offset(body.ShownLinear * _gridLead)
            : body.Position;

    /// <summary>
    /// Lets the replicated grids that move push the predicted character, from
    /// where they stood a step before the lead to where the lead carries them,
    /// as the server pushes it with the grids it moves. A grid that would
    /// crush the character does not push it: the server decides crushes.
    /// </summary>
    [HotPath]
    private void PushLeadCharacter(ref CharacterRecord record, float delta)
    {
        EntityWorld world = record.World!;
        EntityId entity = record.Entity;
        CharacterBody body = Sanitize(world.Read(entity, _characterComponent));
        if ((body.Filter.Mask & CollisionFilter.VoxelLayer) == 0 || _adoptedGrids.Count == 0)
        {
            return;
        }

        Grid? support = record.Support;
        if (support is not null && (support.IsDestroyed || world.GetParent(entity) != support.Entity))
        {
            support = null;
        }

        FrameOf(world, entity, support, out Frame frame, out Vector3 feet);
        var half = new Vector3(body.Size.X / 2, 0, body.Size.Z / 2);
        var extent = new Vector3(half.X, body.Size.Y / 2, half.Z);
        Quaternion inverse = Quaternion.Conjugate(frame.Rotation);
        float before = MathF.Max(_gridLead - delta, 0f);
        bool moved = false;
        foreach (Grid voxels in _adoptedGrids.Keys)
        {
            if (voxels == support || voxels.IsDestroyed || voxels.Dimension != record.Dimension || !TryGetLeadBody(voxels, out int slot))
            {
                continue;
            }

            ref BodyRecord grid = ref _bodies[slot];
            if (!body.Filter.CollidesWith(grid.Filter))
            {
                continue;
            }

            Vector3 center = feet + new Vector3(0, extent.Y, 0);
            WorldPosition centerInWorld = frame.ToWorld(center);
            if (centerInWorld.RelativeTo(grid.Position).Length() > _shapes[grid.Shape.Index].Radius + extent.Length() + _gridLeadMargin)
            {
                continue;
            }

            _boxCount = 0;
            GatherCells(voxels, frame, center, extent, centerInWorld, whole: false);
            if (_boxCount == 0)
            {
                continue;
            }

            Vector3 push = Vector3.Transform(Moved(Carry(voxels, grid, before), PoseOf(voxels), centerInWorld), inverse);
            float length = push.Length();
            if (length < SmallestPush)
            {
                continue;
            }

            Vector3 direction = push / length;
            Vector3 minimum = feet - half;
            Vector3 maximum = feet + half + new Vector3(0, body.Size.Y, 0);
            float depth = Separation(minimum, maximum, direction);
            if (depth <= 0)
            {
                continue;
            }

            push = direction * (depth + Skin);
            _ignoredGrid = voxels;
            GatherBoxes(record.Dimension, frame, Vector3.Min(minimum, minimum + push) - new Vector3(Skin), Vector3.Max(maximum, maximum + push) + new Vector3(Skin), body.Filter);
            _ignoredGrid = null;
            Vector3 made = Collide(minimum, maximum, push, out _);
            if (Vector3.DistanceSquared(made, push) <= Skin * Skin)
            {
                feet += made;
                moved = true;
            }
        }

        if (moved)
        {
            WriteFeet(world, entity, support, frame, feet);
        }
    }

    /// <summary>Gets how far the point of a grid at a place of the world moves from one pose of the grid to another, in the world.</summary>
    [HotPath]
    private static Vector3 Moved(in WorldTransform from, in WorldTransform to, in WorldPosition point)
    {
        Difference(point, from.Position, out double x, out double y, out double z);
        Rotate(Quaternion.Conjugate(Quaternion.Normalize(from.Rotation)), x, y, z, out double lx, out double ly, out double lz);   // the point on the grid
        Rotate(Quaternion.Normalize(to.Rotation), lx, ly, lz, out double wx, out double wy, out double wz);
        Difference(to.Position, point, out double ox, out double oy, out double oz);
        return new Vector3((float)(ox + wx), (float)(oy + wy), (float)(oz + wz));
    }
}
