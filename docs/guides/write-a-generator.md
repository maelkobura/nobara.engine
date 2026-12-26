# Write a generator

This guide writes a generator of hills covered with grass, with boulders that
cross the borders of chunks, then inserts ores in it from another module. The
code excerpts come from `src/nWorld/Nobara.World.Tests/Samples/Dunes.cs`, which
the tests of nWorld compile and run.

Prerequisites:

- a module with a dependency on `nobara.world`, `nobara.voxel`, and
  `nobara.blocks`;
- blocks, in this example `block:example.worlds.stone`, `grass`, and `ore`;
- `[assembly: Nobara.Core.DeterministicGeneration]` in the module, so that the
  analyzers report what would make two machines generate different worlds. See
  [deterministic generation](../explanation/deterministic-generation.md).

## 1. Make the shape of the terrain

A [generation stage](../explanation/glossary.md#generation-stage) implements
`IGenerationStage`. Its constructor runs once for each dimension and prepares
what is costly, such as noises. `Run` is then called for each chunk, on several
threads at once: it changes no field.

```csharp
public sealed class DuneShape(StageContext context, IBlockRegistry blocks) : IGenerationStage
{
    private readonly Noise _relief = new(new NoiseSettings { Frequency = 0.01, Octaves = 3, Amplitude = 20 }, context.StageSeed);
    private readonly uint _stone = blocks.Get("block:example.worlds.stone").DefaultState;

    [HotPath]
    public void Run(in StageChunk chunk)
    {
        Span<uint> states = chunk.Blocks;
        BlockCoordinate origin = chunk.Origin;
        for (int z = 0; z < 32; z++)
        {
            for (int x = 0; x < 32; x++)
            {
                double height = 40 + _relief.Evaluate(origin.X + x, origin.Z + z);
                for (int y = 0; y < 32 && origin.Y + y <= height; y++)
                {
                    states[VoxelCoordinates.ToIndex(new LocalBlockCoordinate(x, y, z))] = _stone;
                }
            }
        }
    }
}
```

The blocks are all air before the first stage. Work with the coordinates of the
world, never with those of the chunk alone, or a seam appears at each border.

nWorld cuts what goes beyond the band of the generator.

## 2. Read the chunks around

The grass goes on the stone that has air above it. For the highest layer of a
chunk, that air is in the chunk above: the stage reads one chunk vertically.

```csharp
public sealed class DuneCover(IBlockRegistry blocks) : IGenerationStage
{
    private readonly uint _stone = blocks.Get("block:example.worlds.stone").DefaultState;
    private readonly uint _grass = blocks.Get("block:example.worlds.grass").DefaultState;

    [HotPath]
    public void Run(in StageChunk chunk)
    {
        Span<uint> states = chunk.Blocks;
        ReadOnlySpan<uint> above = chunk.Read(GenerationData.Blocks, 0, 1, 0);
        const int Layer = 32 * 32;
        for (int i = 0; i < states.Length; i++)
        {
            uint over = i + Layer < states.Length ? states[i + Layer] : above[i + Layer - states.Length];
            if (states[i] == _stone && over == 0) states[i] = _grass;
        }
    }
}
```

`Read` gives a neighbor as the previous stage left it: here, the stone of the chunk
above, never its grass, even if that chunk is already finished.

## 3. Cross the borders

A stage writes in its own chunk only. For a boulder that crosses a border, each
chunk looks for the boulders that start around it and places its own part:

```csharp
[HotPath]
public void Run(in StageChunk chunk)
{
    ChunkCoordinate center = chunk.Coordinate;
    for (int y = -1; y <= 1; y++)
    {
        for (int z = -1; z <= 1; z++)
        {
            for (int x = -1; x <= 1; x++)
            {
                PlaceBoulderOf(new ChunkCoordinate(center.X + x, center.Y + y, center.Z + z), chunk);
            }
        }
    }
}
```

```csharp
// The draw belongs to the chunk where the boulder starts: the chunks that it crosses all find the same one.
[HotPath]
private void PlaceBoulderOf(ChunkCoordinate source, in StageChunk chunk)
{
    DerivedRandom random = context.StageSeed.Derive(source).CreateRandom();
    BlockCoordinate corner = VoxelCoordinates.ToBlock(source, default);
    var ground = new BlockCoordinate(corner.X + random.NextInt32(32), corner.Y + random.NextInt32(32), corner.Z + random.NextInt32(32));
    if (chunk.GetBlock(ground) != _grass) return;
    for (int y = -Radius; y <= Radius; y++)
    {
        for (int z = -Radius; z <= Radius; z++)
        {
            for (int x = -Radius; x <= Radius; x++)
            {
                if ((x * x) + (y * y) + (z * z) > Radius * Radius) continue;
                chunk.TrySetBlock(new BlockCoordinate(ground.X + x, ground.Y + y, ground.Z + z), _stone);
            }
        }
    }
}
```

Three things make the parts fit together:

- the draw derives from the chunk where the boulder starts, not from the chunk
  that places it;
- the ground is read with `GetBlock`, which gives the blocks before this stage,
  the same for all the chunks;
- `TrySetBlock` ignores the blocks of the other chunks.

A boulder must not be larger than the radius of the stage. Two boulders that
overlap are placed in the same order by every chunk when the loop always goes in
the same direction.

## 4. Register the type

The type gives the stages in order, with what each reads and writes. A stage that
touches something else fails with a message that says what to declare.

```csharp
public static GeneratorType CreateType(IBlockRegistry blocks) => new GeneratorType("example.terrain.dunes")
    .WithStages(stages => stages
        .Add("example.terrain.shape", new StageOptions { Writes = [GenerationData.Blocks] }, context => new DuneShape(context, blocks))
        .AddInsertionPoint(InsertionPoints.Terrain)
        .Add("example.terrain.cover", new StageOptions { VerticalRadius = 1, Reads = [GenerationData.Blocks], Writes = [GenerationData.Blocks] }, _ => new DuneCover(blocks))
        .AddInsertionPoint(InsertionPoints.Ground)
        .Add("example.terrain.boulders", new StageOptions { HorizontalRadius = 1, VerticalRadius = 1, Reads = [GenerationData.Blocks], Writes = [GenerationData.Blocks] }, context => new Boulders(context, blocks))
        .AddInsertionPoint(InsertionPoints.Decoration));
```

The insertion points let other modules add stages without knowing yours. Register
the type while the module initializes. A client has no generator, so a module of
both sides asks for the service with `TryResolve`:

```csharp
if (context.TryResolve(out IGeneratorRegistry? generators))
{
    _registration = generators.RegisterType(context, Dunes.CreateType(context.Resolve<IBlockRegistry>()));
}
```

A [`Generator` resource](../reference/formats/generator.md) then uses the type:

```xml
<Generator>
  <Name>Hills</Name>
  <Content>
    <Type>example.terrain.dunes</Type>
    <Band min="-64" max="95"/>
    <Fill>block:example.worlds.bedrock</Fill>
  </Content>
</Generator>
```

## 5. Give it to a dimension

The game chooses the generator of each dimension and the seed of the world before
it starts the session, on the server:

```csharp
public static void Start(ModuleContext context, IWorldSessions sessions, GenerationSeed? typedSeed)
{
    IWorldGeneration generation = context.Resolve<IWorldGeneration>();
    Generator generator = context.Resolve<IGeneratorRegistry>().Get("generator:example.worlds.hills");
    generation.SetGenerator(context, DimensionId.Default, generator);
    if (typedSeed is { } seed) generation.SetWorldSeed(seed);
    sessions.Start();
}
```

Without a seed, nWorld draws one. With [nSave](../../src/nSave/README.md), the
world keeps its seed and its chunks: the seed that you set serves for a new world
only. Without nSave, read it in `IWorldGeneration.WorldSeed`, once the session has
started, and give it back the next time.

## Tell the player that the generation changed

A saved world also keeps the settings that it was generated with: the generator,
its biomes, and its stages. When it opens with others, because the game was
updated or a mod came or went, its chunks stay as they are and the new ones follow
the new settings. There may be seams between them. nWorld tells the game, which
decides what to do:

```csharp
public static void Warn(ModuleContext context) =>
    context.Resolve<IWorldGeneration>().SubscribeSettingsChanged(context, change =>
        context.Logger.Warning($"The {change.Dimension} is no longer generated as before. Changed: {string.Join(", ", change.Resources.Concat(change.Stages))}."));
```

The new settings are recorded at the next save point, and the handler is not
called for them again.

## Insert a stage from another module

A module adds its stages to every generator that has the insertion point it
needs. It calls this while it initializes:

```csharp
public static void Insert(ModuleContext context, IBlockRegistry blocks) =>
    context.Resolve<IGeneratorRegistry>().InsertStages(context, stages =>
    {
        if (stages.Contains(InsertionPoints.Ground))
        {
            stages.InsertAfter(InsertionPoints.Ground, "example.play.ores", new StageOptions { Writes = [GenerationData.Blocks] }, stage => new Ores(stage, blocks));
        }
    });
```

Stages inserted at one place follow the order of their names, so the result does
not depend on the order in which the modules load.

## Let modules add features

Trees, ores, and plants seldom need a stage of their own. A generator that calls
`StageList.AddFeatures`, once its ground is finished, places the
[`Feature`](../reference/formats/feature.md) resources of every module. It gives the
height of the highest block of each column, from the
[data](../../src/nWorld/README.md#stages) that an earlier stage wrote; without it, only
the features underground are placed. See [Add a feature](add-a-feature.md).

## Let modules add structures

Ruins and villages are larger than a feature. A generator that calls
`StageList.AddStructures`, before its features, places the
[`Structure`](../reference/formats/structure.md) resources of every module. It gives an
`IGroundHeight`, which calculates the height of any column from the seed, without a chunk;
without it, only the structures at a fixed height are placed.

## Add water

A stage may also write fluids, which enter the world with the blocks: see [Add a lake to a
generator](add-a-lake-to-a-generator.md).

## Give the world biomes

A `<Selector>` in the `Generator` resource chooses a
[biome](../explanation/glossary.md#biome) for each cell of 4 × 4 × 4 blocks before
the first stage: see [its
reference](../reference/formats/generator.md#selector). [Read the biome of a
position](read-the-biome-of-a-position.md) shows how a stage uses the biomes and
mixes them near their borders.

[Heightmap](../../src/Heightmap/README.md) is a whole generator written this way, with
its resources: relief, layers, and caves.

## Check the generator

- Generate the same area twice, in two orders, and compare the blocks: a stage
  that depends on the order of the chunks shows at once.
- Generate chunks a billion blocks from the origin. Integer coordinates and
  `Noise` stay exact there; `float` does not.
- The profiler shows the time of each stage as `generation stage <name>`, in the
  module that provides it.
