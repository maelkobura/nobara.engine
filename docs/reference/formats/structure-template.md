# The structure template

This page is the reference for the `.nbst` file, a box of blocks that a
[`Structure`](structure.md) places. The game [exports
it](../../guides/export-a-structure.md). It is a protobuf message, `StructureTemplateFile`,
defined in `src/nWorld/Nobara.World/Schemas/structure_template.proto`.

## Principles

- **No runtime index.** The file names each block state by its stable identifier: it stays
  valid when a module is added.
- **The blocks of nVoxel.** The box is cut into parts of 32 × 32 × 32 blocks, each in the
  binary form of a [chunk](../../../src/nVoxel/README.md), with its block data.
- **Air is a block.** A cell of air digs. A cell that leaves the world as it is has a mark
  of its own.

## `StructureTemplateFile`

| Field | Type | Content |
| --- | --- | --- |
| `format` | `uint32` | 1. |
| `size_x`, `size_y`, `size_z` | `uint32` | The blocks along each axis, from 1 to 256, and 4,194,304 in all at most. |
| `block_states` | `repeated string` | The states that the file uses, such as `block:example.blocks.lamp[lit=true]`. The palettes of the parts hold positions in this table. |
| `parts` | `repeated StructureTemplatePart` | The parts from the lowest corner: X varies first, then Z, then Y. |

## `StructureTemplatePart`

| Field | Type | Content |
| --- | --- | --- |
| `blocks` | `bytes` | The blocks and their data. Beyond the size of the box, they are air and are not read. |
| `unchanged` | `bytes` | One bit for each cell that leaves the world as it is: 4,096 bytes, or none when the part has no such cell. The cell `i` is the bit `i % 8` of the byte `i / 8`, and `i` is `x + 32 × (z + 32 × y)`. |

## Turns

A template is placed after 0 to 3 clockwise quarter turns, seen from above. The states turn
with their property `orientation`, and the block data with the function that its type
declares, `IBlockDataType.Rotate`.

A [block of several cells](../../explanation/glossary.md#multiblock) turns only with
[`<Orientations>`](block.md#orientations). Without them, a structure that holds one stays
still, with `rotate="false"` and pieces without `turns`, unless its cells are one over the
other.

## Errors

The game does not start with a template that:

- has another `format`, a size out of the limits, or a number of parts that does not match
  its size;
- names a block state that does not exist, or a type of block data that no module declares;
- holds a [block of several cells](../../explanation/glossary.md#multiblock) without all its cells.

The message names the structure, the file, and the block.
