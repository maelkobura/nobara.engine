# Declare a persistent item component

This guide lets the forge of a fictional game of arms engrave a name on a
sword, so that the engraving stays with that one sword when the world is
saved and when the sword travels to a client. The code excerpts come from
`src/nStorage/Nobara.Storage.Tests/Samples/Engraving.cs`, and the message
from `Schemas/forge.proto` of the same project, which the tests of nStorage
compile and run.

Prerequisites:

- a module with a dependency on `nobara.items`, and on `nobara.storage` to
  create stacks;
- the module builds with the Nobara SDK, which compiles the `.proto` files of
  its `Schemas` folder.

An [item component](../explanation/glossary.md#item-component) holds data
that a stack may change for itself. A component that only items declare,
which no stack changes, needs nothing more than its equality. One that a
stack changes, such as an engraving, gives a protobuf message: nStorage
writes it in saves and on the network.

## 1. Describe the value as a message

The value is a protobuf message, in a `.proto` file of the `Schemas` folder
of the module. Field numbers are its contract with every save already
written: add fields with new numbers, never reuse or retype one.

```proto
syntax = "proto3";

package example.arms;

message EngravingRecord {
  string text = 1;
}
```

The value itself is an immutable C# type:

```csharp
/// <summary>A text engraved on an item.</summary>
/// <param name="Text">The text, at most 32 characters.</param>
public sealed record Engraving(string Text)
{
    /// <summary>The longest text.</summary>
    public const int MaxLength = 32;
}
```

## 2. Write the converter

A converter turns the value into its message and back. `Read` receives the
version of the type that wrote the message:

```csharp
public sealed class EngravingConverter : IItemComponentConverter<Engraving, EngravingRecord>
{
    public EngravingRecord Write(Engraving value) => new() { Text = value.Text };

    public Engraving Read(EngravingRecord message, uint version) =>
        new(message.Text.Length <= Engraving.MaxLength ? message.Text : message.Text[..Engraving.MaxLength]);
}
```

A converter may run in a background job: it reads its arguments and nothing
else. A save and a message from the network are data from outside: check what
you read, as the truncation above does.

## 3. Register the type with its converter

Register the type while the module initializes, on every side:

```csharp
_engraving = items.RegisterComponent(
    context,
    "example.arms.engraving",
    values => new Engraving(values.GetString("Text")),
    EqualityComparer<Engraving>.Default,
    new EngravingConverter(),
    version: 1);
```

Raise the version when the meaning of the message changes, and let `Read`
tell old values apart.

## 4. Change the component of a stack

A stack changes its value with `With`. The stack holds the difference only,
and every sword with the same engraving shares it:

```csharp
ItemStack sword = stacks.Create(items.Get("item:example.arms.blade"));
ItemStack engraved = sword.With(_engraving, new Engraving("Dawnbringer"));
```

## 5. Save and send the stack

The module that stores stacks writes them; the engraving goes with them:

```csharp
ItemStackRecord record = stacks.ToRecord(engraved);
ItemStack loaded = stacks.FromRecord(record);
```

`stacks.Write` and `stacks.TryRead` carry the same stack in a message of
nNetwork. A component registered without a converter cannot be written once
a stack changes it: `ToRecord` and `Write` throw
`ItemComponentNotSerializableException`.

## See also

- [nItems](../../src/nItems/README.md#persistent-item-components), the
  registration of component types.
- [nStorage](../../src/nStorage/README.md#saved-stacks), stacks in saves and
  on the network.
- [The item stack](../reference/formats/item-stack.md), the layout of a saved
  stack.
