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

nSave does not yet write any game data: the records of worlds, chunks,
entities, and players, the save points, and loading come later (see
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
No module.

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
| `IStorageBackends` | Backends register here during their initialization; `Active` is the backend nSave chose when it started. |
| `SaveCompression` | Compresses a blob into one zstd frame, and decompresses a frame, refusing malformed input. |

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
<!-- nobara:generated:end -->

`save.backend` names a backend, such as `disk`, or is `auto` for the first one
registered. `save.compressionLevel` is the zstd level of every blob: higher is
smaller and slower. Both are read when nSave starts.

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

## Known limitations

- nSave writes no game data yet: no records of worlds, chunks, entities, or
  players, no save point, no loading, and no API to create or duplicate a
  world for a game.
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
