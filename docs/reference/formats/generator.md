# The `Generator` resource

A `Generator` resource defines a [generator](../../explanation/glossary.md#generator)
that a dimension may use: its type, the heights it fills, and how it chooses
its biomes. Its schema is `Schemas/generator.proto` of the module
`nobara.world`; a module that writes generators declares a dependency on
`nobara.world` and on the module that provides the type. The common structure
of a resource is described in [the `.nof` reference](nof.md).

## Example

```xml
<Nobara version="1.0.0" namespace="Example/Worlds">
  <Generator>
    <Name>Overworld</Name>                               <!-- generator:example.worlds.overworld -->
    <Content>
      <Type>example.terrain.hills</Type>
      <Band min="-64" max="255"/>
      <Fill>block:example.blocks.bedrock</Fill>
      <Selector>
        <Axis name="temperature">
          <Noise type="Simplex"><Frequency>0.002</Frequency><Octaves>4</Octaves></Noise>
        </Axis>
        <Axis name="depth"><Depth from="64"/></Axis>
      </Selector>
      <Stage name="example.terrain.caves" enabled="false"/>
    </Content>
  </Generator>
</Nobara>
```

## Content

| Element | Required | Content | Default |
| --- | --- | --- | --- |
| `<Type>` | Yes | The name of a type of generator, which a module registers in code. | |
| `<Band min="…" max="…"/>` | Yes | The heights of the lowest and of the highest blocks that the generator fills, both included. | |
| `<Fill>` | No | The block that fills everything under the band, in its default state. | Nothing. |
| `<Selector>` | No | How the generator chooses the biome of a position. | None. |
| `<Stage name="…" enabled="…"/>`, repeated | No | Turns one stage of the generator off, or on again in an override, including one that another module inserts. | Every stage is on. |

The name of a stage is in the documentation of the module that provides it. The
game does not load when the generator has no stage of that name, unless the
module at the start of the name is not active: the element then only gives a
warning, so a module can be removed.

Above the band, there is only air. The band limits what is generated, not where
a player builds.

### Selector

A `<Selector>` has from 1 to 32 `<Axis>`. Its attribute `type` names the
selector:

| `type` | Choice |
| --- | --- |
| `nobara.world.nearest`, when absent | The biome whose [target](#target) is the nearest to the values of the position. |
| `nobara.world.thresholds` | A single axis cut into slices. The target of each biome gives only `min`, the lowest value of its slice, which ends where the next one starts. Under every `min`, the lowest slice goes on. |
| Another name | A selector that a module registers in code. |

Each `<Axis>` has a `name` of lowercase letters, digits, and underscores, once
per selector, and one source for its value at a position:

| Source | Value |
| --- | --- |
| [`<Noise>`](noise.md) | A noise in two dimensions, for a climate that varies over the world. It is the same at every height. |
| `<Depth from="…"/>` | The number of blocks from the height `from`, 0 when absent, down to the position, for the biomes of caves. It is negative above. It does not follow the surface of the ground. |

For `nobara.world.nearest`, the distance to a target adds the squares of the
distances on each axis: 0 inside a range, otherwise the distance to its nearest
bound. The attribute `weight` of an `<Axis>`, above 0, multiplies the distance on
this axis. When it is absent, it is 1 divided by the amplitude for a noise, so
that every noise counts alike, and 1 for a depth, so that one block too deep
counts as much as a whole amplitude. At the same distance, the first biome by the
identifier of its parameters wins.

A biome covers whole cells of 4 × 4 × 4 blocks: the axes are read at the middle of
the cell.

## Settings of a type

The settings that only one type of generator understands are not in the
`Generator`. They are in a resource of a type that the generator module defines,
which names the generator:

```xml
<HillsSettings>
  <Name>Overworld</Name>
  <Content>
    <Generator>generator:example.worlds.overworld</Generator>
    <Steepness>1.5</Steepness>
  </Content>
</HillsSettings>
```

The schema of the module checks them, and an override changes one without
touching the generator. A generator has one resource of settings at most; its
type decides what happens without one.

## Biomes of a generator

A `Generator` does not list its biomes. It takes every resource of biome
parameters that names it, whatever the module that defines the resource. The
type of these resources belongs to the generator module:

```xml
<HillsBiome>
  <Name>Desert</Name>
  <Content>
    <Biome>biome:another.desert.dunes</Biome>
    <Generator>generator:example.worlds.overworld</Generator>
    <Target>
      <Axis name="temperature" min="0.5"/>
      <Axis name="depth" max="10"/>
    </Target>
    <Height>12</Height>
  </Content>
</HillsBiome>
```

A module thus adds a biome to the generator of another module with two
resources, a [`Biome`](biome.md) and its parameters, and overrides nothing. The
same biome may have several parameters, each with its own target.

### Target

`<Target>` places the biome on the axes of the selector. Its schema is
`Schemas/nobara/world/biome_target.proto`. Each `<Axis>` takes the `name` of an
axis of the generator, once, with either:

- `value`, for a point;
- `min`, `max`, or both, for a range. A side that is absent has no limit.

An axis that is not written plays no part in the choice of the biome. A biome of
the surface therefore needs a `max` on the depth, or it competes with the biomes
of the caves. A biome without a `<Target>` is never chosen by the selectors of
nWorld.

## Structures and features of a generator

A `Generator` does not list its [structures](../../explanation/glossary.md#structure) or
its [features](../../explanation/glossary.md#feature) either.
A [`Structure`](structure.md) or a [`Feature`](feature.md) names the biomes or the
generators where it is, whatever the module that defines it.

## Order

Generators, biomes, and axes are sorted by identifier or by name before a
generator reads them. The order in which the modules load, and the order in
which resources are written, change nothing.

## Errors

The schemas, the plugin `Nobara.World.Build`, and the plugins derived from it
report these errors when the module is built, with the file and the line:

| Code | Error |
| --- | --- |
| `NRC308` | `<Type>`, `<Band>`, or a bound of the band is missing. |
| `NRC401` | A block, a biome, or a generator does not exist. |
| `NWLD001` | The noise of an axis is not valid; see [the `<Noise>` reference](noise.md#errors). |
| `NWLD004` | The band holds no block: `min` is above `max`. |
| `NWLD005` | The name of a type, of a selector, or of a stage is not valid, or a stage is written twice. |
| `NWLD006` | The selector has no axis or more than 32, or an axis has a name that is not valid or used twice, no source, or a weight that is not above 0. |
| `NWLD007` | An axis of a target has a name that is not valid or used twice, or neither a value nor a range. |
| `NWLD008` | Two biomes of a generator have the same target. |
| `NWLD009` | A target names an axis that the generator does not have. |

`NWLD008` and `NWLD009` point at the parameters of the biome, not at an element
inside them. The build leaves both to the game for a resource that an override
changes.

The same rules apply again when the game starts, overrides applied. These are
errors at that time too: a type of generator or a selector that no active module
registers, axes or targets that do not suit the selector, two settings for the same generator, and parameters that name a generator of
another type. Each error names the resource, and the context does not start. Two
modules that give the same target to two biomes only cause a warning: the first
one, by the identifier of its parameters, hides the other.

## Hot reload

An open world keeps its generation settings. A resource of generation that is
changed while the game runs in development mode is not applied, and a warning
says so: restart the context to use the new settings.
