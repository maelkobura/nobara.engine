# The inventory records

This page is the reference for the protobuf messages of an
[attached inventory](../../explanation/glossary.md#attached-inventory) in a
save, defined in `src/nStorage/Nobara.Storage/Schemas/storage.proto`. An
inventory has no record of its own: it is nested in the data of its owner, in
the [save records](save-records.md) of nSave.

## Where it is

| Owner | Place | Message |
| --- | --- | --- |
| Block | The block data `nobara.storage.inventory` of its cell, in the record of its chunk; for a block of several cells, the origin. | `InventoryRecord` |
| Entity | The component `nobara.storage.inventory` of its record. | `InventoryRecord` |
| Player | The section `nobara.storage/inventories` of the player. | `InventoriesRecord` |
| Key | The section `nobara.storage/inventories` of the world. | `InventoriesRecord` |

A block without an inventory has no block data. An entity whose inventory was
never used has an empty message.

## `InventoryRecord`

| Field | Type | Content |
| --- | --- | --- |
| `layout` | `string` | The object identifier of the layout, such as `inventory:example.arms.chest`; empty for a layout made in code. |
| `sections` | `repeated InventorySectionRecord` | The sections that hold something, in the order of the layout. |

## `InventorySectionRecord`

| Field | Type | Content |
| --- | --- | --- |
| `name` | `string` | The name of the section. |
| `stacks` | `repeated PlacedStackRecord` | Its stacks, in the order of their slots. |

## `PlacedStackRecord`

| Field | Type | Content |
| --- | --- | --- |
| `slot` | `uint32` | The slot; in a grid, the top-left cell, counted row by row. |
| `rotated` | `bool` | Whether the stack is turned by 90° in its grid. |
| `stack` | [`ItemStackRecord`](item-stack.md#itemstackrecord) | The stack. |

## `InventoriesRecord` and `NamedInventoryRecord`

`InventoriesRecord` has one field, `inventories`, a `repeated
NamedInventoryRecord` sorted by name in ordinal order:

| Field | Type | Content |
| --- | --- | --- |
| `name` | `string` | The name of the inventory of the player, or the key. |
| `inventory` | `InventoryRecord` | Its content. |

## Reading

- The record is read at the first use of the inventory. Until then, it is
  written again with the values it was read with.
- The layout that the definition of the owner names comes before the one of
  the record, which may be older.
- A stack goes back to its slot, turned as it was. When the slot does not
  exist or is taken, such as after a change of the layout or of the size of an
  item, it goes to the first free place of the same section.
- The rules of the layout are not applied: the items were accepted once.
- A stack that finds no place, or cannot be read, stays in the record with its
  section and its slot, and the log warns. It is tried again the next time the
  owner loads.
