# Heightmap

This page is the module sheet of Heightmap, a generator of worlds whose ground
has one height for each column of blocks. It describes what it provides to other
modules and the rules it enforces. Terms are defined in [the
glossary](../../docs/explanation/glossary.md).

## Purpose

Heightmap generates hills, layers of blocks, caves, and fluids from resources: a game
writes [biomes](../../docs/explanation/glossary.md#biome) and no code. It is the
reference generator of [nWorld](../nWorld/README.md), and an example for others:
each part is a [stage](../../docs/explanation/glossary.md#generation-stage) that
another module may follow or replace. [Add a biome to a
generator](../../docs/guides/add-a-biome-to-a-generator.md) starts from it.

## Status

`experimental`

## Level

<!-- nobara:generated:begin level -->
Game module, on the client and on the server.
<!-- nobara:generated:end -->

A client loads the resource types, which the modules of biomes use, and
generates nothing.

## Dependencies

<!-- nobara:generated:begin dependencies -->
| Module | Versions | Kind |
| --- | --- | --- |
| `nobara.blocks` | `^1.0` | Required |
| `nobara.voxel` | `^1.0` | Required |
| `nobara.world` | `^1.0` | Required |
| `nobara.fluid` | `^1.0` | Optional |
| `nobara.fluid.world` | `^1.0` | Optional |
<!-- nobara:generated:end -->

## Entry points

The module publishes no service. It registers the type of generator
`nobara.heightmap.terrain`, which a
[`Generator`](../../docs/reference/formats/generator.md) names in its `<Type>`.
The generator needs a `<Selector>` and at least one
[`HeightmapBiome`](../../docs/reference/formats/heightmap-biome.md) with a
`<Target>`; without them, the session does not start.

### Stages

| Stage or insertion point | Work |
| --- | --- |
| `nobara.heightmap.terrain` | Finds the height of each column, and fills what is under it with the last layer of its biome. |
| `InsertionPoints.Terrain` | |
| `nobara.heightmap.surface` | Places the other layers, from the height down. |
| `nobara.heightmap.caves` | Carves the caves. |
| `InsertionPoints.Ground` | |
| `nobara.heightmap.structures` | Places the [structures](../../docs/explanation/glossary.md#structure): ruins, villages. |
| `nobara.heightmap.features` | Places the [features](../../docs/explanation/glossary.md#feature): trees, ores, boulders, plants. |
| `nobara.heightmap.sea` | Fills the sea. |
| `nobara.heightmap.pools` | Fills the lakes and the pockets. |
| `InsertionPoints.Decoration` | |

The last two exist only for a generator whose settings have such fluids; otherwise, their
names are insertion points.

nWorld chooses the biomes before the first stage, and finds the highest blocks of
the columns after the last one: neither is a stage of this module.

Three stages may read the chunks around their own: the caves, beside a sea that does not
flood them; the features, as far as the largest one needs; the lakes and the pockets. In
a world without any of these, a chunk is generated alone.

### Height of the ground

The height of a biome at a column is its `<BaseHeight>` plus its `<Noise>`. Near a
border, the heights of the biomes around are mixed by their weights, up to the
[blend radius](../../docs/explanation/glossary.md#blend-radius): a plain rises
toward a mountain instead of ending on a cliff.

The biomes are those of the surface: with a `<Depth>` axis, they are read in the
cell of 4 blocks where the depth starts, never under it, and with several, at the
highest start. A biome of caves has a `min` on this axis and a biome of the surface
a `max`. The nearest target wins over all the axes together, so leave a wide gap
between 0 and the `min` of the caves, such as 20 blocks: their height and their
layers are then not used.

The height stays inside the band. A mountain that is higher is cut flat, and keeps
its layers.

### Layers

The layers belong to the biome of the column, whatever is mixed near its borders.
They count from the height of the column, and replace only the ground that the
previous stage left there: no layer is in the air, and what another module placed
stays.

### Caves

Caves are tunnels. They follow the lines where two noises of the same shape are
both close to 0, which go on from chunk to chunk. They exist only when the
[`HeightmapSettings`](../../docs/reference/formats/heightmap-settings.md) of the
generator has a `<Caves>`, narrow over 8 blocks before their limits, and never
carve the lowest layer of blocks of the band.

### Features

The [`Feature`](../../docs/reference/formats/feature.md) resources of any module grow in
the biomes of the generator, without any code: see [Add a
feature](../../docs/guides/add-a-feature.md). They come after the caves. On the surface,
one is placed over the height of the column, and not where a cave has opened the ground.

### Structures

The [`Structure`](../../docs/reference/formats/structure.md) resources of any module are
placed after the caves and before the features. Their height comes from the ground of
`nobara.heightmap.terrain` at their origin: neither a cave nor a stage that another module
inserts changes it.

### Sea, lakes, and pockets

The [`HeightmapSettings`](../../docs/reference/formats/heightmap-settings.md#fluids) of the
generator may have a sea, kinds of lake on the ground, and kinds of pocket on the floor of
the caves, each of any fluid. The module `nobara.fluid.world` places them. It is optional:
without it, everything is dry, and a warning says so. The ground and the caves are the
same; only the plants that a fluid would have taken away stay.

All of it is at rest when the world is generated, and runs when a player opens a wall:

- The sea covers the ground under its level. Either the caves stay dry, and none is
  carved in a block that touches the sea, or it floods all those under its level.
- A lake and a pocket fill a closed hollow of the ground or of a cave, up to the lowest
  point of its rim at most. Where the hollow is open, such as over a cave, there is none,
  unless its `canLeak` says to fill it all the same: it then runs into the cave.

The fluids come after the features, so that they fit the blocks that are there. A tree
grows on the bottom of the sea unless the `min` of its placement is above the level.

### Changing the generator from another module

- **Add a structure**: write a `Structure` that names a biome or the generator.
- **Add a feature**: write a `Feature` that names a biome or the generator.
- **Insert a stage** at one of the points above, with
  `IGeneratorRegistry.InsertStages`: see [Write a
  generator](../../docs/guides/write-a-generator.md).
- **Change the ground before its layers**: a stage inserted at
  `InsertionPoints.Terrain` changes the blocks and writes the new heights in
  `HeightmapStages.Heights`. The layers and the caves follow them.
- **Replace the caves**: turn the stage off with `<Stage
  name="nobara.heightmap.caves" enabled="false"/>` in the `Generator`, and insert
  another one after `HeightmapStages.Caves`. A stage that is off keeps its place.

## Events

None.

## Configuration

None. The settings of a generator are resources.

## Resources

| Type | Prefix | Content |
| --- | --- | --- |
| [`HeightmapBiome`](../../docs/reference/formats/heightmap-biome.md) | `heightmapbiome:` | The place, the relief, and the layers of a biome. |
| [`HeightmapSettings`](../../docs/reference/formats/heightmap-settings.md) | `heightmapsettings:` | The blend radius, the caves, and the fluids of a generator. |

## Constraints

- **The bits are a contract.** The assembly is marked `[assembly:
  DeterministicGeneration]`, and the tests compare whole columns of three seeds, at
  the origin and a billion blocks from it, with the fingerprints in
  `Nobara.Heightmap.Tests/fingerprints.txt`. A change of a fingerprint leaves seams
  in every existing world: a pull request that makes one explains it.
- The kinds of lake and of pocket draw from their rank in the settings: one added after
  the others moves none of them.
- The noise of a biome derives from the identifier of its `HeightmapBiome`: a biome
  that a module adds changes the ground only where it is, and up to the blend
  radius around.
- The stages run on several threads at once and allocate nothing.
- Time for one chunk, in release mode, on one thread of a desktop computer, for the
  three biomes of the tests:

  | Stage | Time |
  | --- | --- |
  | `nobara.heightmap.terrain` | 150 µs |
  | `nobara.heightmap.surface` | 21 µs |
  | `nobara.heightmap.caves` | 470 µs |

  With the five features of the tests, loading an area of 8 × 8 columns of chunks takes
  0.2 ms more for each chunk, part of it for the chunks around the area.

## Known limitations

- A column has one height: there is no overhang and no floating island, except
  where caves open.
- A biome under the ground changes neither the blocks nor the caves.
- The cover of the caves counts straight up: a tunnel may still open on the side of
  a cliff.
- The borders of the layers follow the cells of 4 × 4 blocks of the biomes.
- There are no rivers. A sea has no relief nor biome of its own.
- With dry caves, a ground whose highest block leaves room for a fluid, such as a slab,
  is filled by the sea once the chunk is loaded, and not before.
- Nothing digs a lake: they fill the hollows of the ground. A smooth noise leaves few, so
  give several attempts, or more octaves.
- A stage that replaces the caves keeps them away from the sea by itself. Where it does
  not, the sea runs into them.
