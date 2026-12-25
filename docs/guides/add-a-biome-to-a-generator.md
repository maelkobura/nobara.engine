# Add a biome to a generator

This guide adds a swamp to the world of another module, without a line of code and
without changing that module. The resources come from
`src/Heightmap/Nobara.Heightmap.Tests/Samples/swamp.nof`, which the tests of
Heightmap compile and load.

Prerequisites:

- a module that defines a [generator](../explanation/glossary.md#generator) of the
  type `nobara.heightmap.terrain`: here `example.worlds`, with
  `generator:example.worlds.overworld`;
- another module, here `example.swamp`, with a dependency on `example.worlds`,
  `nobara.heightmap`, `nobara.world`, and `nobara.blocks`.

## 1. Find a place on the axes

The generator chooses a biome from its position on some axes. Read its
`<Selector>`, and the targets of the biomes that it has already:

| Biome | `temperature` | `humidity` |
| --- | --- | --- |
| Plains | 0 | 0.3 |
| Desert | 0.4 | -0.3 |
| Mountains | -0.4 | -0.1 |
| Swamp, to add | 0.3 | 0.4 |

The nearest target wins: the swamp takes the places that are warm and wet, mostly
from the plains. A noise is more often close to 0 than to its amplitude, so a target
far from 0 on every axis makes a rare biome.

## 2. Write the biome and its parameters

A [`Biome`](../reference/formats/biome.md) says what the other modules know of the
swamp. A [`HeightmapBiome`](../reference/formats/heightmap-biome.md) says how this
generator makes it, and names both:

```xml
<Nobara version="1.0.0" namespace="Example/Swamp">
  <Block><Name>Mud</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block>

  <Biome>
    <Name>Swamp</Name>
    <Content>
      <Tints grass="#6A7039" water="#617B64"/>
      <Climate temperature="0.7" humidity="1"/>
    </Content>
  </Biome>

  <HeightmapBiome>
    <Name>Swamp</Name>
    <Content>
      <Biome>biome:example.swamp.swamp</Biome>
      <Generator>generator:example.worlds.overworld</Generator>
      <Target><Axis name="temperature" value="0.3"/><Axis name="humidity" value="0.4"/></Target>
      <BaseHeight>22</BaseHeight>
      <Noise><Frequency>0.03</Frequency><Octaves>2</Octaves><Amplitude>2</Amplitude></Noise>
      <Layers>
        <Layer block="block:example.swamp.mud" depth="3"/>
        <Layer block="block:example.worlds.stone"/>
      </Layers>
    </Content>
  </HeightmapBiome>
</Nobara>
```

The base height is lower than that of the plains, 32. The ground goes down toward the
swamp over the [blend radius](../explanation/glossary.md#blend-radius) of the
generator.

If the generator has a `<Depth>` axis, add a `max` on it to the target. Without one,
the biome also competes with the biomes of the caves.

## 3. Check the result

Start a new world. A saved world keeps its chunks, and only the new ones have the
swamp: nWorld tells the game that [the generation settings
changed](../explanation/glossary.md#generation-settings).

The other biomes keep their relief where the swamp is not near.

## Troubleshooting

| Symptom | Cause |
| --- | --- |
| The biome is nowhere. | It has no `<Target>`, or other targets are nearer everywhere. |
| `NWLD008` when the module is built. | Another biome of the generator has the same target. |
| `NWLD009` when the module is built. | The target names an axis that the generator does not have. |
| The biome also covers the caves. | Its target has no `max` on the `<Depth>` axis. |
| A cliff at its border. | The blend radius of the generator is too small for the difference of height. |
