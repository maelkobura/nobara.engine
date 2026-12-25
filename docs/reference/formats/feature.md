# The `Feature` resource

A `Feature` resource defines a [feature](../../explanation/glossary.md#feature):
something that generation places many times, such as a tree, a vein of ore, a
boulder, or a plant. It says what is placed, how often, on which blocks, and in
which biomes. Its schema is `Schemas/feature.proto` of the module `nobara.world`;
a module that writes features declares a dependency on `nobara.world`. The common
structure of a resource is described in [the `.nof` reference](nof.md).

## Example

```xml
<Nobara version="1.0.0" namespace="Example/Features">
  <Feature>
    <Name>Oak</Name>                                      <!-- feature:example.features.oak -->
    <Content>
      <Tree log="block:example.features.log" leaves="block:example.features.leaves" minHeight="4" maxHeight="7"/>
      <Placement count="5"><Support tag="#example.soil"/></Placement>
      <Biome>biome:example.worlds.plains</Biome>
      <BiomeTag>#example.temperate</BiomeTag>
    </Content>
  </Feature>

  <Feature>
    <Name>Iron</Name>
    <Content>
      <Vein block="block:example.features.iron_ore" size="12"/>
      <Placement place="Underground" count="4" max="60"><Replace block="block:example.worlds.stone"/></Placement>
      <Generator>generator:example.worlds.overworld</Generator>
    </Content>
  </Feature>
</Nobara>
```

## Content

| Element | Required | Content | Default |
| --- | --- | --- | --- |
| A [shape](#shapes) | Yes, one | What is placed. | |
| [`<Placement>`](#placement) | Yes | How often, and at which places. | |
| `<Biome>`, repeated | See below | A biome where the feature grows. | |
| `<BiomeTag>`, repeated | See below | A tag of biomes: the feature grows in all its members. | |
| `<Generator>`, repeated | See below | A generator where the feature grows in every biome. | |
| `<Priority>` | No | An integer. Where [two features meet](#features-that-meet), the highest wins. | 0 |

A feature names at least one biome, tag, or generator. It grows wherever one of
them allows it. The biome that counts is the one at its origin: the block over the
ground for a feature on the surface.

The generator must have a stage for features. Those of the type
[`nobara.heightmap.terrain`](../../../src/Heightmap/README.md) have one.

## Shapes

Every block is placed in its default state, except the logs of a tree.

### `<Tree>`

| Attribute | Required | Content | Default |
| --- | --- | --- | --- |
| `log` | Yes | The block of the trunk. It stands up if it has the orientation `up`. | |
| `leaves` | No | The block of the leaves. | No leaves. |
| `minHeight`, `maxHeight` | Yes | The logs of the trunk, from 1 to 24. | |
| `radius` | No | The radius of the ball of leaves around the top of the trunk, from 1 to 8. | 2 |

The whole trunk must have room. Leaves that have none are left out.

### `<Vein>`

| Attribute | Required | Content |
| --- | --- | --- |
| `block` | Yes | The block of the vein. |
| `size` | Yes | The number of blocks on average, from 1 to 512, in rock without a hole. |

A vein is an ellipsoid. It needs a `<Replace>` in its placement: the rock where it
is, which it never leaves.

### `<Boulder>`

| Attribute | Required | Content |
| --- | --- | --- |
| `block` | Yes | The block of the boulder. |
| `minRadius`, `maxRadius` | Yes | The radius in blocks, from 0.5 to 16, drawn for each of the three axes. |

The middle of the boulder is at its origin. It sinks into the ground if the
`<Replace>` of its placement has the blocks of the ground, and not only the air.

### `<Plant>`

The attribute `block` names one block. When it occupies several cells, they are all
placed or none is, and each one at the height of the origin needs its `<Support>`.

### `<Custom>`

The attribute `type` names a type of feature that a module registers in code, such
as `example.terrain.crystal`: see [Add a feature](../../guides/add-a-feature.md). Its
settings are in a resource of that module, which names the feature.

## Placement

| Attribute | Required | Content | Default |
| --- | --- | --- | --- |
| `place` | No | `Surface` or `Underground`. | `Surface` |
| `count` | Yes | The number of attempts on average, from 0 to 256. It may be a fraction: `0.05` makes one attempt in 20 areas. | |
| `min`, `max` | No | The lowest and the highest origin, both included. | The band of the generator. |

| Element | Content | Default |
| --- | --- | --- |
| `<Support block="…"/>` or `<Support tag="…"/>`, repeated | What must be under the feature. | On the surface, any block but air. Underground, nothing is needed. |
| `<Replace block="…"/>` or `<Replace tag="…"/>`, repeated | What the feature may take the place of. | The air. |

- On the **surface**, the attempts are counted in each area of 32 × 32 blocks. The
  origin is the block over the ground.
- **Underground**, they are counted in each cube of 32 blocks, so the density does not
  depend on the height of the band. The origin is anywhere under the surface. With a
  `<Support>`, it goes down to the first floor, 8 blocks lower at most: this is how a
  mushroom finds the floor of a cave.

An attempt that does not suit the feature places nothing, and is not made again
elsewhere. The feature is then rarer than its `count`: in a biome that covers half of
an area, half of the attempts succeed. A feature that would cross the lowest or the
highest block of the band is not placed either.

`<Support>` and `<Replace>` look at the blocks that the stage before the features left,
never at another feature: a plant does not grow on a boulder.

## Features that meet

Where two features cover the same block, the first of these rules that tells them
apart decides:

1. a block that a feature placed whole or not at all needs, such as a plant of
   several cells, wins, even over the trunk of a tree, which then has a gap;
2. a block that the feature needs, such as a trunk, wins over one that it does not,
   such as a leaf or the blocks of a vein or a boulder;
3. the highest `<Priority>` wins;
4. the first object identifier wins;
5. for the same feature, the first one along Y, Z, then X, by chunk, then in the order
   of the draws.

Two plants of several cells are never mixed. When their
[extents](../../explanation/glossary.md#feature-extent) overlap, the second one, by the
rules 3 to 5, is not placed. This holds even if the first one gives way to a third: a
dense placement of such plants has fewer of them than there is room for.

## Settings of a world

The features that a generator places, their settings, and the members of the tags that they name
are part of its [generation settings](../../explanation/glossary.md#generation-settings).
A world that opens with other features keeps its chunks, and a feature may be cut at
the border between these chunks and the new ones.

## Errors

The schema and the plugin `Nobara.World.Build` report these errors when the module is
built, with the file and the line:

| Code | Error |
| --- | --- |
| `NRC307` | The feature has two shapes. |
| `NRC308` | `<Placement>`, its `count`, or a required attribute of a shape is missing. |
| `NRC310` | A number is out of its limits. |
| `NRC401` | A block, a biome, or a generator does not exist. |
| `NWLD005` | The name of the type of a `<Custom>` is not valid. |
| `NWLD010` | The feature has no shape, a minimum is above its maximum, or a vein has no `<Replace>`. |
| `NWLD011` | `min` is above `max`, or a `<Support>` or a `<Replace>` does not name either a block or a tag. |
| `NWLD012` | The feature names no biome, tag, or generator, or a tag of biomes that is not valid. |

The same rules apply again when the game starts, overrides applied. A type of feature
that no active module registers is an error at that time too, unless the module at the
start of its name is not active: the feature is then left out, with a warning. A tag
without a member, or a `<Generator>` without a stage for features, only gives a warning.
