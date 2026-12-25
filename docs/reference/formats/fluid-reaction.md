# The `FluidReaction` resource

A `FluidReaction` resource says what happens where a [fluid](fluid.md) touches
another fluid, or a block: lava that turns into stone beside water, ice that melts.
The schema is `Schemas/fluid_reaction.proto` of the module `nobara.fluid`; a module
that writes a reaction declares a dependency on `nobara.fluid`. The common structure
of a resource is described in [the `.nof` reference](nof.md), and [make two fluids
react](../../guides/make-two-fluids-react.md) goes through an example.

## Example

```xml
<Nobara version="1.0.0" namespace="Example/Volcano">
  <FluidReaction>
    <Name>LavaSourceCools</Name>                         <!-- fluidreaction:example.volcano.lavasourcecools -->
    <Content>
      <Fluid>fluid:example.game.lava</Fluid>
      <WithFluid>fluid:example.game.water</WithFluid>
      <Source>true</Source>
      <Result block="block:example.volcano.obsidian"/>
    </Content>
  </FluidReaction>
</Nobara>
```

## Content

| Element | Content | Default |
| --- | --- | --- |
| `<Fluid>` | The fluid to which `<Source>`, `<Above>`, and `<Result>` apply. | Required. |
| `<WithFluid>`, `<WithBlock>`, `<WithTag>` | What it touches: another fluid, a block in any state, or the blocks of a [tag](nof.md#tags), written `#example.burns`. | Exactly one of the three. |
| `<Source>` | `true` when the cell of `<Fluid>` must be a [source](../../explanation/glossary.md#source), `false` when it must not. | Both. |
| `<Above>` | `true` when the cell of `<Fluid>` must be right above the other one, `false` when it must not. | Any side. |
| `<Priority>` | An integer: the highest one happens. See [priority](#priority). | 0 |
| `<Result>` | What the cell of `<Fluid>` becomes. | Unchanged. |
| `<WithResult>` | What the cell of the other fluid, or the block, becomes. | Unchanged. |

A reaction has a `<Result>`, a `<WithResult>`, or both. Each one has exactly one of
these attributes:

| Attribute | The cell |
| --- | --- |
| `block` | Holds this block, in its default state. The fluid that reacts is gone; a block that reacts leaves the fluid of its own cell, if it fits beside the new one. |
| `fluid` | Holds this fluid. With `source="true"`, for a fluid of the mode `Levels`, it is a source. |
| `empty="true"` | Loses its fluid, or its block. |

- A fluid that becomes another one keeps its amount, up to the
  [capacity](../../explanation/glossary.md#capacity) of the cell. A source, and a
  block that becomes a fluid, give a full cell.
- A fluid of the mode `Levels` without `source="true"` dries up, unless something
  feeds it.
- A fluid does not become a block in a cell that holds a block already, such as a
  slab: the cell stays as it is.
- A block of several cells does not react. It is an error to name one, and a tag that
  has some is accepted.
- A block does not react with the fluid of its own cell, only with those of the
  cells around it.

[Fluids](../../explanation/fluids.md#reactions) explains when a reaction happens.

## Priority

Two reactions meet when one contact fulfills both: the same pair, and conditions that
do not exclude each other. The one with the highest priority happens. With the same
priority, the first identifier in alphabetical order wins, whatever the order of the
modules, and a warning names both reactions:

- when the module is built, if the reactions name the same fluids, block, or tag, in
  the resources of the module and of its dependencies;
- when the game starts, for all of them, including a block with a reaction of its own that
  also has a tag with one, and the reactions of two modules that do not know each other.

When a cell touches several neighbors that react, only one reaction changes it: the one
with the highest priority, then the first identifier.

## Overrides

Another module changes a reaction with [an override](nof.md#overrides), as it does for
any resource, and adds one by writing it.

## Errors

The schema and the plugin `Nobara.Fluid.Build` report these problems when the
module is built, with the file, the line, and the column:

| Code | Error |
| --- | --- |
| `NFLD004` | A reaction has no partner or several, a fluid reacts with itself or with air, or the tag is not one of the blocks. |
| `NFLD005` | A reaction changes nothing, or a result does not have exactly one of `block`, `fluid`, and `empty`, or puts air, or `source` without a fluid. |
| `NFLD006` | A warning: two reactions of the same priority apply to the same contact. |

The other codes are those of [the resource
compiler](../../../tools/Nobara.ResourceCompiler/README.md#diagnostics).

The same rules apply again when the game starts, overrides applied, with those that need
the whole content: a fluid of the mode `Volume` is never a source, and a result is
not a block of several cells. Each error names the reaction, and the context does not
start. The warning `NFLD006` does not stop it.

## Hot reload

A reaction that is changed, added, or removed while the game runs in development mode
is not applied: a warning says that the context must restart.
