# The save records

This page is the reference for the records that
[nSave](../../../src/nSave/README.md) stores for the game: the metadata of
a world and of its dimensions, chunks, grids, entities and their
components, sections, and players. Each record is a protobuf message, defined in
`src/nSave/Nobara.Save/Schemas/save.proto`, which a backend stores as one
blob under a key, once compressed with zstd. Records are the same with every
backend: on disk, each group of keys is a
[container](save-container.md).

## Principles

- **A version in every record.** Each record that is a blob of its own
  starts with `format_version`, the version of this format it was written
  with: `1`. A reader refuses a record whose version is 0, which is not a
  record, with `Corrupted`, and one newer than its own with
  `UnsupportedVersion`, instead of reading it wrong.
- **Evolution by protobuf.** A later version adds fields with new numbers and
  never reuses or retypes one. A reader keeps the fields it does not know,
  and writes them again: a world saved by a newer engine and written by an
  older one keeps what the older one does not know.
- **No runtime index.** Block states are stored by their stable identifier,
  such as `block:example.blocks.lamp[lit=true]`, components by their
  qualified name, and entities by their [persistent
  id](../../explanation/glossary.md#persistent-id): never an index that a
  session gives.
- **The data of a module is nested.** The value of a component, a section,
  and the bytes that nVoxel writes are `bytes` fields: a reader without the
  module reads everything else, and keeps those bytes as they are (see
  [Absent modules](#absent-modules)).

## Keys

| Record | Group | Slot |
| --- | --- | --- |
| `WorldRecord` | `world` | `world` |
| `DimensionRecord` | `dimensions/<number>` | `dimension` |
| `ChunkRecord` of the terrain | `dimensions/<number>/terrain/<x>.<y>.<z>`, indexed, 512 slots | the chunk in its region |
| `ColumnRecord` of the terrain | `dimensions/<number>/columns/<x>.<z>`, indexed, 64 slots | the column in its region |
| `GridRecord` | `dimensions/<number>` | `grid/<id>` |
| `ChunkRecord` of a grid in the [grid pack](../../explanation/glossary.md#grid-pack) | `dimensions/<number>/grids` | `<id>/<x>.<y>.<z>` |
| `ChunkRecord` of a grid with regions of its own | `dimensions/<number>/grids/<id>/<x>.<y>.<z>`, indexed, 512 slots | the chunk in its region |
| `PlayerRecord` | `players/<uuid>` | `player` |
| `Section` | the group of the world, a dimension, or a player | `section/<module>/<name>` |

`<number>` is the number of the dimension in decimal, `0` for the default
one. A region holds 8 × 8 × 8 chunks of the terrain: its coordinates are the
ones of its chunks shifted right by 3, with their sign, and the slot of a
chunk is `(x & 7) + 8 × (y & 7) + 64 × (z & 7)`. The chunk `(9, 2, -17)` is
in the region `1.0.-3`, slot `1 + 16 + 448 = 465`. A region of columns holds 8 × 8
columns of chunks in the same way, in the slot `(x & 7) + 8 × (z & 7)`. `<id>` is
the persistent id of a grid in decimal: in the pack, `<x>.<y>.<z>` is the chunk
in the grid, and in a region, the chunk shifted right by 3, as for the terrain.
`<uuid>` is the UUID of the player in lowercase, with hyphens.

`SaveKeys` gives each key, so that no module writes a path by hand.

## Records

### `WorldRecord`

| Field | Content |
| --- | --- |
| `format_version` | The version of the format. |
| `uuid` | The [UUID of the world](../../explanation/glossary.md#world-uuid), 16 bytes in the byte order of RFC 9562. |
| `modules` | The identifier and version of each module of the context that last saved the world, sorted by identifier. |
| `next_persistent_id` | The persistent id the next persistent entity receives. It only grows. |
| `game_time` | The game time of the world, in ticks. |

### `DimensionRecord`

| Field | Content |
| --- | --- |
| `format_version` | The version of the format. |
| `generator` | The object identifier of the generator of the terrain; empty without one. |
| `seed` | The seed of the dimension, given to the generator. |
| `time` | The clock of the dimension, in ticks. |

### `ChunkRecord`

| Field | Content |
| --- | --- |
| `format_version` | The version of the format. |
| `voxel` | The chunk as nVoxel serializes it: palette, block states, natural flags, dense channels, block data, scheduled ticks. Empty when only the entities of the chunk were ever saved: its blocks are still to be made by the generator. |
| `block_states` | The stable identifier of each block state that the palette uses: the palette of `voxel` holds positions in this list, not runtime indices. |
| `sections` | What modules attach to the chunk, as `Section` messages without `format_version`. |
| `entities` | The persistent entities whose position is in the chunk, as `EntityRecord` messages. |

A chunk that a generator made has a record, whether something changed in it or
not. A chunk that nobody made has none until something changes in it. The entity
of a player is in their `PlayerRecord`, not in a chunk.

Reading a chunk maps each identifier of `block_states` to the runtime index
of the state in this context. An identifier that the context lacks is kept with
the cells that use it, and written again ([absent modules](#absent-modules)).
Two entries of the list may thus be shown as the same state. A chunk with an
identifier that is malformed is refused: it starts with `block:`, and its
properties, if any, end with `]`.

### `ColumnRecord`

| Field | Content |
| --- | --- |
| `format_version` | The version of the format. |
| `heights` | The highest opaque block of each of the 1,024 columns of blocks of the column of chunks, X first, `-2147483648` where none is known. |
| `generated_heights` | The highest opaque block that the generator gave each of them, in the same order, `-2147483648` where it gave none, or where that block was dug since. Empty when no chunk of the column was ever generated: its ground is not known. |

The chunks of a column are saved at different times, and some of them never: the
heights of the column are therefore in a record of their own, written when one of
its chunks was generated or changed. The generated heights are apart so that what
was dug is told from what is not known yet. A chunk that
loads receives them, so that the column knows its high chunks before they are in
memory. A record with another number of heights is left out: heights come from
blocks.

### `GridRecord`

A grid other than the terrain, such as a ship. The records of the grids of a
dimension are its index: they are read when the world opens, without the chunks.

| Field | Content |
| --- | --- |
| `format_version` | The version of the format. |
| `entity` | The entity of the grid, as an `EntityRecord`: its transform tells where the grid is. It never has a `parent`. |
| `owner` | The identifier of the module that created the grid. |
| `storage` | Where the chunks are: `PACK` or `REGIONS`. A record with another value is left out. |
| `chunks` | The coordinates of the chunks, three numbers for each, sorted. |
| `box` | The chunks of the terrain that the grid covers, both corners included. The grid loads when one of them does. |
| `bounds` | The bounds the grid was created with, in blocks; absent without any. |
| `sections` | What modules attach to the grid, as `Section` messages without `format_version`. |

The chunks of a grid are `ChunkRecord` messages without entities. A chunk that
holds nothing has no record and is not listed. A grid whose record or one of
whose chunks is damaged is not loaded, and the save keeps it as it is.

### `EntityRecord`

| Field | Content |
| --- | --- |
| `persistent_id` | The persistent id of the entity, never 0. |
| `definition` | The object identifier of the entity definition it was created from, such as `entity:example.animals.pig`; empty when it has none. |
| `components` | Its persistent components, as `ComponentRecord` messages, those of absent modules included. |
| `parent` | What the entity is attached to, as a `ParentRecord`; absent for a root, and when the parent is not persistent. |

An entity is created again from its definition, then each component of the
record replaces the value that the definition gives. A component that the
definition has and the record lacks keeps the value of the definition. A
component whose `data` cannot be read is written again with the same `version`
and `data`, until the game changes the component of that entity.

### `ParentRecord`

| Field | Content |
| --- | --- |
| `persistent_id` | The persistent id of the parent, which may be in another chunk, a player, or a grid. |
| `x`, `y`, `z` | The position in the frame of the parent. |
| `rotation_x` to `rotation_w` | The rotation in the frame of the parent, as a quaternion. |
| `scale_x`, `scale_y`, `scale_z` | The scale relative to the parent; three zeros stand for 1. |
| `destroyed_with_parent` | Whether the entity is destroyed with its parent, instead of detached. |

An entity whose parent is not in memory is where its transform puts it, and
keeps this record until the parent loads.

### `ComponentRecord`

| Field | Content |
| --- | --- |
| `type` | The qualified name of the component, such as `example.animals.health`. |
| `version` | The version of the component that wrote `data`, at least 1. |
| `data` | The message of the component, which its module defines, serialized. |

The world transform of an entity is the component
`nobara.entity.transform`, whose message is `TransformRecord`: the chunk of
the position, as three signed integers, the position in the chunk, the
rotation as a quaternion, and the scale. A scale whose three values are 0
stands for 1; a rotation that is absent, zero, or not finite reads as none.

### `Section`

| Field | Content |
| --- | --- |
| `module` | The identifier of the module that owns the section. |
| `name` | The name of the section in its module. |
| `version` | The version of the section that wrote `data`. |
| `data` | The content, which the module defines. |
| `format_version` | The version of the format when the section is a blob of its own; 0 in a chunk or grid record, which carries its own. |

In a chunk record, a section belongs to a [chunk
contributor](../../../src/nSave/README.md#chunk-contributors), and is written
with the blocks of the chunk, or when its module tells that it changed. In a grid record, it belongs to a [grid
contributor](../../../src/nSave/README.md#grids). Elsewhere, it belongs to a [save
participant](../../explanation/glossary.md#save-participant). It is written
when the data of its domain changed; until then, the one of an earlier save
point stays.

### `PlayerRecord`

| Field | Content |
| --- | --- |
| `format_version` | The version of the format. |
| `uuid` | The UUID of the player, 16 bytes in the byte order of RFC 9562. |
| `name` | The name of the player when it was last saved. |
| `dimension` | The dimension that the entity of the player is in. |
| `entity` | The entity of the player, as an `EntityRecord`; absent when the game gives players none. |

## Absent modules

A world may be opened by a context that lacks one of the modules that saved
it. Nothing of that module is lost: what it wrote becomes an
[orphan section](../../explanation/glossary.md#orphan-section), kept as it
was read and written again byte for byte.

- **A component** of an absent module stays with its entity, and is written
  again after the components of the context. An entity that only such
  components made persistent stays persistent.
- **A block** of an absent module keeps its identifier in `block_states`, and
  its cells keep their block data and their scheduled ticks. The game shows the
  [placeholder block](../../explanation/glossary.md#placeholder-block) in its
  place. A state that a block no longer has is kept in the same way, and the game
  shows the closest state of the block. The identifier leaves the cell when its
  block is broken, replaced, or changes state.
- **A section** of an absent module stays in its slot, in its chunk, or with its
  grid. A grid that an absent module created loads all the same, and keeps the
  name of that module.
- **A dense channel or a block data type** of an absent module stays in the
  chunk, which nVoxel reads with `KeepUnknown`. When a block of the chunk is
  replaced, the cell of such a channel returns to the default value that the
  channel was written with, and such block data of the cell is dropped:
  without the module, nothing can tell what its value should become. The
  network never reads with `KeepUnknown`: a client never receives what the
  server does not know.

## The chunk inside `voxel`

`voxel` is the serialization of nVoxel, version 3, whose block states are
positions in `block_states`. Each dense channel has its default value, as a varint
after its width, so that a channel unknown to the reader can still return a cell to
it.

Version 3 adds, after the default value, the names behind the indices that the
values hold in their low bits, such as the identifiers of fluids: the number of
these bits, 0 for a channel without names, then the count of names and each of
them. The values hold positions in this table, from 1 on. A chunk of version 2 is
still read.
