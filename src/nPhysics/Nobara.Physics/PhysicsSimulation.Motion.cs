// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.Physics;

/// <summary>
/// The state of the movement of an entity that a prediction keeps for each
/// tick and starts again from: where the entity is, and, for a character,
/// what its controller carries from one step to the next.
/// </summary>
internal struct CharacterMotion
{
    /// <summary>Whether the entity is a character; otherwise its module moves it, and only its position counts.</summary>
    public bool IsCharacter;

    /// <summary>Whether the character stands on something.</summary>
    public bool IsGrounded;

    /// <summary>The steps the character spent in the air.</summary>
    public int AirSteps;

    /// <summary>The entity of the support grid of the character, or <see cref="EntityId.Null"/>.</summary>
    public EntityId Support;

    /// <summary>The position of the entity in the world: the feet of a character.</summary>
    public WorldPosition Position;

    /// <summary>The position of the feet in the frame of the support grid, when there is one.</summary>
    public Vector3 Local;

    /// <summary>The velocity of the character in its frame: along the axes of its support grid, or of the world.</summary>
    public Vector3 Velocity;

    /// <summary>The bits the movement rules keep in <see cref="MovementIntent.Memory"/>.</summary>
    public uint Memory;

    /// <summary>The body of the character.</summary>
    public CharacterBody Body;
}

/// <summary>
/// The movement of one entity taken out of the step and put back, for the
/// prediction of the player on a client: what an entity was at a tick, the
/// same state put back, and one step of one character alone.
/// </summary>
internal sealed partial class PhysicsSimulation
{
    /// <summary>Reads the state of the movement of an entity.</summary>
    /// <returns><see langword="false"/> when the entity is not alive or has no world transform.</returns>
    [HotPath]
    internal bool TryCaptureMotion(EntityWorld world, EntityId entity, out CharacterMotion motion)
    {
        motion = default;
        if (world.IsDestroyed || !world.IsAlive(entity) || !world.Has(entity, _transform))
        {
            return false;
        }

        motion.Position = world.Read(entity, _transform).Position;
        if (TryGetCharacterSlot(world, entity, out int slot))
        {
            ref CharacterRecord record = ref _characters[slot];
            CharacterState state = world.Read(entity, _characterStateComponent);
            motion.IsCharacter = true;
            motion.IsGrounded = state.IsGrounded;
            motion.AirSteps = state.AirSteps;
            motion.Velocity = record.Velocity;
            motion.Memory = world.Has(entity, _intentComponent) ? world.Read(entity, _intentComponent).Memory : 0;
            motion.Body = world.Has(entity, _characterComponent) ? world.Read(entity, _characterComponent) : CharacterBody.Default;
            if (record.Support is { IsDestroyed: false } support && world.GetParent(entity) == support.Entity)
            {
                motion.Support = support.Entity;
                motion.Local = world.Read(entity, _localTransform).Position;
            }
        }

        return true;
    }

    /// <summary>
    /// Puts an entity back in a state of its movement: it becomes a character
    /// or stops being one, stands on the support grid of the state at the
    /// place of the state, and its controller goes on from there. A support
    /// grid that is gone, or cannot carry it, leaves it at the position of the
    /// state in the world.
    /// </summary>
    /// <param name="dimension">The dimension of the entity.</param>
    /// <param name="world">Its entity world.</param>
    /// <param name="entity">The entity.</param>
    /// <param name="motion">The state.</param>
    /// <param name="lead">How far ahead of the shown replicated grids the state is, in seconds; 0 for none.</param>
    /// <returns><see langword="false"/> when the entity is not alive or has no world transform.</returns>
    [HotPath]
    internal bool RestoreMotion(DimensionId dimension, EntityWorld world, EntityId entity, in CharacterMotion motion, float lead = 0)
    {
        if (world.IsDestroyed || !world.IsAlive(entity) || !world.Has(entity, _transform))
        {
            return false;
        }

        bool isCharacter = TryGetCharacterSlot(world, entity, out int slot);
        if (!motion.IsCharacter)
        {
            if (isCharacter)
            {
                RemoveCharacterCore(slot);
            }

            world.Set(entity, _transform, world.Read(entity, _transform) with { Position = motion.Position });
            return true;
        }

        CharacterBody body = Sanitize(motion.Body);
        if (!isCharacter)
        {
            if (!world.GetParent(entity).IsNull)
            {
                world.ClearParent(entity);
            }

            if (world.Has(entity, _bodyComponent))
            {
                return false;   // a body stays a body: its module chose it
            }

            world.Set(entity, _transform, world.Read(entity, _transform) with { Position = motion.Position });
            AddCharacter(dimension, entity, body);
            TryGetCharacterSlot(world, entity, out slot);
        }
        else
        {
            world.Set(entity, _characterComponent, body);
        }

        ref CharacterRecord record = ref _characters[slot];
        Grid? next = ResolveSupport(dimension, world, motion.Support);
        if (next is not null)
        {
            WorldTransform grid = next.Transform;
            if (record.Support != next || world.GetParent(entity) != next.Entity)
            {
                ChangeSupport(ref record, grid.TransformPoint(motion.Local), next);
            }

            LocalTransform local = world.Read(entity, _localTransform) with { Position = motion.Local };
            world.Set(entity, _localTransform, local);
            world.Set(entity, _transform, grid.Combine(local.Position, local.Rotation, local.Scale));
        }
        else
        {
            if (record.Support is not null || !world.GetParent(entity).IsNull)
            {
                ChangeSupport(ref record, motion.Position, null);
            }

            world.Set(entity, _transform, world.Read(entity, _transform) with { Position = motion.Position });
        }

        record.Velocity = motion.Velocity;
        CharacterState state = world.Read(entity, _characterStateComponent);
        state.IsGrounded = motion.IsGrounded;
        state.AirSteps = motion.AirSteps;
        state.IsFrozen = false;
        state.Support = next?.Entity ?? EntityId.Null;
        state.Velocity = motion.Velocity;
        if (next is null)
        {
            ImmerseCharacter(ref record, body, ref state);
        }
        else
        {
            // The rules read it at the tick replayed next, along the axes the grid had on the server; the medium, where the grid had it.
            BeginLead(lead);
            try
            {
                state.Velocity = Vector3.Transform(motion.Velocity, LaidAxes(Quaternion.Normalize(PoseOf(next).Rotation)));
                ImmerseCharacter(ref record, body, ref state);
            }
            finally
            {
                EndLead();
            }
        }

        if (world.Has(entity, _intentComponent))
        {
            world.Write(entity, _intentComponent).Memory = motion.Memory;
        }

        world.Set(entity, _characterStateComponent, state);
        Quaternion frame = next is null ? Quaternion.Identity : Quaternion.Normalize(next.Transform.Rotation);
        world.Set(entity, _velocityComponent, new BodyVelocity { Linear = Vector3.Transform(motion.Velocity, frame) });
        return true;
    }

    /// <summary>
    /// Moves one character for one step, alone, as a replay: no step or
    /// landing is reported, and no body is pushed. With a lead, the replicated
    /// grids that move push it, then it moves, where the lead carries them.
    /// </summary>
    /// <param name="world">The entity world of the character.</param>
    /// <param name="entity">The character.</param>
    /// <param name="delta">The length of the step, in seconds.</param>
    /// <param name="lead">How far ahead of the shown replicated grids the step is, in seconds; 0 for none.</param>
    /// <returns><see langword="false"/> when the entity is not a character.</returns>
    [HotPath]
    internal bool StepCharacter(EntityWorld world, EntityId entity, float delta, float lead = 0)
    {
        if (!TryGetCharacterSlot(world, entity, out int slot))
        {
            return false;
        }

        if (!world.Has(entity, _characterComponent))
        {
            RemoveCharacterCore(slot);   // its module removed the component itself
            return false;
        }

        BeginLead(lead);
        try
        {
            if (_gridLead > 0)
            {
                PushLeadCharacter(ref _characters[slot], delta);
            }

            MoveCharacter(ref _characters[slot], delta, replay: true);
        }
        finally
        {
            EndLead();
        }

        return true;
    }

    /// <summary>Gets the entity world of a dimension.</summary>
    [HotPath]
    internal bool TryGetEntityWorld(DimensionId dimension, [NotNullWhen(true)] out EntityWorld? world) => _entities!.TryGet(dimension, out world);

    /// <summary>Gets the component of the smoothed correction of a prediction.</summary>
    internal ComponentType<PredictionCorrection> CorrectionComponent => _correctionComponent;

    /// <summary>Gets or sets the prediction of the movement of the local player, over the replication of entities.</summary>
    internal Func<PredictionStatistics>? PredictionReport { get; set; }

    public PredictionStatistics Prediction => PredictionReport?.Invoke() ?? default;

    /// <summary>Gets the data the movement of one entity reads and writes: its capture, its restoration, and a step of one character alone.</summary>
    /// <param name="reads">The data read only.</param>
    /// <param name="writes">The data written.</param>
    internal void DescribeMotionAccess(out JobData[] reads, out JobData[] writes)
    {
        reads = _replicatedMarker is { } marker
            ? [_voxels!.ChunkAccess, Data(_voxels.GridComponent), Data(marker)]
            : [_voxels!.ChunkAccess, Data(_voxels.GridComponent)];
        writes =
        [
            _entities!.Structure,
            Data(_transform),
            Data(_localTransform),
            Data(_characterComponent),
            Data(_characterStateComponent),
            Data(_intentComponent),
            Data(_velocityComponent),
            Data(_bodyComponent),
            Data(_correctionComponent),
        ];
    }

    /// <summary>Finds the slot of the character an entity is.</summary>
    [HotPath]
    private bool TryGetCharacterSlot(EntityWorld world, EntityId entity, out int slot)
    {
        slot = -1;
        if (!world.IsAlive(entity) || !world.Has(entity, _characterStateComponent))
        {
            return false;
        }

        int found = world.Read(entity, _characterStateComponent).Slot;
        if ((uint)found >= (uint)_characterHigh || !_characters[found].Alive || _characters[found].World != world || _characters[found].Entity != entity)
        {
            return false;
        }

        slot = found;
        return true;
    }

    /// <summary>Gets the grid of an entity, when it can carry a character.</summary>
    [HotPath]
    private Grid? ResolveSupport(DimensionId dimension, EntityWorld world, EntityId entity)
    {
        if (entity.IsNull || !world.IsAlive(entity) || !world.Has(entity, _voxels!.GridComponent))
        {
            return null;
        }

        return _voxels.TryGet(dimension, world.Read(entity, _voxels.GridComponent).Handle, out Grid? grid) && grid is not null && CanSupport(grid) ? grid : null;
    }
}
