# nSave

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="logo.png">
  <img alt="nSave" src="logo-light.png" width="225">
</picture>

This page is the module sheet of nSave, the save module, and of its backend
extension nSave.Disk. It describes what they provide to other modules and
the rules they enforce. Terms are defined in [the
glossary](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md).

## Purpose

nSave keeps the worlds of a server. It defines the
[storage contract](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#storage-contract): a
world holds [blobs](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#blob) under keys, and a
[storage batch](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#storage-batch) of writes
and deletions becomes committed at once. The contract knows nothing of the
game, and nothing of files: a storage
[backend](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#backend) keeps the blobs on its
medium. nSave keeps the registry of backends, chooses one when it starts, and
compresses blobs with zstd before any backend sees them.

nSave.Disk is the backend for the file system, on Windows, Linux, and
dedicated servers. It keeps each world in a folder, and each group of keys in
a [container](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#container) file, whose
layout is specified in [the container format](https://github.com/NobaraEngine/docs/blob/main/reference/formats/save-container.md).

nSave defines what a world holds for the game: the
[records](https://github.com/NobaraEngine/docs/blob/main/reference/formats/save-records.md) of worlds,
dimensions, chunks, entities, and players, and the keys under which they are
stored. A save never holds a runtime index: block states are stored by
their stable identifier, and entities by their
[persistent id](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#persistent-id). Modules
choose what is saved by marking
[persistent components](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#persistent-component).
What a module absent from the context wrote is kept and written again
unchanged, its blocks included: a
[placeholder](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#placeholder-block) stands for
each until the module is back.

nSave opens the world of a [world
session](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#world-session) and commits
[save points](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#save-point) of it when the
game asks: each is the world at one tick, written while the game goes on. The
chunks, their entities, the [grids](#grids) that move, and the players
[load](#loading) from the world as the
game needs them, and leave memory through the
[save cache](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#save-cache).

## Status

`experimental`

## Level

nSave:

<!-- nobara:generated:begin level -->
Platform module, on the server. Requires an active backend on the server.
<!-- nobara:generated:end -->

nSave.Disk:

<!-- nobara:generated:begin level nobara.save.disk -->
Platform module, on the server. Backend of `nobara.save`.
<!-- nobara:generated:end -->

Only servers save, the server of a solo game included: a client keeps no
world.

## Dependencies

nSave:

<!-- nobara:generated:begin dependencies -->
| Module | Versions | Kind |
| --- | --- | --- |
| `nobara.blocks` | `^1.0` | Required |
| `nobara.context` | `^1.0` | Required |
| `nobara.entity` | `^1.0` | Required |
| `nobara.game` | `^1.0` | Required |
| `nobara.voxel` | `^1.0` | Required |
| `nobara.network` | `^1.0` | Optional |
| `nobara.network.entities` | `^1.0` | Optional |

Third-party libraries: `ZstdSharp.Port` 0.9.1.
<!-- nobara:generated:end -->

nSave.Disk:

<!-- nobara:generated:begin dependencies nobara.save.disk -->
| Module | Versions | Kind |
| --- | --- | --- |
| `nobara.save` | `^1.0` | Required |
<!-- nobara:generated:end -->

nSave uses ZstdSharp.Port (MIT), a managed port of zstd with no native
library. No other module sees its types. nSave.Disk uses nothing but .NET.

## Entry points

| Service | Use |
| --- | --- |
| `IWorldSaves` | A game module chooses the world that the next session opens or creates, asks for save points, and duplicates worlds. The module that generates reads and records the generator of each dimension once the world is open, and finds which chunks the save holds. |
| `SavePointResult` | How a point ended: success or the reason of the failure, the tick, the time, the freeze, what was captured, and the bytes written. |
| `ISaveParticipants`, `ISaveParticipant<TState, TMessage>` | Modules save data that is neither a component nor in a chunk, for the world, a dimension, or a player. |
| `IChunkContributor<TContent, TMessage>` | Modules save data with each chunk of the terrain, such as its light. |
| `ISavedGrids`, `IGridOwner` | A module takes back the grids it created, such as ships, as they load, and keeps some out of the save. |
| `IGridContributor<TMessage>` | Modules save data with each grid, such as its motion. |
| `IEntityReferences`, `EntityReference` | References to persistent entities that may not be in memory. |
| `IStorageBackends` | Backends register here during their initialization; `Active` is the backend nSave chose when it started. |
| `SaveCompression` | Compresses a blob into one zstd frame, and decompresses a frame, refusing malformed input. |
| `IPersistentComponents` | Modules mark the components that a save keeps, each with a converter to its protobuf message. |
| `SaveKeys` | The key of each record of a world. |
| `SaveFormat` | The version of the save format, and the reading of a record that checks it. |
| `Nobara.Save.Records` | The records, as protobuf messages: `WorldRecord`, `DimensionRecord`, `ChunkRecord`, `ColumnRecord`, `GridRecord`, `EntityRecord`, `ComponentRecord`, `Section`, `PlayerRecord`. |

### The storage contract

A key is a group and a slot. A group (`StorageGroup`) is a logical path, such
as `dimensions/overworld/terrain/0.0.0`, made of lowercase ASCII letters,
digits, `.`, `_` and `-` in segments separated by `/`. It is either named,
whose slots are texts, or indexed, with a fixed number of numbered slots, up
to 65,536. A path has one kind: a key that names it with another kind, or
another slot count, fails with `GroupMismatch`. A slot name (`StorageKey`) has
1 to 200 characters, none of them a control character.

A backend (`IStorageBackend`) lists, creates, opens, and deletes worlds. World
names have 1 to 64 ASCII letters, digits, spaces, `.`, `_` and `-`, and are
compared without regard to case (`WorldNames`). A world is open for one user
at a time: opening it twice fails with `WorldLocked`.

An open world (`IStorageWorld`):

- reads the committed blob of a key, or of several keys in one request; a
  read writes each blob it finds to a buffer that the caller provides, so
  that reading allocates nothing once the buffer has grown;
- lists its groups, and the slots of a group;
- opens batches (`IStorageBatch`), which write and delete apart from the
  committed data, read what they wrote, and are committed in the order in
  which they were opened, or abandoned;
- announces its limits (`StorageLimits`): the largest blob, and the room
  left on the medium when the backend can tell.

A read reports `Found`, `Absent`, or `Failed` with its reason. Only `Absent`
means that nothing is stored: a failed read must never be taken for an absent
key, or a later commit would overwrite the stored blob. Every other failure
is a `StorageException` that names its reason (`StorageFailure`): no room
left, blob too large, access denied, truncated or corrupted data, unknown
format, and so on. A write that fails makes its batch fail; the committed data
is never touched. What a failed batch wrote can still be read until the batch is
abandoned, so that the caller can write it again in another one.

Every backend guarantees that a commit is atomic whatever its size, that a
world reopened after a crash is the one of the last committed batch, and that
a world is open for one user at a time. The tests of nSave hold a memory
backend and a conformance suite of the contract that every backend runs; they
never ship.

### Compression

Each blob is one zstd frame that records the size of its content and a
checksum of it. The level comes from `save.compressionLevel` and applies to
every world. Decompressing refuses a frame that is malformed, that does not
record its size, that is followed by other bytes, or that announces more than
the caller accepts, before anything is allocated.

### Backends

A backend module depends on `nobara.save`, declares `<BackendOf
module="nobara.save" />`, and registers its backend during its
initialization. When it starts, nSave takes the backend that `save.backend`
names, without regard to case, or the first one registered for `auto`; an
unknown name falls back to the first one with a warning. A server
distribution without any backend fails to start.

### Records and keys

Each record is a protobuf message that starts with the version of the save
format; `SaveFormat.TryRead` refuses a record without one with `Corrupted`,
and one newer than this engine with `UnsupportedVersion`. A field that a
newer engine added is kept and written again. The data of a module, such as
the value of a component or a section, is nested as bytes. `SaveKeys` places
each record:

- the metadata of the world under `world`, slot `world`, with its
  [UUID](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#world-uuid), the modules that
  saved it, its game time, and the next persistent id;
- each dimension under `dimensions/<number>`;
- the chunks of the terrain of a dimension in regions of 8 × 8 × 8 chunks,
  indexed groups of 512 slots;
- the heights of the columns of chunks of a terrain in regions of 8 × 8
  columns, indexed groups of 64 slots;
- the record of each other grid in a slot `grid/<id>` of the group of its
  dimension, and its chunks in the [grid
  pack](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#grid-pack) of the dimension, or in
  regions of its own;
- each player under `players/<uuid>`;
- each section of a module that is neither in a chunk nor with a grid in a slot
  `section/<module>/<name>` of the group of the world, a dimension, or a
  player.

A chunk record holds the chunk as nVoxel serializes it, the stable
identifier of each block state its palette uses, the sections of modules, and
its persistent entities. Read in a context whose
blocks were registered in another order, each state finds its new index.
The layout is in [the save records](https://github.com/NobaraEngine/docs/blob/main/reference/formats/save-records.md).

### Persistent components

Components are opt-in. A module marks each component it wants saved with
`IPersistentComponents.Mark`, while it initializes, with a converter
(`IComponentConverter<T, TMessage>`) to a message of its `Schemas` folder,
and options: a version, stored with each value so that the converter can
read old values, and `MakesEntityPersistent`. An entity is persistent when
it holds a component marked with `MakesEntityPersistent`; the others are
never saved. nSave marks the world transform of nEntity itself, without
`MakesEntityPersistent`: it is saved with persistent entities, and does not
make a particle persistent. Marking tracks the writes to the component. The
guide [Make a component persistent](https://github.com/NobaraEngine/docs/blob/main/guides/make-a-component-persistent.md)
walks through it.

An entity record holds the persistent id of the entity, the entity
definition it was created from, the value of each persistent component, and the
persistent entity it is attached to, with its place there.
Reading it creates the entity from its definition, then gives it each value;
an unknown definition gives an entity without it, and is reported. A
converter that throws while it writes is charged to its module, and its
component is skipped.

A component whose value cannot be read, because its converter throws or its
bytes are damaged, is reported, and the entity holds the value of its
definition, or no such component. The save keeps the value it had, bytes and
version, and writes it again as long as the entity holds what it held once
loaded: with a repaired converter, the value is back. Once the game changes the
component, or removes it, the new state is saved and the old value is gone. An
entity that only such a component made persistent stays persistent. A player
with such a component is still [refused](#loading).

### Persistent ids

A persistent entity receives its persistent id the first time it is saved
or named by another one, from a counter of the world that starts at 1 and
only grows: an id is never given twice, even once its entity is destroyed.
Reading an entity moves the counter past its id. A converter turns the
entities that a component names into ids with `PersistentReferences.GetId`,
and back with `Resolve`. nSave holds the mapping between runtime entities
and persistent ids; no component carries it.

### Lazy references

A [lazy reference](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#lazy-reference)
(`EntityReference`) is a persistent id that a component of the server holds, so
that it survives a target that is not in memory. `IEntityReferences` makes one
(`Of`), and finds its entity (`Resolve`): the answer is `Loaded`, `NotLoaded`,
`Destroyed`, or `None`. nSave never loads an entity because something names it.
The module decides to place a ticket on its chunk or to wait, and `WhenLoaded`
tells it once, at the start of a frame, that the entity is there. `Destroyed` is
known for the entities destroyed since the world opened; the save keeps no
trace of those destroyed before, which stay `NotLoaded`.

The parent link of a persistent entity is saved with it. While the parent or the
child is not in memory, the other one is detached and waits; once both are, the
child is attached again at the same place, unless the game attached it to
something else. The guide [Reference a saved
entity](https://github.com/NobaraEngine/docs/blob/main/guides/reference-a-saved-entity.md) walks through both.

### Absent modules

A world read in a context that lacks a module that saved it keeps what that
module wrote, as an
[orphan section](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#orphan-section), and
writes it again byte for byte: a component stays with its entity, which
stays persistent; a section stays in its slot or its chunk; a dense channel
or block data of nVoxel stays in its chunk, read with `KeepUnknown`. A block
replaced resets the cell of such a channel to the default value it was
written with and drops such block data of the cell.

A block whose module is absent is shown as the
[placeholder block](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#placeholder-block), and
a state that its block no longer has as the closest state: the properties that
still exist keep their value, the others take their default. A cell of a
multi-block whose part or orientation is lost is shown as the placeholder. The
cell keeps its
saved state, with its block data and its scheduled ticks, and every point writes
them again. Breaking or replacing the block, or changing its state, ends that:
the save then holds what the game put there. The log warns once of each block
met, as chunks and grids load, with the number of cells, and gives the totals
when the world closes. The guide [Remove a module from an existing
world](https://github.com/NobaraEngine/docs/blob/main/guides/remove-a-module-from-a-world.md) tells what to expect.

### Worlds

A context has one world open at a time, for the length of a world session. A
game module chooses it before the session starts, with
`IWorldSaves.OpenInNextSession` or `CreateInNextSession`; the choice holds for
one session, and a session without a choice keeps no world. The world opens as
a loading task of the session, in a background job:

1. the backend opens the world for this context only, and recovers it from a
   crash if needed; a new world receives a random UUID, and its metadata is
   committed at once;
2. the metadata of the world and of its dimensions, and the sections of the
   participants of the context, are read;
3. on the loop thread, the clock of each dimension takes its saved value, each
   participant loads its sections, and nNetwork, when it is active, receives the
   UUID. A module that saved the world and is absent from the context is named
   in a warning.

Anything that fails cancels the session and leaves the world as it is.
`WorldSession.Failure` holds a `StorageException` that names the reason for a
world that does not exist, that is open elsewhere, or whose metadata or a
section cannot be read, and an `InvalidOperationException` for a participant
that throws. A dimension without a saved clock starts from 0. A world without metadata is one whose
creation a crash interrupted: it is refused as `Corrupted`.

Ending the session closes the world, without saving it. Listing, finding, and
deleting worlds go through `IStorageBackends.Active`.

`IWorldSaves.Duplicate` copies every blob of the last save point of a world,
open or not, into a new one, in one batch. The copy receives a new UUID, so
that a client never mixes the two worlds, unless `DuplicateWorldOptions.KeepId`
is set, for a backup. A copy that fails leaves no world behind. The end of a
session waits for the copy in progress.

### Save points

`IWorldSaves.RequestPoint` asks for a point. nSave never saves by itself, but
for the last point of a dedicated server, below, and for the point that keeps the
[first generator](#generated-chunks) of a dimension. A point has three steps:

1. **Capture.** Before the next tick, on the loop thread, the simulation
   [freezes](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#freeze) while what changed
   since the last point is copied. Workers share the copy of chunks and
   entities, and the loop thread waits for them.
2. **Encoding.** The game goes on while background jobs build the records and
   compress them.
3. **Commit.** One job writes every blob in one batch and commits it: a crash
   before that leaves the previous point, whole.

The task of the request then completes with a `SavePointResult`. Requests made
while a point is written wait for its end, and one point serves them all.

A point captures:

- **chunks** of the terrain that changed since they were loaded or last
  captured, with their scheduled ticks and the block data that a module changed
  in place (`Chunk.MarkBlockDataChanged`). Those that a generator just made are
  [already on their way](#generated-chunks);
- **persistent entities**, with the chunk they are in. An entity that appeared,
  changed, moved to another chunk, or was destroyed makes nSave write the
  chunks concerned. When such a chunk is not in memory, its blocks and its other
  entities stay the ones of the save;
- the **heights** of each column of chunks whose blocks changed, and those that
  the generator gave it, apart: a shaft dug through every chunk in memory stays
  open to the sky, and a building over ground that was never made does not hide it;
- the other **grids** in memory, with their chunks that changed, and the removal
  of those that were destroyed or merged;
- **players**, those connected and those whose entity a module keeps after they
  left, with the entity bound to them in nNetwork.Entities. That entity is
  saved with the player, not with the chunk;
- **participants** whose data changed;
- what the [save cache](#loading) holds;
- the **metadata** of the world and of its dimensions: game time, clocks, next
  persistent id, and modules.

When the storage refuses a point, the committed world is the one of the last
point, the requester receives the reason, and what the point captured waits in
memory: the next point writes it, with what changed since. A chunk whose stored
record cannot be read is never written over for the sake of its entities: the
error is logged, the rest of the point is committed, and the entities wait. The
same holds for a chunk that a batch made without loading it when the save holds
other blocks: the save keeps its own, and the log says so.

A point requested before the session ends is committed before the world closes,
and the end waits for it; once nSave has ended the session, in a `SessionEnded`
handler, a request is refused. When a dedicated server is asked to stop from outside,
such as by Ctrl+C or a service manager, nSave commits a last point by itself,
unless `save.saveOnStop` is `false`. It runs after the `SessionEnding` handlers
of the modules that depend on nSave. The game that hosts an integrated server
decides for itself, in a `SessionEnding` handler: nSave adds no point there.

### Generated chunks

A chunk that a generator made is saved once, whether it changes or not, and is
read from the save from then on: a new version of the generator, or another list
of modules, changes no chunk that a player has seen. The copy starts in the tick
that follows its loading, outside any save point, so the freeze does not grow
with the number of chunks made since the last one. It waits in the [save
cache](#loading), and the next point commits it. Before that, a crash loses the
chunk, and the generator makes it again. If the chunk changes first, the point
captures it like any other.

A chunk that nobody made, such as one above the band of its generator, is saved
only once something changes in it.

The module that generates tells nSave which generator makes a dimension, in each
session, with `SetGenerator` from its `SubscribeOpened` handler. The metadata of
the dimension keep the identifier and the seed, which never leave the server.
The first time, nSave commits a point at once, so that a crash does not lose the
seed. When the metadata name a generator and no module gives one, such as after
its removal, the chunks of the save load, the others are refused with the name
of the generator, and the metadata stay as they are.

### Loading

While a world is open, nSave is the first
[chunk provider](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#chunk-provider) of its
terrains, with the priority 1,000,000; a generator keeps the default, 0. A
background job reads the chunk from the save cache, then from the committed
data, and decompresses it. Three outcomes:

- the save holds the blocks: the chunk has its cells, channels, block data,
  scheduled ticks, and version back;
- it holds none: the next provider makes the chunk, unless the [generator of the
  dimension](#generated-chunks) is gone. The entities that the save knows in it
  are created all the same;
- it holds a record that cannot be read, such as a damaged one: the chunk fails
  with the reason, and no generator replaces it.

`IWorldSaves.FindSavedChunks` tells which chunks the save holds without loading
them, in a background job of the caller: a generator that prepares an area skips
those.

The entities of a chunk are created at the start of the next frame, from their
definition and their persistent components, with their persistent id. They leave
memory with their chunk, at the start of the frame after it unloads; an entity
attached to one that leaves, and that stays, is detached first. An entity that
is already alive is not created twice.

A **player** who connects is read in an [entry step](../nNetwork/README.md#entry-steps)
of nNetwork, before they enter the world where they left it. When the connection
opens, nSave creates their entity, binds it to them, and gives each participant
its section; the modules that depend on nSave hear of the player after that. A
player unknown to the save enters as a new one. A player whose data cannot be
read is refused, and one whose participant throws in `Load` is disconnected: in
both cases, nothing is written over their data. A player who leaves is captured,
entity included, unless a module keeps their entity or they are connected again.

The **save cache** holds the chunks and the players that changed and left memory
since the last point. nSave copies them on the loop thread as they leave, and
background jobs write them at once in the batch that the next point commits: the
medium holds them, not the memory. Reads look in the cache first. While a point
is written, what leaves memory goes to a new batch, for the next point. The index
of the cache is in memory only, so a crash drops it and its blobs, and the world
is the one of the last point. When the medium refuses a write, what the batch
held comes back to memory, the log says so, and the next point tries again.

### Grids

nSave saves every grid other than the terrain that keeps its chunks
(`GridResidency.Kept`) and holds a block, without being asked. A module that
makes a grid for a moment leaves it out with `ISavedGrids.Exclude`. The entity of
a saved grid is persistent: its components, its place, and the entities attached
to it are saved. `ISaveParticipants.AddToGrids` registers a contributor, which
adds the data of a module to the record of each grid: Motion saves [the motion of
the bodies](../Motion/README.md#saved-motion) that way.

**Storage.** The records of the grids of a dimension are its
[grid index](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#grid-index), read when the world
opens. Each tells where the grid is, the chunks of the terrain it covers, and
where its own chunks are:

- in the grid pack of the dimension, one named group for all, while the chunks
  that hold something fit in 8 × 8 × 8, wherever they are in the grid;
- in regions of its own, like the terrain, once they do not. Such a grid returns
  to the pack when its chunks fit in 4 × 4 × 4, so that one near the limit does
  not move at each point.

The point that finds a grid on the other side of the limit writes all its chunks
in the new place and deletes the old ones, in its batch: a crash leaves the grid
whole, in one place or the other.

**Loading.** A grid loads as a whole. When a chunk of the terrain that its box
covers enters memory, a background job reads its chunks; the grid is then created
at the start of a frame, complete, with its components and sections. Whatever
holds the terrain there, a player, a body, or a module, thus loads the grids. No
chunk of a grid is ever missing: one that the index does not list is air. When a
chunk cannot be read, the grid is not created, the log tells why, and the save
keeps it.

**Unloading.** About once per second, nSave looks for the grids that the loaded
terrain left. It captures such a grid into the save cache, like a chunk that
leaves memory, then destroys it. A grid created away from any loaded chunk stays
until the terrain has reached it once. A grid that a waiting batch changes, such as
one that is being split or merged, leaves once the batch has applied.

**Owners.** A grid belongs to the module that created it. A module that calls
`ISavedGrids.AddOwner` while it initializes gets its grids back in its name
(`OnLoaded`), and hears of those that leave (`OnUnloading`):

```csharp
public sealed class Shipyard : IGridOwner
{
    private readonly HashSet<Grid> _ships = [];

    public void OnLoaded(Grid grid) => _ships.Add(grid);

    public void OnUnloading(Grid grid) => _ships.Remove(grid);
}
```

What the module changes in `OnUnloading` is saved, batches included; it then stops
changing the grid, which could not leave otherwise. When the grid stays after all,
because the terrain came back meanwhile, `OnLoaded` gives it back.

It destroys its grids when the session ended, as it does for those it created.
nSave holds the grids whose module is absent or did not register: they are there,
and keep the name of their module in the save. Those that such a module created
in the session itself stay in memory until it destroys them.

### Save participants

A [save participant](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#save-participant) saves
data of a module for a kind of domain: the world, each dimension, or each
player. A module registers it with `ISaveParticipants.Add` while it
initializes, with a name and a version, and calls `MarkChanged` on the handle
it receives when the data of a domain changes. `Capture` copies the data on
the loop thread during the freeze; `Serialize` turns the copy into a message in
a background job; `Load` receives the message when the domain loads, with the
version that wrote it. A player loads when they connect, and is captured when
they leave; `Unload` then tells the module to forget them, which happens later
when a module keeps their entity in the world.

A module that puts off some of its writes, such as the change of a component
that a tick system did not declare, registers `ISaveParticipants.AddSettling`: the
handler makes them just before nSave looks at what changed, at the start of each
frame and again before a save point.

Data that did not change keeps its section in the save, and nothing is written
for it; a domain without a section yet is captured at the first point. A
participant that throws in `Capture` or `Serialize` is charged to its module
once the point ended: the save keeps its previous section, and the next point
asks it again. The guide [Write a save
participant](https://github.com/NobaraEngine/docs/blob/main/guides/write-a-save-participant.md) walks through it.

### Chunk contributors

A module adds a section to the record of each chunk of the terrain with
`ISaveParticipants.AddToChunks`. Its contributor makes the message when the
chunk is copied, in a job; reads it in the job that loads the chunk; and
receives the result on the loop thread just before nVoxel announces the chunk.

The section is written with the blocks, when they or the entities of the chunk
change: a change of the data alone writes nothing. That is enough for what can be
computed again, as nLighting does for [light](../nLighting/README.md#saved-light).
For data that must not be lost, `AddToChunks` returns a `ChunkContribution`: its
`MarkChanged` makes the next save point write the chunk, or the cache when the
chunk leaves memory before. When a contributor throws, or returns nothing, the
chunk is saved without its section.

Data that belongs to single blocks goes in the block data or a dense channel of
nVoxel instead, whose changes, those [written in
place](../nVoxel/README.md#channels-written-in-place) included, write the chunk
again without a call.

### Identity of the world

The [UUID](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#world-uuid) of a world is part
of its metadata. nNetwork sends clients the UUID that a module gives to
`INetworkPlayers.SetWorldId`, without depending on nSave: nSave depends on
nNetwork optionally, gives it the UUID of the world when the world opens, and
takes it back when the world closes.

### nSave.Disk

nSave.Disk registers the backend `disk`. A world is a folder of the `worlds`
folder of the engine paths. A named group is a container file `.nbw`, and an
indexed group a container file `.nbr`, at the path of the group within the
folder of the world: `dimensions/overworld/terrain/0.0.0` is the file
`dimensions/overworld/terrain/0.0.0.nbr`.

A container writes each blob out of place, in free segments of 1 KiB, and
publishes a new directory of its slots by rewriting the older of its two
roots, so that a blob committed before stays readable until its new version
is published. Segments written but never published are free again when the
file is opened. Every blob and directory carries a CRC-32C: a truncated or
damaged file is refused with a named reason, never read wrong. A container
grows by blocks of 16 segments and never shrinks. The layout is in [the
container format](https://github.com/NobaraEngine/docs/blob/main/reference/formats/save-container.md).

The largest blob is 64 MiB. The room left is the free space of the drive.

#### Atomicity

A commit that changes several containers, or creates one, goes through the
[journal](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#journal) of the world,
`journal.nbj`, in four steps:

1. each container has its new blobs and its new directory written, then
   flushed to the medium;
2. the journal records the new root of each container and is flushed: the
   batch is committed;
3. each new container takes its final name, and each container has its new
   root written and flushed;
4. the journal is emptied.

Opening a world replays a complete journal, which is idempotent, and
ignores a torn one: after a crash at any instant, the world is the one of
the last committed batch, never a mix. A commit that changes one existing
container needs no journal, since a container publishes atomically by
itself. The layout of the journal is in [the journal
format](https://github.com/NobaraEngine/docs/blob/main/reference/formats/save-journal.md).

A new container is created under a temporary name, `.nbw.tmp` or
`.nbr.tmp`, and takes its final name in the commit that first publishes it:
opening a world deletes the containers that no commit published. Folders and
renamed files are flushed with their folder, so that a commit finds them
after a crash.

When the medium fails before the journal is flushed, the batch fails with
its reason and the committed data is intact. When it fails after, the batch
is committed: the world then refuses every call with `IOError` until it is
opened again, which completes the commit.

#### Session lock

A world holds its [session lock](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#session-lock),
the file `session.lock` open without sharing, for as long as it is open.
Opening the world again, in this process or another one, fails with
`WorldLocked`, and so does deleting it. The system releases the lock when the
process ends, even when it crashes: the next opening takes it.

## Events

None.

## Configuration

<!-- nobara:generated:begin configuration -->
| Key | Scope | Type | Default | Values | Side |
| --- | --- | --- | --- | --- | --- |
| `save.backend` | distribution | string | `auto` |  | server |
| `save.compressionLevel` | distribution | int | `3` | 1 to 19 | server |
| `save.saveOnStop` | distribution | bool | `true` |  | server |
<!-- nobara:generated:end -->

`save.backend` names a backend, such as `disk`, or is `auto` for the first one
registered. `save.compressionLevel` is the zstd level of every blob: higher is
smaller and slower. `save.saveOnStop` makes a dedicated server that is asked to
stop from outside save its world a last time. They are read when nSave starts.

## Resources

None.

## Constraints

- The contract blocks until the medium answers: call it from background jobs,
  never from a loop thread.
- Any thread may call a backend and an open world, reads included, along
  with batches. One thread at a time uses a batch.
- Reading a blob that is stored allocates nothing once the destination buffer
  has grown; compressing and decompressing allocate nothing once the zstd
  contexts of the thread exist. Every other call of the contract may allocate:
  a job that calls it is not hot path code.
- nSave never opens a file: everything on the file system is in nSave.Disk,
  and no other module depends on nSave.Disk.
- Nothing on the medium depends on the order of a session: no runtime index is
  stored.
- Components are marked while modules initialize, before any entity world
  exists; marking later throws. Owners of grids and contributors are registered
  then too.
- Destroy the grids of a session in a `SessionEnded` handler, never in a
  `SessionEnding` one: the last save point may come after it, and a grid that is
  destroyed leaves the save.
- A converter may run in a background job: it reads its arguments and
  nothing else of the world.
- `IWorldSaves` is used on the loop thread. Without a point in progress, it adds
  no allocation to a frame, and none on the loop thread for a chunk that loads
  without entities: its jobs read and decode. Creating entities, and copying what
  leaves memory, allocate there.
- Hold a ticket on a chunk before writing in it, so that the save is read first.
- The freeze grows with what changed, not with what is in memory. It is
  measured by the profiler marker `save point freeze`, by
  `SavePointResult.FreezeDuration`, and in the log of each point. With one
  persistent entity per chunk of hilly terrain, on 12 logical processors in
  release, the median freeze is 1 ms for 100 changed chunks, 26 ms for 1,000,
  and 93 ms for 5,000; with nothing changed, it stays under 1 ms with 5,000
  chunks in memory. Above a thousand chunks, about half of it is garbage
  collection. Chunks that a generator made do not add to it: with 1,000
  of them since the last point, it is 0.4 ms, as with 1,000 chunks in memory and
  nothing changed. Each takes about 2 KiB on the disk, for hills with 6 blocks.

## Known limitations

- When the stored record of a chunk cannot be read, a point succeeds without the
  entities of that chunk, which only the log tells. A stored chunk that the
  medium fails to read makes every point that needs it fail.
- The mapping between entities and persistent ids keeps the entities that stopped
  being persistent before they were destroyed until the world closes.
- A persistent entity that walks into a chunk that is not loaded stays in memory
  until that chunk loads and unloads again.
- Each frame that follows the unloading of chunks goes through every persistent
  entity of the dimension once, to find those that leave: several frames in a row
  when many chunks leave at once, over several ticks (`voxel.unloadsPerTick`).
- A module that keeps the entity of a player who left keeps their data in memory
  too: what it holds is saved at each point, and leaves with the world.
- A grid that loads its chunks through tickets is not saved; the log says so once.
- A grid loads all its chunks at once, on one thread for their creation: a very
  large one takes time in the frame where it appears.
- A grid that moves into a place whose terrain is not loaded leaves memory, and
  stops there.
- A grid that some module changes through a batch at every tick never leaves memory.
- Chunk contributors are for the terrain: the chunks of a grid are saved without
  their sections, so their light is computed again.
- Two grids linked by a joint load and leave each on its own, and the joint is not
  saved.
- The groups of regions of a grid that returned to the pack, or that is gone, stay
  on the medium, empty.
- A persistent entity without a world transform has no chunk to be saved with:
  it is left out, with a warning. Keep its data in a participant.
- A point cannot be canceled, and nothing saves periodically.
- A world grows with every chunk that a generator makes, and nothing removes
  those that nobody changed.
- A block or an item that a module renamed is unknown under its former name:
  nothing maps the old identifier to the new one.
- An entity whose definition is gone keeps its persistent components only, and
  nothing stands for its look.
- An entity whose saved world transform cannot be read has no chunk to be saved
  with, unless its definition gives it one.
- `PersistentReferences.Resolve` gives the null entity for one that is not in
  memory, and saving the component again then loses the reference. Hold an
  `EntityReference` to keep it.
- The persistent ids of the entities destroyed since the world opened stay in
  memory until it closes.
- When the medium fails while nSave.Disk writes the root of the one
  container of a commit, the outcome of the commit is unknown: the new
  version may or may not be committed. The container then frees nothing and
  refuses writes until the world is opened again.
- Opening a world reads every name of its folder to find the containers that
  no commit published.
- On macOS, flushing a file or a folder asks the system to write it, but
  the drive may still hold it in its cache for a while: a power cut can lose
  the last commit.
- The session lock relies on the locks of the system: on Linux and macOS,
  .NET takes an advisory lock, which a process that does not ask for it
  ignores.
- nSave.Disk keeps every container it opened open until the world closes,
  and listing the groups opens them all: a large world can reach the limit of
  open files of the process.
- A container never shrinks: the room that replaced versions free is reused
  by later writes, but not given back to the file system.
- No backend other than nSave.Disk ships, and there is no tool to copy a world
  from one backend to another.
