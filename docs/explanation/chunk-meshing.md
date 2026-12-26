# The meshing of chunks

This page explains how nVoxel.Renderer, the client extension of
[nVoxel](../../src/nVoxel/README.md), turns blocks into the [chunk
geometry](chunk-geometry.md) of nRenderer, and why. The API is described in
the module sheet.

## A mesher per shape

The shape of a block decides how it is meshed. nVoxel has two shapes, and
nVoxel.Renderer meshes both: cubes, whose faces it merges across the chunk,
and models, whose mesh it places in the cell. A module that adds a shape to
nVoxel adds its [mesher](glossary.md#mesher) too, from its client side: the
server never runs meshing code. A mesher of an instance-dependent shape
receives the block data of its block, so a block whose look depends on its
data, such as a block carved in small cells, needs no special case.

The look of a block is in free properties of its resource:
`RenderTexture` and its forms for each face, `RenderModel`, and `RenderTint`.
nBlocks applies the variants, so a lamp that is lit has a texture of its own
without any code; the meshing reads a table per state, built once at start.

## A mesher per layer

A chunk also holds what modules keep in its cells beside the blocks, such as the fluid
that fills the room around a fence. No block tells about it, and the cell is often one of
air: a mesher called for each block would never see it. A module therefore registers
a [layer mesher](glossary.md#layer-mesher), called once per chunk, which names the
[dense channels](glossary.md#dense-channel) that it reads.

- **When it runs.** Only for a chunk where one of its channels holds something. A chunk of
  air, which has no geometry of its own, is then meshed for its layers alone, without a walk
  through its blocks. A chunk without a layer costs what it cost before: one lookup.
- **What it reads.** A copy of its channels, made at the same moment as the one of the
  blocks and with the same border of one cell. What the mesher needs from elsewhere, such
  as the biomes, it freezes at that moment too.
- **What it writes.** Vertices and triangles in the categories of the blocks. They
  are in the same sections, under the same culling and the same sorting, and a layer
  adds no draw call.

nFluid.Renderer draws the fluids this way: see [fluids](fluids.md#the-surface-that-a-client-draws).
The other way, a geometry of its own for each layer, would draw each chunk twice, and
would have to sort two sets of transparent faces together.

A change of a layer marks the chunk as a change of light does: it does not go before the
blocks that a player changed, even when both touch the same chunk. The module tells each
change once per tick, with a box around the cells that changed, and only the neighbors
that the box touches, and that hold something of the layer, are meshed again.

## Tints

A vertex of a chunk has 7 bits for its tint, not a color: a whole color would
make every vertex larger. The 7 bits are an index in the [palette of
tints](glossary.md#palette-of-tints), which all the geometry of the chunks
shares, whatever the module that made it. nVoxel.Renderer holds the palette alone,
so that two modules never write over the colors of each other: each asks for its
colors before the first chunk is meshed, and receives their indices. When the
colors do not fit, the game stops at the start with the list of who asks for what,
rather than show wrong colors later.

Most blocks have one tint, read in the table of the states. Some depend on where
they are, such as grass that takes the color of its biome. nVoxel.Renderer
does not know biomes: another module, nWorld, tells which states depend on their
position, and gives the index for a state in a cell. What it answers from is
frozen when the remesh starts, like the blocks; for a biome map, which never
changes, that is a reference and copies nothing. The states that do not depend
on their position are never asked for, so a world without biomes meshes as fast.

Greedy meshing does not merge two faces of different tints. The border between two
biomes is therefore an edge between quads, and it is sharp.

A hot reload makes the palette again. A color that stays keeps its index, and
one that is gone keeps its place while there is room: the chunks that still wait for
their remesh show their old colors, not those of another block.

## Greedy meshing of cubes

A chunk of 32³ blocks has up to 196,608 faces of cubes. Most of them are
hidden by a neighbor, and most visible ones lie next to an equal face in the
same plane. The mesher walks the chunk slice by slice, in each of the six
directions: it marks the visible faces of the slice, each with what makes it
look the way it does (texture and its quarter turn in the face, tint, category, ambient occlusion, and light), then
covers the slice with the largest rectangles of equal faces. This is
[greedy meshing](glossary.md#greedy-meshing): a flat floor of a chunk is one
quad instead of 1,024. The texture coordinates of a quad count in blocks, and
the texture repeats, so a merged face looks the same as the faces it replaces.

A face is hidden when the neighbor is opaque and covers that face. Two
transparent blocks of one type, such as panes of glass or cells of water,
hide the face between them. Cut-out blocks, such as leaves, keep the faces
between them: through the holes of one leaf, the next one shows.

## Ambient occlusion

[Ambient occlusion](glossary.md#ambient-occlusion) darkens the corners where
blocks meet, which gives depth to a world lit evenly. For each corner of a
face, the mesher looks at the two blocks beside the corner and the block in
the corner, in front of the face: two sides make the darkest corner, else
each block adds a step. The value goes in the vertex, and the GPU blends it
across the face. Faces whose corners differ are not merged, since a large
quad would spread the shadow of one corner over many blocks. The diagonal of
a quad joins its two lighter corners, so the shadow of a corner does not
streak along the face.

## Smooth light

With [nLighting](../../src/nLighting/README.md), each vertex carries the
light of the sky and the light of blocks, in red, green, and blue. Taken from
the one cell in front of the face, the light would change in steps at every
block edge. The mesher uses [smooth lighting](glossary.md#smooth-lighting)
instead: at each corner of a face, the average of the cells that ambient
occlusion reads, the cell in front of the face, the two beside the corner,
and the one in the corner. A block that hides all its faces holds no light,
so it is left out of the average rather than counted as dark: a wall beside
a lit floor darkens the corner by its ambient occlusion only, and light does
not turn around a corner closed on both sides. The average of four whole
levels falls on quarter levels; the vertex keeps half levels, so the average
is rounded to the nearest half.

A large quad would spread the light of one corner over many blocks, so faces
merge only when their light is the same at their four corners: a floor under
the open sky is still one quad, and the floor around a torch is one quad per
block. The diagonal of a quad with corners of different light joins its two
lighter corners, light and ambient occlusion together.

Models, and the shapes that other modules mesh, take the light of their own
cell at every vertex: their faces do not follow the grid of cells, and a
torch or a plant has one cell. The time of day is not in the vertex: the
shader applies the [day and night
multiplier](glossary.md#day-and-night-multiplier) to the sky light, so that
the sun going down remeshes nothing.

## Copy, then result

The mesher runs in background jobs, while the world goes on changing. A
remesh starts on the loop thread with a frozen copy of the chunk and of one
layer of cells from each of its 26 neighbors, the cells that hide its faces
and cast its shadows; the job reads only that copy. Its result comes back to
the loop thread, during the extraction of nRenderer, and is given to the
chunk geometry. If the chunk changed meanwhile, the result is discarded, and
the chunk is remeshed from a new copy.

With nLighting, the copy also holds the light of the same cells, copied from
nLighting at the same moment: the job sees blocks and light that agree. A
chunk whose light changes is marked like a chunk whose blocks change, and its
neighbors too when the change touches its border, so a remesh that runs on an
old light is discarded the same way. A torch placed by a player lights its
surroundings at the next frame: its light usually spreads within the same
tick, before the remesh copies it; a change larger than the budget of
nLighting for a tick reaches the image over the next ticks.

A chunk is marked when a batch changes it, and its neighbors too when the
change touches its border; marking it again does nothing until its remesh
starts. So a chunk is remeshed at most once per frame, however many blocks
changed in it, and at most one remesh of a chunk runs at a time. The chunks
that a player changed go first, then the nearest the camera, so the world
fills in from the player outward. A change made by a player is shown at the
next frame: its remesh is waited for if it did not finish.

## Faces of the chunk

Each remesh also tells which faces of the chunk see each other through it,
for the [visibility graph](glossary.md#visibility-graph) of nRenderer: a
flood fill of the cells that do not hide all their faces, each region joining
the faces of the chunk it reaches. A chunk of solid stone joins none, and the
graph does not look through it.

## Loading

A world session starts once the chunks of the simulation area are loaded and
meshed. nVoxel.Renderer adds a loading task that waits for the loading task
of nVoxel and for the remeshes of those chunks, so the first frame of the
session shows the ground under the player. The rest of the view area keeps
loading and meshing in play.
