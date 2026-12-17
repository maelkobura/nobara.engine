# The save journal file `.nbj`

This page is the reference for the journal, the file `journal.nbj` with
which the disk backend of [nSave](../../../src/nSave/README.md), nSave.Disk,
makes a commit atomic over every file of a world. Each file of a world is a
[container](save-container.md), which publishes atomically by itself; the
journal records the new root of each file that a commit changes, so that a
crash at any instant leaves either every file of the commit published or
none. The engine writes and reads it; it is never edited by hand.

## In the folder of a world

| Name | Content |
| --- | --- |
| `journal.nbj` | The journal: empty, except during a commit, or after a crash in one. |
| `session.lock` | The session lock: held open by the process that has the world open. |
| `*.nbw`, `*.nbr` | The containers, at the path of their group. |
| `*.nbw.tmp`, `*.nbr.tmp` | A container created since the last commit, which no commit has published yet. |

## Layout

The journal is empty, or holds one commit. Every number is little-endian.
The checksum is a CRC-32C (Castagnoli), with an initial value of
`0xFFFFFFFF` and a final complement, as in iSCSI.

| Offset | Size | Content |
| --- | --- | --- |
| 0 | 8 | Signature: `89 4E 42 4A 0D 0A 1A 0A` (a byte above ASCII, `NBJ`, then CR LF, EOF and LF, which a text transfer would alter). |
| 8 | 2 | Version of the format: `1`. |
| 10 | 2 | Zero. |
| 12 | 4 | Number of entries. |
| 16 | … | The entries, with no gap. |
| … | 4 | End marker: `45 4E 44 0A` (`END` and LF). |
| … | 4 | Checksum of every byte before it. |

The file ends right after the checksum.

## Entries

An entry is the new root of one container:

| Offset in the entry | Size | Content |
| --- | --- | --- |
| 0 | 1 | Kind of the container: `1` for indexed (`.nbr`), `2` for named (`.nbw`). |
| 1 | 1 | Flags: bit 0 is set when the file is new, and still has its temporary name. The other bits are zero. |
| 2 | 1 | Which root of the container to write: `0` or `1`. |
| 3 | 1 | Zero. |
| 4 | 2 | Length of the path of the group, in bytes. |
| 6 | n | Path of the group, in ASCII, such as `dimensions/overworld/terrain/0.0.0`. |
| 6 + n | 8 | Sequence number of the root. |
| 14 + n | 4 | First segment of the directory. |
| 18 + n | 4 | Length of the directory, in bytes. |
| 22 + n | 4 | Checksum of the directory. |

The file of an entry is the path of its group, relative to the folder of the
world, with the extension of its kind. Two entries never name the same path.

## Commit

A commit that changes several files, or creates one, runs in four steps:

1. Each file has its new blobs and its new directory written to free
   segments, then is flushed to the medium.
2. The journal is written with the new root of each file, then flushed. Once
   the flush returns, the commit is done.
3. Each new file is renamed from its temporary name, and its folder is
   flushed. Each file has its new root written over the root that is not
   current, then is flushed.
4. The journal is emptied, then flushed.

A commit that changes one file that exists needs no journal: the file
publishes by itself.

A new container is created, then flushed, with its temporary name: a file
with a final name is always one that a commit published.

## Opening

When it opens a world, nSave.Disk takes the session lock, then reads the
journal:

- **empty**: nothing to do;
- **complete**, with its signature, its end marker, and its checksum: each
  entry is replayed. A file that has only its temporary
  name takes its final name, then gets the root of the entry, unless one of
  its roots is valid with this sequence number or a later one. Replaying a
  journal twice, or a journal older than the files, changes nothing more;
- **incomplete**, because a crash tore it while step 2 wrote it: its
  signature is cut short or zero, or its end marker or its checksum is
  wrong. It is ignored, and the world is the one of the commit before.

A journal whose signature belongs to another format is refused, and so is a
journal of another version, complete or not: it may hold a commit that this
version cannot replay. A journal whose checksum holds was written whole: when
its entries do not add up to its length, when an entry is malformed, or when
it names a file that does not exist, it is refused as corrupted, never
ignored. In each case the
world does not open, and nothing is written.

The journal is then emptied, and every container that still has its
temporary name is deleted: no commit published it. Each container rebuilds
its map of free segments when it is opened, which frees the segments that a
commit wrote and never published.

## Session lock

`session.lock` is open without sharing for as long as the world is open: a
second opening, by another process or by the same one, is refused. The
system releases it when the process ends, even when it crashes, so the next
opening takes it with nothing to clean. The file holds one line of text that
names the process and the machine that opened the world last, for people who
look at the folder; nothing reads it.
