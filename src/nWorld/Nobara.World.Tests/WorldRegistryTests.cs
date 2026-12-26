// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.ResourceCompiler.Nof;
using Nobara.World.Tests.Support;
using static Nobara.World.Tests.Support.WorldHarness;
using F = Nobara.Formats;

namespace Nobara.World.Tests;

/// <summary>What nWorld gives a generator from the resources of every module.</summary>
public sealed class WorldRegistryTests : IDisposable
{
    private const string Overworld = "generator:example.worlds.overworld";

    // A mod that adds a biome to a generator that it does not define, with two resources.
    private static readonly string Desert = Nof("Another/Desert", $"""
        <Biome><Name>Dunes</Name><Content><Tints grass="#BFB755"/></Content><Tags><Tag>#example.hot</Tag></Tags></Biome>
        {Hills("Dunes", "biome:another.desert.dunes", Overworld, "<Target><Axis name=\"heat\" min=\"0.5\"/></Target>")}
        """);

    private static readonly CompiledModule Worlds = Module("example.worlds", Nof("Example/Worlds", $"""
        <Block><Name>Bedrock</Name><Content/></Block>
        <Block><Name>Fern</Name><Content/></Block>
        <Biome>
          <Name>Plains</Name>
          <Content>
            <Tints grass="#79C05A" foliage="#59ae30">
              <Block block="block:example.worlds.fern" color="#4A8F2E"/>
              <Block block="block:example.worlds.bedrock" color="#000102"/>
            </Tints>
            <Climate temperature="0.75" humidity="0.25"/>
          </Content>
          <Tags><Tag>#example.green</Tag></Tags>
        </Biome>
        <Biome><Name>Caves</Name><Content/></Biome>
        <Generator>
          <Name>Overworld</Name>
          <Content>
            <Type>example.terrain.hills</Type>
            <Band min="-64" max="255"/>
            <Fill>block:example.worlds.bedrock</Fill>
            <Selector>
              <Axis name="heat"><Noise type="Simplex"><Frequency>0.002</Frequency><Octaves>4</Octaves></Noise></Axis>
              <Axis name="depth"><Depth/></Axis>
            </Selector>
            <Stage name="example.terrain.caves" enabled="false"/>
            <Stage name="example.terrain.trees" enabled="true"/>
          </Content>
        </Generator>
        <HillsSettings><Name>Overworld</Name><Content><Generator>{Overworld}</Generator><Steepness>1.5</Steepness></Content></HillsSettings>
        {Hills("Plains", "biome:example.worlds.plains", Overworld, "<Height>32</Height><Target><Axis name=\"heat\" value=\"0.25\"/><Axis name=\"depth\" max=\"10\"/></Target><Relief><Noise type=\"Value\"><Amplitude>24</Amplitude></Noise></Relief>")}
        {Hills("Caves", "biome:example.worlds.caves", Overworld, "<Target><Axis name=\"depth\" min=\"10\"/></Target>")}
        """));

    private readonly WorldHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    private static string Nof(string ns, string body) => $"<Nobara version=\"1.0.0\" namespace=\"{ns}\">\n{body}\n</Nobara>";

    private static string Hills(string name, string biome, string generator, string content) =>
        $"<HillsBiome><Name>{name}</Name><Content><Biome>{biome}</Biome><Generator>{generator}</Generator>{content}</Content></HillsBiome>";

    private static CompiledModule Mod(string id, string nof) => Module(id, nof, Worlds);

    private IBiomeRegistry Biomes => _harness.Context.Resolve<IBiomeRegistry>();

    private IGeneratorRegistry Generators => _harness.Context.Resolve<IGeneratorRegistry>();

    private bool Warned(params string[] texts) =>
        _harness.Log.Entries.Any(e => e.Level == LogLevel.Warning && texts.All(t => e.Message.Contains(t, StringComparison.Ordinal)));

    private WorldLoadException LoadFailure(params CompiledModule[] modules)
    {
        using Engine engine = _harness.With(modules).Load();
        Exception? exception = Record.Exception(engine.MainContext.Start);
        while (exception is not null and not WorldLoadException)
        {
            exception = exception.InnerException;
        }

        return Assert.IsType<WorldLoadException>(exception);
    }

    [Fact]
    public void ABiomeHasTheValuesOfItsResource()
    {
        using Engine engine = _harness.With(Worlds).Start();

        Biome plains = Biomes.Get("biome:example.worlds.plains");

        Assert.Equal(new BiomeColor(0x79, 0xC0, 0x5A), plains.GrassColor);
        Assert.Equal("#59AE30", plains.FoliageColor.ToString());
        Assert.Equal(BiomeColor.White, plains.WaterColor);
        Assert.Equal((0.75f, 0.25f), (plains.Temperature, plains.Humidity));
        IBlockRegistry blocks = _harness.Context.Resolve<IBlockRegistry>();
        Assert.Equal(
            [new BlockTint(blocks.Get("block:example.worlds.bedrock"), new BiomeColor(0, 1, 2)), new BlockTint(blocks.Get("block:example.worlds.fern"), new BiomeColor(0x4A, 0x8F, 0x2E))],
            plains.BlockTints.AsEnumerable());
        Biome caves = Biomes.Get("biome:example.worlds.caves");
        Assert.Equal((0.5f, 0.5f, BiomeColor.White), (caves.Temperature, caves.Humidity, caves.GrassColor));
        Assert.True(Biomes.TryGetTag("#example.green", out BiomeTag? green));
        Assert.True(green.Contains(plains));
        Assert.False(green.Contains(caves));
        Assert.False(Biomes.TryGet("biome:example.worlds.unknown", out _));
    }

    [Fact]
    public void AGeneratorHasTheValuesOfItsResources()
    {
        using Engine engine = _harness.With(Worlds).Start();

        Generator overworld = Generators.Get(Overworld);

        Assert.True(overworld.IsAvailable);
        Assert.Equal((-64, 255), (overworld.MinY, overworld.MaxY));
        Assert.Equal("block:example.worlds.bedrock", overworld.Fill!.ObjectId);
        Assert.Equal(1.5, Assert.IsType<HillsSettings>(overworld.Settings).Steepness);
        Assert.False(overworld.IsStageEnabled("example.terrain.caves"));
        Assert.True(overworld.IsStageEnabled("example.terrain.trees"));
        Assert.True(overworld.IsStageEnabled("example.terrain.surface"));
        Assert.Equal(BiomeSelectorSettings.DefaultType, overworld.Selector!.Type);
        Assert.Equal(["depth", "heat"], overworld.Selector.Axes.Select(a => a.Name));
        Assert.True(overworld.Selector.Axes[0].IsDepth);
        Assert.Equal(new NoiseSettings { Algorithm = NoiseAlgorithm.Simplex, Frequency = 0.002, Octaves = 4 }, overworld.Selector.Axes[1].Noise);

        Assert.Equal(["biome:example.worlds.caves", "biome:example.worlds.plains"], overworld.Biomes.Select(b => b.Biome.ObjectId));
        HillsBiome plains = Assert.IsType<HillsBiome>(overworld.Biomes[1].Parameters);
        Assert.Equal(32, plains.Height);
        Assert.Equal([new NoiseSettings { Algorithm = NoiseAlgorithm.Value, Amplitude = 24 }], plains.Relief);
        Assert.Equal([new AxisRange("depth", double.NegativeInfinity, 10), new AxisRange("heat", 0.25, 0.25)], plains.Target.Axes.AsEnumerable());
    }

    [Fact]
    public void AModuleAddsABiomeToTheGeneratorOfAnotherWithTwoResources()
    {
        using Engine engine = _harness.With(Worlds, Mod("another.desert", Desert)).Start();

        Generator overworld = Generators.Get(Overworld);

        Assert.Equal(["biome:another.desert.dunes", "biome:example.worlds.caves", "biome:example.worlds.plains"], overworld.Biomes.Select(b => b.Biome.ObjectId));
        Assert.Empty(overworld.Resource.OverriddenBy);
    }

    [Fact]
    public void TheOrderOfTheModulesDoesNotChangeWhatAGeneratorReads()
    {
        CompiledModule desert = Mod("another.desert", Desert);
        CompiledModule tundra = Mod("third.tundra", Nof("Third/Tundra", $"""
            <Biome><Name>Ice</Name><Content/><Tags><Tag>#example.hot</Tag></Tags></Biome>
            <Generator><Name>Flat</Name><Content><Type>example.terrain.hills</Type><Band min="0" max="0"/></Content></Generator>
            {Hills("Ice", "biome:third.tundra.ice", Overworld, "<Target><Axis name=\"heat\" max=\"0\"/></Target>")}
            """));

        (string[] Modules, string Registries) forward = Describe(Worlds, desert, tundra);
        (string[] Modules, string Registries) backward = Describe(tundra, desert, Worlds);

        Assert.NotEqual(forward.Modules, backward.Modules);
        Assert.Equal(forward.Registries, backward.Registries);

        static (string[] Modules, string Registries) Describe(params CompiledModule[] modules)
        {
            using WorldHarness harness = new WorldHarness().With(modules);
            using Engine engine = harness.Start();
            IBiomeRegistry biomes = harness.Context.Resolve<IBiomeRegistry>();
            IEnumerable<string> lines =
            [
                .. biomes.Biomes.Select(b => $"{b.Index} {b}"),
                .. biomes.Tags.Select(t => $"{t}: {string.Join(' ', t.Members)}"),
                .. harness.Context.Resolve<IGeneratorRegistry>().Generators.Select(g => $"{g.Index} {g}: {string.Join(' ', g.Biomes.Select(b => $"{b.Biome.Index}={b.Parameters.ObjectId}"))}"),
            ];
            return ([.. harness.Context.ContextModules.Select(m => m.Id)], string.Join('\n', lines));
        }
    }

    [Fact]
    public void AnOverrideChangesOneBiomeOnly()
    {
        CompiledModule mod = Mod("another.mod", Nof("Example/Worlds", """
            <Biome override="true"><Name>Plains</Name><Content><Query field="grass" value="#79C05A"><Set field="grass" value="#112233"/></Query></Content></Biome>
            <HillsBiome override="true"><Name>Plains</Name><Content><Height>99</Height></Content></HillsBiome>
            """));

        using Engine engine = _harness.With(Worlds, mod).Start();

        Assert.Equal("#112233", Biomes.Get("biome:example.worlds.plains").GrassColor.ToString());
        Assert.Equal("#59AE30", Biomes.Get("biome:example.worlds.plains").FoliageColor.ToString());
        Assert.Equal(99, Assert.IsType<HillsBiome>(Generators.Get(Overworld).Biomes[1].Parameters).Height);
    }

    [Fact]
    public void AnOverrideThatBreaksARuleIsReportedWhenTheGameLoads()
    {
        CompiledModule mod = Mod("another.mod", Nof("Example/Worlds", """
            <Generator override="true"><Name>Overworld</Name><Content><Query field="min" value="-64"><Set field="min" value="300"/></Query></Content></Generator>
            """));

        WorldLoadException exception = LoadFailure(Worlds, mod);

        WorldProblem problem = Assert.Single(exception.Problems);
        Assert.Equal(Overworld, problem.ObjectId);
        Assert.Contains("from 300 to 255", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheMistakesThatOnlyTheGameSeesAreReportedTogether()
    {
        CompiledModule mod = Mod("another.mod", Nof("Another", $"""
            <Generator><Name>Unknown</Name><Content><Type>example.terrain.unknown</Type><Band min="0" max="1"/></Content></Generator>
            <HillsSettings><Name>Second</Name><Content><Generator>{Overworld}</Generator></Content></HillsSettings>
            """));

        WorldLoadException exception = LoadFailure(Worlds, mod);

        Assert.Equal(["generator:another.unknown", "hillssettings:example.worlds.overworld"], exception.Problems.Select(p => p.ObjectId).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void TwoModulesThatChooseTheSamePlaceAreReportedWithoutStoppingTheGame()
    {
        string other = Desert.Replace("Another/Desert", "Third/Desert", StringComparison.Ordinal).Replace("another.desert", "third.desert", StringComparison.Ordinal);

        using Engine engine = _harness.With(Worlds, Mod("another.desert", Desert), Mod("third.desert", other)).Start();

        Assert.Equal(4, Generators.Get(Overworld).Biomes.Length);
        Assert.True(Warned("hillsbiome:another.desert.dunes", "hillsbiome:third.desert.dunes", "heat 0.5..∞"));
    }

    [Fact]
    public void ATypeWithdrawnIsNoLongerAvailable()
    {
        using Engine engine = _harness.With(Worlds).Start();
        Generator overworld = Generators.Get(Overworld);

        _harness.Registration.Dispose();
        _harness.Registration.Dispose();

        Assert.False(_harness.Registration.IsActive);
        Assert.False(overworld.IsAvailable);
        Assert.Same(overworld, Generators.Get(Overworld));
    }

    [Fact]
    public void ATypeIsRegisteredUnderTheNameOfItsModuleAndBeforeTheStart()
    {
        _harness.OnInitialize = context =>
        {
            IGeneratorRegistry generators = context.Resolve<IGeneratorRegistry>();
            Assert.Throws<ArgumentException>(() => generators.RegisterType(context, new GeneratorType("another.terrain.hills")));
            Assert.Throws<ArgumentException>(() => generators.RegisterType(context, new GeneratorType("example.terrain.Hills")));
            Assert.Throws<InvalidOperationException>(() => generators.Generators);
            GeneratorTypeRegistration first = generators.RegisterType(context, WorldHarness.Hills);
            Assert.Throws<ArgumentException>(() => generators.RegisterType(context, WorldHarness.Hills));
            first.Dispose();
            generators.RegisterType(context, WorldHarness.Hills);
        };

        using Engine engine = _harness.With(Worlds).Start();

        Assert.True(Generators.Get(Overworld).IsAvailable);
        Assert.Throws<InvalidOperationException>(() => Generators.RegisterType(_harness.Context, new GeneratorType("example.terrain.late")));
    }

    [Fact]
    public void AGeneratorWhoseModuleIsOffIsNotAvailable()
    {
        _harness.TerrainPolicy = F.Policy.Disable;
        _harness.OnInitialize = _ => throw new InvalidOperationException("The generator module fails.");

        using Engine engine = _harness.With(Worlds).Start();

        IGeneratorRegistry generators = _harness.PlayContext.Resolve<IGeneratorRegistry>();
        Assert.False(generators.Get(Overworld).IsAvailable);
        Assert.Empty(generators.Get(Overworld).Biomes);
        Assert.True(Warned(Overworld, "'example.terrain'", "is off"));
    }

    [Fact]
    public void AClientHasTheBiomesButNoGenerator()
    {
        using Engine engine = _harness.With(Worlds).Start(Side.Client);

        Assert.Equal(["biome:example.worlds.caves", "biome:example.worlds.plains", "biome:nobara.placeholder"], Biomes.Biomes.Select(b => b.ObjectId));
        Assert.Same(Biomes.Biomes[2], Biomes.Placeholder);
        Assert.False(_harness.Context.TryResolve<IGeneratorRegistry>(out _));
    }

    [Fact]
    public void AReloadKeepsTheSettingsOfTheOpenWorldAndSaysSoButChangesTheColors()
    {
        using Engine engine = _harness.With(Worlds, Mod("another.desert", Desert)).Start();
        Generator overworld = Generators.Get(Overworld);
        Biome dunes = Biomes.Get("biome:another.desert.dunes");

        engine.ReloadResources("another.desert", Mod("another.desert", Desert.Replace("#BFB755", "#000000", StringComparison.Ordinal).Replace("min=\"0.5\"", "min=\"0.75\"", StringComparison.Ordinal)).Resources.ToByteArray());
        _harness.Clock.Advance(TimeSpan.FromSeconds(1.0 / 30));
        engine.MainContext.RunFrame();

        Assert.Same(dunes, Biomes.Get("biome:another.desert.dunes"));
        Assert.Equal("#000000", dunes.GrassColor.ToString());
        Assert.Same(overworld, Generators.Get(Overworld));
        Assert.Equal(0.5, overworld.Biomes[0].Parameters.Target.Axes[0].Min);
        Assert.False(Warned("biome:another.desert.dunes", "an open world keeps its generation settings"));
        Assert.True(Warned("hillsbiome"));
    }

    [Theory]
    [InlineData("<Climate temperature=\"0.9\"/>", "")]
    [InlineData("", "<Fog>thick</Fog>")]
    public void AReloadOfABiomeAppliesItsColorsAndRefusesTheRest(string climate, string properties)
    {
        const string Before = "<Biome><Name>Dunes</Name><Content><Tints grass=\"#BFB755\"/></Content></Biome>";
        using Engine engine = _harness.With(Worlds, Mod("another.desert", Nof("Another/Desert", Before))).Start();
        Biome dunes = Biomes.Get("biome:another.desert.dunes");
        string after = $"<Biome><Name>Dunes</Name><Content><Tints grass=\"#110000\"/>{climate}</Content><Properties>{properties}</Properties></Biome>";

        engine.ReloadResources("another.desert", Mod("another.desert", Nof("Another/Desert", after)).Resources.ToByteArray());
        _harness.Clock.Advance(TimeSpan.FromSeconds(1.0 / 30));
        engine.MainContext.RunFrame();

        Assert.Equal(("#110000", 0.5f), (dunes.GrassColor.ToString(), dunes.Temperature));
        Assert.Empty(dunes.Resource.Properties);
        Assert.True(Warned("biome:another.desert.dunes", "only the colors of a biome change"));
    }

    [Fact]
    public void AReloadedColorThatBreaksARuleIsRefused()
    {
        using Engine engine = _harness.With(Worlds, Override("#112233")).Start();

        engine.ReloadResources("another.mod", Override("#1").Resources.ToByteArray());
        _harness.Clock.Advance(TimeSpan.FromSeconds(1.0 / 30));
        engine.MainContext.RunFrame();

        Assert.Equal("#112233", Biomes.Get("biome:example.worlds.plains").GrassColor.ToString());
        Assert.True(Warned("biome:example.worlds.plains", "'#1' is not a color"));

        static CompiledModule Override(string color) => Mod("another.mod", Nof("Example/Worlds", $"""
            <Biome override="true"><Name>Plains</Name><Content><Query field="grass" value="#79C05A"><Set field="grass" value="{color}"/></Query></Content></Biome>
            """));
    }

    [Theory]
    [InlineData("""<HillsBiome override="true"><Name>Caves</Name><Content><Query field="name" value="depth"><Set field="name" value="wind"/></Query></Content></HillsBiome>""", "hillsbiome:example.worlds.caves", "'wind'")]
    [InlineData("""<HillsBiome override="true"><Name>Caves</Name><Content><Query field="name" value="depth"><Set field="max" value="1"/></Query></Content></HillsBiome>""", "hillsbiome:example.worlds.caves", "holds no value")]
    [InlineData("""<HillsBiome override="true"><Name>Plains</Name><Content><Query field="Amplitude" value="24"><Set field="Lacunarity" value="0"/></Query></Content></HillsBiome>""", "hillsbiome:example.worlds.plains", "lacunarity")]
    [InlineData("""<Biome override="true"><Name>Plains</Name><Content><Query field="temperature" value="0.75"><Set field="temperature" value="2"/></Query></Content></Biome>""", "biome:example.worlds.plains", "temperature")]
    public void AnOverrideThatBreaksABiomeIsReportedWithItsResource(string resource, string id, string message)
    {
        WorldLoadException exception = LoadFailure(Worlds, Mod("another.mod", Nof("Example/Worlds", resource)));

        WorldProblem problem = Assert.Single(exception.Problems);
        Assert.Equal(id, problem.ObjectId);
        Assert.Contains(message, problem.Message, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(problem.Source.File));
    }

    [Fact]
    public void ParametersOfAGeneratorOfAnotherTypeAreReported()
    {
        _harness.OnInitialize = context =>
        {
            IGeneratorRegistry generators = context.Resolve<IGeneratorRegistry>();
            generators.RegisterType(context, WorldHarness.Hills);
            generators.RegisterType(context, new GeneratorType("example.terrain.flat"));
        };
        CompiledModule mod = Mod("another.mod", Nof("Another", $"""
            <Generator><Name>Flat</Name><Content><Type>example.terrain.flat</Type><Band min="0" max="1"/></Content></Generator>
            {Hills("Lost", "biome:example.worlds.plains", "generator:another.flat", string.Empty)}
            """));

        WorldProblem problem = Assert.Single(LoadFailure(Worlds, mod).Problems);

        Assert.Equal("hillsbiome:another.lost", problem.ObjectId);
        Assert.Contains("does not read resources of type 'hillsbiome'", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ATypeWithdrawnBeforeTheStartIsReported()
    {
        _harness.OnInitialize = context => context.Resolve<IGeneratorRegistry>().RegisterType(context, WorldHarness.Hills).Dispose();

        Assert.Equal(Overworld, Assert.Single(LoadFailure(Worlds).Problems).ObjectId);
    }
}
