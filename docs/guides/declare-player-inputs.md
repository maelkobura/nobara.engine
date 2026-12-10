# Declare the inputs of a player

This guide gives the driver of a tractor, in a fictional farming game, a
pedal: the client sends what the player presses at each tick, and the server
moves the tractor with it. The code excerpts come from
`src/nNetwork/Nobara.Network.Entities.Tests/Samples/TractorDriving.cs`, which
the tests of nNetwork.Entities compile and run with a server and a client.

Prerequisites:

- a module with dependencies on `nobara.network.entities` and `nobara.game`,
  declared on both sides;
- a server that gives each player an entity, replicates it with the player as
  its owner, and links them with `IPlayerEntities.Bind`, as the guide
  [Replicate a component](replicate-a-component.md) shows;
- the input as a [serializable struct](make-a-type-serializable.md).

## 1. Write the input

An input is what the player wants at one tick. Write it as states held, never
as "pressed" events: when a packet is lost, the server repeats the last
input it received, and a held state keeps its meaning when repeated. The
logic finds the edges by comparing with the previous tick.

```csharp
// What the driver wants at a tick: states held, never "pressed" events, so
// that the server can repeat it when one is lost and it keeps its meaning.
[NetSerializable]
internal partial struct DriveInput
{
    // From full reverse to full throttle, to 1/100.
    [NetQuantize(-1f, 1f, 0.01f)]
    public float Throttle;

    // The horn, held.
    public bool Horn;
}
```

## 2. Declare it and link it to a component

While the module initializes, on both sides, declare the type of the inputs
with the same name, then link it to the component that the controller of the
player writes and the rules of the game read:

```csharp
// Called on both sides, while the module initializes.
public void Initialize(ModuleContext context)
{
    _worlds = context.Resolve<IEntityWorlds>();
    _entities = context.Resolve<INetworkEntities>();
    INetwork network = context.Resolve<INetwork>();

    // The component the controller writes and the rules read.
    Drive = _worlds.RegisterComponent<DriveInput>(context, "example.game.drive");

    // The same name on both sides; a context has one type of inputs.
    InputType<DriveInput> inputs = network.Inputs.Declare<DriveInput>("example.game.drive");

    // The client sends the component of the tractor it owns; the server writes it into the tractor of each driver.
    _entities.LinkInputs(context, inputs, Drive);
}
```

A context has one type of inputs. From then on, the client submits the
component of the entity it owns at each tick, after the stage `Intents`, and
sets it to the input as the server reads it, rounded by its quantization.
The server writes it into the entity of the player before `Intents`, adding
the component when the entity lacks it.

## 3. Write the input on the client

The controller of the player writes the component in the stage `Intents`, from
the input actions of the player. The entity to write is the replicated entity
the client owns:

```csharp
// On the client: each tick, writes what the player wants into the tractor it drives.
private sealed class Controller(TractorDriving sample) : ITickSystem
{
    // Made once: a query description allocates.
    private readonly QueryDescription _owned = new() { All = [sample._entities.Replicated] };

    public void Run(in TickTime time)
    {
        if (!sample._worlds.TryGet(DimensionId.Default, out EntityWorld? world))
        {
            return;
        }

        // The tractor the server gave to this player is the replicated entity it owns.
        EntityId driven = default;
        ComponentType<ReplicatedEntity> replicated = sample._entities.Replicated;
        foreach (ChunkView chunk in world.Query(_owned))
        {
            ReadOnlySpan<ReplicatedEntity> copies = chunk.Read(replicated);
            for (int i = 0; i < chunk.Count && driven == default; i++)
            {
                driven = copies[i].OwnedLocally ? chunk.Entities[i] : default;
            }
        }

        if (driven == default)
        {
            return;
        }

        var input = new DriveInput { Throttle = Math.Clamp(sample.Pedal, -1f, 1f) };
        if (world.Has(driven, sample.Drive.Untyped))
        {
            world.Write(driven, sample.Drive) = input;
        }
        else
        {
            world.Add(driven, sample.Drive, input);
        }
    }
}
```

The controller knows nothing of the network: it writes a component.

## 4. Read it on the server

The rules of the game read the component like any other, in a stage after
`Intents`:

```csharp
// On the server: moves each tractor by the input of its driver.
private sealed class Rules(TractorDriving sample) : ITickSystem
{
    public void Run(in TickTime time)
    {
        if (!sample._worlds.TryGet(DimensionId.Default, out EntityWorld? world))
        {
            return;
        }

        float seconds = (float)time.Delta.TotalSeconds;
        ComponentType<WorldTransform> transform = sample._worlds.WorldTransform;
        foreach (ChunkView chunk in world.Query(new QueryDescription { All = [sample.Drive, transform] }))
        {
            ReadOnlySpan<DriveInput> drives = chunk.Read(sample.Drive);
            Span<WorldTransform> transforms = chunk.Write(transform);
            for (int i = 0; i < chunk.Count; i++)
            {
                var step = new Vector3(drives[i].Throttle * TopSpeed * seconds, 0, 0);
                transforms[i] = transforms[i] with { Position = transforms[i].Position.Offset(step) };
            }
        }
    }
}
```

The input the rules read is the one the client sent for this tick, or the
last one received when it did not arrive in time. For the client to predict
what the rules do, run them on both sides and give them to `LinkInputs`, as
the guide [Make a player controller
predictable](make-a-player-controller-predictable.md) shows.

## 5. Check the clock and the losses

The client runs a few ticks ahead of the server, so that its inputs arrive
before their tick; it adjusts the speed of its ticks to keep that margin.
`INetwork.Inputs.Clock` gives, on the client, the round trip, the margin and
its target, and the cadence; `Inputs.GetStatistics(connection)` gives, on the
server, the inputs received, repeated, and late of a client.

`network.inputLead` sets the margin, 2 ticks by default, and
`network.inputRedundancy` how many unacknowledged inputs each packet repeats.
A margin of n ticks lets n - 1 packets lost in a row cost nothing: raise it
for players on lossy networks, at the cost of latency on their actions. See
[the nNetwork module sheet](../../src/nNetwork/README.md#inputs).

A module that does not use entities calls `Inputs.Submit` on the client in
its own system of `Intents`, and `Inputs.TryGet` on the server in the stage
`nobara.network.inputs` (`INetworkInputs.Stage`), after the system
`INetworkInputs.QueueSystem`, or in a later stage.
