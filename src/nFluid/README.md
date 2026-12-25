# nFluid

nFluid gives the cells of a grid a fluid beside their block: water, oil, lava,
or any other that a module defines.

## Purpose

nFluid defines the resource type
[`Fluid`](../../docs/reference/formats/fluid.md) and holds the [fluid
layer](../../docs/explanation/glossary.md#fluid-layer): what each cell contains,
up to the [capacity](../../docs/explanation/glossary.md#capacity) that its block
leaves. A module reads, fills, and drains it, and hears what changed. The layer
is saved with the chunks, and sent to the clients with them.

## Status

`experimental`

## Level

<!-- nobara:generated:begin level -->
Platform module, on the client and on the server.
<!-- nobara:generated:end -->

Only the server writes the layer. A client holds a copy of it, and a write there
throws.

## Dependencies

<!-- nobara:generated:begin dependencies -->
| Module | Versions | Kind |
| --- | --- | --- |
| `nobara.blocks` | `^1.0` | Required |
| `nobara.context` | `^1.0` | Required |
| `nobara.game` | `^1.0` | Required |
| `nobara.voxel` | `^1.0` | Required |
<!-- nobara:generated:end -->

## Entry points

On the server, nFluid joins the `Late` stage of the simulation tick with the
system `nobara.fluid.changes`, which tells the changes of the tick.

| Service | Side | Use |
| --- | --- | --- |
| `IFluidRegistry` | Both | The fluids and their tags, from the initialization of the modules that depend on nFluid. |
| `IFluidLayer` | Both | What the cells hold. Writes and notifications on the server only. |

| Type | Use |
| --- | --- |
| `Fluid` | A fluid: mode, viscosity, flow distance, density, appearance, and its resource. |
| `FluidCell` | What a cell holds, in 16 bits: the fluid, an amount from 0 to 255, and whether it is a [source](../../docs/explanation/glossary.md#source) or part of a [reservoir](../../docs/explanation/glossary.md#reservoir). |
| `FluidCapacity` | What a block leaves: the largest amount, and the openings of each face. |
| `FluidWrite` | A cell and its content, for writes in a batch. |
| `FluidChanges`, `DisplacedFluid` | The cells of a chunk that changed during a tick, and the volumes that blocks pushed out. |

### Reading and writing

```csharp
IFluidLayer layer = context.Resolve<IFluidLayer>();
Fluid oil = context.Resolve<IFluidRegistry>().Get("fluid:example.game.oil");

layer.Set(grid, position, new FluidCell(oil, 200));                  // false when it does not fit
int added = layer.Fill(grid, position, oil, 100);                    // 55 in a cell of air
long poured = layer.Fill(grid, positions, oil, 1000);                // the cells in order, each to its capacity
int taken = layer.Drain(grid, position, 30, out Fluid? fluid);
```

- A cell holds one fluid. `Fill` adds nothing to a cell that holds another one,
  and `Set` replaces what is there.
- The writes take effect at once, on the loop thread. An amount above the
  capacity is refused whole by `Set`; `Fill` adds what fits and returns it.
- `Drain` makes a source an ordinary cell, and leaves a cell of a reservoir as it
  is.
- A chunk that is not in memory reads as empty and refuses writes. A grid that
  keeps its chunks, such as a ship, gets the missing chunk at its first fluid,
  within its bounds.
- Every method has a form for one cell and one for many, which behaves as the
  first one for each cell in order.

### Capacity

The capacity of a cell comes from the shape of its block, turned with its
orientation:

- the amount is what the shape states (`ShapeEvaluation.FluidCapacity`), or else
  what its collision boxes leave of the cell, overlaps counted once: 255 in air
  and in a torch, 128 in a slab, 64 in stairs, 0 in a full cube;
- the openings of a face are the cells of a 4 × 4 mask that no collision box
  covers. `FluidCapacity.IsOpenTo` tells whether a fluid crosses between two
  cells: both must be open at the same place. A slab at the bottom of its cell
  is open at the top, half open on its sides, and closed at the bottom.

Two [free properties](../../docs/reference/formats/nof.md#free-properties) of a
block change it, per state if needed:

| Property | Type | Effect |
| --- | --- | --- |
| `<RefusesFluids>` | bool | The cell holds no fluid, whatever the shape leaves. |
| `<DestroyedByFluids>` | bool | A fluid that flows destroys the block. `FluidCapacity.IsDestroyedByFluids` gives it; nothing flows yet. |

### Blocks and fluids

- A block placed in a fluid keeps what fits beside it. The rest leaves the cell:
  for a fluid whose mode is `Volume`, it is listed in `FluidChanges.Displaced`,
  and is lost unless a module puts it elsewhere. For the mode `Levels`, and for
  a reservoir, it is not told.
- A block that breaks leaves its fluid in the cell.
- A block that changes state, such as a door, follows the same rules.
- A split or a merge of grids moves the fluid with the cells, those without a
  block included. In a merge, a block that arrives with a fluid replaces the one of
  the cell; a fluid without a block that meets a block, or another content, does not
  enter. The volumes that find no cell are listed in `FluidChanges.Displaced`, under
  the same conditions. Those that fall outside the bounds of the grid are lost.

### Fluids that no module defines any more

A chunk is written with the identifiers of its fluids, not their indices. A
fluid whose module was removed stays in its cells, with a warning: the registry
gives it an index and `Fluid.IsUnknown`, `IFluidRegistry.TryGet` does not find
it, and the save keeps its identifier until the module comes back.

## Events

Emits no nEvent event. `IFluidLayer.Subscribe` calls a handler on the loop
thread, once per chunk that changed during the tick, in the stage `Late`. What a
handler writes is told on the next tick. A chunk that loads or unloads with its
fluid is not told.

## Configuration

None.

## Resources

| Type | Prefix | Content |
| --- | --- | --- |
| [`Fluid`](../../docs/reference/formats/fluid.md) | `fluid:` | Mode, viscosity, flow distance, density, and appearance. |

## Constraints

- A context holds 63 fluids at most, those that no module defines any more
  included: the type takes 6 of the 16 bits of a cell. A chunk whose fluids would
  go above it cannot be read, blocks included.
- `Fluid.Index` changes when a module is added. Save and send the identifier.
- The layer is the dense channel `nobara.fluid.cells` of nVoxel, which nFluid
  alone writes, [in place](../nVoxel/README.md#channels-written-in-place). A
  write raises `Chunk.ChannelVersion` and not `Chunk.Version`: the chunk is saved
  again, and is neither meshed nor lit again.
- A tick system that writes the layer declares the write access to
  `IVoxelWorlds.ChunkAccess`; one that reads it, the read access. A job may call
  the methods that take a `Chunk`, with the read access.
- A chunk without fluid costs nothing. The first fluid takes 64 KiB in the chunk,
  given back at the end of a tick in which cells were emptied and none is left.
- Reads, writes, and notifications allocate nothing once warm, except for a block
  whose shape depends on its data.
- Time for the 32,768 cells of a chunk, on one thread of a desktop computer,
  median of 1,001 runs:

  | Operation | Time |
  | --- | --- |
  | Write every cell from a job, all of them changed | 0.08 ms |
  | `IFluidLayer.Copy` | 0.05 ms |
  | `IFluidLayer.Set`, cell by cell, with the capacity and the changes | 1.8 ms |
  | Serialize the channel | 0.03 ms |

## Known limitations

- Fluids do not flow, react, or act on what they touch, and nothing draws them.
- A client receives the fluid of a chunk with the chunk. A write that comes later
  reaches it only with the next change of the block of the same cell, or when the
  chunk is sent again.
- Nothing is told on a client.
- A cell loaded from a save keeps its amount when the capacity of its block became
  smaller since.
- A change of the `Fluid` resources while the game runs is refused.
