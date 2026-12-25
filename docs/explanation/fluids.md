# Fluids

This page explains how nFluid moves the fluids of the mode `Levels`: the rule
that every cell follows, why only the cells that may change cost something, and
why the budget of a tick delays a flow without changing where it ends.
The API is in [the nFluid module sheet](../../src/nFluid/README.md).

## Levels

A fluid of the mode `Levels` runs from [sources](glossary.md#source), which never
empty. On flat ground, its level goes down by one with each block, and it stops
after its flow distance. A fluid whose flow distance is 7 has 8 levels: 8 in the
source, 1 in the last cell.

The [fluid layer](glossary.md#fluid-layer) stores no level. A cell holds an amount
from 0 to 255, and the level is a share of the [capacity](glossary.md#capacity)
that the block leaves: a cell of air at level 4 of 8 holds 127, and a slab at the
same level holds 64.

## The rule

What a cell holds is computed from the cells around it. The first line that
applies gives the content:

1. A source, or a cell of a [reservoir](glossary.md#reservoir), keeps what it holds.
2. A cell beside two sources of the same fluid becomes a source, when the bottom
   is closed or when a source of that fluid is below. The fluid may refuse it, with
   [`<FormsSources>`](../reference/formats/fluid.md#content).
3. A cell with a fluid above it is full: the fluid falls into it.
4. A cell takes the highest level of the cells beside it that run toward it, less
   one.
5. Without any of these, the cell is empty.

A fluid crosses a face only where the blocks on both sides leave an opening at the
same place. A cell that no fluid enters, such as a cube, is a wall, and so is the
outside of the bounds of the grid.

Rule 3 comes before rule 4: a fall fills its cells whatever stands beside. When it
reaches the ground, it runs again over its whole flow distance.

Rule 5 is how a flow dries up. Once a source is taken away, the cells that it fed
find nothing higher beside them, and empty one after the other.

### Toward the nearest drop

A cell that has a drop below it does not run aside, unless it is a source, which
does both. Another cell looks for the nearest drop around it: it follows the ways
that the fluid could take, through open faces, up to half the flow distance,
rounded up, and never beyond 4 blocks. It then runs only toward the drops at the
shortest distance, or on every open side when it sees none.

The limit keeps the search small: a cell looks at 41 cells at most. The
directions of a cell depend on the blocks, on the sources, and on the reservoirs,
and not on what runs. Each chunk keeps them until one of these changes.

### Two fluids

Where two fluids reach the same cell, the one that falls wins, then the highest
level, then the denser one. A fluid stops in front of a source of another fluid as
it does in front of a block.

## One end for each world

The rule never reads what the cell itself holds, sources and reservoirs apart, and
a level always goes down from one cell to the next. So no loop of cells feeds
itself, and for given blocks and sources, one state only follows the rule
everywhere. The updates reach it in any order.

The rest of the simulation relies on it: cells can be updated late, chunk by
chunk, or on several threads, and the fluids end in the same place.

There is one exception. A source that forms by rule 2 stays, even when the two
others go away. When two fluids that both form sources compete for one cell, the
first one there keeps it.

## Active cells

A cell is updated only when something it depends on changed. nFluid keeps, for each
chunk where something runs, a set of [active cells](glossary.md#active-cell), one
bit per cell, so a cell woken twice is updated once. An update that changes nothing
puts the cell to sleep. One that changes it wakes the cell below and the four
beside it.

```mermaid
flowchart LR
    B[Block changed] --> W[Cells woken]
    F[Fluid poured or taken] --> W
    L[Chunk loaded] --> W
    W --> U[Update]
    U -->|same content| S[Asleep]
    U -->|other content| N[Neighbors woken]
    N --> U
```

A block that changes may open or close a way to a drop, so it wakes the cells at
the distance where a flow can see it. A block without fluid in its chunk or in the
chunks around it wakes nothing.

A chunk without active cells leaves the list of the simulation and gives its
storage back. A lake at rest costs nothing per tick, whatever its size.

### Viscosity

The viscosity is the number of ticks between two updates of a cell. The steps of a
fluid follow the clock of its dimension, so that all its cells move together: with
a viscosity of 5, water runs one block every 5 ticks. A cell that wakes during a
step waits for the next one.

A dimension whose clock is frozen, and a chunk that is loaded without being active,
do not simulate. Their active cells wait.

## A step in two phases

The simulation runs on the server, in the `World` stage of the tick:

1. **Compute.** One job per chunk reads the layer and the blocks, those of the
   chunks around included, and notes what each cell becomes. Nothing is written.
2. **Apply.** One job per chunk writes its own cells. The cells to wake on the other
   side of a face go to a queue, which the loop thread hands to the chunks around.

Each update thus reads the state before the pass, and a chunk has one writer. The
number of workers changes neither the end nor the way: each tick is the same with
one worker or with twelve.

## A budget per tick

A dam that breaks wakes thousands of cells. An operation is the update of one cell,
and [`fluid.operationsPerTick`](../../src/nFluid/README.md#configuration) limits
those of a tick. The chunks nearest to the players go first, and the cells that are
left keep their turn for the next tick. A flow late on its viscosity is slower, and
ends in the same place. `IFluidSimulation.Backlog` tells how late it is.

## Chunks that come and go

A cell may depend on a chunk that is not in memory, such as one at the edge of the
loaded area. Its content is then unknown: it keeps what it holds and waits, at no
cost, until that chunk loads.

The active cells are not saved. When a chunk loads with fluid, or beside fluid,
nFluid looks once at its cells, and wakes those that run and the empty ones that a
fluid touches. Those at rest go back to sleep at their first update. The others go
on from where the chunk stopped, even when a chunk beside it changed meanwhile. A
mass of sources whose sides are closed wakes nothing.
