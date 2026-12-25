# The `HeightmapSettings` resource

A `HeightmapSettings` resource sets how a [generator](generator.md) of the type
`nobara.heightmap.terrain` mixes its biomes, and what caves it has. A generator has
one at most. The schema is `Schemas/heightmap.proto` of the module
`nobara.heightmap`; a module that writes one declares a dependency on
`nobara.heightmap`. The common structure of a resource is described in [the `.nof`
reference](nof.md).

## Example

```xml
<Nobara version="1.0.0" namespace="Example/Worlds">
  <HeightmapSettings>
    <Name>Overworld</Name>                               <!-- heightmapsettings:example.worlds.overworld -->
    <Content>
      <Generator>generator:example.worlds.overworld</Generator>
      <BlendRadius>24</BlendRadius>
      <Caves threshold="0.1" max="40" cover="6">
        <Noise><Frequency>0.02</Frequency><Octaves>2</Octaves></Noise>
      </Caves>
    </Content>
  </HeightmapSettings>
</Nobara>
```

## Content

| Element | Required | Content | Default |
| --- | --- | --- | --- |
| `<Generator>` | Yes | The generator. | |
| `<BlendRadius>` | No | The [blend radius](../../explanation/glossary.md#blend-radius): how far a biome weighs on the height of the ground around it, in blocks, from 4 to 64. A larger one gives longer slopes. | 16 |
| `<Caves>` | No | The caves. | None. |

### Caves

Every attribute is optional: `<Caves/>` alone gives caves that open on the surface.

| Attribute or element | Content | Default |
| --- | --- | --- |
| `threshold` | The width of the tunnels, above 0, in the unit of the amplitude of the noise. Twice the threshold gives tunnels about twice as wide. | 0.08 |
| `min`, `max` | The heights of the lowest and of the highest blocks carved. | The band, whose lowest layer of blocks always stays. |
| `cover` | The number of blocks kept under the surface of each column. | 0: the tunnels open on it. |
| `<Noise>` | The shape of the tunnels: see [the `<Noise>` element](noise.md). A higher frequency gives more tunnels, closer together and narrower. | `Perlin`, a frequency of 0.015, 2 octaves, an amplitude of 1. |

The tunnels narrow over the 8 blocks before `min`, `max`, and the cover.

To turn the caves off in an override, turn off the stage `nobara.heightmap.caves`
in the [`Generator`](generator.md#content).

## Errors

The schema and the plugin `Nobara.Heightmap.Build` report these errors when the
module is built, with the file, the line, and the column:

| Code | Error |
| --- | --- |
| `NRC308` | The generator is missing. |
| `NRC310` | The blend radius or the cover is out of its range. |
| `NRC401` | The generator does not exist. |
| `NHMP002` | The threshold is not above 0, or `min` is above `max`. |
| `NWLD001` | The noise is not valid; see [the `<Noise>` reference](noise.md#errors). |

The same rules apply again when the game starts, overrides applied: the error names
the resource, and the context does not start.

## Hot reload

An open world keeps its generation settings. A change made while the game runs in
development mode is not applied: a warning says that the context must restart.
