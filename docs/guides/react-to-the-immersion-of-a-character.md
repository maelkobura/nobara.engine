# React to the immersion of a character

This guide makes the farmers of a fictional farming game wade, swim, and run
out of air, from the [immersion](../explanation/glossary.md#immersion) that
nPhysics gives. The code excerpts come from
`src/nPhysics/Nobara.Physics.Tests/Samples/FarmerSwimming.cs`, which the
tests of nPhysics compile, and run with a server and a client.

Prerequisites:

- a character that moves, as
  [Make a character walk](make-a-character-walk.md) shows;
- rules that the client predicts, as
  [Make a player controller predictable](make-a-player-controller-predictable.md)
  shows;
- a module that describes a [medium](../explanation/glossary.md#medium), on
  both sides (see
  [Providers of medium](../../src/nPhysics/README.md#providers-of-medium)).

## 1. Know what nPhysics does

As long as the movement intent of a character is in the mode `Walk`, the
medium lifts it, slows it, and carries it along its current. A farmer that
walks into a lake wades slower and slower, then floats with its head out,
with no code in the game. Four values of `CharacterBody` set it:

| Value | Default | Effect |
| --- | --- | --- |
| `Volume` | 0.1 cubic block | What it displaces when it is wholly immersed: it floats when that much medium is heavier than `Mass`. |
| `DragScale` | 1 | How much the medium slows it. |
| `Grip` | 5 per second | How well it holds the ground against the medium. |
| `HeadHeight` | 1.62 blocks | The point that tells whether its head is under. |

Swimming is a choice of the game: nPhysics gives the immersion, and the
movement rules decide.

## 2. Swim past a depth

`CharacterState.Immersion` is the share of the height of the character that
is in the medium, from 0 to 1. In shallow water, the rules walk as on land:

```csharp
CharacterState now = world.Read(entity, state);   // after the last step, or after the last tick replayed
var move = new Vector3(input.X, 0, input.Z);
if (now.Immersion < SwimDepth)
{
    bool pressed = input.Jump && !previous.Jump;
    world.Set(entity, intent, new MovementIntent { Velocity = move * WalkSpeed, JumpSpeed = pressed ? JumpSpeed : 0 });
    return;
}
```

Deeper, they give the [full velocity](../explanation/glossary.md#full-velocity)
of each step. The medium does nothing to a full velocity, so the rules write
the whole stroke, the rise and the sinking included:

```csharp
// The medium does nothing to a whole velocity: the strokes hold the farmer against the water.
Vector3 wanted = (move * SwimSpeed) + new Vector3(0, input.Jump ? RiseSpeed : -SinkSpeed, 0);
Vector3 velocity = now.Velocity + ((wanted - now.Velocity) * (Stroke * (float)time.Delta.TotalSeconds));
world.Set(entity, intent, new MovementIntent { Mode = MovementMode.FullVelocity, Velocity = velocity });
```

- `Immersion` keeps its value in both modes: the rules see the farmer come
  out of the water, and walk again.
- `MediumDensity` tells media apart: a provider can describe the air too, and
  a character is then immersed in it. Compare the density when the game has
  more than one medium.
- The rules read the state and the inputs only, so the client predicts the
  strokes. nPhysics finds the immersion again before each tick it replays.

## 3. Hold its breath

`IsHeadImmersed` tells whether the head is under. The server alone counts the
air that is left, in a tick system after the stage `Physics`:

```csharp
public static float After(in CharacterState state, float air, in TickTime time)
{
    float delta = (float)time.Delta.TotalSeconds;
    return state.IsHeadImmersed
        ? MathF.Max(air - delta, 0)
        : MathF.Min(air + (delta * 5), Full);   // it breathes in faster than it holds its breath
}
```

In a game whose provider describes the air as a medium, a head in the air is
immersed too: also check that `MediumDensity` is the one of a liquid.

## Related pages

- [Characters in a medium](../../src/nPhysics/README.md#characters-in-a-medium):
  the exact rules of the forces.
- [The physics of nPhysics](../explanation/physics.md#bodies-in-a-medium):
  why they are made this way.
