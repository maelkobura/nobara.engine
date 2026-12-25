# Add a feature

This guide adds trees and ores to the world of another module, without a line of code,
then a crystal whose shape is written in code. The resources come from
`src/Heightmap/Nobara.Heightmap.Tests/Samples/features.nof`, and the code from
`src/nWorld/Nobara.World.Tests/Samples/Crystals.cs`: the tests compile and run both.

Prerequisites:

- a module that defines biomes and a [generator](../explanation/glossary.md#generator)
  with a stage for features, such as those of the type `nobara.heightmap.terrain`: here
  `example.worlds`;
- another module, here `example.features`, with a dependency on `example.worlds`,
  `nobara.world`, and `nobara.blocks`.

## 1. Write a tree

A [`Feature`](../reference/formats/feature.md) names the biomes where it grows. The
module of the biome does not change:

```xml
<Feature>
  <Name>Oak</Name>
  <Content>
    <Tree log="block:example.features.log" leaves="block:example.features.leaves" minHeight="4" maxHeight="7" radius="2"/>
    <Placement count="5"><Support block="block:example.worlds.grass"/></Placement>
    <Biome>biome:example.worlds.plains</Biome>
    <Priority>10</Priority>
  </Content>
</Feature>
```

There are five attempts for each area of 32 × 32 blocks. One that falls in another
biome, or on something else than grass, places nothing.

Name a tag, with `<BiomeTag>` or `<Support tag="…"/>`, rather than a list, when other
modules may add biomes or kinds of soil.

## 2. Write an ore

A vein is underground and replaces the rock only. `<Generator>` puts it under every
biome:

```xml
<Feature>
  <Name>Iron</Name>
  <Content>
    <Vein block="block:example.features.iron_ore" size="12"/>
    <Placement place="Underground" count="4" max="60"><Replace block="block:example.worlds.stone"/></Placement>
    <Generator>generator:example.worlds.overworld</Generator>
  </Content>
</Feature>
```

Underground, the count is for each cube of 32 blocks: four veins of 12 blocks take
about 0.15% of the rock.

## 3. Write a shape in code

When no shape suits, a module registers a type of feature. It needs
`[assembly: Nobara.Core.DeterministicGeneration]`, as a [generator
does](write-a-generator.md).

The settings are a resource type of the module, which names the feature:

```proto
message CrystalSettings {
  option (nobara.resource_type) = "crystalsettings";

  string feature = 1 [(nobara.ref) = "feature", (nobara.required) = true];
  string block = 2 [(nobara.ref) = "block", (nobara.required) = true];
  int32 length = 3 [(nobara.required) = true, (nobara.min) = 1, (nobara.max) = 32];
}
```

The class that its decoder makes implements `IFeatureSettings`. The module registers
the decoder, then the type while it initializes:

```csharp
public static void Register(ModuleContext context) =>
    context.Resources.RegisterDecoder("crystalsettings", data => new CrystalSettings(data));

public static void Initialize(ModuleContext context) =>
    context.Resolve<IGeneratorRegistry>().RegisterFeatureType(
        context,
        new FeatureType("example.terrain.crystal", feature => new Crystal(feature)).WithSettings<CrystalSettings>("crystalsettings"));
```

The shape implements `IFeatureShape`:

```csharp
public sealed class Crystal : IFeatureShape
{
    private readonly uint _block;
    private readonly int _length;

    public Crystal(FeatureShapeContext context)
    {
        if (context.Settings is not CrystalSettings settings) throw new ArgumentException("a crystal needs a <CrystalSettings>");
        _block = context.Blocks.Get(settings.Block).DefaultState;
        _length = settings.Length;
        Extent = new FeatureExtent(1, _length - 1, 0);
    }

    public FeatureExtent Extent { get; }

    [HotPath]
    public void Build(ref FeatureCanvas canvas, ref DerivedRandom random)
    {
        for (int y = 0; y < _length; y++) canvas.Place(0, y, 0, _block);

        // One splinter on each side out of two, where there is room.
        if (random.NextBoolean(0.5)) canvas.PlaceIfFree(1, 0, 0, _block);
        if (random.NextBoolean(0.5)) canvas.PlaceIfFree(-1, 0, 0, _block);
        if (random.NextBoolean(0.5)) canvas.PlaceIfFree(0, 0, 1, _block);
        if (random.NextBoolean(0.5)) canvas.PlaceIfFree(0, 0, -1, _block);
    }
}
```

- `Extent` is how far the shape goes from its origin, 32 blocks at most in each
  direction. A block placed farther makes the generation of the chunk fail, with an
  error that names the feature. Keep it tight: up to 16 blocks on the sides, or 8
  with `IsWhole`, a chunk reads only those that touch it.
- `Build` runs several times for one feature, on several threads: at least twice in each
  chunk that it may touch. It depends on `random` and on the constructor only, and
  changes no field.
- `Place` is for the blocks that the shape needs: if one has no room, nothing is placed.
  `PlaceIfFree` is for the others.
- To place a block of several cells, take them from `FeatureShapeContext.GetCells`,
  place them all with `Place`, and return `true` from `IsWhole`.

The feature names the type. It keeps its own placement, like any other:

```xml
<Feature>
  <Name>Crystal</Name>
  <Content>
    <Custom type="example.terrain.crystal"/>
    <Placement count="3"/>
    <Generator>generator:example.worlds.hills</Generator>
  </Content>
</Feature>
<CrystalSettings>
  <Name>Crystal</Name>
  <Content>
    <Feature>feature:example.features.crystal</Feature>
    <Block>block:example.worlds.ore</Block>
    <Length>9</Length>
  </Content>
</CrystalSettings>
```

## 4. Check the result

Start a new world: a saved world keeps the chunks that it has.

## Troubleshooting

| Symptom | Cause |
| --- | --- |
| The feature is nowhere, with a warning. | Its `<Generator>` has no stage for features or does not tell where its ground is, a tag has no member, or the module of the type is off. |
| The feature is nowhere, without a warning. | The generator of its biomes has no stage for features, nothing there has its `<Support>`, its `min` and `max` leave no room, or what it needs is not in its `<Replace>`. |
| It is rarer than its `count`. | The attempts that do not suit it are lost: raise the `count`. |
| A boulder floats on the grass instead of sinking. | Its `<Replace>` has only the air: add the blocks of the ground, and the air. |
| It is cut at a border. | One side was generated before the feature was added or changed. |
| The chunks fail with `GenerationAccessException`. | The shape places a block out of its `Extent`, or a block of several cells without `IsWhole`. |
