# The `Inventory` resource

An `Inventory` resource defines an [inventory
layout](../../explanation/glossary.md#inventory-layout) of
[nStorage](../../../src/nStorage/README.md): the sections of an inventory,
their shape, and their rules. Its schema is `Schemas/inventory.proto` of the
module `nobara.storage`; a module that writes layouts declares a dependency
on `nobara.storage`. The common structure of a resource is described in [the
`.nof` reference](nof.md).

## Example

```xml
<Nobara version="1.0.0" namespace="Example/Arms">
  <Inventory>
    <Name>Player</Name>                               <!-- inventory:example.arms.player -->
    <Content>
      <Section name="hotbar" layout="list" size="9"/>
      <Section name="bag" layout="grid" width="6" height="4"/>
      <Section name="equipment" layout="list" size="2" maxStack="1">
        <Slot index="0">
          <Accept tag="#example.arms.helmets"/>
        </Slot>
        <Slot index="1" predicate="example.arms.engraved"/>
      </Section>
    </Content>
  </Inventory>
</Nobara>
```

## Content

`<Content>` holds one `<Section>` at least. The sections of an inventory
have at most 4,096 slots together, the cells of its grids included.

### Section

| Attribute | Required | Content | Default |
| --- | --- | --- | --- |
| `name` | Yes | The name of the section, once per inventory: lowercase letters, digits, and underscores. | |
| `layout` | Yes | `list` or `grid`. | |
| `size` | For a list | The number of slots, at least 1. Not written for a grid. | |
| `width`, `height` | For a grid | The columns and the rows, at least 1. Not written for a list. | |
| `ownerOnly` | No | `true` when a server sends the content of the section only to the clients that own the inventory, not to those who open it. | `false` |

A list holds one stack per slot. In a grid, a stack covers the cells of its
size, the item component `nobara.storage.size`, and may be turned by 90°.

`ownerOnly` hides what the section holds, not the section: a client that only
views the inventory reads its slots as empty. See [inventories sent to
clients](../../../src/nStorage/README.md#inventories-sent-to-clients).

### Rules

A `<Section>`, and a `<Slot>` of a list, take these rules:

| Attribute or element | Content | Default |
| --- | --- | --- |
| `maxStack` | The largest number of items of one stack, at least 1. It lowers the maximum of the item and never raises it. | The maximum of the item. |
| `insert` | `false` when items do not go in. | `true` |
| `extract` | `false` when items do not go out. | `true` |
| `predicate` | The name of a filter that a module registers in code. | None. |
| `<Accept tag="…"/>`, repeated | A tag of the item registry. With one or more, an item has one of them at least. | Every item. |
| `<Refuse tag="…"/>`, repeated | A tag of the item registry. An item that has one is refused, even when `<Accept>` takes it. | None. |

A tag is written in its short form, `#example.arms.helmets`, or in full,
`#item:example.arms.helmets`.

### Slot

A `<Slot>` gives one slot of a list rules of its own. Its attribute `index`,
required, is the slot, from 0. A grid has no `<Slot>`.

An item passes the filters of the section and those of the slot. `maxStack`,
`insert`, and `extract` of the slot replace those of the section.

## Overrides

An override changes a layout for every inventory created from it:

```xml
<Nobara version="1.0.0" namespace="Example/Arms">
  <Inventory override="true">
    <Name>Player</Name>
    <Content>
      <Query field="name" value="hotbar">
        <Set field="size" value="12"/>
      </Query>
    </Content>
  </Inventory>
</Nobara>
```

## Errors

The schema and the plugin `Nobara.Storage.Build` report these errors when the
module is built, with the file, the line, and the column:

| Code | Error |
| --- | --- |
| `NRC310` | A number is less than its minimum. |
| `NSTO001` | `layout`, `size`, `width`, and `height` describe neither a list nor a grid, or there is no section. |
| `NSTO002` | The name of a section is not valid, or is used twice. |
| `NSTO003` | A `<Slot>` is outside its list, written twice, or in a grid. |
| `NSTO004` | A tag or the name of a predicate is not valid, or an override sets `maxStack` below 1. |
| `NSTO005` | The sections have more than 4,096 slots together. |

The other codes are those of [the resource
compiler](../../../tools/Nobara.ResourceCompiler/README.md#diagnostics).

The same rules apply again when the game starts, overrides applied. A tag
that no item has, and a predicate that no active module registers, are
errors at that time. Each error names the layout, and the context does not
start.

## Hot reload

In a development build, a layout that changes or appears applies to the
inventories created afterward; the others keep the layout they have. A
layout that fails its checks, or that is removed, is reported in the logs, and
the previous one stays.
