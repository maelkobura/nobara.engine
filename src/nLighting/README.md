# nLighting

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="logo.png">
  <img alt="nLighting" src="logo-light.png" width="306">
</picture>

nLighting computes the light of voxel grids: a sky channel and a block
channel per block, the blocks that emit light and the blocks that filter it,
the propagation of both channels from block to block within a budget per
tick, the light of the terrain around the other grids, and the brightness
query that gameplay modules read, dynamic lights included.

The reasons for the design are in [voxel lighting](https://github.com/NobaraEngine/docs/blob/main/explanation/voxel-lighting.md).

## Purpose

nLighting keeps the light of every loaded chunk of every grid of a context,
reads the sources and filters of the blocks from their free properties, takes
the sky from the height maps of nVoxel, and spreads the light after the
blocks change, in jobs, at the `Late` stage of the tick, within a budget of
operations per tick, nearest the points of interest first. It tells its
subscribers which chunks changed, gives frozen copies of the light of a chunk
that a job may read, such as a mesher, samples the light of the terrain
around each other grid for the renderer, and answers the brightness query.
Another module may add what it keeps beside the blocks, such as the fluids of
[nFluid](../nFluid/README.md#light), to the sources and filters.
On the client, [nVoxel.Renderer](../nVoxel/README.md) draws this light.

## Status

`experimental`

## Level

<!-- nobara:generated:begin level -->
Platform module, on the client and on the server.
<!-- nobara:generated:end -->

The light is only useful on a server when it changes the game, such as the
blocks where creatures appear. A distribution that does not need it there
disables `nobara.lighting` for its server target in `build.nobara`; a module
that needs the light on the server depends on `nobara.lighting`, and the build
of that target then fails with a missing required dependency.

## Dependencies

<!-- nobara:generated:begin dependencies -->
| Module | Versions | Kind |
| --- | --- | --- |
| `nobara.blocks` | `^1.0` | Required |
| `nobara.context` | `^1.0` | Required |
| `nobara.entity` | `^1.0` | Required |
| `nobara.game` | `^1.0` | Required |
| `nobara.voxel` | `^1.0` | Required |
| `nobara.debug` | `^1.0` | Optional |
| `nobara.save` | `^1.0` | Optional |
<!-- nobara:generated:end -->

## Entry points

| Member | Use |
| --- | --- |
| `ILighting` | Whether the block channel has color, the chunks whose light changed (`SubscribeChanges`), frozen copies of the light of a chunk (`CopyFrozen`), the brightness query (`TryGetBrightness`), the terrain light sample of a grid (`TryGetTerrainSample`), the points of interest (`AddFocus`), the job data of the light (`LightAccess`), statistics, the work left (`Backlog`), and the layers that other modules add (`AddLayer`). |
| `ILightSources` | The states that emit light, and the emission, the filter, and the open faces of each state; the component of the dynamic lights, and the dynamic lights of a dimension; the emission and the filter of a resource that is not a block (`TryReadEffect`). |
| `LightLayer`, `ILightLayerSource`, `LightEffect` | A [light layer](#light-layers), what gives the kind of its cells, and what a kind does to light. |
| `Brightness` | The light at a block, channel by channel: sky, block, and dynamic. |
| `DynamicLight`, `DynamicLightSource` | The component `nobara.lighting.dynamic_light` (a color and a radius), and a dynamic light as the last tick read it. |
| `TerrainLightSample` | The average light of the terrain around a grid that is not the terrain. |
| `LightFocus` | A point of interest, such as the camera, near which the propagation works first. |
| `LightingBacklog` | The chunks and cells that still have work, the age of the oldest work, and the operations of the last tick. |
| `LightLevel` | The light of one block: the sky channel and the three components of the block channel, from 0 to 15. |
| `LightColor` | A color of light, each component from 0 to 15: an emission or a filter. |
| `LightSnapshot` | The light of a chunk and of the blocks around it, one block deep, copied for a job. |
| `LightChunkChange` | A chunk whose light changed in a pass, and whether a block on its border changed. |
| `LightingStatistics` | The chunks that have light, the memory of their arrays, and the cost of the last pass. |
| `LightingSettings` | The configuration keys. |
| `LightingModule` | The identifier of the module. |

Resolve the services with `context.Resolve<ILighting>()` and
`context.Resolve<ILightSources>()`. Every context computes the light of its
own grids from its own blocks: nothing is shared or sent between contexts.
On a server target that disables nLighting, the services do not exist.

```csharp
public void Initialize(ModuleContext context)
{
    ILighting lighting = context.Resolve<ILighting>();
    _changes = lighting.SubscribeChanges(context, change => _dirty.Add((change.Grid, change.Chunk)));
}
```

nLighting joins the `Late` stage with the tick system
`nobara.lighting.propagation`, after `nobara.entity.transforms`. A module
whose changes to blocks the light must follow in the same tick, such as
structural integrity, orders its system before it with
`Before = ["nobara.lighting.propagation"]`.

### Brightness query

`TryGetBrightness` gives the light at a block of a grid, channel by channel,
without allocating:

```csharp
if (lighting.TryGetBrightness(terrain, block, out Brightness light)
    && light.Sky < 8 && light.Block.Red < 8 && light.Dynamic.Red < 8)
{
    // dark enough for a creature to appear
}
```

- `Sky` is the stored sky channel, from 0 to 15: it is never combined with
  the time of day. A module that needs the real brightness scales it with the
  time of its day and night cycle.
- `Block` is the block channel; without color, its three components are
  equal.
- `Dynamic` is the light of the dynamic lights of the dimension of the grid,
  read at the last tick: each component gives
  `floor(level × (1 − distance / radius))`, measured from the center of the
  block, and the brightest light wins.
- It returns `false` when the chunk of the block has no light: not loaded,
  or no session.
- A tick system that calls it declares `ILighting.LightAccess` in its
  `Reads`.

### Dynamic lights

An entity carries light with the component `nobara.lighting.dynamic_light`
(`ILightSources.DynamicLight`) and its `nobara.entity.transform`:

```csharp
EntityArchetype held = world.GetArchetype(sources.DynamicLight, entities.WorldTransform);
EntityId torch = world.Create(held);
world.Set(torch, sources.DynamicLight, new DynamicLight { Color = new LightColor(14, 11, 6), Radius = 10 });
```

The tick system reads them once per tick; `ILightSources.GetDynamicSources`
gives those of a dimension. A dynamic light is not spread through the
blocks, so moving it costs nothing, and the stored light does not change.

### Light layers

A module that keeps something beside the blocks, cell by cell, gives it to the
light with `ILighting.AddLayer`, while it initializes. nLighting does not know
what the layer holds. Each cell has a kind, from 0 to 255, and each kind an
effect: an emission and a filter. The kind 0 does nothing.

```csharp
ILightSources sources = context.Resolve<ILightSources>();
if (!sources.TryReadEffect(resource, out LightEffect smoke, out string? problem)) throw new InvalidDataException(problem);
_layer = context.Resolve<ILighting>().AddLayer(context, _source, [default, smoke]);   // _source: an ILightLayerSource
// later, on the loop thread, one bit per cell that may have changed:
_layer.Update(grid, chunk, cells);
```

- A cell emits the brightest of its block and of its layers, component by
  component. Its filters add up, to 15 at most.
- A layer dims the sky under it as a block does: the sky that falls straight down
  loses the filter of each cell, and nothing else. The height maps of nVoxel do
  not change.
- nLighting keeps the kind of each cell and compares it: a cell marked in
  `Update` whose kind has the same effect starts nothing. A module may thus mark
  every cell that moved.
- A chunk that loads is read whole (`CopyKinds`), and needs no `Update`. So is a
  chunk whose content `IChunkLoading.Reload` replaced, when a block of it changed.
- A tick system that calls `Update` runs before `nobara.lighting.propagation`, so
  that the light follows in the same tick.

### Grids and the terrain

Each grid has its own light, in its own frame: its sources and its own sky,
above its height map, which a grid with bounds computes on demand. For a
grid that is not the terrain, `TryGetTerrainSample` gives the average light
of the terrain at its center and its eight corners, without the points in a
block closed on six faces or in a chunk that is not loaded. The sample is
taken again at the end of a tick when the grid moved or when the light of
the terrain changed; `Version` grows when a value changes. A grid gives no
light to the terrain.

### Saved light

With nSave active, the light of each chunk of the terrain is saved with its
blocks, and taken back when the chunk loads instead of being computed. It is
saved when the blocks are: a chunk whose light alone changed, because of a
neighbor, is not written for that.

Saved light can be late on the world: the chunks around may have changed while
the chunk was away. nLighting corrects it, so that once the chunks that light
can come from are loaded, it is the one that their blocks give:

- the chunk and each neighbor compare the light on their common face as soon as
  both are loaded. What nothing explains any more is removed, what is brighter
  spreads;
- where another sky enters the chunk from above, because a roof was built or a
  pane of tinted glass broke, the sky of that column is computed again.

Light is computed as for a new chunk when the save has none, when the blocks
changed without nLighting, when the light properties of a block of the chunk
changed since, when its light layers do something else to light than they did,
when color was turned on or off, or when an earlier version of nLighting saved it
without the sky that entered the chunk. The message, `LightRecord`,
is in `Schemas/light.proto`.

`lighting.save` turns this off: the light that a world holds is then ignored,
and dropped as its chunks are saved. Saves are smaller, and chunks load slower.

### Budget and points of interest

A tick does at most `lighting.operationsPerTick` operations of propagation
(cells taken from a queue, and cells whose light starts to change), give or
take one round of its lanes. A larger change takes a few ticks: the light is
late, then exact. Each round takes the chunks nearest a point of interest
first:

- a focus added with `AddFocus` during a world session, such as one that a
  client module moves with the camera; it ends with the session, and no
  module of the engine adds one yet;
- the centers of the area tickets of nVoxel at the `Active` or
  `ReducedActive` level, such as those of the viewers.

`Backlog` tells how late the light is: the chunks and cells that still have
work, the age of the oldest work in ticks, and the operations and time of
the last tick.

### Debug window

With nDebug active, nLighting adds the tool window *Lighting*: the light in
front of the block aimed at by the first focus that has a direction, the
budget used in the last tick, the work left, the chunks held as one value or
as an array, and the memory of the arrays.

## Events

nLighting listens to the notifications of nVoxel batches and to the chunks
that enter and leave memory. On the loop thread, as they come:

- a block whose emission, filter, or closed faces change loses the light
  its sources no longer give (all of it when its faces change), which then
  leaves the blocks it reached, and its sources and its neighbors spread
  again;
- a cell of a light layer whose effect changes does the same;
- a block that moves the height of its column, or a block or a cell of a layer
  that takes another part of the sky, changes the sky of the blocks under it, in
  every loaded chunk of the column;
- a chunk that loads takes the sky that falls straight down its columns, the
  light of its sources, and the light that waits on the faces of its loaded
  neighbors; when it closes its columns or filters their sky, the chunks below
  lose that sky;
- a chunk that leaves memory takes back from its neighbors the light that
  came from it, since it may come back different.

The propagation itself runs in the system `nobara.lighting.propagation`, once
per tick, whatever the number of batches: a batch of thousands of blocks
gives one pass, which may last a few ticks within the budget. After each
tick, `SubscribeChanges` handlers are called once per chunk whose light
changed in that tick, on the loop thread, synchronously.

During a world session, the world state counter "light chunks" counts the
chunks that have light. nLighting releases them all when the session ends.

## Configuration

<!-- nobara:generated:begin configuration -->
| Key | Scope | Type | Default | Values | Side |
| --- | --- | --- | --- | --- | --- |
| `lighting.color` | distribution | bool | `false` |  | both |
| `lighting.operationsPerTick` | distribution | int | `100000` | 1024 to … | both |
| `lighting.save` | distribution | bool | `true` |  | both |
<!-- nobara:generated:end -->

| Key | Effect |
| --- | --- |
| `lighting.color` | When `true`, the block channel has a red, a green, and a blue component, and a filter can let some of them through: 2 bytes per block. When `false`, it has one level: 1 byte per block. Read when the context starts. |
| `lighting.save` | When `true`, nSave keeps the light of a chunk with its blocks; see [Saved light](#saved-light). Read when the context starts. |
| `lighting.operationsPerTick` | The operations of propagation in one tick, from 1,024. The default, 100,000, took about 3.4 ms in a release build on a machine with 12 hardware threads. Read when the context starts. |

## Resources

nLighting reads two free properties of the `Block` resources, which it
declares, variants applied, when it starts:

| Property | Type | Default | Effect |
| --- | --- | --- | --- |
| `LightEmission` | one level from 0 to 15, or three levels (red, green, blue) | `0` | The light that the block emits. |
| `LightFilter` | the same | `0` | The levels that the block takes from the light that enters it, on top of the level that light loses at each block. |

```xml
<Block>
  <Name>Lantern</Name>
  <Content>
    <Shape>shape:nobara.cube</Shape>
    <States><Bool name="lit" default="false"/></States>
    <Variants>
      <Variant when="lit=true">
        <Properties><LightEmission>15 11 6</LightEmission></Properties>
      </Variant>
    </Variants>
  </Content>
</Block>
<Block>
  <Name>RedGlass</Name>
  <Content><Shape>shape:nobara.cube</Shape><Opacity>translucent</Opacity></Content>
  <Properties><LightFilter>0 15 15</LightFilter></Properties>
</Block>
```

Without color, a source emits its brightest component, and a filter takes
its smallest one. The sky is white light: a filter always takes its smallest
component from the sky channel. The sky that falls straight down loses the
filters it crosses, and no level per block: under a roof of filter `3`, a room is at
12 from its ceiling to its floor, and under a roof of filter `0 15 15`, at 15. A value that is not a level from 0 to 15, or three of them,
stops the start with a `BlockLoadException` that names the block.

Light does not cross a face of a block whose `<Opacity>` is `opaque` and
whose oriented shape covers that face (`IShapeRegistry`): a full cube stops it
on every side, a bottom slab only downward. A block closed on its six faces
lets its own light out, and no light in. The faces of a block of the shape
`shape:nobara.model` are open, as nVoxel.Renderer draws them: its shape is a
box for collision only. An opaque one still ends the sky that falls straight down
its column, as the height maps count it. The faces of an instance-dependent shape are read
from the block data of each block.

## Constraints

- Use `ILighting` on the loop thread of the context. `LightSnapshot` may be
  read on any thread once filled.
- Space above a column that is not loaded counts as sky: a chunk loaded with
  nothing known above it is lit as in the open until the height of its column
  is known.
- The values are integers: two contexts that apply the same batches hold the
  same light, byte for byte.
- The light of a chunk is one value while every block holds it, and an array
  in native memory otherwise; the array is released when the light becomes
  uniform again, at the end of a pass.
- The propagation runs in jobs, one lane per index, at most one per worker:
  a lane works through its share of the chunks that have work, so a chunk has
  one writer in a round. The jobs declare the blocks of nVoxel
  (`IVoxelWorlds.ChunkAccess`) as read and the light as written. A pass, and the system when nothing changed, allocate nothing once
  their buffers have grown.
- An instance-dependent shape is evaluated in those jobs: its `Evaluate`
  reads only its block data.
- A light layer is added before nLighting starts, and stays until it is
  disposed or the context is released. Disposing it takes its light and its
  filters away.
- A light front that reaches a chunk that is not loaded stops; it goes on
  when that chunk loads, from the face of the loaded chunk.

## Memory notes

Per chunk, without color: 0 bytes of native memory when the light is
uniform, such as full sky without block light; 32,768 bytes once it varies.
With color: 0 or 65,536 bytes. A chunk where a light layer does something takes
32 KiB more for each such layer. The managed object of a chunk takes about 150
bytes. A pass takes about 55 KiB of buffers per chunk it works on, from a pool
that keeps them, and about 200 KiB of queues for each worker thread that runs
it, kept once used.

A pass after a batch that places 10,000 light sources across 16 chunks took
40 to 46 ms in a release build, on a machine with 12 hardware threads, and
the pass that removes them 32 to 39 ms, compilation included. A pass after one source placed or
removed in a chunk took about 1 ms.

With the default budget, in the same build, 50,000 light sources across 56
chunks took 16 ticks of at most 3.4 ms each, instead of one tick of 20 ms.
Loading the default view area (1,773 chunks of a rough ground with holes)
took about 590,000 operations, never more than 16,000 in a tick. The heights
of a column of chunks take 4 KiB, once per column that has light, and 60 KiB
more from the first cell that filters its sky on, until the column unloads.

Without a block that filters the sky, the filters cost nothing. In a rough ground
of 405 chunks under a sea of blocks of filter 2, loaded from the bottom up, the
heights and the sky took about 13 ms more on the loop thread in all, and the
propagation 14 ms more, in a release build.

An area of 18 chunks with 400 random walls, sources, and filters took about
580,000 operations to light when it loaded, and none with saved light, in a
release build.

## Known limitations

- What filters the sky in a chunk that is not loaded does not shade what is under
  it: a room under a roof of tinted glass, or a pocket of air under water, is lit
  as in the open until that chunk loads. Saved light knows it, and is corrected
  once that chunk loads.
- The sky channel has no color: a colored glass never tints the sky.
- Saved light that came from a chunk that is not loaded stays until that chunk
  loads, even when that chunk changed since.
- The faces of an instance-dependent shape come from code: when its `Evaluate`
  changes, saved light does not know it. Change a light property of the block,
  or turn `lighting.save` off until its chunks are saved again.
- Blocks do not hide a dynamic light from the brightness query: its light
  goes through walls.
- Dynamic lights are not drawn, and a `.nof` entity definition cannot set
  `nobara.lighting.dynamic_light` yet: set it from code.
- A grid receives the light of the terrain only through its terrain light
  sample, and no light from other grids; it gives none.
- No module of the engine runs a day and night cycle: a game sets the day
  and night multiplier of the view of nRenderer (`RenderView.SkyLight`).
- In a grid that keeps its chunks, a chunk that does not exist holds no
  light: light stops at the border of the chunks that exist.
