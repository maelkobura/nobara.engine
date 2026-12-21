// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network.Entities;

namespace Nobara.Physics.Tests.Samples;

// The sample of the section "Write your own movement formulas" of the guide
// "Make a player controller predictable": the farmer slides, falls with the
// drag of the air, and rests between two leaps, with formulas of the game.

/// <summary>
/// Movement rules that give the whole velocity of the farmer at each tick.
/// They start from the velocity the collisions left, and remember two things
/// in the intent: whether the farmer stood on the ground before the last
/// step, and the ticks before its next leap.
/// </summary>
internal sealed class LeapRules(IPhysicsSystem physics, ComponentType<MovementIntent> intent, ComponentType<CharacterState> state) : IInputRules<Walk>
{
    public const float Acceleration = 40f;

    public const float LeapSpeed = 8f;

    public const float Gravity = 20f;

    /// <summary>The share of the speed kept each tick, on the ground, in the air, and along the vertical.</summary>
    public const float GroundKeep = 0.7f;

    public const float AirKeep = 0.92f;

    public const float FallKeep = 0.98f;

    /// <summary>The ticks between two leaps.</summary>
    public const uint Rest = 20;

    private const uint StoodOnGround = 1;

    public void Apply(EntityWorld world, EntityId entity, in Walk input, in Walk previous, in TickTime time)
    {
        if (!physics.IsCharacter(world.Dimension, entity))
        {
            return;
        }

        CharacterState now = world.Read(entity, state);
        uint memory = world.Read(entity, intent).Memory;
        bool stood = (memory & StoodOnGround) != 0;   // before the last step
        uint rest = memory >> 1;
        float delta = (float)time.Delta.TotalSeconds;

        // The drag of the last step, then the gravity, from the velocity the collisions left.
        Vector3 velocity = now.Velocity;
        float keep = stood ? GroundKeep : AirKeep;
        velocity = new Vector3(velocity.X * keep, (velocity.Y - (Gravity * delta)) * FallKeep, velocity.Z * keep);
        velocity += new Vector3(input.X, 0, input.Z) * (Acceleration * delta);
        rest = rest > 0 ? rest - 1 : 0;
        if (input.Jump && now.IsGrounded && rest == 0)
        {
            velocity.Y = LeapSpeed;
            rest = Rest;
        }

        world.Set(entity, intent, new MovementIntent
        {
            Mode = MovementMode.FullVelocity,
            Velocity = velocity,
            Memory = (rest << 1) | (now.IsGrounded ? StoodOnGround : 0),
        });
    }

    /// <summary>On the server only, after the rules of the tick and before the step: pushes a farmer, such as a ram that charges it.</summary>
    public void Knock(EntityWorld world, EntityId farmer, Vector3 push) => world.Write(farmer, intent).Velocity += push;
}
