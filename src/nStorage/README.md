# nStorage

This page is the module sheet of nStorage, the toolkit for storing items. It
describes what the module provides to other modules and the rules it
enforces. Terms are defined in [the glossary](../../docs/explanation/glossary.md).

## Purpose

nStorage defines the [item stack](../../docs/explanation/glossary.md#item-stack),
the public type that every module storing or moving items uses: an item, a
quantity, and the components of the stack, kept as
[interned components](../../docs/explanation/glossary.md#interned-components).
It gives [unique identities](../../docs/explanation/glossary.md#unique-identity)
to items that ask for one, and writes stacks to a save and to the network. It
defines no concrete container: a game builds its own.

## Status

`experimental`

## Level

<!-- nobara:generated:begin level -->
Platform module, on the client and on the server.
<!-- nobara:generated:end -->

## Dependencies

<!-- nobara:generated:begin dependencies -->
| Module | Versions | Kind |
| --- | --- | --- |
| `nobara.items` | `^1.0` | Required |
| `nobara.network` | `^1.0` | Required |
| `nobara.save` | `^1.0` | Optional |
<!-- nobara:generated:end -->

nItems gives the items and the types of item components. nNetwork gives the
session index tables that stacks travel with. nSave, when present on a server,
saves the counter of unique identities with the world.

## Entry points

| Member | Use |
| --- | --- |
| `IItemStacks` | Creates stacks (`Create`), gives identities (`AssignIdentity`, `HasUniqueIdentity`, `NextIdentity`), reads the size of a stack (`GetSize`), and writes stacks to a save (`ToRecord`, `FromRecord`) and to the network (`Write`, `TryRead`). |
| `ItemStack` | A stack: `Item`, `Count`, `MaxCount`, `Components`, `Identity`, `Differences`; `CanStackWith`, `WithCount`, `Split`, `With`, `Without`, `Reset`. |
| `StackComponents` | The interned differences of a stack from the defaults of its item: `Changed`, `Removed`, `Unknown`, and `OriginalItem` for a placeholder. |
| `ItemSize`, `UniqueItemId` | The values of the components `nobara.storage.size` and `nobara.storage.identity`. |
| `UnknownComponent` | A component of a module absent from the context, kept as a save holds it. |
| `ItemStackFormatException` | Why a saved stack cannot be read. |
| `Nobara.Storage.Records` | The messages of a save: `ItemStackRecord`, `StackComponentRecord`. |

The service is resolved with `context.Resolve<IItemStacks>()`; there is one
per context.

<!-- nobara:generated:begin states -->
States provided: none.
<!-- nobara:generated:end -->

### Stacks

A stack is a value: every operation returns another stack, and the default
value is the empty stack. A stack is created from its item, with the default
components of the item, then changed:

```csharp
IItemStacks stacks = context.Resolve<IItemStacks>();
ItemStack steaks = stacks.Create(items.Get("item:example.food.steak"), count: 3);
ItemStack spiced = steaks.With(edible, new Edible(Food: 5, Duration: 48));
```

- `Count` goes from 1 to `MaxCount`: the maximum stack size of the item, or 1
  for an item with a unique identity. 0, and a number above the maximum, are
  refused.
- `Split(count)` returns the items taken and those left; taking every item
  leaves the empty stack.
- `With` sets a component, `Without` removes one, even one that the item
  gives, and `Reset` drops the difference and goes back to the value of the
  item. Setting the value of the item is not a difference: the stack is then
  the same as one that never changed it.
- `Components` gives the effective components, which the usage service of
  nItems takes in an `ItemStackView`.

### Interned components

A stack holds its item and its differences in one `StackComponents`, shared by
every stack with the same item and the same differences: ten thousand
identical stacks hold one set. Two stacks merge when `CanStackWith` is true,
which compares two references and allocates nothing.

The table belongs to the context and holds no set strongly, except the set of
each item without differences: a set that no stack holds any more is
collected, and its entry is removed once the table has twice the live entries
it had after the previous sweep. Creating stacks may happen on any thread.

### Size in a grid

The item component `nobara.storage.size` gives the cells an item covers in a
spatial grid, one by one without it. An item declares it in its `.nof` file,
and a stack may change it:

```xml
<Component ref="nobara.storage.size">
  <Width>2</Width>
  <Height>3</Height>
</Component>
```

`GetSize` reads it. Sections that use it are not part of this module yet.

### Unique identities

An item whose resource sets the free property `UniqueIdentity` to `true`
receives a unique identity in each of its stacks, the component
`nobara.storage.identity`, and holds one item per stack:

```xml
<Item>
  <Name>Crown</Name>
  <Content />
  <Properties>
    <UniqueIdentity>true</UniqueIdentity>
  </Properties>
</Item>
```

- `Create` gives the identity on a server, or in a context that is not a
  client of a server. A client creates such stacks without identity, for its
  predictions; `AssignIdentity` throws there.
- The identities come from a counter of the world that starts at 1 and only
  grows, distinct from the persistent ids of entities. With nSave, it is the
  section `identities` of the world; reading a stack moves it past the
  identity of the stack, and loading the section never lowers it.
- `With`, `Without`, and `Reset` refuse the identity. `Split` moves the
  identity with the item and never copies it. A copy of the struct holds the
  same identity: whoever stores stacks keeps such a stack in one place.

### Saved stacks

`ToRecord` turns a stack into an `ItemStackRecord`, which a module nests in its
own messages: the item by its object identifier, and each difference by the
name of its component type, with the version and the protobuf message that
the type gives ([nItems](../nItems/README.md#persistent-item-components)). The
layout is in [the item stack reference](../../docs/reference/formats/item-stack.md).

`FromRecord` reads it back in any context, whatever the indices of its items:

- a component of a module absent from the context is kept as an
  `UnknownComponent`, and written again unchanged;
- a component that differs and has no protobuf message cannot be written:
  `ToRecord` throws `ItemComponentNotSerializableException`;
- a stack whose item no module defines becomes a stack of the [placeholder
  item](../../docs/explanation/glossary.md#placeholder-item);
- a record without an item, or a value that is not a valid message of its type,
  fails with `ItemStackFormatException`.

A placeholder keeps the quantity, and the identifier and the components of the
item it stands for, as they were saved: `ToRecord` writes them again byte for
byte. `StackComponents.OriginalItem` gives that identifier. A placeholder can be
moved and split, but `CanStackWith` is false with every other stack, even one
that stands for the same item. What the game does to the components of a
placeholder is not saved. A unique identity that the stack holds is not given to
another item. The log warns once of each unknown item, and gives the number of
stacks read with each when the context stops.

### Stacks on the network

`Write` and `TryRead` carry a stack in a message of nNetwork: the item by its
index in the session table `items.types` of nItems, each difference by its
index in the table `storage.components` and the bytes of its message. The
indices are translated with the tables of the connection, in both
directions. A stack whose bytes are not valid, that holds more items than the
maximum of its item, or that a client sends with a unique identity, fails the
read and marks the reader failed: only a server gives identities. The components of absent modules do not
travel, nor does what a placeholder stands for: a client receives the
placeholder and its quantity.

## Events

None.

## Configuration

<!-- nobara:generated:begin configuration -->
None.
<!-- nobara:generated:end -->

## Resources

nStorage reads the free property `UniqueIdentity` (boolean) of `Item`
resources, and registers the item components `nobara.storage.size`
(`<Width>` and `<Height>`, whole numbers from 1, 1 by default) and
`nobara.storage.identity`, which an item never declares.

## Constraints

- `CanStackWith`, `Equals`, `IsEmpty`, `Count`, `Item`, and `Differences`
  allocate nothing. Operations that change a stack allocate a new set the
  first time a set of differences appears.
- `Create`, `FromRecord`, and `TryRead` may run on any thread.
  `AssignIdentity`, and `Create` of an item with a unique identity, run on
  the loop thread.
- A stack belongs to the context whose `IItemStacks` created it.
- nStorage keeps no static state: each context has its own table.

## Known limitations

- Inventories, sections, transactions, and their replication are not
  provided yet.
- A reload that changes the default components of an item recomputes the
  effective components of its stacks, but keeps a difference that has become
  equal to the new default.
- A stack read with more items than its maximum keeps them.
- A stack of the placeholder that a client sends stands for nothing: its server
  keeps its own stack rather than the one received.
- On a client, a stack that the server sent without the components of absent
  modules does not compare equal to the stack of the server.
