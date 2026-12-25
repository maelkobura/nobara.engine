// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Voxel;
using Nobara.World.Tests.Support;
using F = Nobara.Formats;

namespace Nobara.World.Tests;

/// <summary>How a generator chooses the biome of a position.</summary>
public sealed class BiomeSelectorTests
{
    private const int Far = 1_000_000_000;

    [Fact]
    public void TheNearestTargetWinsAndTheFirstOneAtTheSameDistance()
    {
        // The depth of the middle of a cell whose lowest block is at Y is 12 - (Y + 2).
        using GeneratedWorld world = BiomeWorlds.Start(
            "<Selector><Axis name=\"depth\"><Depth from=\"12\"/></Axis></Selector>",
            ("Deep", "<Axis name=\"depth\" value=\"20\"/>"),
            ("Abyss", "<Axis name=\"depth\" min=\"50\"/>"),
            ("Top", "<Axis name=\"depth\" value=\"0\"/>"));
        BiomeSampler sampler = world.Sampler();

        Assert.Equal("top", At(8));
        Assert.Equal("top", At(4));

        // At the depth 10, as far from 0 as from 20: "deep" comes before "top".
        Assert.Equal("deep", At(0));
        Assert.Equal("deep", At(-12));
        Assert.Equal("deep", At(-20));
        Assert.Equal("abyss", At(-28));
        Assert.Equal("abyss", At(-500_000));

        // A block has the biome of its cell.
        Assert.Equal("top", At(7));
        Assert.Equal("deep", At(3));

        string At(int y) => world.Sampler().Generator.Biomes[sampler.Select(new BlockCoordinate(5, y, -9))].Biome.ObjectId["biome:example.biomes.".Length..];
    }

    [Fact]
    public void EveryChoiceIsTheOneOfTheDefinition()
    {
        (string Name, double? HeatMin, double? HeatMax, double? WetMin, double? WetMax)[] biomes =
        [
            ("A", 0.4, 0.4, 0.1, 0.1), ("B", -0.5, -0.2, null, null), ("C", null, null, 0.3, null), ("D", 0.1, 0.2, -0.4, -0.1), ("E", -0.1, -0.1, null, -0.3), ("F", 0.4, 0.4, -0.1, 0.1),
        ];
        using GeneratedWorld world = BiomeWorlds.Start(
            "<Selector><Axis name=\"wet\" weight=\"3\"><Noise><Frequency>0.03</Frequency></Noise></Axis><Axis name=\"heat\"><Noise type=\"Simplex\"><Frequency>0.01</Frequency><Amplitude>0.5</Amplitude></Noise></Axis></Selector>",
            [.. biomes.Select(b => (b.Name, Target("heat", b.HeatMin, b.HeatMax) + Target("wet", b.WetMin, b.WetMax)))]);
        BiomeSampler sampler = world.Sampler();
        Assert.Equal(["heat", "wet"], sampler.Axes.Select(a => a.Name));
        Assert.Equal((2.0, 3.0), (sampler.Axes[0].Weight, sampler.Axes[1].Weight));
        Assert.Equal((1, -1), (sampler.FindAxis("wet"), sampler.FindAxis("depth")));

        var seen = new HashSet<int>();
        foreach (int origin in new[] { 0, Far, -Far })
        {
            for (int i = 0; i < 2000; i++)
            {
                var block = new BlockCoordinate(origin + (i * 37), i, origin - (i * 91));
                var middle = new BlockCoordinate((block.X & ~3) + 2, block.Y, (block.Z & ~3) + 2);
                double heat = sampler.GetValue(0, middle);
                double wet = sampler.GetValue(1, middle);
                int expected = 0;
                double shortest = double.PositiveInfinity;
                for (int b = 0; b < biomes.Length; b++)
                {
                    double x = Outside(heat, biomes[b].HeatMin, biomes[b].HeatMax) * 2;
                    double z = Outside(wet, biomes[b].WetMin, biomes[b].WetMax) * 3;
                    if ((x * x) + (z * z) >= shortest) continue;
                    shortest = (x * x) + (z * z);
                    expected = b;
                }

                Assert.Equal(expected, sampler.Select(block));
                seen.Add(expected);
            }
        }

        Assert.True(seen.Count >= 5);

        static double Outside(double value, double? min, double? max) => value < min ? min.Value - value : value > max ? value - max.Value : 0;
        static string Target(string axis, double? min, double? max) => FormattableString.Invariant(
            $"{(min is null && max is null ? "" : $"<Axis name=\"{axis}\"{(min is { } low ? FormattableString.Invariant($" min=\"{low}\"") : "")}{(max is { } high ? FormattableString.Invariant($" max=\"{high}\"") : "")}/>")}");
    }

    [Fact]
    public void ARectangleGivesTheSameBiomesAsEachBlock()
    {
        using GeneratedWorld world = BiomeWorlds.Start();
        BiomeSampler sampler = world.Sampler();
        foreach (var corner in new[] { new BlockCoordinate(-13, 38, 7), new BlockCoordinate(Far, -20, -Far) })
        {
            // Wider than what it calculates at once.
            ushort[] biomes = new ushort[70 * 9];
            sampler.Fill(biomes, corner, 70, 9);
            for (int i = 0; i < biomes.Length; i++)
            {
                Assert.Equal(sampler.Select(new BlockCoordinate(corner.X + (4 * (i % 70)), corner.Y, corner.Z + (4 * (i / 70)))), biomes[i]);
            }
        }

        Assert.Throws<ArgumentException>(() => sampler.Fill(new ushort[3], default, 2, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => sampler.Fill(new ushort[4097], default, 4097, 1));
    }

    [Fact]
    public void ThresholdsCutASingleAxis()
    {
        using GeneratedWorld world = BiomeWorlds.Start(
            "<Selector type=\"nobara.world.thresholds\"><Axis name=\"depth\"><Depth/></Axis></Selector>",
            ("Low", "<Axis name=\"depth\" min=\"10\"/>"),
            ("Middle", "<Axis name=\"depth\" min=\"-10\"/>"),
            ("High", "<Axis name=\"depth\" min=\"-30\"/>"),
            ("Nowhere", string.Empty));
        BiomeSampler sampler = world.Sampler();

        // The depth of the middle of a cell is -(Y + 2): the slice starts at its threshold, included.
        Assert.Equal(["high", "high", "high", "middle", "middle", "low", "low"], new[] { 400, 28, 12, 8, -8, -12, -4000 }.Select(At));

        string At(int y) => sampler.Generator.Biomes[sampler.Select(new BlockCoordinate(0, y, 0))].Biome.ObjectId["biome:example.biomes.".Length..];
    }

    [Theory]
    [InlineData("<Selector type=\"nobara.world.thresholds\"><Axis name=\"a\"><Depth/></Axis><Axis name=\"b\"><Depth/></Axis></Selector>", "<Axis name=\"a\" min=\"1\"/>", "takes a single axis")]
    [InlineData("<Selector type=\"nobara.world.thresholds\"><Axis name=\"a\"><Depth/></Axis></Selector>", "<Axis name=\"a\" value=\"1\"/>", "must give only 'min'")]
    [InlineData("<Selector type=\"nobara.world.thresholds\"><Axis name=\"a\"><Depth/></Axis></Selector>", "<Axis name=\"a\" max=\"1\"/>", "must give only 'min'")]
    [InlineData("<Selector type=\"nobara.world.unknown\"><Axis name=\"a\"><Depth/></Axis></Selector>", "<Axis name=\"a\" min=\"1\"/>", "no active module registers the biome selector 'nobara.world.unknown'")]
    [InlineData("<Selector type=\"example.terrain.picky\"><Axis name=\"a\"><Depth/></Axis></Selector>", "<Axis name=\"a\" min=\"1\"/>", "not in the mood")]
    [InlineData("<Selector type=\"example.terrain.broken\"><Axis name=\"a\"><Depth/></Axis></Selector>", "<Axis name=\"a\" min=\"1\"/>", "its biome selector could not be created: out of order")]
    public void ASelectorThatCannotChooseStopsTheLoad(string selector, string target, string message)
    {
        using var harness = new WorldHarness();
        harness.OnInitialize = context =>
        {
            IGeneratorRegistry generators = context.Resolve<IGeneratorRegistry>();
            generators.RegisterType(context, WorldHarness.Hills);
            generators.RegisterSelector(context, "example.terrain.picky", _ => throw new ArgumentException("not in the mood"));
            generators.RegisterSelector(context, "example.terrain.broken", _ => throw new InvalidOperationException("out of order"));
        };
        harness.With(GeneratedWorld.Worlds(BiomeWorlds.Band(selector)), BiomeWorlds.ModuleFor(selector, "example.biomes", ("Any", target)));

        Exception exception = Assert.ThrowsAny<Exception>(() => harness.Start());
        Assert.Contains(message, exception.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void AModuleRegistersASelector()
    {
        using var world = new GeneratedWorld(w =>
        {
            w.Band = BiomeWorlds.Band("<Selector type=\"example.terrain.floors\"><Axis name=\"depth\"><Depth/></Axis></Selector>");
            w.Mods.Add(BiomeWorlds.Module("example.biomes", ("A", string.Empty), ("B", string.Empty)));
            w.Harness.OnInitialize = context =>
            {
                IGeneratorRegistry generators = context.Resolve<IGeneratorRegistry>();
                generators.RegisterType(context, w.Harness.Type);
                BiomeSelectorRegistration old = generators.RegisterSelector(context, "example.terrain.floors", _ => throw new InvalidOperationException());
                Assert.Throws<ArgumentException>(() => generators.RegisterSelector(context, "example.terrain.floors", _ => null));
                Assert.Throws<ArgumentException>(() => generators.RegisterSelector(context, "another.floors", _ => null));
                old.Dispose();
                generators.RegisterSelector(context, "example.terrain.floors", _ => new Floors());
            };
        });

        var chunk = new ChunkCoordinate(0, 0, 0);
        world.Load(chunk);
        Assert.Equal(["biome:example.biomes.a", "biome:example.biomes.b"], world.BiomeIds(chunk).Distinct().Order());
        Assert.True(world.Maps.TryGetBiome(default, new BlockCoordinate(3, 3, 3), out Biome? biome));
        Assert.Equal("biome:example.biomes.b", biome.ObjectId);
        Assert.True(world.Maps.TryGetBiome(default, new BlockCoordinate(3, 4, 3), out biome));
        Assert.Equal("biome:example.biomes.a", biome.ObjectId);
    }

    [Fact]
    public void AGeneratorWithoutABiomeToChooseGoesOn()
    {
        using GeneratedWorld world = BiomeWorlds.Start(BiomeWorlds.Selector, ("Nowhere", string.Empty));

        Assert.Null(world.Sampler());
        var chunk = new ChunkCoordinate(0, 0, 0);
        world.Load(chunk);
        Assert.False(world.Map(chunk).IsKnown);
        Assert.Contains(world.Harness.Log.Entries, e => e.Message.Contains("the generator chooses none", StringComparison.Ordinal));
    }

    [Fact]
    public void ASelectorThatFailsFailsItsChunksAndItsModule()
    {
        using var world = new GeneratedWorld(w =>
        {
            const string Selector = "<Selector type=\"example.play.lost\"><Axis name=\"depth\"><Depth/></Axis></Selector>";
            w.Band = BiomeWorlds.Band(Selector);
            w.Mods.Add(BiomeWorlds.ModuleFor(Selector, "example.biomes", ("A", string.Empty)));
            w.Harness.PlayPolicy = F.Policy.Disable;
            w.Harness.OnPlayInitialize = context => context.Resolve<IGeneratorRegistry>().RegisterSelector(context, "example.play.lost", _ => new Lost());
        });
        Generator generator = world.Sampler().Generator;
        Assert.True(generator.IsAvailable);

        world.Hold(default);
        world.RunUntil(() => world.Loading.GetStatus(world.Terrain, default).State == ChunkLoadState.Failed);
        Assert.False(generator.IsAvailable);
        Assert.False(world.Harness.Context.IsModuleActive(WorldHarness.PlayId));
        Assert.Contains(world.Harness.Log.Entries, e => (e.Message + e.Exception).Contains("chose the biome 7", StringComparison.Ordinal));
    }

    [Fact]
    public void ASelectorThatFailsUnderTheBandIsAFaultOfItsModule()
    {
        using GeneratedWorld world = WithPlaySelector(new LostUnderTheBand());
        var under = new ChunkCoordinate(0, -4, 0);
        world.Load(under);
        Assert.False(world.Map(under).IsKnown);
        Assert.False(world.Harness.Context.IsModuleActive(WorldHarness.PlayId));
    }

    [Fact]
    public void AStageKeepsTheBiomesOfItsDimensionWhileTheModuleOfTheSelectorGoesOff()
    {
        using var started = new ManualResetEventSlim();
        bool? lost = null;
        using GeneratedWorld world = WithPlaySelector(new Floors(), w => w.Declare = stages =>
            stages.Add("example.terrain.slow", new StageOptions { Writes = [GenerationData.Blocks] }, context => new Watcher(context, started, l => lost = l)));
        DimensionGeneration generation = Assert.IsType<DimensionGeneration>(world.Generation.TryGet(DimensionId.Default, out DimensionGeneration? found) ? found : null);
        world.Hold(default);
        world.RunUntil(() => started.IsSet);

        world.Context.ReportFault(new InvalidOperationException("The selector is out of order."));
        world.RunUntil(() => lost is not null && generation.Biomes is null);
        Assert.False(lost);
    }

    private static GeneratedWorld WithPlaySelector(IBiomeSelector selector, Action<GeneratedWorld>? configure = null) => new(w =>
    {
        const string Selector = "<Selector type=\"example.play.lost\"><Axis name=\"depth\"><Depth/></Axis></Selector>";
        w.Band = BiomeWorlds.Band(Selector);
        w.Mods.Add(BiomeWorlds.ModuleFor(Selector, "example.biomes", ("A", string.Empty), ("B", string.Empty)));
        w.Harness.PlayPolicy = F.Policy.Disable;
        w.Harness.OnPlayInitialize = context => context.Resolve<IGeneratorRegistry>().RegisterSelector(context, "example.play.lost", _ => selector);
        configure?.Invoke(w);
    });

    // Reads the biomes of the dimension for a while, as a long stage does.
    private sealed class Watcher(StageContext context, ManualResetEventSlim started, Action<bool> end) : IGenerationStage
    {
        public void Run(in StageChunk chunk)
        {
            if (started.IsSet) return;
            started.Set();
            end(SpinWait.SpinUntil(() => context.Dimension.Biomes is null, 500));
        }
    }

    private sealed class Lost : IBiomeSelector
    {
        [Core.HotPath]
        public int Select(ReadOnlySpan<double> axes) => 7;
    }

    private sealed class LostUnderTheBand : IBiomeSelector
    {
        [Core.HotPath]
        public int Select(ReadOnlySpan<double> axes) => axes[0] > 64 ? 7 : 0;
    }

    // One biome on every other layer of cells.
    private sealed class Floors : IBiomeSelector
    {
        [Core.HotPath]
        public int Select(ReadOnlySpan<double> axes) => (int)Math.Floor(axes[0] / 4) & 1;
    }
}
