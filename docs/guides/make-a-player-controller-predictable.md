# Make a player controller predictable

This guide makes the walk of a farmer, in a fictional farming game,
[predictable](../explanation/glossary.md#prediction): the client moves the
farmer of its player at once, instead of a round trip later, and nPhysics
corrects it when the server disagrees. The code excerpts come from
`src/nPhysics/Nobara.Physics.Tests/Samples/PredictedWalk.cs`, which the tests
of nPhysics compile and run with a server and a client, over a link with
latency, jitter, and loss.

Prerequisites:

- a module with dependencies on `nobara.physics`, `nobara.network.entities`,
  and `nobara.game`, declared on both sides;
- a server that gives each player an entity, makes it a character with
  `AddCharacter`, replicates it with the player as its owner, and links them
  with `IPlayerEntities.Bind`, as the guides
  [Replicate a component](replicate-a-component.md) and
  [Make a character walk](make-a-character-walk.md) show;
- inputs declared and linked to a component, as the guide
  [Declare the inputs of a player](declare-player-inputs.md) shows.

nPhysics predicts the entity of the player by itself once nNetwork and
nNetwork.Entities are active: it needs the movement rules of the game, to
run them again on past inputs. What follows makes those rules fit for it.

## 1. Write the input as states held

The input is what the player wants at one tick, as states held. The client
predicts with the input as the server reads it: a quantized field is
rounded on the client too, before the rules see it.

```csharp
/// <summary>What the farmer wants at a tick: states held, along the axes of the world.</summary>
[NetSerializable]
internal partial struct Walk
{
    // To 1/256: the client predicts with the input as the server reads it.
    [NetQuantize(-1, 1, 1f / 256)]
    public float X;

    [NetQuantize(-1, 1, 1f / 256)]
    public float Z;

    public bool Jump;

    // Held while the farmer looks around as a spectator, without a character.
    public bool Spectate;
}
```

## 2. Write the rules as a function of the input

The movement rules implement `IInputRules<T>`. `Apply` gets the entity, the
input of the tick, the input of the tick before, and the time of the tick.
It must depend on them and on the state of the entity only: no field that
remembers the last tick, no clock, no random draw. A replay runs it again
on the state the server confirmed, and must do what the server did.

```csharp
public void Apply(EntityWorld world, EntityId entity, in Walk input, in Walk previous, in TickTime time)
{
    Applied++;
    DimensionId dimension = world.Dimension;
    bool character = physics.IsCharacter(dimension, entity);

    // The edges come from the input before, never from a field of the rules: a replay gives it back.
    if (input.Spectate && !previous.Spectate && character)
    {
        physics.RemoveCharacter(dimension, entity);
        character = false;
    }
    else if (!input.Spectate && previous.Spectate && !character)
    {
        physics.AddCharacter(dimension, entity, CharacterBody.Default);
        character = true;
    }

    var move = new Vector3(input.X, 0, input.Z);
    if (character)
    {
        bool pressed = input.Jump && !previous.Jump;
        world.Set(entity, intent, new MovementIntent { Velocity = move * Speed, JumpSpeed = pressed ? JumpSpeed : 0 });
    }
    else if (input.Spectate)
    {
        // Without a character, the rules move the entity themselves, from the duration of the tick they get.
        WorldTransform transform = world.Read(entity, worlds.WorldTransform);
        Vector3 flight = new Vector3(input.X, input.Jump ? 1 : 0, input.Z) * FlightSpeed * (float)time.Delta.TotalSeconds;
        world.Set(entity, worlds.WorldTransform, transform with { Position = transform.Position.Offset(flight) });
    }
}
```

- A jump on the press of a button compares the input with the input before.
- A character moves through its [movement intent](../explanation/glossary.md#movement-intent):
  the prediction steps the character controller after the rules.
- An entity that is not a character, such as a spectator, is moved by the
  rules themselves. The prediction replays them as they are, and compares
  the position only.

## 3. Link the rules to the inputs

Give the rules to `LinkInputs` while the module initializes, on both sides,
with the data they write. In development mode, a replay that touches other
data throws:

```csharp
// What the rules touch: the intent, the transforms, and the components a character comes and goes with.
JobData[] writes =
[
    worlds.Structure,
    worlds.GetComponent(worlds.WorldTransform).Data,
    worlds.GetComponent(worlds.LocalTransform).Data,
    worlds.GetComponent(worlds.ParentLink).Data,
    Data<MovementIntent>(worlds),
    Data<CharacterBody>(worlds),
    Data<CharacterState>(worlds),
    Data<BodyVelocity>(worlds),
    Data<PhysicsBody>(worlds),
];

// A client replays these rules with the inputs it sent; the game still applies them itself each tick.
entities.LinkInputs(context, type, component, rules, ruleWrites: writes);
```

Rules that only set a movement intent write that intent alone. These ones
also add and remove a character, which touches the structure of the entity
world and the components of nPhysics.

## 4. Apply the rules after the stage of the inputs

The game still applies the rules itself, each tick, on both sides. Do it in
the stage `World`: on a server, after the stage of the inputs that puts the
input of each player in place; on a client, after the stage of the inputs
that sets the component to the input as the server reads it.

```csharp
public static TickSystemHandle AddRules(ModuleContext context, WalkSystem system, ReadOnlySpan<JobData> writes) =>
    // In World: on a client, after the stage of the inputs, where the input is the one the server reads.
    context.Resolve<ITickSchedule>().AddSystem(context, "example.game.walk", TickStages.World, system, new TickSystemOptions { Writes = [.. writes] });
```

The system keeps the input of the tick before in a component of its own, so
that it gives the rules what a replay gives them:

```csharp
foreach (EntityId farmer in _farmers)
{
    // The input of the tick before is kept in a component of its own, as the rules may not keep it.
    Walk now = world.Read(farmer, input);
    Walk before = world.Has(farmer, previous.Untyped) ? world.Read(farmer, previous).Input : now;
    rules.Apply(world, farmer, now, before, time);
    if (world.Has(farmer, previous.Untyped))
    {
        world.Write(farmer, previous).Input = now;
    }
    else
    {
        world.Add(farmer, previous, new PreviousWalk { Input = now });
    }
}
```

The input layer still writes the component in the stage `Intents`, from the
input actions of the player.

## 5. Draw the farmer where it was

When the server disagrees, nPhysics puts the farmer back where the server
says and replays the inputs since: the simulated position jumps. The
[correction smoothing](../explanation/glossary.md#correction-smoothing) keeps
the jump out of sight: draw the farmer at its position plus the offset of
`PredictionCorrection`, which fades within a few tenths of a second.

```csharp
public static WorldPosition DrawnAt(EntityWorld world, EntityId farmer, IEntityWorlds worlds, ComponentType<PredictionCorrection> correction)
{
    WorldPosition position = world.Read(farmer, worlds.WorldTransform).Position;
    return world.Has(farmer, correction.Untyped) ? position.Offset(world.Read(farmer, correction).Offset) : position;
}
```

Only the display reads the offset; a camera that follows the player adds it
too, so that the view does not jump.

## 6. Watch the corrections

`IPhysicsSystem.Prediction` gives, on the client, the states the server
confirmed, the corrections, the ticks replayed, and the distance of the
last and of the largest correction. A player who walks, jumps, and stops
against a wall should make no correction. Corrections that come back while
nothing disturbs the player point to rules that depend on something else
than their input and their entity, or to code that moves the entity outside
the rules.

## 7. Write your own movement formulas

The rules above leave the gravity, the jump, and the steering in the air to
nPhysics. Rules can give the whole velocity of each step instead, in the
mode [full velocity](../explanation/glossary.md#full-velocity): nPhysics
then only resolves the collisions. The excerpts of this section come from
`src/nPhysics/Nobara.Physics.Tests/Samples/PredictedLeap.cs`.

```csharp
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
```

- Start from `CharacterState.Velocity`, not from `BodyVelocity`: it is
  relative to the ground, as the velocity of the intent, and a replay
  restores it.
- Keep a small downward velocity on the ground, here the gravity of one tick:
  without it, the character no longer stands on the ground.
- What the rules must remember from one tick to the next goes into
  `MovementIntent.Memory`, 32 bits that the prediction restores. Any
  difference there is a correction: keep flags and whole numbers, not the
  bits of a computed number.
- Declare `CharacterState` in the data the rules read, or write, as in step 3.

A push the server decides, such as the charge of a ram, is added to the
velocity the rules gave, on the server only, between the rules and the step:

```csharp
public void Knock(EntityWorld world, EntityId farmer, Vector3 push) => world.Write(farmer, intent).Velocity += push;
```

No message is needed: the state of the server carries the velocity, the
client corrects itself once, and its rules go on from there.

See [the nPhysics module
sheet](../../src/nPhysics/README.md#prediction-of-the-player) for what the
server sends, the tolerances, and the limits of the prediction.
