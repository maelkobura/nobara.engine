# The `Fluid` resource

A `Fluid` resource defines a fluid that the cells of a grid may hold beside their
block, in the [fluid layer](../../explanation/glossary.md#fluid-layer). The schema
is `Schemas/fluid.proto` of the module `nobara.fluid`; a module that writes fluids
declares a dependency on `nobara.fluid`. The common structure of a resource is
described in [the `.nof` reference](nof.md).

## Example

```xml
<Nobara version="1.0.0" namespace="Example/Fluids">
  <Fluid>
    <Name>Water</Name>                                   <!-- fluid:example.fluids.water -->
    <Content>
      <Mode>Levels</Mode>
      <Viscosity>5</Viscosity>
      <FlowDistance>7</FlowDistance>
      <FormsSources>true</FormsSources>
      <Density>1000</Density>
      <Appearance texture="texture:example.fluids.water" color="#3F76E4">
        <Fog color="#050533" distance="24"/>
      </Appearance>
    </Content>
    <Tags><Tag>#example.drinkable</Tag></Tags>
  </Fluid>
</Nobara>
```

## Content

| Element | Content | Default |
| --- | --- | --- |
| `<Mode>` | How the fluid moves: `Levels` or `Volume`. | Required. |
| `<Viscosity>` | The number of ticks between two updates of a cell, from 1 to 1,200. | 5 |
| `<FlowDistance>` | The number of blocks that the fluid runs from its source on flat ground, from 1 to 64. For the mode `Levels` only. | 7 |
| `<FormsSources>` | Whether a cell between two sources becomes a source. For the mode `Levels` only. | `true` |
| `<Density>` | The mass of a cubic meter, in kilograms, above 0. Where two fluids reach a cell with the same level, the denser one takes it. | 1000, the one of water. |
| `<Appearance>` | What a renderer shows of the fluid. | None. |

### Mode

- `Levels`: levels that run down from [sources](../../explanation/glossary.md#source),
  which never empty. The fluid that a block pushes out is lost. [Fluids](../../explanation/fluids.md)
  explains how it runs.
- `Volume`: a volume that falls and levels, and is neither made nor lost, apart from
  [residue](../../explanation/glossary.md#residue). See [volumes](../../explanation/fluids.md#volumes).

The mode does not change what a cell holds: a fluid and an amount from 0 to 255,
whatever the mode.

### Appearance

| Attribute or element | Content | Default |
| --- | --- | --- |
| `texture` | The [texture](texture.md) of the surface and of the sides. Its alpha is the opacity of the fluid: with one texel that is not opaque, the fluid is drawn transparent. Where the fluid flows, the texture runs from its top to its bottom. | None: the checker of a missing block. |
| `color` | A color, written `#RRGGBB` in sRGB, that multiplies the texture. | White, which leaves the texture as it is. |
| `<Fog color="…" distance="…"/>` | The fog seen from inside the fluid. `color` is required; `distance` is the number of blocks from which only the fog is seen, above 0. | None; the distance is 16. |

## Tags and free properties

The fluid registry accepts [tags](nof.md#tags): `#example.drinkable`, or
`#fluid:example.drinkable` in full. Values for other modules are [free
properties](nof.md#free-properties), which a module reads from `Fluid.Resource`.

Modules of the engine read these:

| Property | Type | Effect |
| --- | --- | --- |
| `LightEmission` | One level from 0 to 15, or three levels (red, green, blue) | With nLighting, the [light](../../../src/nFluid/README.md#light) that a cell of the fluid emits: `15 8 2` for lava. |
| `LightFilter` | The same | With nLighting, the levels that a cell takes from the light that enters it, on top of the level that light loses at each block. |
| `RenderBiomeTint` | `grass`, `foliage`, or `water` | With nFluid.Renderer and nWorld, the fluid takes that [color of the biome](biome.md) of each cell instead of its `color`, where the biome gives one. Another value stops the client. |

What a fluid does where it touches another one, or a block, is a resource of its own: see
[`FluidReaction`](fluid-reaction.md).

The properties by which a block refuses fluids, or is destroyed by them, belong to
the block: see [the nFluid module
sheet](../../../src/nFluid/README.md#capacity).

## Errors

The schema and the plugin `Nobara.Fluid.Build` report these errors when the
module is built, with the file, the line, and the column:

| Code | Error |
| --- | --- |
| `NRC310` | A viscosity, a flow distance, a density, or a fog distance is out of its range. |
| `NFLD001` | A color is not written `#RRGGBB`. |
| `NFLD002` | A fluid whose mode is not `Levels` has a flow distance, or tells whether it forms sources. |
| `NFLD003` | A density or a fog distance is 0. |

The other codes are those of [the resource
compiler](../../../tools/Nobara.ResourceCompiler/README.md#diagnostics).

The same rules apply again when the game starts, overrides applied, and so do those of
`LightEmission` and `LightFilter`, which only nLighting reads. Each error
names the fluid, and the context does not start. A distribution with more than 63
fluids does not start either.

## Hot reload

A fluid that is changed, added, or removed while the game runs in development mode
is not applied: a warning says that the context must restart.
