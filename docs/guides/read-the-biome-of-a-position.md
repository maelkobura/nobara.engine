# Read the biome of a position

This guide asks which [biome](../explanation/glossary.md#biome) covers a block,
for the weather, the creatures, or the ambient sounds of a module, then changes
the biomes of a place, and mixes them in a terrain stage. The code excerpts come
from `src/nWorld/Nobara.World.Tests/Samples/BiomeReading.cs`, which the tests of
nWorld compile and run.

Prerequisites:

- a module with a dependency on `nobara.world`, `nobara.voxel`, and `nobara.game`,
  on either side: a client knows the biomes of the chunks that it holds;
- a generator with a `<Selector>` and biomes. See [the `Generator`
  resource](../reference/formats/generator.md#selector).

## 1. Read one biome

`IBiomeMaps.TryGetBiome` gives the biome of a block of the terrain. It allocates
nothing. A tick system or a job that calls it declares `IBiomeMaps.Access` in what
it reads.

```csharp
public sealed class Frost(IBiomeMaps maps, IBiomeRegistry biomes) : ITickSystem
{
    private readonly BiomeTag? _cold = biomes.TryGetTag("#example.cold", out BiomeTag? tag) ? tag : null;

    public BlockCoordinate Camp { get; set; }

    public bool IsFreezing { get; private set; }

    public static Frost Add(ModuleContext context)
    {
        IBiomeMaps maps = context.Resolve<IBiomeMaps>();
        var frost = new Frost(maps, context.Resolve<IBiomeRegistry>());
        context.Resolve<ITickSchedule>().AddSystem(context, "example.play.frost", TickStages.Late, frost, new TickSystemOptions { Reads = [maps.Access] });
        return frost;
    }

    [HotPath]
    public void Run(in TickTime time)
    {
        // The chunk of the camp may not be in memory: keep the last answer.
        if (maps.TryGetBiome(DimensionId.Default, Camp, out Biome? biome))
        {
            IsFreezing = _cold is not null ? _cold.Contains(biome) : biome.Temperature < 0.2f;
        }
    }
}
```

- It returns `false` when the chunk of the block is not in memory. That is not
  an absence of biome: ask again later, or keep the last answer.
- Compare biomes with a tag, or read their climate, rather than naming them: a
  biome that another module adds then works too.
- In a dimension without biomes, and in place of a biome whose module was
  removed, it gives `IBiomeRegistry.Placeholder`, with a neutral climate.

## 2. Read many biomes

A biome covers cells of 4 × 4 × 4 blocks. Read the
[map](../explanation/glossary.md#biome-map) of a chunk once, then its cells:

```csharp
public static int CountCells(IBiomeMaps maps, ChunkCoordinate chunk, Biome biome)
{
    int count = 0;
    if (!maps.TryGetMap(DimensionId.Default, chunk, out BiomeMap? map)) return count;
    for (int cell = 0; cell < BiomeMap.CellCount; cell++)
    {
        if (map.GetBiome(cell) == biome) count++;
    }

    return count;
}
```

`BiomeMap.ToCell` gives the cell of a block. A map never changes, so a job may
keep it. When `IsUniform` is `true`, one cell answers for all of them.

## 3. Change the biomes of a place

On the server, `SetBiome` gives a biome to every cell that a box of blocks
touches. The blocks stay as they are.

```csharp
public static void Curse(IBiomeMaps maps, BlockCoordinate center, Biome cursed) =>
    maps.SetBiome(
        DimensionId.Default,
        new BlockCoordinate(center.X - 8, center.Y - 8, center.Z - 8),
        new BlockCoordinate(center.X + 8, center.Y + 8, center.Z + 8),
        cursed);
```

The clients that hold the chunks receive the change, and the save keeps it. The
method returns `false` when a part of the box is not in memory: that part keeps
its biomes. A tick system that calls it declares `Access` in what it writes.

## 4. Follow the changes

What a module prepares from the biomes, such as colors, follows them with a
subscription, on both sides:

```csharp
public static BiomeChangeSubscription Watch(ModuleContext context) =>
    context.Resolve<IBiomeMaps>().SubscribeChanged(context, change =>
        context.Logger.Info($"The biomes of {change.Chunk} changed."));
```

The handler is not called for a chunk that loads: its biomes are there when
nVoxel announces the chunk (`IChunkLoading.SubscribeResidency`).

## 5. Use the biomes in a terrain stage

The chunk does not exist yet while its stages run. A stage reads
`GenerationData.Biomes` for its own chunk, and `DimensionGeneration.Biomes` for the
choice of the generator at any position.

A height that changes at once at the border of a biome makes a cliff.
`BiomeBlend` mixes the values of the biomes up to a radius:

```csharp
public sealed class Lowlands(StageContext context, uint stone) : IGenerationStage
{
    private readonly BiomeBlend _blend = new(context.Dimension.Biomes!, radius: 16);

    // One height for each biome of the generator, in the order of Generator.Biomes.
    private readonly double[] _heights = [.. context.Dimension.Generator.Biomes.Select(b => 20.5 + (40 * (double)b.Biome.Humidity))];

    [HotPath]
    public void Run(in StageChunk chunk)
    {
        Span<ushort> biomes = stackalloc ushort[_blend.CellCount];
        Span<double> heights = stackalloc double[32 * 32];
        _blend.FillBiomes(biomes, chunk.Coordinate, y: 40);
        _blend.Mix(heights, biomes, _heights);

        Span<uint> states = chunk.Blocks;
        BlockCoordinate origin = chunk.Origin;
        for (int i = 0; i < states.Length; i++)
        {
            // X varies first, then Z, then Y.
            if (origin.Y + (i >> 10) <= heights[i & 1023]) states[i] = stone;
        }
    }
}
```

- Give `FillBiomes` the height of the surface: under it, a generator with a depth
  axis answers with the biomes of its caves.
- When each biome has its own noise, multiply it by the weights of
  `BiomeBlend.FillWeights`, and add the results.

## Troubleshooting

| Symptom | Cause |
| --- | --- |
| Every biome is the placeholder. | The generator has no `<Selector>`, or no biome has a `<Target>`: a warning says so when the game starts. |
| `JobAccessException` in development mode. | The system does not declare `IBiomeMaps.Access`. |
| A client throws in `SetBiome`. | The server decides the biomes: send it a message. |
