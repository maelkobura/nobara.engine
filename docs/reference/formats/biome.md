# The `Biome` resource

A `Biome` resource defines a [biome](../../explanation/glossary.md#biome): what
every module may know of it, whatever the generator that places it. How a
generator makes the biome is written in a second resource, the [biome
parameters](generator.md#biomes-of-a-generator), whose type belongs to the
generator. The schema is `Schemas/biome.proto` of the module `nobara.world`; a
module that writes biomes declares a dependency on `nobara.world`. The common
structure of a resource is described in [the `.nof` reference](nof.md).

## Example

```xml
<Nobara version="1.0.0" namespace="Example/Biomes">
  <Biome>
    <Name>Plains</Name>                                  <!-- biome:example.biomes.plains -->
    <Content>
      <Tints grass="#79C05A" foliage="#59AE30" water="#3F76E4">
        <Block block="block:example.blocks.fern" color="#4A8F2E"/>
      </Tints>
      <Climate temperature="0.8" humidity="0.4"/>
    </Content>
    <Tags><Tag>#example.temperate</Tag></Tags>
  </Biome>
</Nobara>
```

## Content

Every element is optional.

### Tints

| Attribute or element | Content | Default |
| --- | --- | --- |
| `grass`, `foliage`, `water` | A color, written `#RRGGBB` in sRGB. It multiplies the texture of the blocks and of the fluids that ask for it. | They keep their own color. |
| `<Block block="…" color="…"/>`, repeated | The color of one type of block in this biome, instead of the three others. A block is written once. | None. |

A block asks for one of the three with its free property
[`RenderBiomeTint`](../../../src/nWorld/README.md#colors-of-the-blocks), and a fluid with
[its own](fluid.md#tags-and-free-properties). In code, a
color that the biome does not give reads as white (`Biome.GrassColor`).

### Climate

| Attribute | Content | Default |
| --- | --- | --- |
| `temperature` | From the coldest, 0, to the hottest, 1. | 0.5 |
| `humidity` | From the driest, 0, to the wettest, 1. | 0.5 |

The climate describes the biome to the modules that read it, such as weather.
It does not place the biome: the target of the [biome
parameters](generator.md#target) does.

## Tags and free properties

The biome registry accepts [tags](nof.md#tags): `#example.temperate`, or
`#biome:example.temperate` in full. Values for other modules, such as an ambient
sound, are [free properties](nof.md#free-properties), which a module reads from
`Biome.Resource`.

## Errors

The schema and the plugin `Nobara.World.Build` report these errors when the
module is built, with the file, the line, and the column:

| Code | Error |
| --- | --- |
| `NRC310` | A temperature or a humidity is out of its range. |
| `NRC401` | A tint names a block that does not exist. |
| `NWLD002` | A tint is not a color, or a block has two. |

The other codes are those of [the resource
compiler](../../../tools/Nobara.ResourceCompiler/README.md#diagnostics).

The same rules apply again when the game starts, overrides applied. Each error
names the biome, and the context does not start. `NWLD003`, a climate out of
its range, can only come from an override.

## Hot reload

The tints of a biome that change while the game runs in development mode apply at
once: the chunks are drawn again with the new colors. The rest of the biome, and a
biome that is added or removed, are not applied: a warning says that the context must
restart.
