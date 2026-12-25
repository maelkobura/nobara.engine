// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.Physics;

/// <summary>
/// The component <c>nobara.physics.character</c>: makes an entity a
/// character that the character controller of nPhysics moves, as an upright
/// box, after its <see cref="MovementIntent"/>. The module of the character
/// writes it; nPhysics reads it at each step.
/// </summary>
/// <remarks>
/// The position of the entity is the middle of the bottom of the box, at its
/// feet. The controller reads no input and knows no walking speed: the speed
/// and the jumps come from <see cref="MovementIntent"/>.
/// </remarks>
public struct CharacterBody
{
    /// <summary>The size of the box along X, Y (its height), and Z, in blocks, each above 0.</summary>
    public Vector3 Size;

    /// <summary>The highest step the character walks up without jumping, in blocks, from 0.</summary>
    public float StepHeight;

    /// <summary>The share of the gravity of the world that pulls the character, from 0.</summary>
    public float GravityScale;

    /// <summary>How fast the character changes its horizontal velocity toward the wanted one in the air, in blocks per square second, from 0.</summary>
    public float AirAcceleration;

    /// <summary>The mass of the character, in kilograms, above 0: it sets how hard it pushes dynamic bodies.</summary>
    public float Mass;

    /// <summary>The collision layers of the character, against voxels (<see cref="CollisionFilter.VoxelLayer"/>), static bodies, and the dynamic bodies it pushes.</summary>
    public CollisionFilter Filter;

    /// <summary>
    /// How much medium the character displaces once it is wholly immersed, in
    /// cubic blocks, from 0: it floats where the mass it displaces is its own.
    /// It does not come from <see cref="Size"/>, whose box is far larger than
    /// what a character is made of. At 0, a medium neither lifts nor slows it.
    /// </summary>
    public float Volume;

    /// <summary>The share of the drag of the medium (<see cref="MediumSample.Drag"/>) that slows the character, from 0.</summary>
    public float DragScale;

    /// <summary>
    /// How firmly the character holds the ground against a medium, per second,
    /// from 0: on the ground, its velocity goes from the wanted one toward the
    /// current by the share of the drag in the drag plus this.
    /// </summary>
    public float Grip;

    /// <summary>The height of its head above its feet, in blocks, from 0: the point that <see cref="CharacterState.IsHeadImmersed"/> looks at.</summary>
    public float HeadHeight;

    /// <summary>
    /// Gets the default character: 0.6 by 1.8 by 0.6 blocks, steps of 0.6 block, the whole gravity, an air acceleration of 2 blocks per square second, 80 kilograms, the default layers;
    /// a volume of 0.1 cubic block, which floats in water with its head out, the whole drag, a grip of 5 per second, and its head at 1.62 blocks.
    /// </summary>
    public static CharacterBody Default
    {
        [HotPath]
        get => new()
        {
            Size = new Vector3(0.6f, 1.8f, 0.6f),
            StepHeight = 0.6f,
            GravityScale = 1f,
            AirAcceleration = 2f,
            Mass = 80f,
            Filter = CollisionFilter.Default,
            Volume = 0.1f,
            DragScale = 1f,
            Grip = 5f,
            HeadHeight = 1.62f,
        };
    }
}

/// <summary>How a character follows its <see cref="MovementIntent"/>.</summary>
public enum MovementMode : byte
{
    /// <summary>nPhysics makes the velocity of the step: the wanted horizontal velocity, the jumps, the steering in the air, the gravity, and what a medium does.</summary>
    Walk,

    /// <summary>
    /// The module gives the whole velocity of the step, its vertical part
    /// included, and nPhysics only resolves the collisions: no gravity, no
    /// steering in the air, no jump of its own, and no force of a medium.
    /// </summary>
    FullVelocity,
}

/// <summary>
/// The component <c>nobara.physics.movement_intent</c>: how a character wants
/// to move at the next step. Any module writes it, at the stage
/// <c>Intents</c>: the movement rules of a game for its players, the
/// artificial intelligence of a mob.
/// </summary>
public struct MovementIntent
{
    /// <summary>
    /// The wanted horizontal velocity, in blocks per second, along the axes of
    /// the world, relative to the ground the character stands on; its vertical
    /// part is ignored. On the ground, the character takes it at once; in the
    /// air, it turns toward it at <see cref="CharacterBody.AirAcceleration"/>,
    /// and keeps its velocity when this is zero. With
    /// <see cref="MovementMode.FullVelocity"/>, the velocity of the step on its
    /// three parts, in the axes of <see cref="CharacterState.Velocity"/>; a
    /// velocity that is not finite counts as zero.
    /// </summary>
    public Vector3 Velocity;

    /// <summary>The upward speed of a jump, in blocks per second: while it is above 0, the character jumps each time it stands on the ground. Ignored with <see cref="MovementMode.FullVelocity"/>.</summary>
    public float JumpSpeed;

    /// <summary>
    /// How the character follows the intent; a module may change it at any
    /// tick, and the velocity of the character goes on. With
    /// <see cref="MovementMode.FullVelocity"/>, <see cref="JumpSpeed"/>,
    /// <see cref="CharacterBody.GravityScale"/>,
    /// <see cref="CharacterBody.AirAcceleration"/>, and the gravity of the
    /// world are ignored. The character stands on the ground only when its
    /// velocity goes down into it: the module keeps a small downward velocity
    /// while it walks.
    /// </summary>
    public MovementMode Mode;

    /// <summary>
    /// What the movement rules remember from one tick to the next, whatever
    /// the mode: nPhysics gives no meaning to these bits and never changes
    /// them in a step. The prediction of the player keeps them for each tick,
    /// receives them from the server, puts them back before a replay, and
    /// takes any difference as a divergence: keep whole numbers and flags
    /// there, not the bits of a computed number. It does so while the entity
    /// is a character, not while it spectates. Rules that write a whole new
    /// intent carry them over.
    /// </summary>
    public uint Memory;
}

/// <summary>The fixed rules of the character controller of nPhysics.</summary>
public static class CharacterController
{
    /// <summary>The slowest downward speed, in blocks per second, at which a character that touches the ground is reported as landing.</summary>
    public const float LandingSpeed = 1f;

    /// <summary>The number of steps a character spends in the air before it leaves its support grid; it stays longer on a tilted grid, until it is out of the boxes that hold the cells along the axes of the world.</summary>
    public const int SupportGraceSteps = 3;

    /// <summary>The steepest a grid can be turned, in degrees from the vertical of the world, to be a support grid.</summary>
    public const float MaxSupportTilt = 45f;
}

/// <summary>What a character stands on, or touched when it landed.</summary>
public enum CharacterGroundKind : byte
{
    /// <summary>Nothing: the character is in the air.</summary>
    None,

    /// <summary>A block of a grid.</summary>
    Block,

    /// <summary>A static body.</summary>
    Body,
}

/// <summary>What a character stands on, or touched when it landed.</summary>
/// <param name="Kind">A block, a static body, or nothing.</param>
/// <param name="Grid">The grid of the block, by its handle.</param>
/// <param name="Block">The block, in the coordinates of its grid.</param>
/// <param name="State">The state of the block, as nBlocks numbers it; 0 for a body or nothing.</param>
/// <param name="Body">The static body.</param>
[HotPath]
public readonly record struct CharacterGround(CharacterGroundKind Kind, GridHandle Grid, BlockCoordinate Block, uint State, BodyHandle Body);

/// <summary>The component <c>nobara.physics.character_state</c>: the state of a character after the last step, written by nPhysics only.</summary>
/// <remarks>Its velocity in the world, the motion of its support grid included, is in <see cref="BodyVelocity"/>.</remarks>
public struct CharacterState
{
    /// <summary>Whether the character stands on the ground.</summary>
    public bool IsGrounded;

    /// <summary>Whether the character is frozen: it reaches a chunk of the terrain that is not loaded or not active, and does not move.</summary>
    public bool IsFrozen;

    /// <summary>The entity of its support grid, its parent in the hierarchy of nEntity; <see cref="EntityId.Null"/> when it is on no grid.</summary>
    public EntityId Support;

    /// <summary>What it stands on.</summary>
    public CharacterGround Ground;

    /// <summary>The number of steps since it last stood on the ground; 0 on the ground.</summary>
    public int AirSteps;

    /// <summary>
    /// The velocity after the collisions of the step, in blocks per second,
    /// relative to the support grid of the character. The collisions stop the
    /// axes of the frame of the character, those of its grid when it has one:
    /// the part a wall or the ground stopped is gone. Off a grid, it is along the axes of the world;
    /// on one, along the axes of the world laid on the grid, whose vertical is
    /// the vertical of the grid. A module that gives the whole velocity
    /// (<see cref="MovementMode.FullVelocity"/>) starts the next one from it.
    /// </summary>
    public Vector3 Velocity;

    /// <summary>
    /// The share of the height of the character that is in a medium after the
    /// step, from 0 to 1, whatever its movement mode. The movement rules of a
    /// game read it, with <see cref="IsHeadImmersed"/> and
    /// <see cref="MediumDensity"/>, to swim, to climb out, or to drown.
    /// </summary>
    public float Immersion;

    /// <summary>The density of that medium, in kilograms per cubic block; 0 when the character is in none.</summary>
    public float MediumDensity;

    /// <summary>Whether the head of the character, at <see cref="CharacterBody.HeadHeight"/>, is in a medium.</summary>
    public bool IsHeadImmersed;

    internal int Slot;
}

/// <summary>A character that walked on the ground during a step.</summary>
/// <param name="Dimension">The dimension of the character.</param>
/// <param name="Entity">Its entity.</param>
/// <param name="Position">Where its feet are after the step.</param>
/// <param name="Distance">The distance it walked on the ground during the step, relative to the ground, in blocks, above 0.</param>
/// <param name="Ground">What it walks on.</param>
[HotPath]
public readonly record struct CharacterStep(DimensionId Dimension, EntityId Entity, WorldPosition Position, float Distance, CharacterGround Ground);

/// <summary>A character that landed on the ground during a step.</summary>
/// <param name="Dimension">The dimension of the character.</param>
/// <param name="Entity">Its entity.</param>
/// <param name="Position">Where its feet are after the step.</param>
/// <param name="Speed">Its downward speed relative to the ground when it touched it, in blocks per second, at least <see cref="CharacterController.LandingSpeed"/>.</param>
/// <param name="AirSteps">The number of steps it spent in the air.</param>
/// <param name="Ground">What it landed on.</param>
[HotPath]
public readonly record struct CharacterLanding(DimensionId Dimension, EntityId Entity, WorldPosition Position, float Speed, int AirSteps, CharacterGround Ground);
