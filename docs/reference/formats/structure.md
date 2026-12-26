# The `Structure` resource

A `Structure` resource defines a [structure](../../explanation/glossary.md#structure):
a building that generation places, larger than a chunk or not, such as a ruin or a
village. It says how far apart, at which height, in which biomes, and which
[templates](structure-template.md) it is made of. Its schema is
`Schemas/structure.proto` of the module `nobara.world`; a module that writes structures
declares a dependency on `nobara.world`. The common structure of a resource is described
in [the `.nof` reference](nof.md).

[Export and place a structure](../../guides/export-a-structure.md) goes through one. For
something small that comes many times, such as a tree, use a
[`Feature`](feature.md).

## Example

```xml
<Nobara version="1.0.0" namespace="Example/Ruins">
  <Structure>
    <Name>Camp</Name>                                     <!-- structure:example.ruins.camp -->
    <Content>
      <Placement spacing="384" separation="96" chance="0.5"/>
      <Surface offset="-1"/>
      <Piece x="-20" z="-20"><Template file="Structures/tower.nbst"/></Piece>
      <Piece x="8" z="-6" turns="1">
        <Template file="Structures/house.nbst" weight="3">
          <Marker name="example.ruins.chest" x="3" y="1" z="2"/>
        </Template>
        <Template file="Structures/burnt_house.nbst"/>
      </Piece>
      <BiomeTag>#example.temperate</BiomeTag>
    </Content>
  </Structure>
</Nobara>
```

## Content

| Element | Required | Content | Default |
| --- | --- | --- | --- |
| [`<Placement>`](#placement) | Yes | How far apart, and how often. | |
| [`<Surface>`, `<Buried>`, or `<Fixed>`](#height) | Yes, one | The height of the origin. | |
| [`<Piece>`](#pieces), repeated | Yes | What the structure is made of. | |
| `<Biome>`, repeated | See below | A biome where the structure is. | |
| `<BiomeTag>`, repeated | See below | A tag of biomes: the structure is in all its members. | |
| `<Generator>`, repeated | See below | A generator where the structure is in every biome. | |
| `<Priority>` | No | An integer. Where [two structures meet](#structures-that-meet), the highest wins. | 0 |

A structure names at least one biome, tag, or generator. The biome that counts is the
one at its origin.

The generator must have a stage for structures. Those of the type
[`nobara.heightmap.terrain`](../../../src/Heightmap/README.md) have one.

## Placement

The world is divided into squares of `spacing` blocks. Each one has one origin at most, at
a random place.

| Attribute | Required | Content | Default |
| --- | --- | --- | --- |
| `spacing` | Yes | The side of the squares, from 16 to 65,536 blocks: the average distance between two neighbors. | |
| `separation` | Yes | The smallest distance between the origins of two neighbors, along X and along Z, less than `spacing`. | |
| `chance` | No | The part of the squares that have a structure, from 0 to 1. | 1 |
| `seed` | No | The name of a [shared draw](#two-dimensions). | A draw of its own. |
| `min`, `max` | No | The lowest and the highest origin, both included. | The band of the generator. |
| `rotate` | No | Whether the whole structure is turned by a random number of quarter turns. | `true` |

`separation` must keep two neighbors from meeting. For a structure that turns, this is
twice the distance along X or Z from the origin to its farthest block, so put the origin in
the middle. Otherwise, it is the length of its longest side, less one. The game does not
start with less.

### Two dimensions

`seed` is a name, such as `example.ruins.gates`. Structures with the same `seed`, the same
`spacing`, and the same `separation` have the same X, Z, and turns in every dimension of the
world, whatever the seed of the dimension. Each one keeps its own height, biomes, and
`chance`.

## Height

| Element | Height of the origin |
| --- | --- |
| `<Surface offset="-1"/>` | The block over the ground, plus `offset`, from -256 to 256; 0 by default. |
| `<Buried minDepth="10" maxDepth="30"/>` | A random depth under the highest block of the ground, from 1 to 4,096. |
| `<Fixed y="-40"/>` | This height, whatever the ground. |

The ground is read at the origin only, and before the caves. A large structure on a slope
is partly in the air or in the ground: give its template a foundation.

A structure with a piece that would go out of the band is not placed.

## Pieces

| Attribute | Required | Content | Default |
| --- | --- | --- | --- |
| `x`, `y`, `z` | No | The lowest corner of the piece, already turned, from the origin, from -2,048 to 2,048. | 0 |
| `turns` | No | Its clockwise quarter turns, seen from above, from 0 to 3. | 0 |

Each piece draws one of its `<Template>`:

| Attribute or element | Required | Content | Default |
| --- | --- | --- | --- |
| `file` | Yes | A [`.nbst` file](structure-template.md) of the module, from its `resources` folder. | |
| `weight` | No | Its chances against the others of the piece, above 0. | 1 |
| `<Marker name="…" x="…" y="…" z="…"/>`, repeated | No | A cell that code finishes. | |

Two pieces never overlap, whichever templates are drawn.

### Markers

A [marker](../../explanation/glossary.md#structure-marker) names a cell of the template, as
the file holds it, before any turn. A module handles the name with
`IStructures.SubscribeMarker`, for example to fill a chest: see [the nWorld module
sheet](../../../src/nWorld/README.md#markers). Markers are in the resource and not in the
file, so that another module can change them with an
[override](nof.md).

## Structures that meet

Where the boxes around two structures meet, the one with the highest `<Priority>` is
placed, then the one whose object identifier comes first. The other is not placed at all.
A structure gives way even to one that gives way to a third.

Structures come before features. A feature that would touch the box of a piece is not
placed. Between two pieces, features grow as elsewhere.

## Settings of a world

The structures of a generator and the content of their templates are part of its
[generation settings](../../explanation/glossary.md#generation-settings).

A saved world keeps each structure of which one chunk was generated. The chunks generated
later place the rest where it was decided, even if the resource changed since. The blocks
and the markers come from the current resource. Two cases leave a structure cut at the border of the chunks
generated before:

- a structure added to the resources of an existing world;
- one whose resource, or the file of one of its pieces, is gone. A warning names it.

## Errors

The schema and the plugin `Nobara.World.Build` report these errors when the module is
built, with the file and the line:

| Code | Error |
| --- | --- |
| `NRC307` | The structure has two heights. |
| `NRC308` | `<Placement>`, `<Piece>`, `<Template>`, or a required attribute is missing. |
| `NRC310` | A number is out of its limits. |
| `NRC401` | A biome or a generator does not exist. |
| `NWLD005` | The name of a `seed` or of a marker is not valid. |
| `NWLD011` | `separation` is not less than `spacing`, or `min` is above `max`. |
| `NWLD012` | The structure names no biome, tag, or generator, or a tag of biomes that is not valid. |
| `NWLD013` | The structure has no height, `minDepth` is above `maxDepth`, or a weight is not above 0. |

The game checks the rest when it starts, because it depends on the blocks of every module:
the content of the templates, whether their blocks of several cells can turn, the overlap of the pieces, the `separation`, and the cells of
the markers. An error stops the start. A tag without a member, or a `<Generator>` without a
stage for structures, only gives a warning.
