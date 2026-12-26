# Add a lake to a generator

This guide adds a sea, lakes, and pockets of lava to a [generator written in
code](write-a-generator.md). The code comes from
`src/nFluid/Nobara.Fluid.World.Tests/Samples/Marsh.cs`, which the tests compile and run.

For a generator of the type `nobara.heightmap.terrain`, write no code: give a `<Sea>`, a
`<Lake>`, or a `<Pocket>` to its
[`HeightmapSettings`](../reference/formats/heightmap-settings.md#fluids).

Prerequisites:

- a generator whose first stage writes the height of the highest block of each column in a
  value of its own, here `heights`;
- [`Fluid`](../reference/formats/fluid.md) resources, here `fluid:example.game.water` and
  `lava`;
- a dependency of the module on `nobara.fluid` and `nobara.fluid.world`.

## 1. Declare the stages

Add them after the stages that change the ground, the caves, and the features: what they
fill must stay closed.

```csharp
public static void AddFluids(StageList stages, ModuleContext context, GenerationData<int> heights)
{
    IFluidGeneration tools = context.Resolve<IFluidGeneration>();
    IFluidRegistry fluids = context.Resolve<IFluidRegistry>();
    stages.Add(
        "example.game.sea",
        new StageOptions { Reads = [heights], Writes = [GenerationData.Blocks, FluidGeneration.Cells] },
        stage => new Sea(tools.CreateFill(stage.Dimension, fluids.Get("fluid:example.game.water")), heights));
    stages.Add("example.game.lakes", FluidPools.Options(heights), stage =>
    {
        var lake = new FluidPool(fluids.Get("fluid:example.game.water"), stage.StageSeed.Derive("lake"))
        {
            IsOnSurface = true,
            Count = 6,
            Radius = 12,
            Depth = 5,
        };
        var lava = new FluidPool(fluids.Get("fluid:example.game.lava"), stage.StageSeed.Derive("lava")) { Count = 2, MaxY = -10 };
        return new Lakes(tools.CreatePools(stage.Dimension, [lake, lava], heights));
    });
}
```

- `FluidPools.Options` gives what the stage reads and writes: the blocks and the fluids
  one chunk around, and the heights.
- Each kind of pool has a seed of its own, so that adding one leaves the others in place.
- `Count` is for each area of 32 × 32 blocks on the surface, and for each cube of 32 blocks
  underground.

## 2. Run the tools

```csharp
public sealed class Sea(FluidFill fill, GenerationData<int> heights) : IGenerationStage
{
    [HotPath]
    public void Run(in StageChunk chunk) => fill.FillUnder(chunk, 4, chunk.Read(heights));
}

public sealed class Lakes(FluidPools pools) : IGenerationStage
{
    [HotPath]
    public void Run(in StageChunk chunk) => pools.Run(chunk);
}
```

Without the heights, `FillUnder` also floods the caves under the level. With them, the
caves stay dry: the stage that carves these must leave a wall beside the sea, or the
water runs into them.

## 3. Check that the world sleeps

Load an area, let the simulation run, and read the active cells:

```csharp
Assert.Equal(0, context.Resolve<IFluidSimulation>().Activity.ActiveCells);
```

A cell that wakes shows a fluid that is open somewhere.

## Let a lake run into a cave

A hollow with a hole in its bottom stays dry. Set `FluidPool.CanLeak`, and it is filled
too: the fluid falls through the hole as soon as the chunks are active. The hollow must
still be closed on its sides. Each of these lakes costs updates when a player comes near,
and a lake of a fluid of the mode `Levels` never runs dry.

## Make a reservoir

An ocean that players drain should stay full. Pass `isReservoir: true` to `CreateFill`, or
set `FluidPool.IsReservoir`: the cells give fluid and [never
empty](../explanation/fluids.md#reservoirs).

## Troubleshooting

| Symptom | Cause |
| --- | --- |
| There are few lakes, or none. | A pool fills a hollow that is closed and at most 15 blocks away on each side, and digs nothing. Raise `Count`, or make the ground rougher. |
| The fluid runs as soon as the world loads. | A later stage opened a wall, or a cave touches the sea. Move the stages of the fluids after it. |
| The sea is dry around a plant of two blocks. | A stage cannot take away a block of several cells. The fluid destroys it once the chunk is loaded. |
| The stage fails with `GenerationAccessException`. | Its options do not declare `FluidGeneration.Cells`, or are not those of `FluidPools.Options`. |
| `Resolve<IFluidGeneration>` throws on a client. | The tools are on the server only. Declare the stages in the type of the generator, which a client does not register. |
