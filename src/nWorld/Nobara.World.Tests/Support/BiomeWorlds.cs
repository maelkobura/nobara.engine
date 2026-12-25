// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Game;
using Nobara.ResourceCompiler.Nof;

namespace Nobara.World.Tests.Support;

/// <summary>Worlds whose generator chooses biomes: plains and a desert by heat, and caves under both.</summary>
internal static class BiomeWorlds
{
    public const string Plains = "biome:example.biomes.plains";
    public const string Desert = "biome:example.biomes.desert";
    public const string Caves = "biome:example.biomes.caves";
    public const string Placeholder = "biome:nobara.placeholder";

    /// <summary>The height from which the depth counts.</summary>
    public const int Surface = 40;

    /// <summary>Heat changes within a few chunks; caves start 30 blocks under the surface.</summary>
    public const string Selector = """
        <Selector>
          <Axis name="heat"><Noise><Frequency>0.02</Frequency><Octaves>2</Octaves></Noise></Axis>
          <Axis name="depth"><Depth from="40"/></Axis>
        </Selector>
        """;

    /// <summary>Gets the band of the tests with a selector.</summary>
    public static string Band(string selector = Selector) => "<Band min=\"-64\" max=\"95\"/><Fill>block:example.worlds.bedrock</Fill>" + selector;

    /// <summary>Compiles biomes with their parameters, for a generator that has <see cref="Selector"/>.</summary>
    public static CompiledModule Module(string id, params (string Name, string Target)[] biomes) => ModuleFor(Selector, id, biomes);

    /// <summary>Compiles biomes with their parameters, for a generator that has a selector.</summary>
    public static CompiledModule ModuleFor(string selector, string id, params (string Name, string Target)[] biomes) => WorldHarness.Module(
        id,
        $"<Nobara version=\"1.0.0\" namespace=\"{string.Join('/', id.Split('.').Select(p => char.ToUpperInvariant(p[0]) + p[1..]))}\">"
        + string.Concat(biomes.Select(b => $"""
            <Biome><Name>{b.Name}</Name><Content/></Biome>
            <HillsBiome><Name>{b.Name}</Name><Content>
              <Biome>biome:{id}.{b.Name.ToLowerInvariant()}</Biome><Generator>{GeneratedWorld.GeneratorId}</Generator>
              {(b.Target.Length > 0 ? $"<Target>{b.Target}</Target>" : string.Empty)}
            </Content></HillsBiome>
            """))
        + "</Nobara>",
        GeneratedWorld.Worlds(Band(selector)));

    /// <summary>Gets the biomes of <see cref="Selector"/>.</summary>
    public static CompiledModule Default { get; } = Module(
        "example.biomes",
        ("Plains", "<Axis name=\"heat\" max=\"0\"/><Axis name=\"depth\" max=\"30\"/>"),
        ("Desert", "<Axis name=\"heat\" min=\"0\"/><Axis name=\"depth\" max=\"30\"/>"),
        ("Caves", "<Axis name=\"depth\" min=\"30\"/>"));

    /// <summary>Starts a server whose generator chooses the biomes of <see cref="Default"/>.</summary>
    public static GeneratedWorld Start(Action<GeneratedWorld>? configure = null) => new(world =>
    {
        world.Band = Band();
        world.Mods.Add(Default);
        configure?.Invoke(world);
    });

    /// <summary>Starts a server with a selector and biomes of its own.</summary>
    public static GeneratedWorld Start(string selector, params (string Name, string Target)[] biomes) => new(world =>
    {
        world.Band = Band(selector);
        world.Mods.Add(ModuleFor(selector, "example.biomes", biomes));
    });

    /// <summary>Gets the choices of the generator of the default dimension.</summary>
    public static BiomeSampler Sampler(this GeneratedWorld world)
    {
        Assert.True(world.Generation.TryGet(DimensionId.Default, out DimensionGeneration? generation));
        return generation.Biomes!;
    }
}
