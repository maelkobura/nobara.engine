# Remove a module from an existing world

This guide takes a module out of a distribution whose players already have
worlds, and tells what becomes of what the module put in them. The example is a
fictional farming game that drops its module `example.orchard`, which defines
the block `block:example.orchard.press` and the item `item:example.orchard.cider`.

Prerequisites:

- a server that saves its worlds: see [Save a world from a game
  module](save-a-world-from-a-game-module.md);
- no other module of the distribution that requires the one to remove.

## 1. Duplicate the world

Nothing is lost as long as nobody touches what the module left. Players do touch
it: keep a copy of the world made with the module.

```csharp
await saves.Duplicate("Valley", "Valley with orchard");
```

## 2. Remove the module and open the world

Remove the module from the distribution, build it, and open the world as usual.
The log names what is missing:

```text
World 'Valley' was saved with module 'example.orchard' 1.4.0, which is absent: its data stays in the save, unused, until the module is back.
World 'Valley' holds 'block:example.orchard.press', which no module defines (12 cells so far): placeholders stand for it, and the save keeps it until they are broken.
A save holds 'item:example.orchard.cider', which no module defines: placeholders stand for its stacks, and the save keeps them until its module is back.
```

The first line comes when the world opens. The others come once per block or
item, when the first chunk, grid, or stack that holds it loads: play through the
world, or load its chunks, to find them all. The totals are in the log when the
world closes.

## 3. Know what players see

| Saved by the module | In the game | In the save |
| --- | --- | --- |
| A block | A [placeholder block](../explanation/glossary.md#placeholder-block): a magenta and black cube, solid, without behavior. It breaks like another block and drops nothing. | The block, its state, its block data, and its scheduled ticks, until it is broken or replaced. |
| A stack of an item | A [placeholder item](../explanation/glossary.md#placeholder-item) with the same quantity. It moves and splits, and merges with nothing. | The item, its quantity, and its components. |
| A component of an entity, a section, a dense channel | Nothing. | An [orphan section](../explanation/glossary.md#orphan-section), written again unchanged. |

Clients receive placeholders, never what they stand for.

The same happens on a smaller scale when a module stays and one of its blocks
loses a state property, or a value of one: the block shows its closest state,
and the save keeps the former one until the state of the block changes.

## 4. Bring the module back, or not

Add the module again and open the world: the blocks, the stacks, and the
components are there as they were, except what players broke or replaced
meanwhile. A scheduled tick that came due while the module was absent runs once
its chunk is active.

To clear the remains for good, break the placeholders. Nothing removes them on
its own.

## Limits

- A block or an item that was renamed is not found under its new name: the world
  keeps the former identifier, behind a placeholder.
- Each cell of a multi-block is a placeholder of its own. Breaking one cell
  leaves the others, and the multi-block comes back incomplete.
- An entity whose definition was in the module keeps its persistent components
  that other modules define, without the rest of its definition.
- What the game sets on a placeholder item is not saved.
- The scheduled ticks of a placeholder are lost when a cut or a merge of grids
  moves it.
