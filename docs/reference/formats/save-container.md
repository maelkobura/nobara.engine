# The save container files `.nbw` and `.nbr`

This page is the reference for the container, the file in which the disk
backend of [nSave](../../../src/nSave/README.md), nSave.Disk, keeps the blobs
of one group of a world: `.nbw` for a named group, whose slots are texts, and
`.nbr` for an indexed group, such as a region of chunks, whose slots are
numbered. The engine writes and reads them; they are never edited by hand.

## Layout

A container is a sequence of segments of fixed size, a power of two from 512
bytes to 64 KiB; nSave.Disk writes segments of 1 KiB. Segment 0 holds the
header. Every other segment belongs to at most one blob. A blob occupies
consecutive segments, from the start of its first one; the end of its last
segment is unused.

The slots of the container are listed by its directory, which is a blob too.
One of the two roots of the header points to the current directory.

Every number is little-endian. Every checksum is a CRC-32C (Castagnoli), with
an initial value of `0xFFFFFFFF` and a final complement, as in iSCSI.

## Header

The header takes the first 128 bytes of segment 0; the rest of the segment is
zero.

| Offset | Size | Content |
| --- | --- | --- |
| 0 | 8 | Signature: `89 4E 42 43 0D 0A 1A 0A` (a byte above ASCII, `NBC`, then CR LF, EOF and LF, which a text transfer would alter). |
| 8 | 2 | Version of the format: `1`. A reader refuses any other version. |
| 10 | 1 | Kind: `1` for indexed, `2` for named. |
| 11 | 1 | Base-2 logarithm of the size of a segment, from 9 to 16. |
| 12 | 4 | Number of slots of an indexed container, from 1 to 65,536; `0` for a named one. |
| 16 | 44 | Zero. |
| 60 | 4 | Checksum of bytes 0 to 59. |
| 64 | 32 | Root 0. |
| 96 | 32 | Root 1. |

## Roots

| Offset in the root | Size | Content |
| --- | --- | --- |
| 0 | 8 | Sequence number of the publication, from 1. |
| 8 | 4 | First segment of the directory. |
| 12 | 4 | Length of the directory, in bytes. |
| 16 | 4 | Checksum of the directory. |
| 20 | 8 | Zero. |
| 28 | 4 | Checksum of the number of the root plus 1 (`1` for root 0, `2` for root 1) as a 4-byte value, followed by bytes 0 to 27 of the root: a root copied to the other place fails it. |

A root is valid when its checksum matches and its sequence number is not
zero. The current root is the valid root with the highest sequence number. When
neither root is valid, the container is empty if one of them is all zero,
and damaged otherwise.

## Directory

The directory starts with the number of entries (4 bytes), followed by the
entries, with no gap and nothing after them. An entry locates a blob:

| Field | Size | Content |
| --- | --- | --- |
| First segment | 4 | The first segment of the blob; `0` for an empty blob. |
| Length | 4 | The length of the blob, in bytes. |
| Checksum | 4 | The checksum of the blob; `0` for an empty blob. |

In an indexed container, each entry is preceded by the number of its slot
(4 bytes), and entries are sorted by slot number. In a named container, each
entry is preceded by the length of the name in bytes (2 bytes) and the name in
UTF-8, and entries are sorted by name, in ordinal order of the UTF-16 code
units. A slot without entry holds no blob.

## Publication

A container never writes a blob over a segment that the current directory
uses:

1. Each new blob is written to free segments. The file grows by blocks of
   segments when no run of free segments is long enough.
2. A new directory, which lists the new entries and the unchanged ones, is
   written to free segments, then the file is flushed to the medium.
3. The root that is not current is overwritten with the next sequence number
   and the new directory, then the file is flushed again. The new directory is
   now current.
4. The segments of the previous directory, and of the blobs it listed that the
   new one does not, are free again.

A crash before step 3 completes leaves the previous root current: the file is
as it was before the publication. A root torn in step 3 fails its checksum,
which has the same effect.

A commit that publishes several containers at once records their new roots
in the journal of the world before it writes any of them, and replays them
after a crash: see [the journal format](save-journal.md).

## Opening

A reader checks the signature, the version, then the checksum of the header,
takes the current root, reads the directory and checks its checksum. It
refuses a file that ends inside the header or the directory, whose header or
directory fails its checksum, whose directory is malformed, or in which two
blobs share a segment.

Every segment that the current directory and its entries do not use is free,
including segments written by a publication that never completed.

Reading a blob checks its checksum. A blob that lies past the end of the file
is reported as truncated, and a blob that fails its checksum as corrupted:
neither is ever returned.
