# The `HeightmapSettings` resource

A `HeightmapSettings` resource sets how a [generator](generator.md) of the type
`nobara.heightmap.terrain` mixes its biomes, and what caves and fluids it has. A generator has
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
      <Sea fluid="fluid:example.worlds.water" level="28"/>
      <Lake fluid="fluid:example.worlds.water" count="8" depth="5"/>
      <Pocket fluid="fluid:example.worlds.lava" count="4" depth="3" max="-20"/>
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
| `<Sea>` | No | The [sea](#fluids). | None. |
| `<Lake>` | No, repeated | A kind of [lake](#fluids). | None. |
| `<Pocket>` | No, repeated | A kind of [pocket](#fluids) in the caves. | None. |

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

### Fluids

The module `nobara.fluid.world` places the fluids. Without it, they are left out, with a
warning. The module that defines a [`Fluid`](fluid.md) is a dependency of the one that
names it here.

`<Sea>` covers the ground under a level:

| Attribute | Content | Default |
| --- | --- | --- |
| `fluid` | The fluid. Required. | |
| `level` | The height of its highest cells. Required. | |
| `floodCaves` | Whether every cave under the level is full of it. Otherwise the caves are dry, and none is carved in a block that touches the sea. | `false` |
| `reservoir` | Whether its cells are a [reservoir](../../explanation/glossary.md#reservoir). | `false` |

`<Lake>` fills hollows of the ground, and `<Pocket>` hollows in the floor of the caves:

| Attribute | Content | Default |
| --- | --- | --- |
| `fluid` | The fluid. Required. | |
| `count` | The number of attempts, above 0 and up to 256: for each area of 32 × 32 blocks for a lake, for each cube of 32 blocks for a pocket. A fraction is a chance. An attempt that finds no closed hollow places nothing. Required. | |
| `radius` | How far one goes from its origin, from 1 to 15 blocks. A larger hollow stays dry. | 15 |
| `depth` | The most blocks between its origin and its surface, from 1 to 16. Each one draws its own. | 4 |
| `min`, `max` | The heights of the lowest and of the highest origin. | The band. |
| `reservoir` | Whether its cells are a reservoir. | `false` |
| `canLeak` | Whether a hollow with a hole in its bottom, such as one over a cave, is filled too, from the origin up. Its fluid runs out once the chunks are loaded. Otherwise it stays dry. | `false` |

Where two hollows are one, the highest surface wins, whatever the order. Otherwise,
the order decides of the draws: add a new kind after the others, and these stay where
they are.

To turn the fluids off in an override, turn off the stages `nobara.heightmap.sea` and
`nobara.heightmap.pools` in the [`Generator`](generator.md#content).

## Errors

The schema and the plugin `Nobara.Heightmap.Build` report these errors when the
module is built, with the file, the line, and the column:

| Code | Error |
| --- | --- |
| `NRC308` | The generator, a fluid, the level of the sea, or a count is missing. |
| `NRC310` | The blend radius, the cover, or a value of a lake or of a pocket is out of its range. |
| `NRC401` | The generator or a fluid does not exist. |
| `NHMP002` | The threshold or a count is not above 0, or a `min` is above its `max`. |
| `NWLD001` | The noise is not valid; see [the `<Noise>` reference](noise.md#errors). |

The same rules apply again when the game starts, overrides applied: the error names
the resource, and the context does not start.

## Hot reload

An open world keeps its generation settings. A change made while the game runs in
development mode is not applied: a warning says that the context must restart.
