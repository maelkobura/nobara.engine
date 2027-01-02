# nWorld

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="logo.png">
  <img alt="nWorld" src="logo-light.png" width="249">
</picture>

nWorld is the framework of world generation. It brings each chunk through the
stages that a generator module writes, and holds the calculations that they are
written with, which give the same bits on every machine, and the resources that
describe generators and biomes.

The reasons for the design are in [deterministic
generation](https://github.com/NobaraEngine/docs/blob/main/explanation/deterministic-generation.md).

## Purpose

nWorld gives the code that generates a world what it needs to be
[deterministic](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#deterministic-generation):
`DeterministicMath` replaces the functions of `Math` whose result changes with
the platform, `GenerationSeed` and `DerivedRandom` replace a global random
number generator, and `Noise` gives coherent noises that stay correct a billion
blocks from the origin.

It also defines [biomes](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#biome) and
[generators](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#generator) as data, so that a
module adds or changes one of them without touching the others.

A generator module registers a type of generator, made of
[stages](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#generation-stage). nWorld runs them in
jobs for the chunks that nVoxel asks for, and hands over the finished chunks.
[Write a generator](https://github.com/NobaraEngine/docs/blob/main/guides/write-a-generator.md) goes through one.

With nSave, a world keeps its seed, its chunks, and its [generation
settings](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#generation-settings), and nWorld
tells when they changed.

## Status

`experimental`

## Level

<!-- nobara:generated:begin level -->
Platform module, on the client and on the server.
<!-- nobara:generated:end -->

Biomes exist on both sides: a client needs their colors, and knows the biome of
each block in memory. Generators exist on the
server only: a client never generates a world nor receives its seed.

## Dependencies

<!-- nobara:generated:begin dependencies -->
| Module | Versions | Kind |
| --- | --- | --- |
| `nobara.blocks` | `^1.0` | Required |
| `nobara.context` | `^1.0` | Required |
| `nobara.game` | `^1.0` | Required |
| `nobara.voxel` | `^1.0` | Required |
| `nobara.debug` | `^1.0` | Optional |
| `nobara.graphics` | `^1.0` | Optional |
| `nobara.network` | `^1.0` | Optional |
| `nobara.network.voxel` | `^1.0` | Optional |
| `nobara.renderer` | `^1.0` | Optional |
| `nobara.save` | `^1.0` | Optional |
| `nobara.voxel.renderer` | `^1.0` | Optional |
<!-- nobara:generated:end -->

## Entry points

On the server, nWorld joins the `World` stage of the simulation tick with the
system `nobara.world.generation`, before `nobara.voxel.loading`, and provides
the content of chunks to nVoxel with the priority 0: a save, whose priority is
higher, is asked first.

| Service | Side | Use |
| --- | --- | --- |
| `IBiomeRegistry` | Both | The biomes and their tags, from the initialization of the modules that depend on nWorld. |
| `IBiomeMaps` | Both | The biome of a block, the [biomes of a chunk](#biomes-of-the-chunks), and their changes. On the server, changes them. |
| `IGeneratorRegistry` | Server | Registers a type of generator, a type of feature, or a biome selector, and inserts stages while modules initialize; gives the generators from their start. |
| `IStructures` | Server | Finds the structures at a place, in a box, or the nearest one, without generating a chunk, and calls the handlers of their [markers](#markers). |
| `IWorldGeneration` | Server | Gives a generator to a dimension and the seed to the world, before the session starts; tells how a dimension is generated during the session, and when the settings of a saved world changed. [Generates a chunk again](#check-of-a-chunk) to check it. |
| `IPregeneration` | Server | Generates [areas](#pregenerated-areas) of a saved world, by default while no player is connected. |

A generator uses the other types directly:

| Type | Use |
| --- | --- |
| `DeterministicMath` | `Sin`, `Cos`, `Exp`, `Log`, `Pow`, `Lerp`, `SmoothStep`, and `SmootherStep`, in `float` and `double`. |
| `GenerationSeed` | A seed of 64 bits, from which others are derived by a number, an identifier, a column, or a position. |
| `DerivedRandom` | The random number generator of a seed: integers without bias, real numbers, weighted draws, random order. |
| `Noise` | A noise in two or three dimensions, for one point, a block of points, or a chunk. |
| `NoiseSettings`, `NoiseAlgorithm` | The shape of a noise: algorithm, frequency, octaves, lacunarity, persistence, and amplitude. |
| `GeneratorType`, `IBiomeParameters`, `IGeneratorSettings` | What a generator module declares. |
| `Generator`, `GeneratorBiome`, `BiomeTarget` | What nWorld gives it, sorted by identifier. |
| `IGenerationStage`, `StageOptions`, `StageContext`, `StageChunk` | A stage: what it declares, what it is created with, and the chunk that it generates. |
| `GenerationData` | What stages write in each chunk: the blocks, the biomes, or values that one stage leaves to the next ones. |
| `BiomeSampler` | The biome and the axes of the selector at any position, from the seed alone. |
| `BiomeBlend` | The weights of the biomes around a column of blocks, for a terrain without cliffs at their borders. |
| `Feature`, `FeatureType`, `IFeatureSettings` | A feature, and what a module declares to add a type of its own. |
| `IFeatureShape`, `FeatureExtent`, `FeatureCanvas` | The shape of a feature: how far it goes, and where it places its blocks. |
| `Structure`, `IGroundHeight` | A structure, and what a generator gives to place it: the height of its ground. |
| `StructureLocation`, `StructureMarker` | A structure in the world, and a cell of it that code finishes. |
| `IBiomeSelector` | A way to choose the biomes, which a module registers. |
| `StageList`, `StageInsertions`, `InsertionPoints` | The stages of a type, and those that other modules insert. |

### Mathematical functions

The largest errors, in units in the last place, were measured against a
calculation in high precision over at least 200,000 arguments for each
function, most of them chosen where the error is the largest. The bound to rely
on is 1 for all of them:

| Function | Largest error measured |
| --- | --- |
| `Sin`, `Cos`, for an angle of any size | 0.78 |
| `Exp` | 0.61 |
| `Log` | 0.51 |
| `Pow` | 0.58 |

The versions in `float` are the versions in `double`, rounded: at most 0.5001.

### Random draws

A draw starts from the seed of the dimension and derives a seed for each thing
that narrows it down: the stage, the chunk, the feature. Two draws made for
different things are unrelated, and a draw does not depend on those made before
it for other chunks:

```csharp
// Once, when the generator loads: hashing an identifier costs more than hashing a position.
GenerationSeed trees = dimensionSeed.Derive("example.trees");

// For each chunk, on any thread.
DerivedRandom random = trees.Derive(chunk).CreateRandom();
int count = random.NextInt32(2, 6);
```

Derive from the stable identifier of a resource, never from its run-time index,
which changes when a mod is added.

### Noises

```csharp
var settings = new NoiseSettings { Algorithm = NoiseAlgorithm.Perlin, Frequency = 0.01, Octaves = 4, Amplitude = 24 };
var hills = new Noise(settings, dimensionSeed.Derive("example.hills"));

double height = 64 + hills.Evaluate(x, z);
hills.FillChunk(density, chunk); // 32,768 values, in the order of the blocks of the chunk
```

- The octaves are scaled together, so the noise stays between minus `Amplitude`
  and `Amplitude` whatever `Octaves` and `Persistence` are.
- `Fill` and `FillChunk` give the same bits as `Evaluate` at each point. Their
  `spacing` samples one point in several blocks, for a coarse volume that the
  generator interpolates.
- Positions are in blocks. The noise does not repeat between -2⁴⁰ and 2⁴⁰, far
  beyond the coordinates of blocks.

### Types of generator

A generator module defines a resource type for what it reads in each biome,
and, if it has settings of its own, a second one:

```proto
import "nobara/world/biome_target.proto";
import "nobara/world/noise.proto";

message HillsBiome {
  option (nobara.resource_type) = "hillsbiome";
  string biome = 1 [(nobara.ref) = "biome", (nobara.required) = true];
  string generator = 2 [(nobara.ref) = "generator", (nobara.required) = true];
  nobara.world.BiomeTarget target = 3;
  nobara.world.Noise relief = 4;
}
```

It decodes them into classes that implement `IBiomeParameters` and
`IGeneratorSettings`, then registers its type:

```csharp
public void Register(ModuleContext context)
{
    context.Resources.RegisterDecoder("hillsbiome", data => new HillsBiome(data));
    context.Resources.RegisterDecoder("hillssettings", data => new HillsSettings(data));
}

public void Initialize(ModuleContext context)
{
    if (context.TryResolve(out IGeneratorRegistry? generators))
    {
        _registration = generators.RegisterType(context, new GeneratorType("example.terrain.hills")
            .WithBiomeParameters<HillsBiome>("hillsbiome")
            .WithSettings<HillsSettings>("hillssettings"));
    }
}
```

`Generator.Biomes` then holds every `HillsBiome` that names the generator,
whichever module defines it. Disposing the registration withdraws the type:
`Generator.IsAvailable` becomes `false`.

### Stages

A type declares its stages in order with `GeneratorType.WithStages`. Each one
says what it reads and writes, and its horizontal and vertical radii: the number
of chunks around its own that it reads, 4 at most.

- A stage writes in its own chunk only. A tree that crosses a border is drawn by
  each chunk that it crosses, which places its own part.
- A stage sees the chunks around, and its own through `Read` with the offset 0,
  as the previous stage left them, however far they have advanced since. The
  result therefore never depends on the order of the chunks.
- Touching a value or a chunk that is not declared throws a
  `GenerationAccessException`, in every build.
- `StageContext.StageSeed` derives from the seed of the dimension and the name of
  the stage: adding a stage changes the draws of no other.

A module inserts stages in the generators of the others with
`IGeneratorRegistry.InsertStages`, before or after a stage or an insertion
point. nWorld names three points, so that a module needs to know no generator:

| `InsertionPoints` | Once |
| --- | --- |
| `Terrain` | The mass of the terrain is there. |
| `Ground` | The ground is finished: ores go here. |
| `Decoration` | Everything is placed, features included. |

A generator has only the points that it declares: test `StageInsertions.Contains`
first. Stages inserted at the same place follow the order of their names. An
unknown place, or two stages with the same name, stop the loading of the game.

### Values that enter the world

The blocks and the biomes of a finished chunk enter the world. Another kind of value
does too when a module registers what puts it there, such as a
[channel](../nVoxel/README.md) of the chunk:

```csharp
generators.RegisterOutput(context, Moisture, (values, content) =>
{
    for (int i = 0; i < values.Length; i++)
    {
        if (values[i] != 0) content.SetChannel(moistureChannel, i, values[i]);
    }
});
```

The handler runs in the job that loads the chunk, once the blocks are final, for the
chunks of the band whose stages write the value. When it throws, the failure is that of
its module, and the chunk fails.
[nFluid.World](../nFluid/README.md#fluids-in-a-generated-world) brings the fluids this way.

### Features

A generator declares one stage for its
[features](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#feature), with `StageList.AddFeatures`.
It gives the heights of the ground, which the features of the surface need:

```csharp
stages.AddFeatures("example.terrain.features", heights);
```

Any module then adds trees, ores, or plants to the biomes of any other with a
[`Feature`](https://github.com/NobaraEngine/docs/blob/main/reference/formats/feature.md) resource, and new shapes with
`IGeneratorRegistry.RegisterFeatureType`: see [Add a
feature](https://github.com/NobaraEngine/docs/blob/main/guides/add-a-feature.md).

A chunk places its own part of each feature and waits for no other chunk to do so:

1. It goes through the places drawn in the chunks around, as far as the
   [extent](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#feature-extent) of each feature. Their
   draws come from the identifier of the feature and from the chunk where it starts, so
   every chunk finds the same ones.
2. It checks the whole feature, with the parts that fall in other chunks, against the
   blocks that the previous stage left. All the chunks that the feature crosses thus
   accept it or refuse it together.
3. It places the blocks that it holds. The [order of the
   features](https://github.com/NobaraEngine/docs/blob/main/reference/formats/feature.md#features-that-meet) decides where
   two of them meet.

The radii of the stage follow the extents of the features that are there: 0 without any,
1 while none goes farther than 16 blocks
on the sides, or 8 for those placed whole or not at all. The order comes from the resources only, never
from the chunk.

When a shape throws, the failure is that of the module of its type. If the error policy
turns this module off, the new chunks are generated without its features, with a warning.

### Structures

A generator declares one stage for its
[structures](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#structure), with `StageList.AddStructures`,
before the one of the features. It gives an `IGroundHeight`, which tells the height of the
ground at any place from the seed alone:

```csharp
stages.AddStructures("example.terrain.structures", context => new Ground(context));
```

Without it, only the structures at a fixed height are placed. The stage reads no chunk
around its own.

Any module then adds a [`Structure`](https://github.com/NobaraEngine/docs/blob/main/reference/formats/structure.md), made of
[templates](https://github.com/NobaraEngine/docs/blob/main/reference/formats/structure-template.md):

1. The first chunk near a square of the placement decides its structure: origin, height,
   biome, turns, and the template of each piece. This reads the generator, never a block, and
   the result is the same whichever chunk asks first.
2. Each chunk places its own part of the pieces that cross it. The block data and the
   markers come with the blocks, only where a later stage left the block of the template.
3. The features come next, and stay out of the box of each piece.

```csharp
IStructures structures = context.Resolve<IStructures>();
StructureLocation? ruin = await structures.FindNearestAsync(dimension, "structure:example.ruins.camp", player, radius: 5000);
```

The search runs in a job, up to 32,768 blocks away, or 128 times the `spacing` if that is less. Its task completes out of the loop
thread.

`IStructures.Export` makes a template of a box of the world. With nDebug and nNetwork, a
client has the window "Structure export": it selects two corners, nRenderer draws the box, and
the server writes the file in `exports/structures/` of its data folder. Only a server in
development mode answers. See [Export and place a
structure](https://github.com/NobaraEngine/docs/blob/main/guides/export-a-structure.md).

With nSave, the section `nobara.world/structures` of the dimension keeps the structures of
which a chunk entered the world, with their pieces. A change in the resources moves none of
them.

### Markers

A structure marks the cells that code finishes, such as a chest to fill:

```csharp
_chests = structures.SubscribeMarker(context, "example.ruins.chest", marker =>
{
    DerivedRandom random = marker.Seed.CreateRandom();
    // Attach the inventory to marker.Block of marker.Terrain, and fill it from the draws.
});
```

The handler runs on the loop thread, in the tick when the generated chunk enters the world.
The chunk is saved with what the handler did, and one read from the save calls nothing: a
marker is handled once in the life of a saved world. `marker.Seed` is the same each time the
world is generated. A marker whose block a later stage replaced is dropped. A name that no
module handles gives one warning.

Only what the handler writes in the chunk is saved with it. Work that it submits for later, such
as an entity to create, is lost if the game crashes after a save point and before that work: the
marker is not handled again.

### Biomes of the chunks

A chunk has one biome for each cell of 4 × 4 × 4 blocks, 512 in all, so a cave
may have another biome than the ground above it.
[Read the biome of a position](https://github.com/NobaraEngine/docs/blob/main/guides/read-the-biome-of-a-position.md)
shows how to use them.

They come from the first of these that has them:

1. the save, in the section `nobara.world/biomes` of the chunk;
2. the generator: before the first stage, its
   [selector](https://github.com/NobaraEngine/docs/blob/main/reference/formats/generator.md#selector) fills
   `GenerationData.Biomes`, which the stages read and may change;
3. the selector again, for a chunk that no stage generates, above or under the
   band, or that was saved without biomes. The save keeps these biomes when it
   writes the chunk for another reason; until then, they follow the generator.

A chunk of a dimension without a selector, or without a generator, has
`biome:nobara.placeholder` everywhere, and `BiomeMap.IsKnown` is `false`: nothing
is saved nor sent.

`IBiomeMaps.SetBiome` changes the biomes afterward. The save keeps the change,
even if no block of the chunk changes, and the clients that hold the chunk
receive its new biomes alone.

The save names each biome by its identifier. When the module of a biome is gone,
`BiomeMap.GetBiome` gives the placeholder, `BiomeMap.GetObjectId` still gives the
identifier, and the save keeps it: the biome comes back with its module. A client
receives the placeholder.

With nNetwork.Voxel, the biomes go with the blocks, as the [chunk
attachment](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#chunk-attachment)
`nobara.world/biomes`: the number of biomes, the index of each one in the session
table `world.biomes`, and the cells. A client drops an attachment that is not valid:
the chunk shows the placeholder, or keeps the biomes that it had.

| Biomes in the chunk | Memory of the cells | Wire, uncompressed | Save, uncompressed |
| --- | --- | --- | --- |
| 1 | 0 | 2 bytes | About 30 bytes |
| 2 | 64 bytes | 67 bytes | About 125 bytes |
| 4 | 128 bytes | 133 bytes | About 250 bytes |
| 16 | 256 bytes | 273 bytes | About 725 bytes |

Choosing the biomes of a chunk with three noises of 4 octaves and a depth takes
29 µs for 5 biomes, 40 µs for 20, and 180 µs for 100, on one thread of a desktop
computer. Without a depth, the 8 layers of cells are the same, and 100 biomes take
16 µs. A mix with `BiomeBlend` over 16 blocks takes 43 µs for 20 biomes.

### Colors of the blocks

On a client with nVoxel.Renderer, a block takes a color of the biome of its cell
when it asks for it, with a free property that nWorld declares, variants applied:

| Property | Type | Effect |
| --- | --- | --- |
| `RenderBiomeTint` | `grass`, `foliage`, or `water` | The block takes that color of its biome instead of its [`RenderTint`](../nVoxel/README.md#resources). |

```xml
<Block>
  <Name>Grass</Name>
  <Content><Shape>shape:nobara.cube</Shape></Content>
  <Properties>
    <RenderTexture>texture://Example/Blocks/Grass</RenderTexture>
    <RenderTint>#7CBD6B</RenderTint>
    <RenderBiomeTint>grass</RenderBiomeTint>
  </Properties>
</Block>
```

The color is the first of these that exists:

1. the one that the biome gives to the type of the block, in its `<Block>` elements,
   even if the block asks for none;
2. the one of the biome that the block asks for;
3. the `RenderTint` of the block: where there is no biome, where the biome does not
   give the color, on a grid other than the terrain, out of the world such as in an
   icon, and without nWorld.

The border between two biomes is sharp, and follows the cells of 4 × 4 × 4 blocks.
A change of the biomes of a chunk remeshes that chunk. The colors that blocks may
take count in the [palette of
tints](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#palette-of-tints), which holds 127: a color
that several biomes share counts once, and one that no block and no fluid asks for does not
count.

A fluid takes a color of its biome with the same property: see [the `Fluid`
resource](https://github.com/NobaraEngine/docs/blob/main/reference/formats/fluid.md#tags-and-free-properties).

### Generation of a chunk

nVoxel asks for a chunk; nWorld answers `Later`, and wakes it once it is
finished. Meanwhile, the chunk is a
[proto-chunk](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#proto-chunk), outside the world:

1. The heights of its column are found first, from the finished chunks of the
   column, down from the top of the band until every highest opaque block is
   known. They are delivered with the chunk, so that a cave has no sky light
   while nothing above it is loaded.
2. The jobs of all the stages that the chunk needs are scheduled at once, one
   job per chunk and per stage, each after those that it reads. The most urgent
   chunks for nVoxel, then the closest ones, start first.
3. The blocks are copied into the chunk of nVoxel, in the job that loads it.

Only the terrain is generated. Above the band, a chunk is air, and no stage
runs. Under it, a chunk is full of `<Fill>`. nWorld gives up the chunks that
nVoxel no longer waits for, keeps the proto-chunks that may be read again up to
`world.protoChunkLimit`, and frees them all after 1,800 ticks without a request,
or at the end of the session. The chunks that are kept never decide of the result.

The biomes of the generator, chosen before the first stage, are not a stage of
`Generator.Stages`, and count in the settings with the `<Selector>`.

When a stage throws, the failure is reported to the module of the stage, and
the chunks that need it fail; a later request tries again. If the error policy
turns off a module that inserts stages, the new chunks are generated without
them, with a warning. If it turns off the generator module, or the one of
the biome selector, the new chunks are refused.

### Pregenerated areas

`IPregeneration.Start` generates the chunks of a vertical cylinder, from its center
outward and each column from the top. [Generate an area before anyone goes
there](https://github.com/NobaraEngine/docs/blob/main/guides/pregenerate-an-area.md) goes through one.

The chunks take the way of those of a player: nWorld holds a ticket of nVoxel on
256 of them at most, and nSave keeps each finished one. A visit gives the same
blocks, whether it comes before or after. The rest protects the server:

- nSave tells which chunks the save holds, 1,024 at a time in a job, and they are
  skipped without being loaded;
- no other chunk is asked for while 8,192 generated ones wait for nVoxel to unload them,
  so the memory does not depend on the area. A chunk that something else holds does not count;
- with nNetwork, a connection suspends the area as soon as its handshake starts, and the
  end of the last one resumes it. The tickets are released at the next tick;
- nWorld asks nSave for a save point every 8,192 chunks and at the end of an area, unless
  `PregenerationArea.RequestsSavePoints` is `false`.
  nSave writes nothing by itself, and its cache would otherwise grow with the area.

Whoever runs the server chooses when areas go on, with `world.pregeneration`: `off`,
`withoutPlayers`, or `withPlayers`. A module changes it during the session with
`IPregeneration.SetMode`, such as to generate while every player is away from the
keyboard, unless `world.modulesManagePregeneration` is `false`. With players, the areas do not look at the load of the
server, but nVoxel asks for the chunks around the players first.

After 64 chunks that fail, a save point that fails, or when a module that takes part in
the generation is turned off, the area is given up, and `Pregeneration.Problem` says why.

On a desktop computer, an area without a limit generates about 210 chunks per second with
the small generator of the tests, whose ticks have a median of 0.7 ms. With one player
connected and `withPlayers`, the longest tick in ten seconds is 6 ms.

### Check of a chunk

`IWorldGeneration.RegenerateAsync` generates a chunk twice, apart from the world and
from its proto-chunks, with new instances of the stages. The second time, the chunks
that a stage needs go through it in the opposite order. The results of each stage are
compared in each chunk: the first stage that differs is in
`ChunkRegeneration.DivergentStage`. When the two are the same, the
[natural](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#natural-channel) blocks of the chunk in
memory are compared with them, which finds a change of settings or of code.

### Generation window

With nDebug and nNetwork, a client has the window "Generation": [a map of the biomes, of
the axes, and of the structures, the stage of each chunk, and the time of the
stages](https://github.com/NobaraEngine/docs/blob/main/guides/debug-windows.md#look-at-the-generation-of-a-world). Only a
server in development mode answers, twice per second while the window is open; it draws
the map in a job, and sends it when it changes. The messages have no field for the
seed.

### Seeds

The seed of the world is the one of `IWorldGeneration.SetWorldSeed`, or a random
one. The seed of a dimension derives from it and from the number of the
dimension, unless `DimensionGeneratorOptions.Seed` gives it. A dimension of a
[saved world](#saved-worlds) keeps the one it had.

### Saved worlds

With nSave, nWorld waits until the world of the session is open, then reads what
the save holds before it builds the dimensions:

- the **seed** of each dimension, in its metadata, wins over the ones that the
  game gives. A dimension that is new in the world derives its own from the
  seed of the world, which is kept too;
- the **generation settings** are in the section `nobara.world/generation` of the
  dimension: the band, the names of the stages that run, and the compiled content
  of the generator, of its settings, of its biomes with their parameters and without
  their colors, of its features with their settings, of its structures with the
  fingerprints of their templates, and the members of the tags that they name.

The settings have a
[fingerprint](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#settings-fingerprint),
`DimensionGeneration.Fingerprint`: the SHA-256 of all that. Resources are sorted by
identifier, so the order in which the modules load changes nothing. The versions
of the modules do not count: an update that changes no data gives no warning. A
change in the code of a stage therefore goes unseen, and the seams with it.

When the fingerprints differ, nWorld calls the handlers of
`SubscribeSettingsChanged` before it generates anything. The chunks of the save
stay as they are, the new ones follow the new settings, and the next save point
records these. When the generator of the save cannot run, its settings stay in the
save, and [nSave](../nSave/README.md#generated-chunks) refuses the chunks that it
does not hold.

nSave writes each finished chunk once, and never the proto-chunks. A crash before
the first save point of the game loses only chunks that are generated again, the
same: the seed is committed as soon as the world is created.

### Build plugin

The build plugin of the module derives from `BiomeParametersPlugin` of
`Nobara.World.Build`, which reports invalid noises and targets, and two biomes
at the same place, with the file and the line.

## Events

nWorld publishes nothing on the bus. `IWorldGeneration.SubscribeSettingsChanged`
gives a `GenerationSettingsChange` on the loop thread, while the session starts:
the dimension, the old and the new fingerprint, and the resources and stages that
were added, removed, or changed.

## Configuration

| Key | Scope | Default | Effect |
| --- | --- | --- | --- |
| `world.protoChunkLimit` | distribution | 4096 | Proto-chunks kept at once, from 64 to 65,536. Each takes 128 KiB for its blocks, twice that while a stage that reads around rewrites them, and what its stages add: 512 MiB to 1 GiB of blocks when the default is reached. Too few of them, and chunks at the border of the area under way are generated several times. Players far apart share the limit: raise it for a server where many of them explore at once. |
| `world.jobsPerWorker` | distribution | 32 | Stage jobs under way for each worker thread from which no other chunk starts, from 1 to 1,024. The jobs that one chunk needs are scheduled together, so the count may go over. |
| `world.pregeneration` | user, on a server | `withoutPlayers` | When [pregenerated areas](#pregenerated-areas) go on: `off`, `withoutPlayers`, or `withPlayers`. |
| `world.modulesManagePregeneration` | user, on a server | `true` | Whether modules may change that mode during a session. |

One chunk that needs more proto-chunks than the limit is generated all the same.

## Resources

| Type | Prefix | Content |
| --- | --- | --- |
| [`Biome`](https://github.com/NobaraEngine/docs/blob/main/reference/formats/biome.md) | `biome:` | Colors, climate, tags, and free properties. |
| [`Generator`](https://github.com/NobaraEngine/docs/blob/main/reference/formats/generator.md) | `generator:` | Type, band, selector, and stages. |
| [`Feature`](https://github.com/NobaraEngine/docs/blob/main/reference/formats/feature.md) | `feature:` | Shape, placement, and biomes of a tree, an ore, or a plant. |
| [`Structure`](https://github.com/NobaraEngine/docs/blob/main/reference/formats/structure.md) | `structure:` | Placement, height, pieces, and biomes of a building. |

The schemas of other modules may import
[`<Noise>`](https://github.com/NobaraEngine/docs/blob/main/reference/formats/noise.md) and
[`<Target>`](https://github.com/NobaraEngine/docs/blob/main/reference/formats/generator.md#target).

## Constraints

- The assembly is marked `[assembly: DeterministicGeneration]`: the [rules of
  deterministic generation](https://github.com/NobaraEngine/docs/blob/main/reference/analyzers.md#deterministic-generation-rules)
  apply to all its code. An assembly that implements `IBiomeParameters`,
  `IGeneratorSettings`, or `IFeatureShape` follows them too.
- The registries never change after they are built, so any thread may read them.
  An open world keeps its generation settings: a reload in development mode is
  refused with a warning, except for the colors of the biomes, which change at once.
- `Biome.Index` and `Generator.Index` change when a module is added. Save, send,
  and derive seeds from the identifier instead.
- **The bits are a contract.** A change to a function, to the derivation of the
  seeds, to a draw, or to a noise changes every world generated afterward, and
  leaves seams in those that exist. The tests freeze reference values, and the blocks
  of a small world with biomes, noises, a stage that reads its neighbors, structures, and
  features (`Nobara.World.Tests/fingerprints.txt`): a test that fails is a break of
  compatibility, not a value to update.
- Every function may be called from any thread. A `Noise` is immutable and
  shared; a `DerivedRandom` is a mutable `struct`, local to one calculation.
- A stage runs on several threads at once: it changes no field. What it needs is
  prepared in its constructor, on the loop thread.
- The shape of a feature runs on several threads at once, and several times for one
  feature: it depends on its draws and its settings only.
- A selector runs on several threads at once, and depends on the values of the
  axes only.
- `IStructures` is used on the loop thread. An `IGroundHeight` is called by several threads
  at once.
- `IBiomeMaps` is read on the loop thread, or in a job that declares
  `IBiomeMaps.Access`; it is written on the loop thread. A `BiomeMap` never
  changes.
- `BiomeSampler` and `BiomeBlend` follow the choice of the generator, not what a
  stage or the game changed.
- The radii add up from one stage to the next. With a horizontal radius of 1 in
  two stages, one chunk alone needs a square of 5 × 5 columns at the first one.
- `IPregeneration` and its areas are used on the loop thread, during a session that
  keeps its world.
- `IWorldGeneration` is used on the loop thread. The generator of a dimension
  cannot change during a session.
- Evaluating, deriving, and drawing allocate nothing. Creating a `Noise`
  allocates: create it when the generator loads.
- Time for one chunk of 32,768 blocks with 4 octaves, on one thread of a
  desktop computer:

  | Algorithm | `FillChunk` | `Evaluate` at each block |
  | --- | --- | --- |
  | `Perlin` | 0.6 ms | 5.1 ms |
  | `Value` | 0.6 ms | 4.3 ms |
  | `Simplex` | 5.7 ms | 9.9 ms |

## Known limitations

- nWorld provides no generator, only what one is written with.
  [Heightmap](https://github.com/NobaraEngine/nobara.heightmap/blob/main/src/Heightmap/README.md) is one.
- Without nSave, the seed and the settings are lost with the session: the game
  gives the same ones each time.
- Features are blocks: none places an entity, or data in a block.
- The pieces of a structure are at fixed places and at the height of one origin: none follows
  the ground by itself, and none is chosen from another one.
- A structure added to an existing world is cut at the border of the chunks generated
  before.
- The save holds one list of started structures for each dimension, written whole when it changes:
  a small `spacing` in a large world makes it long.
- An export reads the whole box in one tick, 4,194,304 blocks at most. It leaves out the dense
  channels, such as the fluids, and the scheduled ticks.
- A structure places blocks, block data, and markers. It places no entity and no fluid.
- A feature is refused when a part of it that it needs has no room. It is not moved to
  a better place.
- When a module that inserts stages is turned off during a session, the chunks
  made without them are saved, and the fingerprint stays the one of the start of
  the session. The next session compares its own settings with that one.
- The fingerprint does not see a change in the code of a stage, nor in a resource
  that a stage reads by itself.
- An area generated in advance does not depend on the load of the server, only on its
  connections. The player of a solo game is one: an area goes on there only in
  the mode `withPlayers`.
- The chunks under the band are not generated in advance. A visit that goes there looks
  for the heights of their column, and may run stages again.
- Nothing remembers an area after its session: the game starts it again.
- The check of a chunk runs on one thread at a time: it does not see a stage that fails
  only when two threads run it.
- The generation window shows the dimension of the player only.
- nVoxel starts at most two chunks for each worker thread in one tick, which
  limits how fast short stages fill an area.
- The heights of a column need its chunks from the top of the band: in a high
  band with little ground, the first chunk of a column costs several.
- A depth counts from a fixed height, not from the surface of the ground, which no
  stage has made yet. A stage that finds caves writes their biome itself in
  `GenerationData.Biomes`.
- The noises of a selector are the same at every height.
- The biomes of a chunk above the band are chosen on the loop thread, as the chunk
  loads.
- Only the terrain has biomes, not the other grids.
- The colors of two biomes do not blend at their border.
- `DeterministicMath` has no tangent, no inverse trigonometric function, and no
  hyperbolic function.
- `Noise.FillChunk` uses no SIMD instructions.
- The tests run on x64 only.
