# nVoxel

nVoxel stores voxel worlds in dimensions, ECS-backed grids, resident 32³ chunks, compact palettes, and extensible block metadata. Its client extension nVoxel.Renderer meshes the chunks into the chunk geometry of [nRenderer](../nRenderer/README.md).

The reasons for the design of the meshing are in [the meshing of chunks](../../docs/explanation/chunk-meshing.md).

## Purpose

nVoxel owns the dimensions of a context and stores the terrain and other voxel grids of each world session. It also applies block batches at the World tick, expands multiblocks, reports chunk notifications, and exposes split/merge operations. It loads chunks through tickets and a chain of chunk providers, runs scheduled and random block ticks, keeps height maps, and answers spatial queries. It remains independent of rendering, meshing, and persistence.

nVoxel.Renderer, on the client, turns the blocks of every grid into chunk geometry: cubes merged face by face with hidden faces removed, models placed and turned with their block, shapes of other modules through their meshers, and ambient occlusion and smooth light at each vertex. It remeshes chunks in background jobs, nearest the camera first, when their blocks change, when their light changes, or when they load. With [nLighting](../nLighting/README.md), it also gives each grid that is not the terrain the light of the terrain around it.

nVoxel.Sound plays the sounds of blocks that a player or a module places and
breaks. It reads the sounds that blocks declare and starts
them with [nAudio](../nAudio/README.md) at the position of the block, in the
frame of its grid. Neither nVoxel nor nAudio knows the other: the extension
links them. With [nPhysics](../nPhysics/README.md), it also plays the steps
of characters on blocks, their landings, and the impacts of bodies on blocks,
those of [Motion](../Motion/README.md) grids first of all. Connected to a
server, a client plays the changes of the other players from the display
events of [nNetwork.Voxel](../nNetwork/README.md#chunk-differences), and the
server emits to its clients the steps, landings, and impacts it simulates.

## Status

`experimental`

## Level

nVoxel:

<!-- nobara:generated:begin level -->
Platform module, on the client and on the server.
<!-- nobara:generated:end -->

nVoxel.Renderer:

<!-- nobara:generated:begin level nobara.voxel.renderer -->
Platform module, on the client.
<!-- nobara:generated:end -->

nVoxel.Sound:

<!-- nobara:generated:begin level nobara.voxel.sound -->
Platform module, on the client and on the server.
<!-- nobara:generated:end -->

## Dependencies

nVoxel:

<!-- nobara:generated:begin dependencies -->
| Module | Versions | Kind |
| --- | --- | --- |
| `nobara.blocks` | `^1.0` | Required |
| `nobara.context` | `^1.0` | Required |
| `nobara.entity` | `^1.0` | Required |
| `nobara.game` | `^1.0` | Required |
| `nobara.items` | `^1.0` | Required |
<!-- nobara:generated:end -->

nVoxel.Renderer:

<!-- nobara:generated:begin dependencies nobara.voxel.renderer -->
| Module | Versions | Kind |
| --- | --- | --- |
| `nobara.blocks` | `^1.0` | Required |
| `nobara.context` | `^1.0` | Required |
| `nobara.renderer` | `^1.0` | Required |
| `nobara.voxel` | `^1.0` | Required |
| `nobara.lighting` | `^1.0` | Optional |
<!-- nobara:generated:end -->

nVoxel.Renderer reads the blocks of nBlocks and nVoxel, and gives its geometry
to nRenderer. nLighting is optional: when the distribution has it, the
vertices carry its light; without it, chunks are meshed at full light, with
ambient occlusion only, and the image is the same as before nLighting
existed. The code that uses nLighting is confined to one class, so the module
loads without it.

nVoxel.Sound:

<!-- nobara:generated:begin dependencies nobara.voxel.sound -->
| Module | Versions | Kind |
| --- | --- | --- |
| `nobara.audio` | `^1.0` | Required |
| `nobara.blocks` | `^1.0` | Required |
| `nobara.game` | `^1.0` | Required |
| `nobara.voxel` | `^1.0` | Required |
| `nobara.network.voxel` | `^1.0` | Optional |
| `nobara.physics` | `^1.0` | Optional |
<!-- nobara:generated:end -->

nVoxel.Sound reads the blocks of nBlocks and their hooks, the grids of
nVoxel, and plays through nAudio. A distribution without it has no sound of
blocks, and no module fails for that. nPhysics is optional: without it,
nVoxel.Sound plays the sounds of placing and breaking only. No physics module
depends on nAudio. nNetwork.Voxel is optional too: it is the isolation class
`DisplaySounds` that reads its display events, on a client.

## Entry points

| Member | Use |
| --- | --- |
| `IVoxelWorlds` | Dimensions, terrain grids, grid creation and destruction, the grid that an identifier names, the spatial index, and the job data of the blocks of every chunk (`ChunkAccess`). |
| `BlockCoordinate`, `ChunkCoordinate`, `LocalBlockCoordinate`, `VoxelCoordinates` | Overflow-checked grid coordinates and 32³ chunk indexing. |
| `Grid`, `GridStorage`, `GridBounds` | ECS-backed grids and their resident chunk tables. |
| `GridContent` | The chunks of a grid that does not exist yet, filled in a background job: `IVoxelWorlds.CreateGrid` creates the grid with all of them at once. |
| `GridTransformWriter` | The only way to move a grid after its creation, given by `IVoxelWorlds.ClaimGridTransforms` to the module that reserves `voxel.grid.transform`. |
| `Chunk`, `ChunkSnapshot`, `Palette` | Palette storage, versions, frozen copies, and compact native memory. |
| `BlockDataView` | The block data of a cell, read live (`Chunk.GetBlockDataView`) or from a frozen copy that a job may read (`Chunk.CopyBlockData`); `Chunk.TryGetBlockDataValue` reads the value of one declared type, whatever its value type. |
| `DenseChannelDefinition`, `BlockDataType<T>` | Lazy dense channels and serializable block data declarations. |
| `DenseChannelWriter`, `IChannelIdentities` | Writes of a dense channel [in place](#channels-written-in-place), by the module that declared it, and the names behind the indices that its values hold. |
| `IShapeRegistry`, `IBlockShape`, `ShapeEvaluation` | Shape registration, cached oriented collision, face opacity, contact masks, instance-dependent queries, and the rotation of the orientation of a state (`GetOrientation`). |
| `IMultiBlockRegistry`, `MultiBlockCell` | Rotated footprints, part indices, and calculated origins. |
| `BlockRotation` | Quarter-turn transformations for block states and block-data values. |
| `IVoxelBatches`, `CellMetadataWrite` | Tick-aligned placement, breaking, interaction, technical batches, writes of block data and dense channels (`WriteMetadata`), whether a batch waits for a grid (`HasPending`), and chunk notifications. |
| `IProvisionalBlocks`, `IBlockRequestRouter`, `BlockRequest`, `ProvisionalStatistics` | The [provisional changes](#provisional-changes) of a client connected to a server: the router that sends its actions as requests, their settlement, and the state the server gave a cell shown ahead of it. |
| `VoxelBatchNotification`, `VoxelBlockChange`, `RemovedBlockData` | Per-chunk results with the cause and the actor of the batch, removed block data (`HasRemovedData` tells whether there is any), and optional notification filters. |
| `IChunkLoading` | Chunk tickets, area and viewer tickets (`AreaTickets` lists the area tickets in effect), the chunk provider chain, `Reload` of a chunk in memory, residency subscriptions, chunk status, and the chunk limit of the context (`ChunkLimit`). |
| `ChunkTicket`, `AreaTicket`, `ViewerTicket`, `TicketLevel`, `ChunkArea` | Revocable tickets that hold chunks loaded, active, or active at a reduced frequency. |
| `IChunkProvider`, `ChunkRequest` | A source of chunks; the first provider that accepts a chunk produces it in a background job. |
| `IChunkContentProvider`, `ChunkOffer`, `ChunkContent` | A source of whole chunks, such as a save or the network: blocks, version, natural flags, dense channels, block data, scheduled ticks, and the heights of the column. It may pass a chunk on once it has looked for it, refuse one it cannot read, or answer that it comes later, and wakes its handle (`ChunkProviderHandle.Wake`) when it has it. |
| `IBlockTicks` | Scheduled ticks in a queue per chunk, on the dimension clock. Random ticks need no call: subscribe to `RandomTick`. |
| `IChunkSerialization`, `ChunkBuffer`, `ChunkSections`, `ChunkWriteOptions`, `ChunkReadOptions`, `IChunkStateMap` | The one binary form of a chunk (version, palette and indices, natural flags, dense channels that hold a value other than their default, block data, scheduled ticks) that a save and the network share, each with its own compression; reading checks every value and never throws on a malformed input. |
| `IOriginalStates`, `Chunk.GetOriginalState` | The state that a cell was saved with, when this context lacks it and another one stands in its place. |
| `IHeightMaps` | The highest opaque block known in a column of blocks, the copy of the map of a column of chunks (`CopyColumn`), and the states that count (`IsOpaque`). |
| `IVoxelQueries` | Block reads in grid coordinates, and raycasts, boxes, and spheres in the world. |

nVoxel.Renderer:

| Member | Use |
| --- | --- |
| `IVoxelMeshing` | The meshing of chunks: the registration of meshers and of tints, the visual of each state, the geometry of one block alone, whether a chunk is meshed, and statistics. |
| `BlockGeometryPart` | The triangles of a block that share a texture, a category, and a tint, from `IVoxelMeshing.MeshBlock`. |
| `IBlockMesher`, `BlockMeshContext`, `BlockMeshWriter` | The mesher of a shape added by a module: it receives a block of the frozen copy of its chunk, with its neighbors and its block data, and writes vertices and triangles. |
| `ILayerMesher`, `ChunkLayerMesher`, `LayerMeshContext`, `LayerMeshWriter`, `LayerMesherRegistration` | The mesher of what a module keeps in dense channels beside the blocks, such as fluids: it receives the frozen copy of a chunk with its channels, and writes vertices and triangles. |
| `ITintUser`, `ITintPalette`, `TintRegistration` | A module that needs colors in the palette of tints that the chunks share, and how it asks for them. |
| `IBlockTintSource`, `ChunkTints` | A module that gives blocks a tint that depends on where they are, such as nWorld with its biomes. |
| `BlockVisual` | The visual of a state: the texture of each face after its orientation, its tint, its category, and its orientation. |
| `VoxelMeshingStatistics` | The chunks followed, waiting, and running, the sections, and the remeshes started, applied, and discarded. |
| `BlockVisualException` | A visual that cannot be used, such as a texture that no module provides. |
| `VoxelRendererModule` | The identifier of the module. |

nVoxel.Sound:

| Member | Use |
| --- | --- |
| `VoxelSoundModule` | The identifier of the module. It has no service: it works from what blocks declare. |
| `BlockSoundException` | Why the sounds of blocks cannot be used: a property names a sound event that no module provides. |

A module that adds a shape to nVoxel registers its mesher while it registers
or initializes, from its client side:

```csharp
public void Initialize(ModuleContext context)
{
    context.Resolve<IVoxelMeshing>().RegisterMesher(context, "shape:example.sculpted", new SculptedMesher(_carving));
}
```

Resolve the services with `context.Resolve<IVoxelWorlds>()` and the like. Every context has its own dimensions, entity worlds, grids, chunks, tickets, providers, and spatial index.

A viewer, such as the local player before the network, holds its areas with
`IChunkLoading.AddViewer`, and moves them with `ViewerTicket.Move`. Place the
tickets that the session waits for in a `SessionStarting` handler: nVoxel has
created the terrain grid by then, since its handler runs first. Dispose them
before the session ends, in a `SessionEnding` handler. `IChunkLoading.AreaTickets`
lists the area tickets in effect, those of viewers included, as read-only views, for modules that
favor the places around them, such as nLighting.

A grid keeps the transform it was created with until the module that
reserves `voxel.grid.transform`, the physics module in a game, moves it.
That module claims the writer once, and writes the transform of a grid and
its entry in the spatial index with it:

```csharp
GridTransformWriter writer = worlds.ClaimGridTransforms(context);   // only the module that reserves voxel.grid.transform
writer.Set(grid, WorldTransform.At(WorldPosition.FromBlocks(10, 64, 10)));
```

Any other module that claims it gets an `InvalidOperationException`: it moves
a grid through the API of the physics module.

`GridSpatialIndex.Query(box)` returns a new list of the grids that overlap a
box. Hot path code passes its own list to `Query(box, results)`, which adds to
it without allocating once the list has grown.

`GridStorage.GetResidentChunks(chunks)` adds the chunks of a grid that are in
memory to a list, in no particular order, without allocating once the list
has grown.

A module that attaches a dense channel or a block data type to chunks also
declares it to `IChunkSerialization` while it registers or initializes, so
that its values can be written; a chunk that holds an undeclared one cannot
be. `BlockDataTypes` and `Channels` list what modules declared, for a module
that carries the values of cells itself, such as the network. `Write` adds a chunk to a reusable `ChunkBuffer` without allocating once
the buffer has grown, apart from the serializers of block data. It may run in
a job that reads `IVoxelWorlds.ChunkAccess`, except for the scheduled ticks,
which belong to the loop thread: a job writes them only while the loop thread
waits for it. `IBlockTicks.GetScheduledVersion` tells whether the ticks of a chunk
changed, which `Chunk.Version` does not count. With `ReplicatedOnly`, only what
travels to clients is written: no natural flags, and only the channels and
block data types whose `IsReplicated` is `true`. An `IChunkStateMap` gives
states the identity they have on the medium, such as a stable identifier in
a save.

A read refuses a chunk that names a channel or a block data type that no
module declares, as the network needs. A save reads with `KeepUnknown`
instead, so that the data of a module absent from this context survives: the
chunk keeps such a channel, with the width and default value it was written
with (`DenseChannelDefinition.IsUnknown`), and such block data as its bytes,
and `Write` writes them again as they were read, except with
`ReplicatedOnly`. They follow the rules of the cells of the chunk: a block
replaced resets the cell of an unknown channel to its default and drops its
unknown block data, and a cut or a merge moves them with the cell, without
rotating block data. A channel declared with another width is refused even
then. `KeepUnknown` cannot be combined with `ReplicatedOnly`.

A channel whose values hold an index in their low bits, such as the type of a
fluid, gives the names of these indices with `DenseChannelDefinition.Identities`.
`Write` then puts the names that the chunk uses in a table, and positions in the
values; a read asks the channel for the index of each name in this context.
Without the module that declared the channel, a chunk read with `KeepUnknown`
keeps the names, and writes them again. `ChannelIdentityTable` does the same for a
module that writes the values of cells itself.

With `KeepUnknown`, the `IChunkStateMap` may also give another state for one
that the context lacks, such as the
[placeholder block](../../docs/explanation/glossary.md#placeholder-block), and
the number of the original one (`GetOriginal`), whose identifier
`IOriginalStates` holds. The chunk keeps that number with the cell, 16 bits per
cell in the chunks that have any, and `Write` asks the map for its written value
(`ToStoredOriginal`). `Chunk.GetOriginalState` reads it. Breaking or replacing
the block forgets it; a cut or a merge moves it with the block. Clients never
receive it. The scheduled ticks of a placeholder are held: they never come due,
`CountScheduled` leaves them out, and a save writes them as long as the block is
there.

```csharp
var buffer = new ChunkBuffer();
serialization.Write(grid, chunk, buffer, new ChunkWriteOptions(ChunkSections.All));

var content = new ChunkContent();
bool read = serialization.TryRead(buffer.WrittenSpan, content, default, out string? error);   // false and a reason for a malformed input
```

Blocks that are in no grid, such as a model kept in a file, are written from a
`ChunkContent` in the same form, without scheduled ticks, which belong to a
dimension. `ChunkContent.GetBlockData` lists the block data that a read found, and
`Chunk.GetBlockData` that of a chunk.

Block data and dense channels of a cell that keeps its block change through
`IVoxelBatches.WriteMetadata`, a technical batch like the others: it applies
on the next World tick, runs no hook, and gives each chunk it changed one
ordinary notification, where `DataChanged` is set, the old and new states are
the same, and the values removed by a `RemoveData` are in `RemovedData`. A
write that leaves a value as it was changes nothing and notifies nobody. A
write to a chunk that is not in memory when the batch applies is dropped.
Replacing a block with a batch resets the metadata of the cell, so a write
queued after the replacement sets the values of the new block.

A module may also keep an object of its own as block data, make it at its first
use, and change it in place, such as an inventory.
`Chunk.AttachBlockData` attaches such a value at once, without a batch, when
the cell has none; its type is not replicated, and nobody is notified. After
each later change, the module calls `Chunk.MarkBlockDataChanged`. Both raise
`Chunk.BlockDataVersion`, which a save compares with `Chunk.Version` to know
that the chunk changed.

```csharp
batches.WriteMetadata(grid, BlockActor.OfCommand("crack"), BlockCause.Damage,
[
    CellMetadataWrite.SetChannel(position, crack, 3),
    CellMetadataWrite.RemoveData(position, counter),
]);
```

### Channels written in place

A simulation that changes thousands of cells per tick writes its dense channel
without batches. The module that declared the channel claims its only writer with
`IChunkSerialization.ClaimWriter`, then writes one cell (`Set`), some (`Write`),
or all of them (`WriteAll`), on the loop thread or in a job that declares the
write access to `IVoxelWorlds.ChunkAccess`. The indices of one `IJobFor` may write
different chunks at the same time.

```csharp
DenseChannelWriter writer = serialization.ClaimWriter(context, channel);
int changed = writer.WriteAll(chunk, values, changedCells);   // a bit per cell that changed, for the module to tell
writer.Release(chunk);                                        // gives the memory back when only default values are left
```

- nVoxel notifies nobody: the module tells those who follow its channel.
- A write raises `Chunk.ChannelVersion`, not `Chunk.Version`. A save writes the
  chunk again; the network does not send it again to the clients that hold it, and
  meshes and lights stand. A module that keeps something worked out from the
  channels of a chunk compares both versions.
- When a batch replaces a block, `Replaced` gives the module the values that its
  channel held in the cells, before the notifications of the batch, so that it puts
  back what the new block leaves room for.
- `WriteMetadata` still writes such a channel. `Replaced` then gives the values after
  the batch, except those put back to the default: leave the channel of another
  module to that module.

A split or a merge also moves the values of the cells without a block that it
covers, for every channel, and `Moved` tells the writer. A cell of the target that
has a block, or a value of its own, keeps it; a block that arrives with a value
replaces the one of the cell. `Lost` tells the writer the values that a merge leaves
in no cell this way.

### Content providers

A content provider (`IChunkContentProvider`) takes its place in the chain of
providers beside the providers of blocks, by priority. `Offer` runs on the
loop thread and answers `Declined` (the next provider is asked), `Accepted`
(`Produce` fills a cleared `ChunkContent` in a background job), or `Later`.
Whatever the content carries applies when the chunk loads: the chunk takes
its `Version` when it has one, its metadata, and its scheduled ticks, which
join the queue of `IBlockTicks`; heights given with `SetColumnHeights` are
kept for the column until another content of the column gives its own or
the column leaves memory, and `IHeightMaps.TryGetHeight` gives the highest of
those and of the blocks in memory, so a client knows the surface where the
chunks above are not loaded. A known height is forgotten once its block is
removed. Heights older than the blocks in memory, such as those of a save,
are given with `keepNewer: true`: they serve only a column without a chunk
in memory. The heights that a generator works out go through
`SetGeneratedColumnHeights`: the map keeps them beside the others, so the
ground counts under what was built above it, and a place that was dug stays
dug, whatever chunk of the column is generated later. Only the chunk that holds
the ground tells that it was dug: a block known lower proves nothing. A save keeps them too
(`IHeightMaps.CopyGeneratedColumn`, `RestoreGeneratedColumnHeights`), and so
tells a column dug through from one that was never generated.
`IHeightMaps.IsOpaque` tells the generator which states count.
A provider that must act on a chunk only once it holds its content, such as
the network applying the later changes of a server to it, sets
`ChunkContent.Applied` from `Produce`: nVoxel calls it on the loop thread
right after the chunk took the cells, the metadata, and the version.

`Offer` cannot wait for a medium. A provider that only knows once it has
looked, such as a save, accepts, then answers from its job:

- `ChunkContent.Decline` passes the chunk on to the next provider. The
  blocks are dropped; the heights of the column and `Applied` are kept, and go
  with the chunk whichever provider makes it. `IsProduced` then tells whether
  one did, or whether the chunk is empty because nobody makes it.
- `ChunkContent.Refuse` tells that the chunk exists and cannot be read: no
  other provider makes it, the reason is logged, and the chunk is `Failed`
  until no ticket holds it and a new ticket does. An exception does the same,
  and is also a fault of the module of the provider.

```csharp
public sealed class SavedChunks(ChunkStore store) : IChunkContentProvider
{
    public ChunkOffer Offer(in ChunkRequest request) =>
        store.IsReady ? (store.Contains(request) ? ChunkOffer.Accepted : ChunkOffer.Declined) : ChunkOffer.Later;

    [HotPath]
    public void Produce(in ChunkRequest request, ChunkContent content) => store.Read(request, content);
}

ChunkProviderHandle handle = loading.AddProvider(context, new SavedChunks(store), priority: 10);
store.Opened += handle.Wake;   // asks again for the chunks it answered Later
```

A chunk answered `Later` is asked of no other provider: it stays `Loading`,
counted in `PendingChunks`, until the provider calls
`ChunkProviderHandle.Wake` on the loop thread, which asks it for all of them at the
next loading. `Wake(grid, chunk)` asks for one chunk and leaves the others: a
generator that finishes chunks one by one uses it, and reads with `IsWaiting`
whether a ticket still holds a chunk and how soon it is wanted
(`ChunkUrgency`: level, then distance). Disposing the handle asks the other providers for the chunks
it kept; a chunk that no ticket holds any longer is forgotten.

`IChunkLoading.Reload` asks the providers again for a chunk in memory, such
as a chunk that a server sends again. The chunk keeps its blocks until the
new content replaces all of them, metadata, scheduled ticks, and version
included, at the `World` stage, as a technical batch of cause `generation`;
the height map follows. A chunk that no provider produces again, or whose
provider fails or refuses, keeps its content; a failure is reported to the
module of the provider. A `Reload` during a production asks again once it is applied.
`Reload` returns `false` for a chunk that is not in memory and in a grid that
keeps its chunks.

`IHeightMaps.CopyColumn` copies the 32 × 32 heights of a column of chunks of
a grid without bounds, X first, `int.MinValue` where none is known, such as
for a server that sends them with the chunks of the column.

nVoxel joins the `World` stage with four tick systems, in this order:
`nobara.voxel.loading`, `nobara.voxel.batches`,
`nobara.voxel.scheduled_ticks`, and `nobara.voxel.random_ticks`.

## Events

`IVoxelBatches` applies submitted batches in the `World` stage of the next
simulation tick. Each touched chunk produces one notification for that batch;
subscribers may filter by block type, tag, or block-data type. Direct neighbors
are notified on the following tick, so a neighbor handler that submits another
batch cannot cascade inside the current application pass. Action batches fire
the nBlocks `Placing`, `Breaking`, `Placed`, `Broken`, and `Interact` hooks;
technical batches used by generation, split, and merge do not fire action hooks.

### Provisional changes

On a client connected to a server, the server decides the blocks of its
terrain and of the grids it replicates, and the client shows ahead what its
player does. The network installs a router with
`IProvisionalBlocks.Route` while the client is connected (nNetwork.Voxel
does); from then on, on a grid the router routes:

- `Place` and `Break` number the action, send it to the server as a
  request (`IBlockRequestRouter.Send`), and return a handle whose `Request`
  is that number. At the next `World` tick, the cells show the new blocks as
  **provisional changes**, the chunks are notified (cause and actor of the
  action, not technical), and nBlocks fires `PlacePredicted` or
  `BreakPredicted`. `Placing`, `Placed`, `Breaking`, `Broken`, and
  `NeighborChanged` are not fired: the server fires them, and its changes
  bring the effects of the action, such as light.
- `Interact` sends the use; the subscribers of `Interact` on the client
  still run, to predict whether the use is consumed: they must change no
  block, since a block they write on the client is not sent to the server.
- `UseItem` on an item of block places it the same way: nVoxel adds the
  handler of `nobara.blocks.placeable` as predicted
  ([nItems](../nItems/README.md#predicted-handlers)).
- When the router cannot send more (`CanSend`), `Place` and `Break` throw
  `InvalidOperationException`, and the handler of `nobara.blocks.placeable`
  passes.

A provisional change is written in the chunk: every read sees it at no cost,
`Grid.GetBlock`, the queries, the collision of a character that walks on the
block it placed, the meshing. The layer keeps, for each cell, the number of
the last request that wrote it and the state the server gave it
(`TryGetAuthoritative`). The block data of the cell stays: it belongs to that
state.

- A batch the server sends, such as a difference of a chunk, that writes a
  provisional cell keeps what the cell shows: the state goes under it, and
  the block data of the cell is reset if that state changed. A chunk that
  the server sends whole keeps its provisional cells the same way; a chunk
  that loads anew forgets them.
- `Settle(request)` queues the settlement at the next `World` tick, after the
  batches submitted before: each cell the request still holds takes back the
  state the server gave it. When the server accepted, that state is the one
  shown, and nothing changes: no notification, no remesh. When it refused,
  the cell is written back, with its data, and its chunk is notified with
  the cause `voxel.settle` (a technical batch), so it is remeshed. A cell
  that a later request wrote again waits for that one. `SettleAll` settles
  every request, such as when the connection closes.
- On a grid the router does not route (a grid of the client alone), and in a
  context without a router, the actions apply as before. `Submit` and
  `SubmitTechnical` are never routed.

Chunk loading runs at the `World` stage, in the system
`nobara.voxel.loading`, before the batches: it collects the results of the
providers, which then apply in the order of batches as technical batches of
cause `generation`, at most `voxel.chunksPerTick` of them; unloads the chunks
that no ticket held for `voxel.unloadDelay` ticks, at most
`voxel.unloadsPerTick` of them; and asks the providers for
the next chunks, at most two per worker under way (a result that applies at
the tick no longer counts, one that waits for a later tick does),
nearest chunks of the highest level first, and, between chunks of the same
level and distance, such as those of single chunk tickets, the longest
waiting first. The requests wait in a priority queue: a dispatch takes only
the chunks it asks for, so its cost does not grow with the number of chunks
that wait.

The job that runs a provider also prepares its result: the palette of the
chunk, its packed indices, the cells that hold a block, and the highest
opaque block of each column, except in a chunk that holds a block whose data
tells whether it is opaque: the loop thread reads those heights. The loop
thread copies the result, merges the heights
in the height map, and tells the subscribers. The results over
`voxel.chunksPerTick` wait for the next tick, in the order of the requests,
by the tickets of that tick: a chunk whose tickets were dropped meanwhile is
given up. A chunk of air that no provider takes counts as one.
`IChunkLoading.SubscribeResidency`
reports a chunk once it is loaded with its blocks, and before it leaves
memory, including when its grid is destroyed. The systems
`nobara.voxel.scheduled_ticks` and `nobara.voxel.random_ticks` run after the
batches and deliver the nBlocks `ScheduledTick` and `RandomTick` hooks.

During `SessionStarting`, nVoxel adds the loading task "chunks of the
simulation area": it completes once every chunk that an active ticket holds
is loaded, so a session without such a ticket becomes active one frame after
it starts. A provider that fails for one of these chunks, or refuses it,
fails the task, and the session.

nVoxel.Renderer listens to the notifications of batches and to the chunks
that load and unload, and marks the chunks to remesh: the chunk itself, and
its neighbors when a change touches its border or when a neighbor loads.
With nLighting, it also listens to the chunks whose light changed
(`ILighting.SubscribeChanges`), after each tick, and marks the chunk, and its
26 neighbors when the change touches its border. A change of light alone is
not waited for: its remesh comes after those of the changes made by a player.
During the extraction of nRenderer, at every frame, it applies the remeshes
that finished, then starts the next ones, chunks changed by a player first,
then the nearest the camera, at most `IVoxelMeshing.MaxRunning` at once. A
chunk has at most one remesh at a time, and is remeshed at most once per
frame, however many batches changed it. A remesh whose chunk changed while it
ran is discarded, and the chunk is remeshed again; a change of its light
discards it the same way. A change made by an action batch shows at the next
frame, with the light that the propagation computed in the same tick: its
remesh is waited for if needed. Light that spreads over more ticks, within
the budget of nLighting, reaches the image as its chunks are remeshed.

A module that draws a layer of the chunks registers a [layer
mesher](../../docs/explanation/glossary.md#layer-mesher) at the same time, with
`RegisterLayerMesher`: see [Draw a layer of the
chunks](../../docs/guides/draw-a-layer-of-the-chunks.md). It runs for the chunks where one
of its channels holds something, those of air included, and
`LayerMesherRegistration.MarkChanged` meshes a chunk again when the layer changed.

With nLighting, at every extraction, nVoxel.Renderer reads the terrain light
sample of each grid that is not the terrain (`ILighting.TryGetTerrainSample`)
and, when its version changed, gives it to the group of the grid
(`ChunkGeometry.SetGroupLight`): a ship that enters a cave grows darker, at
the next frame, without a remesh.

In development mode, nVoxel.Renderer compares at each extraction the blocks,
meshes, and materials of the engine with those that the look of blocks was
built from. Once a hot reload changed one, it builds the look of every block
again, increments `IVoxelMeshing.VisualVersion`, and remeshes every chunk. A
look that cannot be built is refused with a warning, and the blocks keep the
previous one.

During `SessionStarting`, nVoxel.Renderer adds the loading task "meshed
chunks of the simulation area": it completes once the loading task of nVoxel
completed and every chunk held by an active ticket is meshed. At
`SessionEnded`, it waits for its remeshes and forgets its chunks; their
sections leave the chunk geometry at the next frame. Its world state counter,
"meshed chunks", counts the chunks it follows and its remeshes.

A module that puts geometry in the chunks asks for its colors with
`IVoxelMeshing.RegisterTints`, and one module may give blocks a tint by position,
with `RegisterBlockTints`. Both register while modules initialize. nVoxel.Renderer
fills the [palette of tints](../../docs/explanation/glossary.md#palette-of-tints)
when it starts, with the `RenderTint` of the blocks first, then with what each module
asks for, by the identifier of the module; equal colors share an index. A palette
that needs more than 127 colors besides white stops the start, and the message names
every module and what it asks for. `TintRegistration.Refresh` makes the palette again
at the next frame, which increments `IVoxelMeshing.VisualVersion` and remeshes every
chunk, and `TintRegistration.MarkChanged` remeshes a chunk whose blocks
have other tints.

nVoxel.Sound subscribes to the nBlocks hooks `Placed` and `Broken`, after
a batch is applied, and to `PlacePredicted` and `BreakPredicted`, when a
client connected to a server shows its action ahead: the sound plays at once,
and once, since the change the server sends for the same block shows nothing
new. It subscribes only for the types of blocks that have a sound in at least
one state: a batch without such a block costs nothing. The guide
[Give sounds to a block](../../docs/guides/give-sounds-to-a-block.md) walks
through it.

With nPhysics, nVoxel.Sound also observes the end of each physics step
(`IPhysicsSystem.SubscribeStepEnd`) and reads its batches of character steps,
character landings, and impacts, on the loop thread.

**With a server.** nVoxel.Sound runs on both sides. A client connected to a
server plays at once the sounds of what it predicts, as above. The changes
the server sends are technical writes, which run no hook: nVoxel.Sound
subscribes to the display events of nNetwork.Voxel
(`INetworkChunks.SubscribeDisplayEvents`) and plays, for each cell an event
lists, the `BreakSound` of its old state when it becomes air, and the
`PlaceSound` of its new state otherwise, grouped by zone within the budget of
the tick, as a batch is. An event of the local player
(`ChunkDisplayEvent.IsLocalActor`) is skipped: the client predicted it and
heard it already. A destruction, such as an explosion, is heard the same way:
its sounds come with its changes, in the same message, and a mass change
makes no more sounds than a batch.

A server plays nothing. With nPhysics and the emission service of nAudio
(`IServerSounds`), it emits the sounds of the steps, the landings, and the
impacts it simulates, grouped the same way, to the clients near them: on the
terrain at their position, on another grid attached to the entity of the
grid. The steps and landings of a character leave out its owner, whose client
predicts them and plays them itself (`SoundEmission.InitiatorEntity`). A
client does not simulate the grids of the server, nor the characters of the
other players, so these sounds come from the server only.

## Configuration

nVoxel:

<!-- nobara:generated:begin configuration -->
| Key | Scope | Type | Default | Values | Side |
| --- | --- | --- | --- | --- | --- |
| `voxel.chunkLimit` | distribution | int | `250000` | 1000 to 100000000 | both |
| `voxel.chunksPerTick` | distribution | int | `64` | 1 to 65536 | both |
| `voxel.freezeInactiveDimensions` | distribution | bool | `true` |  | both |
| `voxel.randomTicksPerChunk` | distribution | int | `3` | 0 to 4096 | both |
| `voxel.reducedTickInterval` | distribution | int | `4` | 2 to 64 | both |
| `voxel.simulationHeight` | distribution | int | `2` | 1 to 16 | both |
| `voxel.simulationRadius` | distribution | int | `4` | 1 to 32 | both |
| `voxel.unloadDelay` | distribution | int | `300` | 0 to 72000 | both |
| `voxel.unloadsPerTick` | distribution | int | `512` | 1 to 65536 | both |
| `voxel.viewHeight` | user | int | `4` | 1 to 16 | both |
| `voxel.viewRadius` | user | int | `8` | 2 to 32 | both |
<!-- nobara:generated:end -->

| Key | Effect |
| --- | --- |
| `voxel.viewRadius`, `voxel.viewHeight` | The view area of `AddViewer`, in chunks: a cylinder of that horizontal radius and vertical half-height, held loaded. The defaults hold 1,773 chunks. |
| `voxel.simulationRadius`, `voxel.simulationHeight` | The simulation area of `AddViewer`, held active: its blocks tick. The defaults hold 245 chunks. |
| `voxel.randomTicksPerChunk` | The cells drawn at random in each active chunk at each tick; a drawn cell whose type subscribes to `RandomTick` receives it. 0 turns random ticks off. |
| `voxel.reducedTickInterval` | A chunk held at `ReducedActive` ticks once every this many ticks. |
| `voxel.chunksPerTick` | The number of chunks that providers produced, or that are of air because none took them, that enter the world in one tick at most, in all the grids; the others wait for the next tick, the nearest of the highest level first. Lower it when the handlers of a game make a chunk that loads expensive; raise it when chunks of air fill a large area. Two productions per worker at most are under way, so with 32 workers or fewer the default bounds only the chunks of air. Read when a session starts. |
| `voxel.unloadDelay` | The ticks a chunk stays in memory once no ticket holds it, at least: more when many chunks leave at once (`voxel.unloadsPerTick`). |
| `voxel.unloadsPerTick` | The number of chunks that leave memory in one tick at most, in all the grids; the others stay for a later tick, in no particular order, and a ticket may still take them back. It spreads the work when many players leave at once. Lower it when the handlers of a game make a chunk that unloads expensive. Keep it above the number of chunks that load in a tick, or the chunks in memory grow while players move. Read when a session starts. |
| `voxel.freezeInactiveDimensions` | When `true`, nVoxel freezes the clock of a dimension that has no active chunk during a session, and unfreezes it when a chunk becomes active again. A dimension frozen by another module stays frozen. A context without authority over game time, such as a client connected to a server, freezes nothing: its server sends the freezes. |
| `voxel.chunkLimit` | The number of chunks in memory that the context aims to stay under, in all its grids, given by `IChunkLoading.ChunkLimit`. nVoxel refuses no chunk beyond it: the modules that place tickets for players hold fewer as `LoadedChunks` and `PendingChunks` approach it. |

The keys are read when a world session starts, except the view and
simulation areas, which `AddViewer` reads when it is called, and
`voxel.chunkLimit`, read each time `ChunkLimit` is.

nVoxel.Renderer:

<!-- nobara:generated:begin configuration nobara.voxel.renderer -->
None.
<!-- nobara:generated:end -->

nVoxel.Sound:

<!-- nobara:generated:begin configuration nobara.voxel.sound -->
None.
<!-- nobara:generated:end -->

## Resources

nVoxel: none. Block state indices are supplied by nBlocks and are never persisted by nVoxel in this version.

nVoxel.Renderer provides the texture of the placeholder block,
`texture://Nobara/Voxel/Placeholder`, a magenta and black checker. It draws the
block with it unless an override gives the block a texture.

nVoxel.Renderer reads free properties of the `Block` resources, which it
declares, variants applied, when it starts:

| Property | Type | Effect |
| --- | --- | --- |
| `RenderTexture` | resource identifier of a `Texture` | The texture of every face of the block. |
| `RenderTextureSide`, `RenderTextureTop`, `RenderTextureBottom` | the same | The texture of the four sides, of the top, or of the bottom, over `RenderTexture`. |
| `RenderTextureNorth`, `RenderTextureEast`, `RenderTextureSouth`, `RenderTextureWest` | the same | The texture of one side, over `RenderTextureSide`. |
| `RenderModel` | resource identifier of a `Mesh` | The model of a block of the shape `shape:nobara.model`. |
| `RenderTint` | `#RRGGBB`, in sRGB | A color that multiplies the textures of the block; white without it. With nWorld, a block may take a [color of its biome](../nWorld/README.md#colors-of-the-blocks) instead. |

Each property of a texture takes an optional attribute `turn`, `0`, `90`,
`180`, or `270`: the texture is turned by that many degrees in the face,
clockwise seen from the front of the face, such as
`<RenderTextureEast turn="90">`. On a property that several faces use, it
turns the texture of each of them.

```xml
<Block>
  <Name>Grass</Name>
  <Content><Shape>shape:nobara.cube</Shape></Content>
  <Properties>
    <RenderTexture>texture://Example/Blocks/Dirt</RenderTexture>
    <RenderTextureTop>texture://Example/Blocks/GrassTop</RenderTextureTop>
    <RenderTint>#7CBD6B</RenderTint>
  </Properties>
</Block>
```

Faces are named as the block is drawn in its reference orientation, north
toward -Z: an oriented state turns them with it, each texture turned in its
face as the block turns. A block with `facing` orientations, such as a log,
lies along Z in its reference orientation: give its east face its side
texture with `turn="90"` and its west face with `turn="270"`, so that the
bark runs along the log in every orientation, and stands upright on every
side of a standing log. The textures are those of
nRenderer, in its texture arrays, one per size and settings: a block may mix
textures of several sizes, each face in its own array. A model is placed with
its origin at the center of the bottom of its cell, then turned with the
orientation of the state around the center of the cell; a multi-block draws
its model from its origin cell only. Each part of a model takes the `Albedo`
texture of the material of its slot, or else the `RenderTexture` of the
block. The category of the faces comes from the `Opacity` of the state:
`opaque`, `cutout`, or `translucent`. A texture or a mesh that no module
provides, a tint that is not a color, or more than 127 tints stop the start
with a `BlockVisualException`; a cube without texture, a model without
`RenderModel`, and a shape without mesher are drawn by nothing, with a
warning.

nVoxel.Sound reads five free properties of the `Block` resources, which it
declares, variants applied, when it initializes:

| Property | Type | Effect |
| --- | --- | --- |
| `PlaceSound` | identifier of a `Sound` | The sound of the block when it is placed. |
| `BreakSound` | identifier of a `Sound` | The sound of the block when it is broken. |
| `StepSound` | identifier of a `Sound` | The sound of a step of a character on the block. Needs nPhysics. |
| `FallSound` | identifier of a `Sound` | The sound of a character that lands on the block. Needs nPhysics. |
| `ImpactSound` | identifier of a `Sound` | The sound of a body, such as a grid, that hits the block. Needs nPhysics. |

```xml
<Block>
  <Name>Stone</Name>
  <Content><Shape>shape:nobara.cube</Shape></Content>
  <Properties>
    <PlaceSound>sound:example.world.stoneplace</PlaceSound>
    <BreakSound>sound:example.world.stonebreak</BreakSound>
    <StepSound>sound:example.world.stonestep</StepSound>
    <FallSound>sound:example.world.stonefall</FallSound>
    <ImpactSound>sound:example.world.stoneimpact</ImpactSound>
  </Properties>
</Block>
```

A property absent from a block, or from one of its states, is silence. A
variant of a state may override it, and so may the qualified form
`<VoxelSound.BreakSound>`, which only nVoxel.Sound reads. A sound that no
module provides stops the start with a `BlockSoundException` that names the
file and the line of the property.

The sound is the one of the state that was placed, or of the state that was
broken. It plays on the bus of its event, usually
`bus:nobara.audio.effects.blocks`, at the middle of the cell, spatialized
by the settings of the event. A block of several cells makes one sound, at
its origin. On a grid other than the terrain, the sound is attached to the
grid at the local position of the block, so it follows the grid when it
moves and turns.

A batch of many blocks does not make as many sounds. In one batch, the blocks
of one type that have the same sound event and stand in the same zone of 4 × 4 × 4 blocks
of a grid make one sound, at the middle of their cells, and the blocks of
all the batches of a tick start at most 16 sounds. The limits of instances of
nAudio apply on top of that.

The sounds of physics come from the end of each step of nPhysics:

- **Steps.** A character that walks on the ground plays the `StepSound` of
  the block under its feet, at its feet, every 1.5 blocks it walks relative
  to the ground. A walk starts with half a stride, so the first step sounds
  after 0.75 block; a character that stops, or lands, starts again from
  there. A step plays at most one sound.
- **Landings.** A character that lands at 4 blocks per second or faster
  downward, a drop of about 0.8 block, plays the `FallSound` of the block it
  lands on, from half the volume at 4 blocks per second to the full volume at
  10 (a drop of about 5 blocks). A slower landing is silent.
- **Impacts.** An impact of a body that reports its contacts on a block, at 2
  blocks per second or faster, plays the `ImpactSound` of that block, from
  0.3 of the volume at 2 blocks per second to the full volume at 10. Motion
  makes the bodies of grids report their contacts, so a grid that hits the
  terrain plays the sound of the block of the terrain it hits, and a grid
  that hits another grid plays the sound of the block of the other. The
  impacts of a step that share a sound and a zone of 4 × 4 × 4 blocks of a
  grid make one sound, at the loudest of their volumes, and impacts start at
  most 16 sounds per tick, apart from those of batches.

A step or a landing on a static body, which has no block, is silent. On a
grid other than the terrain, the sound is attached to the grid, so it follows
the grid when it moves.

## Constraints

nVoxel:

- Grid and chunk state belongs to a world session and is created on the context loop thread.
- Chunk reads use native palette and channel memory and do not allocate.
- The chunks of a context share one `JobData`, `IVoxelWorlds.ChunkAccess`:
  nVoxel writes it at the `World` stage, and a tick system or a job that
  reads blocks at a later stage declares it as read. Background consumers
  use `ChunkSnapshot`, which copies the chunk and requested borders.
- Palette compaction is explicit and can be scheduled as background work by a later consumer.
- A terrain grid loads its chunks through tickets (`GridResidency.Tickets`): a chunk outside every ticket is not loaded, and queries report it as such, never as air. Other grids keep every chunk they have written (`GridResidency.Kept`), and an absent chunk is air. `GridOptions.Residency` chooses otherwise.
- A grid created with a `GridContent` has every chunk before anything hears of it: the notifications of its blocks, whose cause is `BlockCause.Generation`, and the `Loaded` residency changes follow. `Chunk.IsEmpty` tells which chunks need not be kept: an absent one reads the same.
- `IChunkProvider.Produce` and `IChunkContentProvider.Produce` run in a background job and are checked as hot path code: they read nothing that the loop thread changes and do not allocate. A chunk that no provider accepts is air.
- Linked tickets keep a multi-block whole: while the chunk of its origin is held by a ticket, the other chunks of its footprint are held loaded. A chunk held only by a linked ticket does not hold others.
- A tick allocates nothing once the chunks are loaded; loading and unloading do.

nVoxel.Renderer:

- Client only; use `IVoxelMeshing` on the loop thread of the client context.
- Remeshes run in background jobs on a frozen copy of the chunk and of a border of one cell from its 26 neighbors, made on the loop thread during extraction, and, with nLighting, on a frozen copy of its light over the same cells (`ILighting.CopyFrozen`), taken at the same time; the result returns to the loop thread. A mesher reads nothing else, and is checked as hot path code: the mesher allocates nothing once its scratch memory has grown to the largest chunk, and a frame allocates nothing once the world is loaded, lit, and meshed.
- Smooth light: each corner of a face of a cube takes the average of the light of the cells that its ambient occlusion reads (the cell in front of the face, the two beside the corner, and the one in the corner, which is left out when both sides are closed), leaving out the blocks that hide all their faces, as they hold no light. It is rounded to the half level, channel by channel: sky, then red, green, and blue of blocks, equal without color. Faces merge only when their light is the same at their four corners. A model, and a block of another shape, takes the light of its own cell at every vertex.
- A chunk that nLighting does not hold yet is meshed at full light; the change of light that follows meshes it again.
- A neighboring chunk that is not loaded hides the faces next to it, in a grid that loads its chunks with tickets; in other grids, an absent chunk is air.
- Meshers and tints are registered before nVoxel.Renderer starts. The visual of every state is built once, when it starts.

nVoxel.Sound:

- On a client, the hooks and the display events run on the loop thread of the client context, which is where nAudio is called. On a server, the module emits through `IServerSounds` and subscribes to no hook of blocks.
- The sound of every state is resolved once, when the module initializes: a hook reads a table, and a hot reload of the properties of blocks is not applied until a restart.
- A batch makes no allocation once its sounds have played once: the grouping reuses its tables, and a grid gets its sound anchor at its first sound.
- The sounds of physics make no allocation per step once each walking character has been seen: the walks are kept in a table that reuses its entries.

## Memory notes

The native palette payload is 0 bytes for a uniform chunk, 320 bytes for a
4-bit chunk with 16 entries, and 67,584 bytes for a 16-bit chunk with 257
entries. The 4-bit payload is 576,000 bytes (562.5 KiB) for 1,800 chunks.
These figures exclude managed object and dictionary overhead; the chunk mix and
metadata determine the final client footprint.

A remesh of nVoxel.Renderer keeps a frozen copy of 34³ states (154 KiB) and
its geometry, which grows to the largest chunk it meshed and is kept; there
are at most `IVoxelMeshing.MaxRunning` of them, twice the number of workers
by default. Each also keeps the light of the cells of its copy (76 KiB), and,
with nLighting, the frozen copy of the light that nLighting fills (76 KiB).
The tables of the visual hold about 100 bytes per block state.

Each production under way, at most two per worker, keeps the buffers of its
chunk: 128 KiB of states and 194 KiB of prepared data, 322 KiB in all, and
128 KiB more once it met a chunk of more than 16 states. They are reused from
chunk to chunk. A chunk that loads allocates about 2 KB of managed memory,
the objects that live as long as it does, light included.

A remesh of a chunk of surface (hills of dirt on stone, 4,488 triangles) took
1.1 to 1.2 ms in a release build, with its code compiled, and 1.5 ms with
smooth light from a light that varies across the chunk. Tints by position cost
nothing to the blocks that have none.

## Known limitations

nVoxel:

- Model shapes use a full unit-block collision fallback; a renderer supplies the visual mesh separately.
- nVoxel serializes chunks (`IChunkSerialization`) but keeps none: until a module saves them, an unloaded chunk loses its changes, its scheduled ticks, and its block data; its column of the height map is released once none of its chunks is in memory, with the heights known from a content.
- Each context has its own providers; nVoxel has no provider of its own that reads a save or the network.
- `voxel.chunkLimit` is not enforced by nVoxel: tickets beyond it still load their chunks.
- A provider that answers `Later` and never wakes keeps its chunks `Loading` until it is disposed or their tickets are dropped.
- A known height whose block is removed leaves the height unknown where the chunks below are not in memory, until they load.
- A batch that writes in a chunk that a provider is producing waits until the chunk is loaded, then applies over the generated blocks; batches submitted after it may apply first. A batch that writes in a chunk that nothing loads creates it empty, and the chunk is unloaded later if no ticket holds it.
- The freeze of a dimension is one flag shared with other modules: nVoxel unfreezes only a dimension it froze itself, but when another module also freezes a dimension that nVoxel froze, nVoxel still unfreezes it once a chunk becomes active; and a dimension without an active chunk that another module unfreezes is frozen again at the next tick while `voxel.freezeInactiveDimensions` is `true`.
- A box or sphere query visits every cell of the box around the region in each grid: keep queries small.
- Random ticks draw cells uniformly: a block of a subscribed type is ticked about `voxel.randomTicksPerChunk` / 32,768 times per tick, whatever the other blocks of its chunk.
- The transform of a grid entity written directly in its entity world, rather than through `GridTransformWriter`, is not refused, and the spatial index does not see it.
- An unbounded grid is always a candidate in the spatial index; finite grids use transformed axis-aligned bounds.
- A provisional change in a chunk of the terrain that the client does not hold shows nothing. A refused action is not told to the game: its blocks turn back.
- A context numbers at most 65,535 distinct original states: a chunk that needs one more is refused.
- Each cell of a multi-block whose module is absent is a placeholder of its own: breaking one leaves the others.
- A merge that turns a grid turns neither the original state of a placeholder nor its block data. A block that is there, but whose saved state is not, turns as the state it shows, and forgets the saved one.
- Scheduled ticks do not follow a block that a cut or a merge moves, those held for a placeholder included.
- A settlement that arrives while the client waits for a chunk the server sends whole again may show the former state of a cell until the chunk lands.

nVoxel.Renderer:

- Without nLighting in the distribution, every vertex is at full light, with ambient occlusion only.
- A change of light remeshes the whole chunk, and its 26 neighbors when it touches its border, even when only a few cells changed. While a large change of light spreads over several ticks, the chunks it crosses are remeshed at each tick, and the remeshes still running are discarded.
- A change of a layer, such as a flow of fluid, does the same: a chunk whose changes come faster than its remesh ends keeps its former look until they slow down.
- Models and the shapes of other modules are lit evenly by their cell, without smooth light; a mesher cannot give a vertex its own light.
- A cell of a neighboring chunk that is not loaded reads as full sky without light of blocks, as nLighting copies it.
- Dynamic lights are not drawn.
- The light of the terrain around a grid applies at once when it changes, without interpolation.
- Models do not hide the faces of their neighbors and cast no ambient occlusion.
- A color that a hot reload removes keeps its place in the palette while there is room. Once 127 colors were used since the start, a new one takes the place of a removed one, and chunks may show it until they are remeshed.
- One module gives the tints by position. A block out of the world (`IVoxelMeshing.MeshBlock`) has its own tint.
- A multi-block whose origin is in a chunk that is not loaded is not drawn.
- When a chunk loads, its loaded neighbors are remeshed, so the chunks of an area that loads are remeshed several times.
- Ambient occlusion is cast by blocks that hide all their faces; quads whose corners differ in occlusion or in light are not merged.
- The turn of the texture of a face applies to cubes: the mesher of another shape reads the texture of each face (`BlockVisual.TryGetTexture`), not its turn.

nVoxel.Sound:

- Without nPhysics, only placing and breaking make sounds. A block has no persistent sound, such as a machine that hums, and hits on a block (`HitSound`) are not played.
- A body that is not a grid has no sound of its own: a crate that falls on stone plays the `ImpactSound` of the stone, if the crate reports its contacts, and nothing of the crate.
- An impact names one block, the one of the other part: a grid that hits another grid plays the sound of the block of the other only.
- The rhythm of steps, the thresholds, and the volumes are constants, the same for every character, whatever its size or speed.
- The sounds of impacts are the first 16 zones of the tick in the order of the impacts, not the nearest to the listener.
- A display event lists the first 32 cells of a change in a chunk: a larger change sounds from those cells only.
- The clients do not draw the same variant for the sound of a change of blocks: the display event carries no seed.
- An action of the local player that the server changes (a placement that a hook trims) is heard as it was predicted.
- The sounds of a mass batch are the first 16 zones of the tick in the order of the batch, not the nearest to the listener.
- The anchors of destroyed grids stay in memory, one small object each.
- A sound attached to a grid stops when the grid is destroyed, as a merge does right after its removal batch.
- A block that changes state in a placing batch, such as a door that opens, makes the place sound of its new state.
