# Fluids

This page explains how nFluid moves the fluids of its two modes: the rule that
the cells follow in each, why only the cells that may change cost something, and
what the budget of a tick delays.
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

## Volumes

A fluid of the mode `Volume` has no source. What leaves a cell enters another one,
to the unit: a pool that is drained is lower, and a vat with a hole empties.

An update moves the content of one cell, in this order:

1. The cell gives to the cell below all that fits there.
2. When the cell below takes nothing more, the rest is leveled with the cells beside
   it that are less full. The level is a share of the capacity, so a slab in a
   passage does not stop two basins from leveling.
3. When nothing moved, a small amount joins a cell beside it, and
   [residue](glossary.md#residue) alone in its place goes away.

The cells of a chunk are updated from the lowest layer up. A column in the air thus
falls as one, a block per step, without spreading on the way.

There is no pressure: a fluid does not rise in the other branch of a U-shaped tube.

### Residue

Without a limit, a bucket poured on flat ground would become a film without end. So
a fluid enters an empty cell beside it only when both cells keep at least 8 units
out of 255, about 3% of a block. Two cells beside each other that hold less than
that gather into one. An amount under this threshold that touches no cell of its
fluid is removed, and counted in `IFluidSimulation.Balance`.

A cell above a drop is the exception: the fluid enters it whatever the amount, since
it falls next.

The threshold and the integers leave two visible effects. Two cells beside each other
rest when they differ by one unit, so a wide pool may slope by 1/255 of a block per
block. And a vat that emptied through a hole keeps a film of some units on its floor.

### Why it comes to rest

A rule that moves integers back and forth may never end. This one cannot, because
each update sees what the ones before it did, and because each move lowers a sum. A
fall lowers the height of the volume, and a move toward a cell above a drop comes
just before a fall. Any other move aside lowers the squares of the amounts,
which are the smallest when the cells are level, plus a constant for each cell that
holds fluid. The threshold above comes from that constant, and it decides both ways:
a fluid spreads when two cells give the lower sum, and gathers when one does. It
never does both in turn.

Where a volume comes to rest is not unique, unlike a level: it depends on the order
of the updates, and so on the budget. It does not depend on the number of workers.

### Reservoirs

A cell of a reservoir fills the cells that it touches up to its own level, and keeps
its amount. Since it does not change, the cells behind it have nothing to do: a hole
in the side of an ocean wakes the cells around the hole, not the ocean. What falls
into a reservoir, or stands beside it above its level, enters it and is gone.
`IFluidSimulation.Balance` counts both ways.

Two reservoirs at different levels that touch the same volume never come to rest: the
fluid runs from the higher one to the lower one, in the cells between them only.

The mark is part of the cell. Write the cell with it to make a reservoir, and
without it to get an ordinary volume again.

### A block placed in a volume

The volume that no longer fits in the cell goes to the cells around it: below, beside,
then above. When they are full, it goes through the fluid, first straight up, and comes
out at the surface. It also goes through the cells of the other blocks placed at the
same time, so that a large structure pushes out what its middle held.

The search goes through 1,024 cells at most, and each one is an operation of the
budget. What finds no room, such as in a closed pocket, is lost: it is counted, and told
in `FluidChanges.Displaced`. When the search meets a chunk that is not in memory, the
volume waits for a chunk to load, and tries again. It is in no cell meanwhile: a save
does not hold it, and it is lost when the chunk of the block leaves memory first.

### Beside a level

Two fluids never mix. Without a [reaction](#reactions), a volume is a wall for a fluid of the mode `Levels`, and the
other way around. When a volume leaves a cell, the levels around it take the place.

## Reactions

A [fluid reaction](glossary.md#fluid-reaction) says what happens where a fluid touches
another fluid, or a block. The game declares them in
[resources](../reference/formats/fluid-reaction.md); without one, two fluids only compete
for the cells. Two cells touch when they share a face that a fluid crosses: a slab
keeps the fluid above it from the one below.

The update of a cell looks for reactions before anything else:

1. While nothing is written yet, the update notes the cells that a reaction
   changes, and leaves them out of the flow.
2. Once the updates of the tick are done, each cell keeps one reaction: the highest
   priority, then the first identifier. The order of the updates, and of the
   chunks, changes nothing.
3. The next tick applies the results together, on the cells that are still as they
   were: all the blocks in one batch, then the fluids.

The two sides of a contact are cells like the others. A cell of water between two cells of
lava can cool both. When another contact wins one side, the other side still gets its own
result.

What a reaction makes can react in turn, from the next step of the fluid on. A chain
thus takes a step per link, and stays within the budget of the tick, even when it never
ends.

When the game starts, the reactions go into a table by fluid and by block. A fluid
without a reaction pays one look into it per update.

A volume that reacts is neither kept nor lost by the flow: `IFluidSimulation.Balance`
counts what the reactions took, and what they made.

## Blocks that a flow destroys

A fluid that is about to enter the cell of a block with `<DestroyedByFluids>`, such as a
torch, asks for the block to break, and stays out meanwhile. The block breaks in the next
tick, as if a player broke it: a hook may drop its item, or refuse.

- When the block breaks, the fluid enters.
- When a hook refuses, the block holds the fluid back: a fall that lands on it spreads
  aside. nFluid asks again only when something changes around.

Until the block breaks, a fluid does not see a drop there. One that falls on a torch may
thus spread for a step, then fall into the hole: during that step, it may react with
what it touches, or destroy another block. A volume that a placed block pushes out
does not enter such a cell either, and is lost when it finds no other room.

## Active cells

A cell is updated only when something it depends on changed. nFluid keeps, for each
chunk where something runs, a set of [active cells](glossary.md#active-cell), one
bit per cell, so a cell woken twice is updated once. An update that changes nothing
puts the cell to sleep. One that changes it wakes the cells that depend on it: for a
level, the cell below and the four beside it; for a volume, the cell itself, those that
received, the four beside it, and the one above.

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

## The phases of a step

The simulation runs on the server, in the `World` stage of the tick:

1. **Compute.** One job per chunk reads the layer and the blocks, those of the
   chunks around included, and notes what each cell of a level becomes. Nothing is
   written.
2. **Apply.** One job per chunk writes its own cells. The cells to wake on the other
   side of a face go to a queue, which the loop thread hands to the chunks around.
3. **Move the volumes.** One job per chunk updates its volumes in place, and writes
   directly in the chunks that its faces touch. The chunks go in rounds: the lowest
   layer of chunks first, and in a layer, five colors that leave no neighbor in common
   to two chunks of the same round.

The update of a level thus reads the state before the pass, and that of a volume the
state that the last one left. A chunk has one writer at a time. The number of workers
changes neither the end nor the way: each tick is the same with one worker or with
twelve.

## A budget per tick

A dam that breaks wakes thousands of cells. An operation is the update of one cell,
and [`fluid.operationsPerTick`](../../src/nFluid/README.md#configuration) limits
those of a tick. The chunks nearest to the players go first, and the cells that are
left keep their turn for the next tick. A flow late on its viscosity is slower. A
level ends in the same place, and a volume keeps every unit.
`IFluidSimulation.Backlog` tells how late it is.

## Chunks that come and go

A cell may depend on a chunk that is not in memory, such as one at the edge of the
loaded area. Its content is then unknown: it keeps what it holds and waits, at no
cost, until that chunk loads. A volume above a missing chunk does not move at all; one
beside a missing chunk still levels with the cells that are there.

The active cells are not saved. When a chunk loads with fluid, or beside fluid,
nFluid looks once at its cells, and wakes those that run and the empty ones that a
fluid touches. Those at rest go back to sleep at their first update. The others go
on from where the chunk stopped, even when a chunk beside it changed meanwhile. A
mass of sources whose sides are closed wakes nothing, and neither does a flat pool of
a volume, apart from thin edges.

## What a client sees

A client simulates nothing: it could not agree with the server on a flow for long, since
it does not hold every chunk that the flow depends on. It receives the layer, with each
chunk first, then with the cells that changed, some times per second.

A volume that levels moves a few units from cell to cell for a long time, which nobody
sees. The server therefore leaves out a cell that still changes as long as it is close to
what the client has, and sends the exact amount once it stops. The error of a client is
small while a fluid runs, and none when it is at rest.

The order matters more than the delay. A block that takes the place of the water, and the
water that is gone, travel together; what comes after waits its turn behind it. The client
never keeps a cell where the block and the fluid contradict each other. The [module
sheet](../../src/nFluid/README.md#clients) gives the settings, and the traffic of a cave
that is flooded.

## The surface that a client draws

nFluid.Renderer turns the layer of a client into geometry, in the
[layer mesher](glossary.md#layer-mesher) that it gives to nVoxel.Renderer.

**The height at a corner.** The amount of a cell gives the height of its surface: 128 of
255 is half a block in air, and more beside a block that takes a part of the room,
since the collision boxes of the block tell how much room there is at each height. Drawn
flat, each cell would make a step with the next. So the height is computed at the corners:
the mean of the cells around the corner that hold the same fluid, up to four. The cells
without it do not count, or the edge of a pool would sink to nothing. Under a cell of the
same fluid, the corner is at the top of the block, so that a fall joins the pool under it.

**No gap between chunks.** Two cells that share a corner read the same four cells, in
their chunk or in the border of the copy, and compute in whole steps of 1/1024 of a block. They
find the same height, whichever chunk they are in. A corner is lifted only where a block
holds it: over a slab, the surface does not go below the slab.

**What is hidden.** No face is drawn between two cells of the same fluid, nor against an
opaque block that covers it. A lake is thus its surface and nothing else, and where the
surface is flat, still, and evenly lit, its cells join into large rectangles. The surface
and the sides are seen from both sides, since a player may be in the fluid.

**The current.** The texture runs toward the lower cells, and over the edge of a fall; on
the sides of a fall, it runs downward. Nothing is meshed again for that: the vertex holds
its rate, and the shader moves the texture with the time. A thick fluid runs slower. A
surface whose slope is under 1/64 of a block, such as a volume that settles, is still.

**No movement between two updates.** The height changes when an update of the server
arrives, five times per second by default. To blend two heights, each vertex would hold
both and the time of the change, and the two chunks of a border would have to start at the
same time, or the surface would open between them. The updates are close enough, and the
threshold small enough, for the steps to be small.

## The light of a fluid

A fluid may emit light or filter it, with the same free properties as a block. nFluid
gives its cells to nLighting as a [light layer](glossary.md#light-layer): the server and
each client compute the light of the layer that they hold, and nothing is sent. While a
fluid runs, the light of a client is as late as its fluid. At rest, both layers are equal,
and so is the light. [Voxel lighting](voxel-lighting.md#what-is-beside-the-blocks) explains
why a cell counts in full or not at all.

## Fluids made by generation

A generated chunk brings its fluids, and nFluid looks at it as at any chunk that loads.
Nothing has to run for a lake to exist: if its mass is closed, the look wakes nothing,
and the lake costs nothing until a player digs. If a cell is open, it wakes and runs. No
fluid is ever stuck in the air.

A spring is placed to run. A sea and a pool are placed closed. For a sea, this comes from
its shape: every cell over the ground up to one height, as long as no cave opens on it.
For a [pool](glossary.md#fluid-pool), it is
searched. From a drawn origin, the search takes every open cell that touches it, at its
height or lower. If one of them is out of reach, in another fluid, or under the band, the
hollow is open and stays dry, unless the pool may leak: it then starts at its origin, and
runs out through what is open under it. Otherwise, the level goes up by one, and the search goes on,
until the hollow opens or the depth drawn is reached.

A pool that crosses chunks is found by each one of them alone, from the blocks that the
stage before left. All of them see the same blocks, so they find the same cells, and each
fills its own.

Two closed pools never meet halfway. A pool is all the open cells that touch each other up to
its level. So if two of them share a cell, the lower one is inside the higher one, and
giving each cell to the highest pool leaves whole pools only. The order of the chunks
has no part in it, and neither has it for a pool that leaks.
