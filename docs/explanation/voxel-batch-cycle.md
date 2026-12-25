# The voxel batch cycle

`nVoxel` changes block storage through `IVoxelBatches`. A caller creates a
placement, breaking, or technical `BlockBatch` on the context loop thread and
submits it. The call returns a `VoxelBatchHandle`; the handle is incomplete
until the batch reaches the `World` stage of a simulation tick.

## One batch

The cycle has four boundaries:

1. The caller queues the batch. Reads still see the old chunk state.
2. At the next `World` tick, `Placing` or `Breaking` subscribers inspect the
   batch. A subscriber can remove cells, remove a whole multiblock through its
   shared group, or cancel the batch.
3. Remaining cells are grouped by grid and chunk, then applied in jobs. One
   `VoxelBatchNotification` is sent for each touched chunk. Replaced block data
   and dense channels are detached unless the batch sets `PreserveData` for a
   technical copy such as a split or merge.
4. `Placed` or `Broken` runs after storage is visible. Direct neighbors are
   queued for the next tick, and the handle is marked complete.

A batch that still waits when the world session ends is dropped, since the
grids it would change go with the session: it runs no hook, and its handle
never completes. The provisional changes are forgotten at the same time.

On a client connected to a server, the actions on the grids the server
decides do not follow these steps: they are sent to the server and shown
ahead as provisional changes, without the action hooks; see [Provisional
changes](../../src/nVoxel/README.md#provisional-changes).

Technical batches skip action hooks but still update storage, notifications,
and neighbor queues. They carry their `BlockCause`, so persistence and network
modules can distinguish generation, split, and merge work without inventing a
second storage path.

## Writing the metadata of a cell

`WriteMetadata` queues writes of block data and dense channels on cells that
keep their block. It is a technical batch: it applies at the next `World` tick
without hooks, in the order of the writes, one chunk at a time on the loop
thread. A write that leaves a value as it was is skipped, and a chunk with no
value changed sends no notification. Each chunk that changed gets one ordinary
notification, with `DataChanged` set, the same old and new state, and the
values removed by a `RemoveData` in `RemovedData`; the cause and the actor of
the call travel with it. A write to a chunk that is not in memory is dropped.

A module that changes thousands of cells per tick writes its dense channel outside
the batches, in jobs, and tells the changes itself: see [channels written in
place](../../src/nVoxel/README.md#channels-written-in-place).

## Notifications and neighbors

Notifications are per chunk and per batch, with changes ordered by local chunk
index, and carry the cause and the actor of the batch. A change carries
the old state, the new state, whether metadata changed, and the block data detached from the old cell;
`HasRemovedData` tells whether any change of the notification has such data, so that a handler that only
follows block data skips the others, such as those of the chunks that load. A subscription can select a
block type, a tag, or a data type for the detached values.

Neighbor hooks run after the storage pass. The handler receives the current
state of the block being told and the old and new state of the direct neighbor
that changed. A batch submitted by that handler is included in the following
batch pass, never in the pass currently being processed; this prevents a
single edit from recursively walking the world in one tick.

## The chunks that load

The content that a provider produced enters the world as a technical batch of
cause `generation`, at its place in the order of batches. What reads no shared
state was done in the job of the provider: the palette, its packed indices,
and the highest opaque block of each column. The loop thread copies the
storage, merges the heights, and sends the notification, so the cost of a
chunk on that thread barely depends on its blocks, except in the handlers that
read each change, and for the heights of a chunk that holds a block whose data
tells whether it is opaque: the loop thread reads those.

At most `voxel.chunksPerTick` chunks apply per tick. The unit is a number of
chunks rather than a time, so the bound does not change with the speed or the
load of the machine. The results that wait keep their chunks loading, so a batch
that writes in one of them waits too, and applies at the tick after the chunk
entered the world.

`VoxelBatchNotification.Changes` lists the blocks of such a chunk without
copying them: it reads the buffers of the production, which serve another
chunk once every handler was told. A handler copies the changes it keeps;
reading one after it returned may throw `InvalidOperationException`. The changes
of the other causes can be kept.

## Placement and grid moves

`Place` expands every multiblock footprint and validates all target cells
before queueing, so a partial placement cannot become visible. `Break` resolves
the multiblock origin from any selected part and removes the complete
footprint.

`IVoxelWorlds.Split` and `Merge` use technical batches. Split moves complete
multiblocks and their metadata to a new grid. Merge rotates block states and
rotatable block data by zero to three quarter turns, applies an offset, rejects
occupied destinations, and destroys the absorbed grid after its removal batch
completes. The dense channels of the cells of air follow too: those that the split
selects, and all those of the grid that a merge absorbs. A target cell that has a
block, or a value of its own, keeps it.

The item usage handler supplied by nVoxel turns a placeable block item into a
`Place` request on the face adjacent to the targeted block. If the block has
an orientation property, the face selects its matching orientation value. A
block with `horizontal` orientations placed on a top or bottom face, such as
a furnace on the ground, has no matching value: when the target carries the
direction of the ray (`UseTarget.OnBlock` with a direction), the block faces
the actor, turned toward the nearest horizontal direction opposite to the
ray in the frame of the grid; without it, the block keeps the state of its
item.
When a cell of the block is outside the bounds of the grid or does not hold
air, the handler returns `Pass` instead of submitting the request, so
`UseItem` reports that nothing handled the use and the game goes on. `Place`
called directly still throws for such a cell: game code checks the cells
before it places a block.
