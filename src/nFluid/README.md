# nFluid

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="logo.png">
  <img alt="nFluid" src="logo-light.png" width="205">
</picture>

nFluid gives the cells of a grid a fluid beside their block: water, oil, lava,
or any other that a module defines.

## Purpose

nFluid defines the resource type
[`Fluid`](https://github.com/NobaraEngine/docs/blob/main/reference/formats/fluid.md) and holds the [fluid
layer](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#fluid-layer): what each cell contains,
up to the [capacity](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#capacity) that its block
leaves. A module reads, fills, and drains it, and hears what changed. The layer
is saved with the chunks, sent to the clients with them, and kept up to date there.

On the server, nFluid moves the fluids of the terrain. Those of the mode `Levels`
fall, run toward the nearest drop, and dry up without their source. Those of the
mode `Volume` fall and level, and keep every unit.
Fluids react with each other and with blocks, as the
[`FluidReaction`](https://github.com/NobaraEngine/docs/blob/main/reference/formats/fluid-reaction.md) resources say, and
sweep away the blocks that they destroy.
[Fluids](https://github.com/NobaraEngine/docs/blob/main/explanation/fluids.md) explains these rules and their cost.

With nLighting, a fluid may [emit light and filter it](#light). With nPhysics, it
[lifts, slows, and carries](#bodies-in-a-fluid) the bodies and the characters in it.

The client extension nFluid.Renderer draws the fluids.

## Status

`experimental`

## Level

<!-- nobara:generated:begin level -->
Platform module, on the client and on the server.
<!-- nobara:generated:end -->

Only the server writes the layer. A client holds a copy of it, and a write there
throws.

The extension `nobara.fluid.world` places fluids while a world is generated:

<!-- nobara:generated:begin level nobara.fluid.world -->
Platform module, on the client and on the server.
<!-- nobara:generated:end -->

The extension `nobara.fluid.renderer` draws the fluids:

<!-- nobara:generated:begin level nobara.fluid.renderer -->
Platform module, on the client.
<!-- nobara:generated:end -->

## Dependencies

<!-- nobara:generated:begin dependencies -->
| Module | Versions | Kind |
| --- | --- | --- |
| `nobara.blocks` | `^1.0` | Required |
| `nobara.context` | `^1.0` | Required |
| `nobara.game` | `^1.0` | Required |
| `nobara.voxel` | `^1.0` | Required |
| `nobara.debug` | `^1.0` | Optional |
| `nobara.graphics` | `^1.0` | Optional |
| `nobara.lighting` | `^1.0` | Optional |
| `nobara.network` | `^1.0` | Optional |
| `nobara.network.voxel` | `^1.0` | Optional |
| `nobara.physics` | `^1.0` | Optional |
| `nobara.renderer` | `^1.0` | Optional |
<!-- nobara:generated:end -->

Those of the extension `nobara.fluid.world`:

<!-- nobara:generated:begin dependencies nobara.fluid.world -->
| Module | Versions | Kind |
| --- | --- | --- |
| `nobara.blocks` | `^1.0` | Required |
| `nobara.fluid` | `^1.0` | Required |
| `nobara.voxel` | `^1.0` | Required |
| `nobara.world` | `^1.0` | Required |
<!-- nobara:generated:end -->

Those of the extension `nobara.fluid.renderer`:

<!-- nobara:generated:begin dependencies nobara.fluid.renderer -->
| Module | Versions | Kind |
| --- | --- | --- |
| `nobara.blocks` | `^1.0` | Required |
| `nobara.fluid` | `^1.0` | Required |
| `nobara.renderer` | `^1.0` | Required |
| `nobara.voxel` | `^1.0` | Required |
| `nobara.voxel.renderer` | `^1.0` | Required |
| `nobara.world` | `^1.0` | Optional |
<!-- nobara:generated:end -->

## Entry points

On the server, nFluid joins the simulation tick with three systems:

- `nobara.fluid.blocks`, in the stage `World`, before `nobara.voxel.batches`, submits
  the blocks that the last tick decided to change;
- `nobara.fluid.flow`, in the stage `World`, after `nobara.voxel.random_ticks`, moves
  the fluids;
- `nobara.fluid.changes`, in the stage `Late`, tells the changes of the tick, before
  `nobara.lighting.propagation`.

A client has the last one, and `nobara.fluid.settled`, in the stage `World` after
`nobara.voxel.batches`, which shows again the fluid of a cell once the server
answered the request of a block there.

| Service | Side | Use |
| --- | --- | --- |
| `IFluidRegistry` | Both | The fluids and their tags, from the initialization of the modules that depend on nFluid. |
| `IFluidReactions` | Both | The reactions. A module may add some while it initializes. |
| `IFluidLayer` | Both | What the cells hold. Writes on the server only. |
| `IFluidSimulation` | Both | The active cells, the delay on the budget, the balance of the volumes, and the directions of a flow. All but the last are zero on a client. |

| Type | Use |
| --- | --- |
| `Fluid` | A fluid: mode, viscosity, flow distance, forming of sources, density, drag, current, appearance, and its resource. |
| `FluidReaction`, `FluidReactionResult` | A reaction: the fluid, what it touches, its conditions, its priority, and what both cells become. |
| `FluidCell` | What a cell holds, in 16 bits: the fluid, an amount from 0 to 255, and whether it is a [source](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#source) or part of a [reservoir](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#reservoir). |
| `FluidCapacity` | What a block leaves: the largest amount, and the openings of each face. |
| `FluidWrite` | A cell and its content, for writes in a batch. |
| `FluidActivity`, `FluidBacklog` | The cells that the simulation follows, and how late it is on its budget. |
| `FluidBalance` | The volume that left the cells or entered them: residue, volume lost to blocks, and what reservoirs and reactions gave and took. |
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
- `IFluidLayer.SetContent` gives its fluid to a chunk that a provider makes, before it
  enters the world. It is for any thread, as is `GetCapacity` of the state of a block.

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

Two [free properties](https://github.com/NobaraEngine/docs/blob/main/reference/formats/nof.md#free-properties) of a
block change it, per state if needed:

| Property | Type | Effect |
| --- | --- | --- |
| `<RefusesFluids>` | bool | The cell holds no fluid, whatever the shape leaves. |
| `<DestroyedByFluids>` | bool | A fluid that flows [destroys the block](#blocks-that-fluids-destroy). `FluidCapacity.IsDestroyedByFluids` gives it. |

### Simulation

Pour a source, and the fluid runs; take it away, and the flow dries up. Nothing
has to be called: a write to the layer, a change of a block, and a chunk that
loads wake the cells around.

```csharp
IFluidSimulation simulation = context.Resolve<IFluidSimulation>();
int full = layer.GetCapacity(terrain, position).Amount;
layer.Set(terrain, position, new FluidCell(water, full, isSource: true));

bool isAtRest = simulation.Activity.Chunks == 0;                     // false: the water starts at the next tick
ulong delay = simulation.Backlog.OldestTicks;                        // 0 within the budget
int faces = simulation.GetDirections(terrain, position);             // a bit per BlockFace
```

- Only the terrain is simulated. The fluid of another grid stays where it is.
- A chunk runs its fluids when a ticket makes it active, and at the
  `voxel.reducedTickInterval` when it is active at a reduced rate.
- A cell of the mode `Levels` is computed from its neighbors: an amount written
  there without a source goes away at the next step.
- A volume that is written stays, and moves on. The sum of the cells changes only by
  `IFluidSimulation.Balance` and by the writes of the modules.
- `Fill` with less than 8 units on dry ground leaves [residue](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#residue),
  which goes away at the next step. Pour larger amounts.
- Mark a cell with `FluidCell.WithReservoir` and write it to make a
  [reservoir](https://github.com/NobaraEngine/docs/blob/main/explanation/fluids.md#reservoirs) or to end it.
- `GetDirections` is for the mode `Levels`: it gives 0 for a volume.
- The changes of a flow are told by `IFluidLayer.Subscribe`, as the others are.

### Light

With nLighting active, nFluid gives it the fluids whose resource has one of the free
properties of a block: `<LightEmission>` and `<LightFilter>`, [written the same
way](../nLighting/README.md#resources). Lava lights its cave, and the bottom of a lake is
darker than its shore. Each context does it for its own layer, server or client.

- A cell counts in full from an amount of 8, the least that a volume at rest leaves in a
  cell of air, and not at all below. A flow whose amounts vary starts no propagation: only a
  cell that crosses that amount, or gets another fluid, does.
- A filter that takes something from every component dims the sky from the surface down:
  the filter alone, once per cell. With `<LightFilter>1</LightFilter>`, the sky is 14
  in the first cell of water, 13 in the next, and none from the fifteenth on. A darker
  water takes a stronger filter.
- Without such a fluid, nFluid adds nothing to the light, and its cost is none.

### Bodies in a fluid

With nPhysics active, nFluid is a [provider of
medium](../nPhysics/README.md#providers-of-medium): nPhysics asks it what fills a point or
a box, and moves the bodies and the characters accordingly. Nothing has to be called, and
each context answers from its own layer, server or client.

- A cell is filled from its bottom, to its amount out of its capacity: 102 units in a cell
  of air stand 0.4 block high.
- The density and the drag are the `<Density>` and the `<Drag>` of the
  [`Fluid`](https://github.com/NobaraEngine/docs/blob/main/reference/formats/fluid.md#content). Two fluids in a box count by
  their volumes there.
- Down a box, the immersed part is exact. Across, it is exact up to 4 cells on an axis; a
  larger box is read in 4 columns along it, so its cost stays bounded.
- The current runs toward the lower cells, over the edge of a fall, and down inside a fall.
  At its strongest, it is the `<Current>` of the fluid times the speed at which the fluid
  spreads: by default a half, 3 blocks per second for a viscosity of 5 at 30 ticks per
  second. It weakens where the surface slopes by less than an eighth of a block, and a
  surface that is flat to about a unit per cell has none.
- Each column of a box has the current of its highest cell of fluid.

`IPhysicsSystem.TrySampleMedium` and `TrySampleMediumBox` give a module the same answers; the
tick system that calls them declares the read of `IVoxelWorlds.ChunkAccess`.

### Reactions

The [`FluidReaction`](https://github.com/NobaraEngine/docs/blob/main/reference/formats/fluid-reaction.md) resources of every
module are there without a call: see [make two fluids
react](https://github.com/NobaraEngine/docs/blob/main/guides/make-two-fluids-react.md). A module that computes a reaction registers it while it
initializes, before nFluid starts:

```csharp
IFluidRegistry fluids = context.Resolve<IFluidRegistry>();
context.Resolve<IFluidReactions>().Register(context, new FluidReaction("example.game.burns", fluids.Get("fluid:example.game.oil"), fluids.Get("fluid:example.game.lava"))
{
    Result = FluidReactionResult.Empty,
    Priority = 1,
});
```

- The reactions happen in the terrain, in the active chunks, at the tick that
  follows the contact.
- The blocks of a tick change in one technical batch of cause `BlockCause.Fluid`: no hook
  runs, and nothing is dropped. `IVoxelBatches.Subscribe` tells it, and so does a client
  that receives it.
- A write that puts two fluids beside each other wakes them, and so does the load of a
  chunk.

### Blocks that fluids destroy

A fluid that would enter the cell of a block with `<DestroyedByFluids>` breaks it first,
with an action batch of cause `BlockCause.Fluid`, without an actor. The hooks `Breaking`
and `Broken` of nBlocks run as for a player:

- a handler of `Broken` drops the item;
- a handler of `Breaking` that cancels the batch, or takes the block out of it, keeps
  the block. The fluid stays out, and asks again only when something changes around.

The blocks that the fluids of a tick reach are in the same batch, wherever they are. To keep
one, take it out with `Remove`: `Cancel` keeps them all. A block of several cells breaks whole.

### Fluids in a generated world

The extension `nobara.fluid.world` lets the [generation
stages](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#generation-stage) of
[nWorld](../nWorld/README.md) write fluids in `FluidGeneration.Cells`, which enter the
world with the blocks. On the server, `IFluidGeneration` creates the tools. All of them
fill a cell up to its capacity, with sources for a fluid of the mode `Levels`, or with a
reservoir when it is asked:

| Tool | Use |
| --- | --- |
| `FluidFill.FillUnder` | Fills every cell up to a height, or only those over the ground: a sea. |
| `FluidFill.TryPlace` | Fills one cell: a spring, which runs once its chunk is loaded. |
| `FluidPools` | Fills closed hollows: lakes on the ground, [pools](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#fluid-pool) on the floor of the caves. |

[Add a lake to a generator](https://github.com/NobaraEngine/docs/blob/main/guides/add-a-lake-to-a-generator.md) uses them, and
[fluids](https://github.com/NobaraEngine/docs/blob/main/explanation/fluids.md#fluids-made-by-generation) explains why what
they place is at rest. The generator [Heightmap](https://github.com/NobaraEngine/nobara.heightmap/blob/main/src/Heightmap/README.md#sea-lakes-and-pockets)
has a sea, lakes, and pockets as resources.

- A tool is immutable: any thread uses it. Create it with the stage.
- A block that fluids destroy, such as a flower, is taken away where a fluid is placed.
  One of several cells stays, in a dry cell.
- The fluid stays inside the band of the generator.
- What a later stage puts in a cell cuts its fluid. A later stage that opens a wall lets
  the fluid run once the chunk is loaded.

### Clients

With nNetwork.Voxel, a client holds the layer of its server and simulates nothing. It
reads it with the same `IFluidLayer`, and `Subscribe` tells it each chunk that changed.

- A chunk arrives with its fluid. The difference of a block carries the fluid of its
  cell, so a block and what it leaves of the fluid change together.
- The other changes go in [updates](../nNetwork/README.md#chunk-updates) named
  `fluid.cells`, `fluid.updatesPerSecond` times per second, to the clients that hold the
  chunk. An update has the cells that changed since the last one, in their last state:
  their list, or the whole layer of the chunk when that is shorter once compressed.
- While a cell still changes, it is left out as long as its fluid is the same and its
  amount differs from the one sent by less than `fluid.updateThreshold`. A cell that
  stopped for the time between two updates is sent as it is. The layer of a client is thus
  the one of the server, unit by unit, once the fluids are at rest.
- An update applies after the differences of blocks that the server sent before it, so
  an older block never replaces a newer fluid.
- Each client has a budget, `fluid.updateRate`. The nearest chunks go first, and the
  others keep their cells for a later update. Each time a chunk waits, it counts as one
  chunk nearer, so none waits forever.
- A block that a player places in a fluid shows at once, and its cell then shows only
  what the block leaves of the fluid. What the server sends for the cell meanwhile is kept
  aside, and shown again if the server refuses the block.

`INetworkChunks.TryGetUpdateStatistics("fluid.cells", connection, out …)` counts the
updates and their bytes on both sides.

### Drawing

nFluid.Renderer has no service and no key: with it in the distribution, a client draws the
fluids of every grid. [Fluids](https://github.com/NobaraEngine/docs/blob/main/explanation/fluids.md#the-surface-that-a-client-draws)
explains the surface, its smoothing, and its current.

| What | From |
| --- | --- |
| Texture | `<Appearance texture="…">` of the [`Fluid`](https://github.com/NobaraEngine/docs/blob/main/reference/formats/fluid.md#appearance), or the checker of a missing block, as for a fluid that no module defines. |
| Opacity | The alpha of the texture. The fluid is drawn with the transparent faces of the chunks when a texel is not opaque, and with the opaque ones otherwise, such as lava. |
| Color | `<Appearance color="…">`, or the color of the biome for a fluid with the property `<RenderBiomeTint>` when nWorld is there. The colors count in the [palette of tints](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#palette-of-tints). |
| Light | The light of the cell. |
| Rate of the texture | Near 5 / viscosity times per second, among 1/8, 1/4, 1/2, 1, 2, 4, and 8. |

The changes of a chunk mesh it again once per tick that brings some, so at the cadence of
the updates, after the blocks that a player changed. Another renderer of fluids reads the
channel of the layer, `IFluidLayer.Channel`, with a [layer mesher of its
own](https://github.com/NobaraEngine/docs/blob/main/guides/draw-a-layer-of-the-chunks.md).

### Debug window

With nDebug and nNetwork, a client has the window "Fluids": the active cells, the
cells that wait for a chunk, the operations and the time of the busiest tick, the
delay, and the most active chunks. It also shows the volume in the chunks in memory of the
dimension of the player, the residue removed, the volume lost to blocks, and the cells of
reservoirs with what they gave and took. With nRenderer, it draws the amounts and the
directions of the 2,048 nearest cells, up to 12 blocks around the player. The
server computes these values and sends them only while the window is open, and only
in [development mode](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#development-mode).

### Blocks and fluids

- A block placed in a fluid keeps what fits beside it. The rest leaves the cell:
  for a fluid whose mode is `Volume`, the simulation puts it [in the cells
  around](https://github.com/NobaraEngine/docs/blob/main/explanation/fluids.md#a-block-placed-in-a-volume). What finds
  no room is listed in `FluidChanges.Displaced`, and is lost unless a module puts it
  elsewhere. In a grid that is not the terrain, all of it is listed. For the mode
  `Levels`, and for a reservoir, it is not told.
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
fluid is not told. On a client, the changes are those that the server sent, and a chunk
that is received again while it is in memory is told as a whole.

## Configuration

<!-- nobara:generated:begin configuration -->
| Key | Scope | Type | Default | Values | Side |
| --- | --- | --- | --- | --- | --- |
| `fluid.operationsPerTick` | distribution | int | `16384` | 1024 to … | both |
| `fluid.updateRate` | distribution | int | `64` | 1 to 1048576 | server |
| `fluid.updateThreshold` | distribution | int | `8` | 1 to 255 | server |
| `fluid.updatesPerSecond` | distribution | int | `5` | 1 to 30 | server |
<!-- nobara:generated:end -->

| Key | Effect |
| --- | --- |
| `fluid.operationsPerTick` | The updates of cells that the simulation may do in a tick. The nearest chunks to the players go first, and the rest waits for the next tick. |
| `fluid.updatesPerSecond` | How often a server sends the changes of the fluids, rounded to a whole number of ticks. More is smoother, and sends more. |
| `fluid.updateThreshold` | The change of amount, out of 255, from which a cell that still changes is sent again. 1 sends every change. |
| `fluid.updateRate` | The rate of these updates to a client, in KiB per second. What is left waits, the nearest chunks to the client first. |

## Resources

| Type | Prefix | Content |
| --- | --- | --- |
| [`Fluid`](https://github.com/NobaraEngine/docs/blob/main/reference/formats/fluid.md) | `fluid:` | Mode, viscosity, flow distance, forming of sources, density, drag, current, and appearance. |
| [`FluidReaction`](https://github.com/NobaraEngine/docs/blob/main/reference/formats/fluid-reaction.md) | `fluidreaction:` | A fluid, what it touches, conditions, priority, and what both cells become. |

## Constraints

- A context holds 63 fluids at most, those that no module defines any more
  included: the type takes 6 of the 16 bits of a cell. A chunk whose fluids would
  go above it cannot be read, blocks included.
- `Fluid.Index` changes when a module is added. Save and send the identifier.
- The layer is the dense channel `nobara.fluid.cells` of nVoxel, which nFluid
  alone writes, [in place](../nVoxel/README.md#channels-written-in-place). A
  write raises `Chunk.ChannelVersion` and not `Chunk.Version`: the chunk is saved
  again, and is neither meshed nor lit again for that. What follows the fluids
  subscribes to the changes that nFluid tells.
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

- Time for 100,000 updates of cells in a world of 9 × 9 chunks, on a desktop
  computer with 12 threads, once warm:

  | Operation | One worker | Every worker |
  | --- | --- | --- |
  | Sources poured on flat ground and from 20 blocks high | 32 ms | 18 ms |
  | The same flows, without their sources | 22 ms | 13 ms |
  | Blocks changed among flows, directions computed again | 38 ms | 22 ms |
  | Volumes poured on flat ground from 10 blocks high | 20 ms | 13 ms |
  | Columns of 40 blocks of volume that fall and spread | 21 ms | 16 ms |

  The first line takes 4 ms more with one worker when the fluid has reactions, with a
  fluid or with a block, and none of them happens.

  A cave of 10,000 cells into which a volume is poured for 4,000 ticks comes to rest
  1,210 ticks later. A tick takes 0.8 ms on average, 14 ms at most, without a limit on
  the budget.

  A tick that uses the whole default budget takes 5 ms with one worker, 2 to 3 ms
  with every one. The look at a chunk that loads with fluid takes 0.05 ms, and counts for
  256 operations.
- In a generated world of the generator Heightmap, on one thread of a desktop computer,
  a sea takes about 0.1 ms per chunk. Eight attempts at a lake per area of 32 × 32 blocks,
  or four at a pocket per cube of 32 blocks, take 0.4 to 0.6 ms, part of it for the chunks
  around.
- A chunk without active cells costs nothing. One where a fluid runs takes 80 KiB on
  the server, 12 KiB more in a context with a fluid of the mode `Volume`, and the room
  of its writes. They come from a pool, until the chunk is at rest. A flow allocates
  nothing once warm.

- A cave of 10,000 cells that is flooded, as one client receives it, through no more than
  the chunks that hold it. A volume enters through 20 holes in the roof for a minute; a
  fluid of the mode `Levels` fills every cell in two seconds. "Error" is the mean
  difference between the amounts of the server and of the client while it runs:

  | Fluid, updates per second, threshold | Mean | Worst second | Error |
  | --- | --- | --- | --- |
  | `Volume`, 2, 8 | 6.4 KiB/s | 8.0 KiB/s | 4.0 |
  | `Volume`, 5, 1 | 17.3 KiB/s | 22.4 KiB/s | 4.4 |
  | `Volume`, 5, 8 (default) | 13.3 KiB/s | 16.1 KiB/s | 4.4 |
  | `Volume`, 5, 16 | 9.5 KiB/s | 12.7 KiB/s | 5.0 |
  | `Volume`, 10, 8 | 25.1 KiB/s | 30.1 KiB/s | 3.0 |
  | `Levels`, 2, 8 | 0.7 KiB/s | 0.8 KiB/s | 9.4 |
  | `Levels`, 5, 8 (default) | 2.4 KiB/s | 2.6 KiB/s | 8.0 |
  | `Levels`, 10, 8 | 3.4 KiB/s | 4.0 KiB/s | 5.2 |

- The light, in a release build on a desktop computer with 12 threads. Lava falls from 49
  sources, and lights 22 ticks until it holds 9,000 cells. A volume is poured in 25 places
  for 400 ticks, and runs for 800 more, 13,000 cells in the end. The peak of the volume that
  emits is the one of a warm process: the first runs reach 13 ms while methods compile.

  | Fluid, property | Operations of propagation | Time of the light, in all | Most in a tick |
  | --- | --- | --- | --- |
  | Lava, emission 14 | 1,011,000 | 34 ms in 22 ticks | 3.3 ms |
  | Lava, filter 1 | 100,000 | 8 ms in 21 ticks | 0.7 ms |
  | Volume, emission 14 | 1,545,000 | 250 ms in 1,190 ticks | 1.9 ms |
  | Volume, filter 1 | 231,000 | 266 ms in 1,190 ticks | 0.5 ms |

  A chunk of a sea that loads takes about 0.09 ms more with a filter.
- What nPhysics asks, in still water, in a release build on a desktop computer. It allocates
  nothing, except for a block whose shape depends on its data:

  | Question | Time |
  | --- | --- |
  | A point | 0.2 µs |
  | A box of 1 block a side, in one cell or across eight | 0.5 to 0.8 µs |
  | A box of 4 blocks a side | 4 µs |
  | A box of 16 blocks a side | 10 µs |
  | A box of 4 blocks a side in chunks without fluid | 0.15 µs |

- A server keeps 80 KiB, and the last messages, per chunk whose fluid changes and that a
  client holds, until ten updates after the last change: two seconds by default. They come from a pool, and sending and applying the
  updates allocate nothing once warm.

## Known limitations

- The fluid of a grid that is not the terrain does nothing to the bodies and the characters.
- For nPhysics, the fluid of a cell takes its whole width: the boxes of its block are not
  taken away, and a slab whose room is full counts as a full cell.
- The amounts that a client holds differ from those of its server while a fluid runs, so the
  movement of a player in it may be corrected.
- A block does not react with the fluid of its own cell, such as a slab in water, and
  a block of several cells does not react at all.
- A volume has no pressure: it does not rise in the other branch of a U-shaped tube.
- A volume crosses a face that is open anywhere, whatever its height: a slab at the
  bottom of its cell does not hold back a shallow pool.
- A volume between two reservoirs at different levels runs without end.
- A volume that a block pushed out and that waits for a chunk to load is not saved.
- A pool of a volume may keep a slope of one unit per block, and more through blocks
  that leave little room.
- The fluids of a grid that is not the terrain do not move.
- When a terrain keeps its chunks, a flow does not enter a chunk that does not exist:
  it waits at its edge.
- After `IChunkLoading.Reload` replaced the content of a chunk on a server, a flow
  that turned toward it in another chunk may keep its way until something wakes it.
  A reload that changes the fluid and no block wakes nothing, and the clients that hold
  the chunk are not told. The light does not follow it either.
- A client receives the fluid of a grid that is not the terrain with its chunks. A
  write that comes later reaches it only with the next change of the block of the same
  cell, or when the chunk is sent again.
- A client shows the amounts as they arrive, without a movement between two updates.
- A cell loaded from a save keeps its amount when the capacity of its block became
  smaller since.
- What a reaction or a break decided in the last tick is not saved. The load of the chunk
  finds the contacts again, except a block to destroy placed in a source or in a volume at
  rest, and a contact across two chunks of which only one was unloaded.
- A block of several cells whose other cells are in a chunk that is not in memory does not
  break. The load of that chunk does not always ask again.
- A result of the last tick does not see the batches already waiting for this one. When a
  player breaks a torch in the tick in which a fluid takes it, `Broken` runs twice; a block
  that a player places in a cell about to react is replaced.
- `FluidPools` digs nothing: without a closed hollow, there is no lake. It looks at 15
  blocks on each side of the origin at most, and a larger hollow stays dry.
- A generated fluid that reacts with the blocks or with a fluid beside it does so once its
  chunk is loaded: such a world is not at rest.
- A plant of several cells under a generated sea is destroyed once its chunk is loaded:
  the fluid around it runs into its cells then.
- `FluidPools` keeps pools from touching a fluid that an earlier stage placed, not from
  the one that a later stage adds.
- A change of the `Fluid` and `FluidReaction` resources while the game runs is refused.

nFluid.Renderer:

- Nothing changes in the image when the camera is under a surface: `<Fog>` is not drawn.
- The texture of a fluid is one image that moves. It has no frames of its own, and two
  cells whose currents differ show a seam between their textures.
- Two neighboring chunks whose remeshes end at different frames show a gap between them
  until both are drawn, as high as the change at their border.
- The surface crosses the shape of the block of its cell. In a block whose capacity depends
  on its data, the height is the one of air.
- Two cells of a fluid on both sides of a closed door count as one surface.
- A surface that slopes, or that flows, is one quad per cell; so are the sides.
