# Write a save participant

This guide saves the weather of each dimension of a fictional farming game.
The code excerpts come from
`src/nSave/Nobara.Save.Tests/Samples/Weather.cs`, and the message from
`Schemas/example.proto` of the same project, which the tests of nSave compile
and run.

Prerequisites:

- a module with a dependency on `nobara.save`, optional when the module also
  runs on clients or on servers that keep no world;
- the module builds with the Nobara SDK, which compiles the `.proto` files of
  its `Schemas` folder.

Use a [save participant](../explanation/glossary.md#save-participant) for data
that belongs to the world, to a dimension, or to a player. The data of an
entity goes in a [persistent component](make-a-component-persistent.md), and
the data of a block in a channel or in block data of nVoxel.

## 1. Describe the section as a message

The saved data is a protobuf message, whose field numbers are its contract with
every save already written:

```proto
message WeatherRecord {
  float rain = 1;
  uint32 storms = 2;
}
```

## 2. Write the participant

A participant works in two steps, because the simulation is frozen during the
first one:

- `Capture` copies the data, on the loop thread, as fast as it can. The copy is
  frozen: the game never changes it afterwards;
- `Serialize` turns the copy into the message, in a background job, while the
  game goes on. It reads the copy and nothing else.

`Load` takes the message back, on the loop thread: when the world opens, or when
the player connects for the domain `Player`. The data of a player is also
captured when they leave, before the modules that depend on nSave hear of it;
nSave then calls `Unload`, where the module forgets the player. Do not forget
them when their connection closes: a module may keep their entity in the world
for a while, and nSave their data with it.

```csharp
public sealed class WeatherParticipant(FarmWeather weather) : ISaveParticipant<WeatherState, WeatherRecord>
{
    public WeatherState Capture(SaveDomain domain) => weather.Get(domain.Dimension);

    public WeatherRecord Serialize(WeatherState state) =>
        new() { Rain = state.Rain, Storms = state.Storms };

    public void Load(SaveDomain domain, WeatherRecord message, uint version) =>
        weather.Restore(domain.Dimension, new WeatherState(Math.Clamp(message.Rain, 0, 1), message.Storms));
}
```

Copy a list or a dictionary in `Capture`, rather than returning the one that the
game goes on changing. A save is data from outside: check what `Load` reads. An
exception there cancels the session and leaves the save as it is.

`Load` is not called when the save has no section for the domain, such as in a
new world: the module then starts from its initial data. Set that data in a
`SessionStarting` handler, which runs before the world loads: a participant
outlives the session, and a `SessionStarted` handler would erase what was loaded.

## 3. Register it

Register the participant while the module initializes, for a kind of domain:
`World`, `Dimension`, or `Player`. Its name identifies the section in every
save, with the module: never change it.

```csharp
// nSave runs on servers only: a module that runs on both sides registers its participants where nSave is.
if (context.TryResolve(out ISaveParticipants? participants))
{
    _participant = participants.Add(context, SaveDomainKind.Dimension, "weather", new WeatherParticipant(this));
}
```

A class that uses an optional dependency carries
`[UsesOptionalDependency("nobara.save")]`, so that its types load only when the
dependency is present.

## 4. Tell when the data changes

nSave captures a domain only when its data changed. Mark it at each change, on
the loop thread:

```csharp
public void Set(DimensionId dimension, WeatherState state)
{
    _states[dimension] = state;
    _participant?.MarkChanged(SaveDomain.Of(dimension));
}
```

A change that is not marked is not saved: keep the mark next to the one place
that writes the data. Marking the same domain again costs next to nothing.

## Change the message later

Add fields with new numbers. When the meaning of the message changes, raise the
version with `new SaveParticipantOptions { Version = 2 }`: `Load` receives the
version that wrote the message, and converts the old ones.

A world opened without the module keeps its sections as they are: they are
there again when the module comes back.
