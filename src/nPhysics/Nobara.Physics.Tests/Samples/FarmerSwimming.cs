// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network.Entities;

namespace Nobara.Physics.Tests.Samples;

// The sample of the guide "React to the immersion of a character": the farmer
// of a fictional farming game wades, swims, and runs out of air. The tests of
// the prediction run it with a server and a client.

/// <summary>
/// The movement rules of a farmer that swims: it walks as long as the water
/// is shallow, and the controller of nPhysics slows it; past that, the rules
/// give the whole velocity of its strokes.
/// </summary>
internal sealed class SwimRules(IPhysicsSystem physics, ComponentType<MovementIntent> intent, ComponentType<CharacterState> state) : IInputRules<Walk>
{
    public const float WalkSpeed = 4.3f;

    public const float JumpSpeed = 7f;

    /// <summary>The immersion from which the farmer swims.</summary>
    public const float SwimDepth = 0.6f;

    public const float SwimSpeed = 2.5f;

    /// <summary>The speed at which the farmer rises while the jump button is held, and sinks when it is not.</summary>
    public const float RiseSpeed = 2f;

    public const float SinkSpeed = 0.5f;

    /// <summary>How fast the strokes change the velocity toward the wanted one, per second.</summary>
    public const float Stroke = 4f;

    public void Apply(EntityWorld world, EntityId entity, in Walk input, in Walk previous, in TickTime time)
    {
        if (!physics.IsCharacter(world.Dimension, entity))
        {
            return;
        }

        CharacterState now = world.Read(entity, state);   // after the last step, or after the last tick replayed
        var move = new Vector3(input.X, 0, input.Z);
        if (now.Immersion < SwimDepth)
        {
            bool pressed = input.Jump && !previous.Jump;
            world.Set(entity, intent, new MovementIntent { Velocity = move * WalkSpeed, JumpSpeed = pressed ? JumpSpeed : 0 });
            return;
        }

        // The medium does nothing to a whole velocity: the strokes hold the farmer against the water.
        Vector3 wanted = (move * SwimSpeed) + new Vector3(0, input.Jump ? RiseSpeed : -SinkSpeed, 0);
        Vector3 velocity = now.Velocity + ((wanted - now.Velocity) * (Stroke * (float)time.Delta.TotalSeconds));
        world.Set(entity, intent, new MovementIntent { Mode = MovementMode.FullVelocity, Velocity = velocity });
    }
}

/// <summary>The air a farmer has left, which the server alone counts.</summary>
internal static class FarmerBreath
{
    /// <summary>The air of a farmer that breathes, in seconds under water.</summary>
    public const float Full = 15f;

    /// <summary>Gets the air left after a tick; at 0, the game hurts the farmer.</summary>
    public static float After(in CharacterState state, float air, in TickTime time)
    {
        float delta = (float)time.Delta.TotalSeconds;
        return state.IsHeadImmersed
            ? MathF.Max(air - delta, 0)
            : MathF.Min(air + (delta * 5), Full);   // it breathes in faster than it holds its breath
    }
}
