# The `HeightmapBiome` resource

A `HeightmapBiome` resource gives a [biome](biome.md) its place, its relief, and
its layers of blocks in a [generator](generator.md) of the type
`nobara.heightmap.terrain`. It is the [biome
parameters](../../explanation/glossary.md#biome-parameters) of this type. The
schema is `Schemas/heightmap.proto` of the module `nobara.heightmap`; a module that
writes one declares a dependency on `nobara.heightmap`. The common structure of a
resource is described in [the `.nof` reference](nof.md).

## Example

```xml
<Nobara version="1.0.0" namespace="Example/Worlds">
  <HeightmapBiome>
    <Name>Plains</Name>                                  <!-- heightmapbiome:example.worlds.plains -->
    <Content>
      <Biome>biome:example.worlds.plains</Biome>
      <Generator>generator:example.worlds.overworld</Generator>
      <Target><Axis name="temperature" value="0"/><Axis name="humidity" value="0.3"/></Target>
      <BaseHeight>32</BaseHeight>
      <Noise><Frequency>0.01</Frequency><Octaves>4</Octaves><Amplitude>12</Amplitude></Noise>
      <Layers>
        <Layer block="block:example.worlds.grass" depth="1"/>
        <Layer block="block:example.worlds.dirt" depth="4"/>
        <Layer block="block:example.worlds.stone"/>
      </Layers>
    </Content>
  </HeightmapBiome>
</Nobara>
```

## Content

| Element | Required | Content | Default |
| --- | --- | --- | --- |
| `<Biome>` | Yes | The biome. | |
| `<Generator>` | Yes | The generator that makes it. | |
| `<Target>` | No | The place of the biome on the axes of the selector: see [`<Target>`](generator.md#target). | None: the selectors of nWorld never choose the biome. |
| `<BaseHeight>` | Yes | The height of the highest block of the ground, before the noise. | |
| `<Noise>` | No | What is added to the base height: see [the `<Noise>` element](noise.md). Its amplitude is a number of blocks. | Flat ground. |
| `<Layers>` | Yes | The blocks, from the surface down. | |

Give a biome of the surface a `max` on the `<Depth>` axis of the generator, if it has
one. The surface is where this axis starts, whatever the height of the ground.

### Layers

Each `<Layer>` has:

- `block`, placed in its default state;
- `depth`, its number of blocks, from 1 to 65,536. Every layer has one, except the
  last, which has none and fills everything down to the bottom of the band.

One layer alone is enough: it fills the whole ground.

## Errors

The schema and the plugin `Nobara.Heightmap.Build` report these errors when the
module is built, with the file, the line, and the column:

| Code | Error |
| --- | --- |
| `NRC308` | A required element is missing, or `<Layers>` is empty. |
| `NRC310` | A depth is out of its range. |
| `NRC401` | The biome, the generator, or a block does not exist. |
| `NHMP001` | The last layer has a depth, or another one has none. |
| `NWLD001`, `NWLD007` to `NWLD009` | The noise or the target is not valid: see [the errors of generation](generator.md#errors). |

The same rules apply again when the game starts, overrides applied: the error names
the resource, and the context does not start.

## Hot reload

An open world keeps its generation settings. A change made while the game runs in
development mode is not applied: a warning says that the context must restart.
