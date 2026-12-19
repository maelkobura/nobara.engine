# Make a component persistent

This guide saves the hunger of the animals of a fictional farming game, so
that a cow fed before the server stopped is still fed when the world is
loaded again. The code excerpts come from
`src/nSave/Nobara.Save.Tests/Samples/Hunger.cs` and `Leash.cs`, and the
messages from `Schemas/example.proto` of the same project, which the tests of
nSave compile and run.

Prerequisites:

- a module with a dependency on `nobara.save`, optional when the module also
  runs on clients or on servers that keep no world;
- the module builds with the Nobara SDK, which compiles the `.proto` files of
  its `Schemas` folder.

nSave saves no component by default. A module marks each component it wants
saved: an entity that holds at least one marked component is persistent,
and nSave saves it with its marked components and its world transform. An
entity that holds none, such as a particle or a projectile, is never saved.

## 1. Describe the saved value as a message

The saved value is a protobuf message, in a `.proto` file of the `Schemas`
folder of the module. Field numbers are its contract with every save already
written: add fields with new numbers, never reuse or retype one.

```proto
syntax = "proto3";

package example.save;

message HungerRecord {
  float level = 1;
  uint32 meals = 2;
}
```

The component itself is an ordinary component of nEntity:

```csharp
/// <summary>How hungry an animal is.</summary>
public struct Hunger
{
    /// <summary>From 0, fed, to 1, starving.</summary>
    public float Level;

    /// <summary>The meals eaten since it was born.</summary>
    public uint Meals;
}
```

## 2. Write the converter

A converter turns the component into its message and back. `Read` receives
the value the entity has before, from its definition or the default value of
the component, and the version that wrote the message:

```csharp
public sealed class HungerConverter : IComponentConverter<Hunger, HungerRecord>
{
    public HungerRecord Write(in Hunger value, PersistentReferences references) =>
        new() { Level = value.Level, Meals = value.Meals };

    public Hunger Read(HungerRecord message, in Hunger current, uint version, PersistentReferences references) =>
        new() { Level = Math.Clamp(message.Level, 0, 1), Meals = message.Meals };
}
```

A converter may run in a background job: it reads its arguments and nothing
else of the world. A save is data from outside: check what you read, as the
clamp above does.

## 3. Mark the component

Mark the component while the module initializes, before any entity world
exists. nSave runs on servers only; when it is an optional dependency, the
module marks the component where nSave is:

```csharp
IEntityWorlds worlds = context.Resolve<IEntityWorlds>();
Hunger = worlds.RegisterComponent<Hunger>(context, "example.save.hunger");

// nSave runs on servers only: a module that runs on both sides marks its components where nSave is.
if (context.TryResolve(out IPersistentComponents? persistent))
{
    persistent.Mark(context, Hunger, new HungerConverter());
}
```

A class that uses an optional dependency carries
`[UsesOptionalDependency("nobara.save")]`, so that its types load only when
the dependency is present. Marking a component tracks its writes, so that a
save point finds the entities that changed.

## Reference another entity

A component that names another entity, such as a leash tied to a fence
post, stores its [persistent id](../explanation/glossary.md#persistent-id), never
its `EntityId`, which a session gives:

```csharp
public LeashRecord Write(in Leash value, PersistentReferences references) =>
    new() { Target = references.GetId(value.Target) };

public Leash Read(LeashRecord message, in Leash current, uint version, PersistentReferences references) =>
    new() { Target = references.Resolve(message.Target) };
```

`GetId` gives 0 for an entity that is null, dead, or not persistent, and a
persistent entity receives its id the first time it is named. `Resolve` gives
the null entity for 0 or for an entity that is not loaded.

Such a component loses its target when that one is not in memory as the
component is read. A reference that must survive, such as the one to a mount or
to an owner, holds an `EntityReference` instead: see [Reference a saved
entity](reference-a-saved-entity.md).

## Change the message later

- To add data, add a field with a new number: an older save reads it as its
  default value, and an older engine keeps it as it is.
- When the meaning of the message changes, such as a unit, raise the version
  with `new PersistentComponentOptions { Version = 2 }` and convert old values
  in `Read`, which receives the version that wrote them.
- A component that every entity may hold, such as a tag of the renderer,
  sets `MakesEntityPersistent = false`: it is saved with the entities that
  another component makes persistent, and does not make an entity persistent
  by itself. nSave marks the world transform that way.

## When the module is absent

A world saved with the module and loaded without it keeps the component of
each entity as its bytes, and writes them again unchanged: adding the module
back restores the hunger of every animal. See [the save
records](../reference/formats/save-records.md#absent-modules).
