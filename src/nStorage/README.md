# nStorage

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="logo.png">
  <img alt="nStorage" src="logo-light.png" width="324">
</picture>

This page is the module sheet of nStorage, the toolkit for storing items. It
describes what the module provides to other modules and the rules it
enforces. Terms are defined in [the glossary](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md).

## Purpose

nStorage defines the [item stack](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#item-stack),
the public type that every module storing or moving items uses: an item, a
quantity, and the components of the stack, kept as
[interned components](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#interned-components).
It gives [unique identities](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#unique-identity)
to items that ask for one, and writes stacks to a save and to the network. It
gives [inventories](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#inventory) made of
lists and spatial grids, whose layouts are resources and which change by
atomic [transactions](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#inventory-transaction).
A server sends an inventory to the clients it opens it to, and they predict
their own transactions. An inventory may [belong to a block, an entity, a
player, or the world](#attached-inventories), and is saved with it. nStorage
defines no concrete container: a game [builds its
own](https://github.com/NobaraEngine/docs/blob/main/guides/build-an-inventory.md).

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
| `nobara.context` | `^1.0` | Required |
| `nobara.game` | `^1.0` | Required |
| `nobara.items` | `^1.0` | Required |
| `nobara.network` | `^1.0` | Required |
| `nobara.blocks` | `^1.0` | Optional |
| `nobara.entity` | `^1.0` | Optional |
| `nobara.save` | `^1.0` | Optional |
| `nobara.voxel` | `^1.0` | Optional |
<!-- nobara:generated:end -->

nItems gives the items and the types of item components. nNetwork gives the
session index tables that stacks travel with, and the replicated objects that
carry the inventories. nGame and nContext give the dimensions and the world
sessions.

Each optional module lets an inventory belong to something, on a server:
nBlocks and nVoxel together to a block, nEntity to an entity, and nSave to a
player or to a key of the world. nSave also saves the inventories, and the
counter of unique identities, with the world.

## Entry points

| Member | Use |
| --- | --- |
| `IItemStacks` | Creates stacks (`Create`), gives identities (`AssignIdentity`, `HasUniqueIdentity`, `NextIdentity`), reads the size of a stack (`GetSize`), and writes stacks to a save (`ToRecord`, `FromRecord`) and to the network (`Write`, `TryRead`). |
| `ItemStack` | A stack: `Item`, `Count`, `MaxCount`, `Components`, `Identity`, `Differences`; `CanStackWith`, `WithCount`, `Split`, `With`, `Without`, `Reset`. |
| `StackComponents` | The interned differences of a stack from the defaults of its item: `Changed`, `Removed`, `Unknown`, and `OriginalItem` for a placeholder. |
| `ItemSize`, `UniqueItemId` | The values of the components `nobara.storage.size` and `nobara.storage.identity`. |
| `UnknownComponent` | A component of a module absent from the context, kept as a save holds it. |
| `ItemStackFormatException` | Why a saved stack cannot be read. |
| `IInventories` | Gives the layouts of the resources (`Layouts`, `GetLayout`, `TryGetLayout`), registers predicates (`RegisterPredicate`), creates inventories (`Create`) and transactions (`CreateTransaction`), and follows every inventory (`Subscribe`). A server sends one to a client with `Open`; a client finds them with `Received` and `TryGetReceived`, and hears of them with `Receive`. |
| `InventoryLayout`, `SectionLayout`, `SlotRules`, `SlotPredicate` | The description of an inventory: its sections, lists or grids, and their rules. |
| `Inventory`, `InventorySection`, `InventorySlot`, `PlacedStack` | An inventory and what it holds: `Id`, `Version`, `Sections`, `Stacks`; `AddRule`, `Subscribe`. |
| `InventoryTransaction` | The operations: `Insert`, `Extract`, `Move`, `Split`, `Merge`, `Swap`, `Rotate`, `RequireVersion`; `Simulate`, `Apply`; `GetTransferred`, `GetExtracted`. |
| `TransactionResult`, `TransactionRefusal`, `TransferMode` | Whether a transaction is accepted, why not, and whether an operation may move fewer items. |
| `InventoryChanges`, `SlotChange`, `InventoryCause` | What a transaction changes in one inventory, for the rules and the subscribers. |
| `InventoryView`, `InventoryAccess` | An inventory open to a client, as `Owner` or `Viewer`; dispose the view to close it. |
| `IInventoryReceiver` | What a client hears: `OnOpened`, `OnClosed`, `OnRequestSettled`. |
| `InventoryRegistration` | A rule, a subscription, or a receiver; dispose it to remove it. |
| `IInventoryOwners` | On a server, the inventories of blocks, entities, players, and keys: `Supports`, `GetLayout`, `TryGet`, `GetOrCreate`, `Destroy`, `SubscribeDestroyed`. |
| `InventoryOwner`, `InventoryOwnerKind` | What an inventory belongs to: `OfBlock`, `OfEntity`, `OfPlayer`, `OfKey`. |
| `InventoryRemains`, `InventoryPlace` | What a destroyed owner leaves, and where it was. |
| `IItemTransfers`, `AccessContext`, `AccessMode` | On a server, the access API for machines: `Insert`, `Extract`, `Move`, simulated or applied. |
| `InventoryLoadException` | Why the layouts cannot be loaded. |
| `Nobara.Storage.Records` | The messages of a save: `ItemStackRecord`, `StackComponentRecord`, `InventoryRecord`. |

The services are resolved with `context.Resolve<IItemStacks>()` and
`context.Resolve<IInventories>()`; there is one of each per context.
`IInventoryOwners` and `IItemTransfers` exist on a server only.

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

`GetSize` reads it, and the [grids of the inventories](#inventories) use it.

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
layout is in [the item stack reference](https://github.com/NobaraEngine/docs/blob/main/reference/formats/item-stack.md).

`FromRecord` reads it back in any context, whatever the indices of its items:

- a component of a module absent from the context is kept as an
  `UnknownComponent`, and written again unchanged;
- a component that differs and has no protobuf message cannot be written:
  `ToRecord` throws `ItemComponentNotSerializableException`;
- a stack whose item no module defines becomes a stack of the [placeholder
  item](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#placeholder-item);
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

### Inventories

An inventory is an object outside the entity worlds, made of named sections.
It is created from a layout, which an [`Inventory`
resource](https://github.com/NobaraEngine/docs/blob/main/reference/formats/inventory.md) or code describes:

- A **list** has a number of slots, and one stack in each.
- A **grid** has columns and rows of cells. A stack covers the cells of its
  size, and may be turned by 90°. A slot of a grid is a cell, counted row by
  row; a stack is placed at its top-left cell and found from any cell that it
  covers. Items that merge share the same cells.

The rules of a section, and of single slots of a list, are filters by tags or
by a predicate, a maximum number of items per stack, and directions: whether
items go in and out. A maximum lowers the one of the item and never raises
it.

`Id` is given by the context, from 1, and lasts as long as the object.
`Version` counts the transactions that changed the inventory. nStorage keeps
no list of the inventories that a module creates. A client connected to a server creates none: it
[receives them](#inventories-sent-to-clients).

### Transactions

An `InventoryTransaction` is a list of operations, on one or several
inventories. `Simulate` evaluates it with every rule and has no effect;
`Apply` applies it as a whole, or changes nothing when one operation is
refused. Each operation sees the result of those before it.

| Operation | Effect |
| --- | --- |
| `Insert` | Puts items in a slot, or anywhere in a section: into the stacks they merge with, then into free slots in order, turned in a grid when they fit only that way. |
| `Extract` | Takes items out of a slot; `GetExtracted` gives them to the caller. |
| `Move` | Moves a stack, or some of its items, to a slot or anywhere in a section. |
| `Split` | Makes another stack of some items, in a free slot. |
| `Merge` | Adds a stack to another one that it merges with. |
| `Swap` | Exchanges two slots, each stack turned as it was. |
| `Rotate` | Turns a stack by 90° in its grid, around its top-left cell. |

An operation moves exactly what it asks for, or is refused. With
`TransferMode.UpTo`, it moves as many items as it can, possibly none, and is
never refused: a simulated `Insert` with this mode tells how many items a
section takes.

A stack is modified in place by an `Extract` and an `Insert` of the new
stack in the same transaction.

The result gives the reason of a refusal, and the operation:

| Reason | Meaning |
| --- | --- |
| `Version` | An inventory does not have the version given to `RequireVersion`. |
| `EmptySlot`, `NotEnough` | The slot holds no stack, or fewer items than asked. |
| `Occupied`, `NoSpace` | Another stack is in the way; the section has no room, or the stack leaves the grid. |
| `StackLimit` | The stack would go above the maximum of the slot or of the item. |
| `Filter` | A tag or a predicate refuses the item. |
| `InsertForbidden`, `ExtractForbidden` | The direction is closed. |
| `DuplicateIdentity` | The inventory, or another one that the transaction changed, already holds the same unique identity. |
| `Rule` | An acceptance rule refuses; `TransactionResult.Rule` names it. |
| `Hidden` | On a client, the section is hidden from it. |
| `Unavailable` | An inventory is closed; or, on a client, it sent too many requests. |

`IgnoreDirections` lets the owner of an inventory, such as a machine, fill a
slot that others only empty. It ignores no other rule.

### Acceptance rules and subscribers

`Inventory.AddRule` adds code that judges each transaction as a whole, such
as a limit of weight. It runs once every operation passed, and reads the
inventory as the transaction would leave it, with the list of changed slots.
It sees a simulation too.

`Inventory.Subscribe` and `IInventories.Subscribe` register handlers, called
once the whole transaction is applied, one time per inventory changed. They
receive the inventory, its version, the cause given to `Apply`, and the net
change of each slot: a slot that ends as it started is not listed, and a
transaction without any change calls nobody. A handler may apply another
transaction; its changes are delivered after those under way.

### Inventories sent to clients

A server sends an inventory to a client with `IInventories.Open`: its content
first, then the slots that each transaction changes, through a [byte
object](../nNetwork/README.md#byte-objects) of nNetwork. The guide [Open a
shared container](https://github.com/NobaraEngine/docs/blob/main/guides/open-a-shared-container.md) shows it.

- `Open` returns a [view](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#inventory-view).
  The client receives the inventory until its last view is disposed, its
  connection closes, or the world session ends. nStorage does not check that
  the player may open it: the game does, before the call.
- `InventoryAccess.Owner` sends every section. `Viewer` leaves out the content
  of those marked `ownerOnly` in the layout, which never reaches the client:
  the section reads as empty, and `InventorySection.IsHidden` is `true`. A
  client with several views has the widest access among them.
- On the client, `TryGetReceived` finds the inventory by the `Id` of the
  server. `Received` lists them all.
- The client uses the layout of its own resources, with its rules, when it
  has the same sections as that of the server. Otherwise, such as for a
  layout made in code, it receives the sections without their rules: it may
  then show a transaction that the server refuses.
- `AddRule` works on a received inventory too, from `OnOpened`. Without the
  rule on the client, the server alone refuses.

The version travels with the changes. A viewer sees it grow when a hidden
section changes, but not what changed.

### Requests of a client

`Apply` on a client, with inventories that it received, is a
[request](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#inventory-request). The same
code runs on both sides:

1. The client evaluates the transaction with its rules. When it is refused,
   nothing is sent.
2. The result shows at once, and the subscribers hear it with the cause given
   to `Apply`. `TransactionResult.Request` numbers the request.
3. The server evaluates the operations on its own content, in the order they
   arrive, with the cause `InventoryCause.Request`, whose source is the
   connection.
4. The answer comes with the changes. `OnRequestSettled` gives it.

What a client shows is the content of the server with the requests that wait
on top, the [provisional
layer](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#provisional-layer). When the server
sends something, the client applies one whole frame of the server at once: it
takes the layer off, applies the changes, and runs the requests that still
wait again. One that no longer passes is not shown, but stays until its
answer. The subscribers hear only the difference between what was shown and
what is, with the cause `InventoryCause.Received`: nothing at all when the
server did what the client predicted.

When two clients take the same stack, the server applies the first request it
receives. The second finds the slot empty and is refused: that client goes
back to the content of the server.

A request only moves what the inventories hold. `Apply` throws
`InvalidOperationException` when it:

- inserts or extracts, which would create or destroy items;
- sets `IgnoreDirections`;
- mixes received inventories with others;
- has more than 32 operations, or names more than 16 inventories.

`Simulate` has none of these limits. For anything else, such as crafting, the
client sends a message of the game, and the server applies the transaction.

A request without an answer after five seconds is dropped, and reported as
refused; if the server applies it later, its changes show all the same. A
client has at most 64 requests waiting, and sends 30 per second after a burst
of 64: past that, `Apply` returns `Unavailable`. The server accepts more, so a
slow network never gets a player rejected. When the connection closes, the
inventories close, with the last content of the server, and the requests are
dropped without a call.

The server checks everything again: the client receives each inventory that
it names, no section is hidden from it, and the rules and the versions hold.
Bytes that are no transaction count as a [rejected
message](../nNetwork/README.md#validation). The version given to `RequireVersion` counts the
requests under way: the server refuses when one of them was refused, or when
anyone else changed the inventory since.

### Attached inventories

`IInventories.Create` gives an inventory that the game keeps itself.
`IInventoryOwners` gives those that belong to something, and that nStorage
closes and saves with it. The guide [Give an inventory to a block or an
entity](https://github.com/NobaraEngine/docs/blob/main/guides/give-an-inventory-to-a-block-or-an-entity.md) shows
them.

| Owner | Needs | Layout | Saved in |
| --- | --- | --- | --- |
| Block | nBlocks and nVoxel | The free property `Inventory` of the block | The block data of its cell |
| Entity | nEntity | The component `nobara.storage.inventory` | The component |
| Player, by name | nSave | Given to `GetOrCreate` | A section of the player |
| Key | nSave | Given to `GetOrCreate` | A section of the world |

`Supports` tells whether the modules of a kind are in the distribution; the
other methods throw for a kind that is not supported.

- **First use.** `GetOrCreate` makes the inventory; `TryGet` never does. What a
  save holds is read at the first use too: a chunk full of chests that nobody
  opens creates no inventory.
- **Layout.** The one given to `GetOrCreate` comes first, then the one of the
  definition, then the one that the save names. An inventory in use keeps its
  own. An owner whose definition names no layout may have an inventory all the
  same. A definition that names an unknown layout stops the start of the
  context.
- **Start.** The inventories of keys are there from `SessionStarted`, once the
  world is read: before, the methods throw. Those of a player are there once
  they are connected.
- **Out of memory.** The inventory closes when its owner leaves memory: with its
  chunk, with its player, or as the session ends. `IsClosed` is `true`, its
  views, rules, and subscribers end, and a transaction on it is refused with
  `Unavailable`. The object is not used again: `TryGet` gives another one, with
  the same content, when the owner is back. Add the rules and the subscribers
  again to that one.
- **Destroyed.** A block that is broken or replaced, an entity that is destroyed,
  and an inventory given to `Destroy` close it too, and the handlers of
  `SubscribeDestroyed` receive its content at the start of the next frame.
  Without a handler, the content is lost. An empty inventory calls nobody.
- **Blocks that move.** A split or a merge of grids takes the inventory along,
  open as it is.
- **Grids.** The entity of a grid may have an inventory as any other entity,
  which follows the grid in the save.

With nSave, an attached inventory refuses a stack that a save cannot write,
one with a component without a protobuf message, with the rule
`nobara.storage.saved`.

The form in a save is in [the inventory
records](https://github.com/NobaraEngine/docs/blob/main/reference/formats/inventory-record.md). The inventory of a
player is saved with them rather than with their entity, so that a new entity
does not lose it.

### Access API

`IItemTransfers` serves machines, such as a hopper, which know neither the
sections nor the slots of an inventory. It works with any inventory of the
server:

| Method | Effect |
| --- | --- |
| `Insert` | Puts items in each section in turn, as `InventoryTransaction.Insert` does. Returns the number inserted. |
| `Extract` | Takes items by number, by item, or by filter: those of the first stack that can leave, and of the others that stack with it. |
| `Move` | Moves items of any kind to another inventory, with an optional filter. What does not fit stays. |

`AccessMode.Simulate` gives the same answer without any effect. A call is one
transaction, with the cause `nobara.storage.transfer`: the directions, the
filters, and the acceptance rules apply.

`AccessContext` tells the face that the items go through, and what moves them.
No rule reads the face yet.

## Events

None on the event bus. The changes of inventories go to the [subscribers of
nStorage](#acceptance-rules-and-subscribers), at once, on the loop thread.

## Configuration

<!-- nobara:generated:begin configuration -->
None.
<!-- nobara:generated:end -->

## Resources

nStorage defines the resource type `Inventory`, with the prefix `inventory:`,
described in [the `Inventory`
reference](https://github.com/NobaraEngine/docs/blob/main/reference/formats/inventory.md). The plugin
`Nobara.Storage.Build` checks it when a module is built.

nStorage reads the free property `Inventory` of `Block` resources, the object
identifier of a layout, whose value may differ between the variants of a
block, and registers the component `nobara.storage.inventory` of entities, whose
`<Layout>` is one too.

It reads the free property `UniqueIdentity` (boolean) of `Item`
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
- Inventories and transactions are used on the loop thread.
- An inventory has at most 4,096 slots, the cells of its grids included. A
  slot of a list takes 16 bytes and a cell of a grid 20: 0.6 KiB for a list of
  27 slots, 16 KiB for 1,000, 0.7 KiB for a grid of 6 × 4, and 80 KiB for one
  of 64 × 64.
- Reading an inventory allocates nothing, nor does a transaction used again
  with `Clear`, once it has run a few times.
- A call of the access API allocates nothing once the service has run a few.
- `TryGet` and `GetLayout` read the chunk or the component of the owner, and
  `GetOrCreate` writes it the first time. A tick system that calls them
  declares it: `IVoxelWorlds.ChunkAccess`, or the component. The transactions
  that follow need no declaration.
- An entity is marked as changed at the start of the next frame, before a save
  point or the unload of its chunk.
- Sending and receiving a change of slots allocates nothing, once run a few
  times, when the stack does not differ from its item.
- A stack whose components take more than 60,000 bytes, or that holds a
  component without a protobuf message or whose conversion fails, reaches the clients with the default
  components of its item. The log of the server warns once per item.
- A view is neither opened nor closed by a rule.
- A predicate and an acceptance rule run no transaction and change nothing;
  an exception they throw cancels the transaction and reaches its caller. A
  predicate gives the same answer on the client and on the server.
- A stack belongs to the context whose `IItemStacks` created it.
- nStorage keeps no static state: each context has its own table.

## Known limitations

- The access API has no rule by face.
- Replacing the state of a block removes its block data, and destroys its
  inventory, unless the batch sets `PreserveData`.
- A grid destroyed whole closes the inventories of its blocks, and calls no
  handler of `SubscribeDestroyed` for them. Nor does the component
  `nobara.storage.inventory` removed from an entity that stays, whose
  inventory then lasts until the session ends.
- In a session that keeps no world, the inventories of a player who leaves stay
  until the session ends.
- Do not copy the component `nobara.storage.inventory` from an entity to
  another: both would refer to one inventory.
- A change of the free property `Inventory` of a block needs a restart of the
  context.
- A client that changes its access to an inventory has the requests under way
  on it refused.
- The rate of the requests of a client cannot be changed.
- `TransferMode.UpTo` adapts to the slots, not to the acceptance rules: a
  rule accepts or refuses the whole transaction.
- A unique identity is searched in the inventory that receives it and in those
  that the transaction changed before, not in the others.
- After a reload that changes the size of an item, the stacks already in a
  grid keep the cells they cover until they are placed again.
- A reload that changes the default components of an item recomputes the
  effective components of its stacks, but keeps a difference that has become
  equal to the new default.
- A stack read with more items than its maximum keeps them.
- A stack of the placeholder that a client sends stands for nothing: its server
  keeps its own stack rather than the one received.
- On a client, a stack that the server sent without the components of absent
  modules does not compare equal to the stack of the server.
