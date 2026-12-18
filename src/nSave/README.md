# nSave

This page is the module sheet of nSave, the save module, and of its backend
extension nSave.Disk. It describes what they provide to other modules and
the rules they enforce. Terms are defined in [the
glossary](../../docs/explanation/glossary.md).

## Purpose

nSave keeps the worlds of a server. It defines the
[storage contract](../../docs/explanation/glossary.md#storage-contract): a
world holds [blobs](../../docs/explanation/glossary.md#blob) under keys, and a
[storage batch](../../docs/explanation/glossary.md#storage-batch) of writes
and deletions becomes committed at once. The contract knows nothing of the
game, and nothing of files: a storage
[backend](../../docs/explanation/glossary.md#backend) keeps the blobs on its
medium. nSave keeps the registry of backends, chooses one when it starts, and
compresses blobs with zstd before any backend sees them.

nSave.Disk is the backend for the file system, on Windows, Linux, and
dedicated servers. It keeps each world in a folder, and each group of keys in
a [container](../../docs/explanation/glossary.md#container) file, whose
layout is specified in [the container format](../../docs/reference/formats/save-container.md).

nSave defines what a world holds for the game: the
[records](../../docs/reference/formats/save-records.md) of worlds,
dimensions, chunks, entities, and players, and the keys under which they are
stored. A save never holds a runtime index: block states are stored by
their stable identifier, and entities by their
[persistent id](../../docs/explanation/glossary.md#persistent-id). Modules
choose what is saved by marking
[persistent components](../../docs/explanation/glossary.md#persistent-component).
What a module absent from the context wrote is kept and written again
unchanged.

nSave opens the world of a [world
session](../../docs/explanation/glossary.md#world-session) and commits
[save points](../../docs/explanation/glossary.md#save-point) of it when the
game asks: each is the world at one tick, written while the game goes on.
Loading chunks, entities, and players comes later (see
[Known limitations](#known-limitations)).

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
| `IWorldSaves` | A game module chooses the world that the next session opens or creates, asks for save points, and duplicates worlds. |
| `SavePointResult` | How a point ended: success or the reason of the failure, the tick, the time, the freeze, what was captured, and the bytes written. |
| `ISaveParticipants`, `ISaveParticipant<TState, TMessage>` | Modules save data that is neither a component nor in a chunk, for the world, a dimension, or a player. |
| `IStorageBackends` | Backends register here during their initialization; `Active` is the backend nSave chose when it started. |
| `SaveCompression` | Compresses a blob into one zstd frame, and decompresses a frame, refusing malformed input. |
| `IPersistentComponents` | Modules mark the components that a save keeps, each with a converter to its protobuf message. |
| `SaveKeys` | The key of each record of a world. |
| `SaveFormat` | The version of the save format, and the reading of a record that checks it. |
| `Nobara.Save.Records` | The records, as protobuf messages: `WorldRecord`, `DimensionRecord`, `ChunkRecord`, `EntityRecord`, `ComponentRecord`, `Section`, `PlayerRecord`. |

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
is never touched.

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
  [UUID](../../docs/explanation/glossary.md#world-uuid), the modules that
  saved it, its game time, and the next persistent id;
- each dimension under `dimensions/<number>`;
- the chunks of the terrain of a dimension in regions of 8 × 8 × 8 chunks,
  indexed groups of 512 slots;
- each player under `players/<uuid>`;
- each section of a module that is not in a chunk in a slot
  `section/<module>/<name>` of the group of the world, a dimension, or a
  player.

A chunk record holds the chunk as nVoxel serializes it, the stable
identifier of each block state its palette uses, its column heights, the
sections of modules, and its persistent entities. Read in a context whose
blocks were registered in another order, each state finds its new index.
The layout is in [the save records](../../docs/reference/formats/save-records.md).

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
guide [Make a component persistent](../../docs/guides/make-a-component-persistent.md)
walks through it.

An entity record holds the persistent id of the entity, the entity
definition it was created from, and the value of each persistent component.
Reading it creates the entity from its definition, then gives it each value;
an unknown definition gives an entity without it, and is reported. A
converter that throws is charged to its module, and its component is
skipped.

### Persistent ids

A persistent entity receives its persistent id the first time it is saved
or named by another one, from a counter of the world that starts at 1 and
only grows: an id is never given twice, even once its entity is destroyed.
Reading an entity moves the counter past its id. A converter turns the
entities that a component names into ids with `PersistentReferences.GetId`,
and back with `Resolve`. nSave holds the mapping between runtime entities
and persistent ids; no component carries it.

### Absent modules

A world read in a context that lacks a module that saved it keeps what that
module wrote, as an
[orphan section](../../docs/explanation/glossary.md#orphan-section), and
writes it again byte for byte: a component stays with its entity, which
stays persistent; a section stays in its slot or its chunk; a dense channel
or block data of nVoxel stays in its chunk, read with `KeepUnknown`. A block
replaced resets the cell of such a channel to the default value it was
written with and drops such block data of the cell.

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
   UUID.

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
for the last point of a dedicated server, below. A point has three steps:

1. **Capture.** Before the next tick, on the loop thread, the simulation
   [freezes](../../docs/explanation/glossary.md#freeze) while what changed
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
  captured, scheduled ticks included. A chunk that the generator made and that
  nothing changed is not saved: the generator makes it again;
- **persistent entities**, with the chunk they are in. An entity that appeared,
  changed, moved to another chunk, or was destroyed makes nSave write the
  chunks concerned, each with all its entities. When such a chunk is not in
  memory, its blocks stay the ones of the save;
- **players**, those connected and those whose entity a module keeps after they
  left, with the entity bound to them in nNetwork.Entities. That entity is
  saved with the player, not with the chunk;
- **participants** whose data changed;
- the **metadata** of the world and of its dimensions: game time, clocks, next
  persistent id, and modules.

Grids other than the terrain, and their entities, are not captured.

When the storage refuses a point, the committed world is the one of the last
point, the requester receives the reason, and what the point captured waits in
memory: the next point writes it, with what changed since. A chunk whose stored
record cannot be read is never written over for the sake of its entities: the
error is logged, the rest of the point is committed, and the entities wait.

A point requested before the session ends is committed before the world closes,
and the end waits for it; once nSave has ended the session, in a `SessionEnded`
handler, a request is refused. When a dedicated server is asked to stop from outside,
such as by Ctrl+C or a service manager, nSave commits a last point by itself,
unless `save.saveOnStop` is `false`. It runs after the `SessionEnding` handlers
of the modules that depend on nSave. The game that hosts an integrated server
decides for itself, in a `SessionEnding` handler: nSave adds no point there.

### Save participants

A [save participant](../../docs/explanation/glossary.md#save-participant) saves
data of a module for a kind of domain: the world, each dimension, or each
player. A module registers it with `ISaveParticipants.Add` while it
initializes, with a name and a version, and calls `MarkChanged` on the handle
it receives when the data of a domain changes. `Capture` copies the data on
the loop thread during the freeze; `Serialize` turns the copy into a message in
a background job; `Load` receives the message when the domain loads, with the
version that wrote it.

Data that did not change keeps its section in the save, and nothing is written
for it; a domain without a section yet is captured at the first point. A
participant that throws in `Capture` or `Serialize` is charged to its module
once the point ended: the save keeps its previous section, and the next point
asks it again. The guide [Write a save
participant](../../docs/guides/write-a-save-participant.md) walks through it.

### Identity of the world

The [UUID](../../docs/explanation/glossary.md#world-uuid) of a world is part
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
container format](../../docs/reference/formats/save-container.md).

The largest blob is 64 MiB. The room left is the free space of the drive.

#### Atomicity

A commit that changes several containers, or creates one, goes through the
[journal](../../docs/explanation/glossary.md#journal) of the world,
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
format](../../docs/reference/formats/save-journal.md).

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

A world holds its [session lock](../../docs/explanation/glossary.md#session-lock),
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
  exists; marking later throws.
- A converter may run in a background job: it reads its arguments and
  nothing else of the world.
- `IWorldSaves` is used on the loop thread. Without a point in progress, it adds
  no allocation to a frame.
- The freeze grows with what changed, not with what is in memory. It is
  measured by the profiler marker `save point freeze`, by
  `SavePointResult.FreezeDuration`, and in the log of each point. With one
  persistent entity per chunk of hilly terrain, on 12 logical processors in
  release, the median freeze is 1 ms for 100 changed chunks, 26 ms for 1,000,
  and 93 ms for 5,000; with nothing changed, it stays under 1 ms with 5,000
  chunks in memory. Above a thousand chunks, about half of it is garbage
  collection.

## Known limitations

- nSave loads the metadata, the clocks, and the participants of the world and
  of its dimensions, but not yet chunks, entities, and players, nor the
  sections of players. Saving a world that was opened again therefore replaces
  the records of the chunks and players that the new session changed with what
  the session holds, without what the save held before.
- When the stored record of a chunk cannot be read, a point succeeds without the
  entities of that chunk, which only the log tells. A stored chunk that the
  medium fails to read makes every point that needs it fail.
- The mapping between entities and persistent ids keeps the entities of players,
  and those that stopped being persistent before they were destroyed, until the
  world closes.
- A chunk that changes and leaves memory before the next point loses what
  changed: nothing keeps it between points yet. Keep such chunks loaded, or
  save before they unload.
- Grids other than the terrain have no keys yet, and are not saved.
- A persistent entity without a world transform has no chunk to be saved with:
  it is left out, with a warning. Keep its data in a participant.
- A point cannot be canceled, and nothing saves periodically.
- A chunk that names a block state unknown to the context is refused: there
  is no substitute block yet.
- A reference to an entity that is not in memory reads as the null entity.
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
- Reading a key of a group that has no file looks for the file each time.
- A container never shrinks: the room that replaced versions free is reused
  by later writes, but not given back to the file system.
- No backend other than nSave.Disk ships, and there is no tool to copy a world
  from one backend to another.
