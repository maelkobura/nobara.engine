# The item stack

This page is the reference for the forms of an [item
stack](../../explanation/glossary.md#item-stack) that
[nStorage](../../../src/nStorage/README.md) writes: the protobuf message that
a save holds, defined in `src/nStorage/Nobara.Storage/Schemas/storage.proto`,
and the bytes that travel on the network. A module that saves stacks nests the
message in its own records, as the [inventory records](inventory-record.md)
do; the [save records](save-records.md) give the rules those records follow.

## Principles

- **Differences only.** A stack holds what differs from the default
  components of its item: a value changed or added, a default component
  removed. The defaults stay in the `.nof` file of the item.
- **No runtime index in a save.** The item is stored by its object
  identifier, and each component by the qualified name of its type, so that
  a context with other indices reads the stack.
- **One message per component type.** The value of a component is the
  protobuf message that its type gives
  ([nItems](../../../src/nItems/README.md#persistent-item-components)), in a
  save and on the network.
- **Absent modules.** A reader that lacks the type of a component keeps its
  entry, and writes it again unchanged. A reader that lacks the item keeps the
  whole record, and shows a [placeholder
  item](../../explanation/glossary.md#placeholder-item).

## `ItemStackRecord`

| Field | Type | Content |
| --- | --- | --- |
| `item` | `string` | The object identifier of the item, such as `item:example.food.steak`. |
| `count` | `uint32` | The number of items, at least 1. |
| `components` | `repeated StackComponentRecord` | The differences, sorted by name in ordinal order. |

## `StackComponentRecord`

| Field | Type | Content |
| --- | --- | --- |
| `name` | `string` | The qualified name of the component type, such as `example.arms.engraving`. |
| `version` | `uint32` | The version of the type that wrote the value, at least 1; 0 for a removed component. |
| `value` | `bytes` | The message of the value; empty for a removed component. |
| `removed` | `bool` | Whether the stack removed the default component of that name. |

A reader:

- refuses a record without an item, or with a count of 0;
- keeps a record that names an item no module defines, with its components in the
  order and with the bytes they had, and writes it again with the current count.
  Splitting the stack writes one such record per part. It reads only
  `nobara.storage.identity`, so that the identity is never given again;
- drops an entry equal to the default of the item, and a removal of a
  component that the item does not have;
- keeps the entry of a type that no active module registers, or that has no
  message, as it is.

## Components of nStorage

| Component | Message | Fields |
| --- | --- | --- |
| `nobara.storage.size` | `ItemSizeRecord` | `width`, `height`: `uint32`, at least 1. |
| `nobara.storage.identity` | `UniqueItemIdRecord` | `value`: `fixed64`, from 1. |

The counter of unique identities is the section `section/nobara.storage/identities`
of the world, an `ItemIdentitiesRecord` whose `next` (`uint64`) is the
identity that the next unique item receives.

## On the network

A stack is written with the [wire format](../../../src/nNetwork/README.md#wire-format)
of nNetwork, indices in the numbering of the server:

| Value | Encoding |
| --- | --- |
| Item | Variable-length integer: 0 for the empty stack, which ends there; otherwise 1 + the index of the item in the session table `items.types`. |
| Count | Variable-length integer, from 1 to the maximum stack size of the item. |
| Changed components | Variable-length count, then for each: the index of its type in the session table `storage.components`, the length of its message as a variable-length integer, and the message as raw bytes. |
| Removed components | Variable-length count, then the index of each type. |

Values are written with the version of their type, which both sides share:
the handshake checks that they run the same modules. A message is at most
64 KiB long. The components of absent modules are not written. A stack whose
item no module defines is written as the item `item:nobara.placeholder`, with
its count and no component. A server
refuses a stack from a client that holds `nobara.storage.identity`.
