# The save records

This page is the reference for the records that
[nSave](../../../src/nSave/README.md) stores for the game: the metadata of
a world and of its dimensions, chunks, entities and their components,
sections, and players. Each record is a protobuf message, defined in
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
| `PlayerRecord` | `players/<uuid>` | `player` |
| `Section` | the group of the world, a dimension, or a player | `section/<module>/<name>` |

`<number>` is the number of the dimension in decimal, `0` for the default
one. A region holds 8 × 8 × 8 chunks of the terrain: its coordinates are the
ones of its chunks shifted right by 3, with their sign, and the slot of a
chunk is `(x & 7) + 8 × (y & 7) + 64 × (z & 7)`. The chunk `(9, 2, -17)` is
in the region `1.0.-3`, slot `1 + 16 + 448 = 465`. A region of columns holds 8 × 8
columns of chunks in the same way, in the slot `(x & 7) + 8 × (z & 7)`. `<uuid>` is the UUID of
the player in lowercase, with hyphens.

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
| `generator` | The object identifier of the generator of the terrain; empty without one. nSave does not fill it yet, and keeps the one it read. |
| `seed` | The seed of the generator. |
| `time` | The clock of the dimension, in ticks. |

### `ChunkRecord`

| Field | Content |
| --- | --- |
| `format_version` | The version of the format. |
| `voxel` | The chunk as nVoxel serializes it: palette, block states, natural flags, dense channels, block data, scheduled ticks. Empty when only the entities of the chunk were ever saved: its blocks come from the generator. |
| `block_states` | The stable identifier of each block state that the palette uses: the palette of `voxel` holds positions in this list, not runtime indices. |
| `sections` | What modules attach to the chunk, as `Section` messages without `format_version`. |
| `entities` | The persistent entities whose position is in the chunk, as `EntityRecord` messages. |

A chunk that nothing changed since the generator made it has no record. The
entity of a player is in their `PlayerRecord`, not in a chunk.

Reading a chunk maps each identifier of `block_states` to the runtime index
of the state in this context.

### `ColumnRecord`

| Field | Content |
| --- | --- |
| `format_version` | The version of the format. |
| `heights` | The highest opaque block of each of the 1,024 columns of blocks of the column of chunks, X first, `-2147483648` where none is known. |

The chunks of a column are saved at different times, and those that nothing
changed are not saved: the heights of the column are therefore in a record of
their own, written when the blocks of one of its chunks changed. A chunk that
loads receives them, so that the column knows its high chunks before they are in
memory. A record without exactly 1,024 heights is left out: heights come from
blocks.

### `EntityRecord`

| Field | Content |
| --- | --- |
| `persistent_id` | The persistent id of the entity, never 0. |
| `definition` | The object identifier of the entity definition it was created from, such as `entity:example.animals.pig`; empty when it has none. |
| `components` | Its persistent components, as `ComponentRecord` messages, those of absent modules included. |

An entity is created again from its definition, then each component of the
record replaces the value that the definition gives. A component that the
definition has and the record lacks keeps the value of the definition.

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
| `format_version` | The version of the format when the section is a blob of its own; 0 in a chunk record, which carries its own. |

In a chunk record, a section belongs to a [chunk
contributor](../../../src/nSave/README.md#chunk-contributors), and is written
with the blocks of the chunk. Elsewhere, it belongs to a [save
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
- **A section** of an absent module stays in its slot, or in its chunk.
- **A dense channel or a block data type** of an absent module stays in the
  chunk, which nVoxel reads with `KeepUnknown`. When a block of the chunk is
  replaced, the cell of such a channel returns to the default value that the
  channel was written with, and such block data of the cell is dropped:
  without the module, nothing can tell what its value should become. The
  network never reads with `KeepUnknown`: a client never receives what the
  server does not know.

## The chunk inside `voxel`

`voxel` is the serialization of nVoxel, version 2, whose block states are
positions in `block_states`. Version 2 records with each dense channel its
default value, as a varint after its width, so that a channel unknown to the
reader can still return a cell to it.
