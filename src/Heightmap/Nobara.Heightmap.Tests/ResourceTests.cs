// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Heightmap.Tests.Support;
using Nobara.ResourceCompiler;
using Nobara.ResourceCompiler.Nof;
using Nobara.World;

namespace Nobara.Heightmap.Tests;

/// <summary>What the build and the load report in the resources of the module.</summary>
public sealed class ResourceTests
{
    private const string Header = "<Nobara version=\"1.0.0\" namespace=\"Example/More\">\n";
    private const string Stone = "<Layer block=\"block:example.worlds.stone\"/>";

    private static string Biome(string content) =>
        $"{Header}<HeightmapBiome><Name>A</Name><Content><Biome>biome:example.worlds.plains</Biome><Generator>{HeightmapWorld.GeneratorId}</Generator>\n{content}</Content></HeightmapBiome></Nobara>";

    [Theory]
    [InlineData($"<Layers>{Stone}</Layers>", "NRC308")]
    [InlineData("<BaseHeight>1</BaseHeight>", "NRC308")]
    [InlineData("<BaseHeight>1</BaseHeight><Layers/>", "NRC308")]
    [InlineData($"<BaseHeight>1</BaseHeight><Layers>{Stone}{Stone}</Layers>", "NHMP001")]
    [InlineData("<BaseHeight>1</BaseHeight><Layers><Layer block=\"block:example.worlds.stone\" depth=\"2\"/></Layers>", "NHMP001")]
    [InlineData("<BaseHeight>1</BaseHeight><Layers><Layer block=\"block:example.worlds.stone\" depth=\"0\"/></Layers>", "NRC310")]
    [InlineData("<BaseHeight>1</BaseHeight><Layers><Layer block=\"block:example.worlds.unknown\"/></Layers>", "NRC401")]
    [InlineData($"<BaseHeight>1</BaseHeight><Noise><Frequency>0</Frequency></Noise><Layers>{Stone}</Layers>", "NWLD001")]
    [InlineData($"<BaseHeight>1</BaseHeight><Target><Axis name=\"wind\" value=\"1\"/></Target><Layers>{Stone}</Layers>", "NWLD009")]
    public void AnInvalidBiomeIsReported(string content, string code)
    {
        CompilationResult result = HeightmapWorld.Compile("example.more", Biome(content), HeightmapWorld.Worlds());
        Assert.Contains(result.Diagnostics, d => d.Code == code);
        Assert.False(result.Success);
    }

    [Fact]
    public void ALayerWithoutADepthIsReportedAtItsLine()
    {
        CompilationResult result = HeightmapWorld.Compile("example.more", Biome($"<BaseHeight>1</BaseHeight><Layers>\n<Layer block=\"block:example.worlds.dirt\" depth=\"1\"/>\n{Stone}\n{Stone}</Layers>"), HeightmapWorld.Worlds());
        Assert.Equal(5, Assert.Single(result.Diagnostics, d => d.Code == "NHMP001").Line);
    }

    [Theory]
    [InlineData("<BlendRadius>3</BlendRadius>", "NRC310")]
    [InlineData("<BlendRadius>65</BlendRadius>", "NRC310")]
    [InlineData("<Caves threshold=\"0\"/>", "NHMP002")]
    [InlineData("<Caves min=\"2\" max=\"1\"/>", "NHMP002")]
    [InlineData("<Caves cover=\"-1\"/>", "NRC310")]
    [InlineData("<Sea fluid=\"fluid:example.worlds.water\"/>", "NRC308")]
    [InlineData("<Sea fluid=\"fluid:example.worlds.unknown\" level=\"3\"/>", "NRC401")]
    [InlineData("<Lake fluid=\"fluid:example.worlds.water\"/>", "NRC308")]
    [InlineData("<Lake fluid=\"fluid:example.worlds.water\" count=\"0\"/>", "NHMP002")]
    [InlineData("<Lake fluid=\"fluid:example.worlds.water\" count=\"257\"/>", "NRC310")]
    [InlineData("<Lake fluid=\"fluid:example.worlds.water\" count=\"1\" radius=\"16\"/>", "NRC310")]
    [InlineData("<Pocket fluid=\"fluid:example.worlds.water\" count=\"1\" depth=\"17\"/>", "NRC310")]
    [InlineData("<Pocket fluid=\"fluid:example.worlds.water\" count=\"1\" min=\"3\" max=\"2\"/>", "NHMP002")]
    [InlineData("<Caves><Noise><Octaves>17</Octaves></Noise></Caves>", "NRC310")]
    [InlineData("<Caves><Noise><Lacunarity>0</Lacunarity></Noise></Caves>", "NWLD001")]
    public void InvalidSettingsAreReported(string content, string code)
    {
        string nof = $"{Header}<HeightmapSettings><Name>A</Name><Content><Generator>{HeightmapWorld.GeneratorId}</Generator>{content}</Content></HeightmapSettings></Nobara>";
        CompilationResult result = HeightmapWorld.Compile("example.more", nof, HeightmapWorld.Worlds());
        Assert.Contains(result.Diagnostics, d => d.Code == code);
        Assert.False(result.Success);
    }

    [Fact]
    public void WhatIsNotWrittenKeepsItsDefault()
    {
        using var world = new HeightmapWorld(content: HeightmapWorld.Worlds(("<BlendRadius>24</BlendRadius>", string.Empty), ("<Caves threshold=\"0.08\"/>", "<Caves/>")));
        var settings = Assert.IsType<HeightmapSettings>(world.Generation.Generator.Settings);
        Assert.Equal(16, settings.BlendRadius);
        Assert.Equal(new CaveSettings(), settings.Caves);
        var biome = Assert.IsType<HeightmapBiome>(world.Generation.Generator.Biomes[0].Parameters);
        Assert.Equal([new HeightmapLayer("block:example.worlds.sand", 5), new HeightmapLayer("block:example.worlds.sandstone", 40), new HeightmapLayer("block:example.worlds.stone", null)], biome.Layers.AsEnumerable());
    }

    [Fact]
    public void AGeneratorWithoutSettingsHasNoCaves()
    {
        string nof = HeightmapWorld.Sample("worlds.nof");
        int start = nof.IndexOf("<HeightmapSettings>", StringComparison.Ordinal);
        int end = nof.IndexOf("</HeightmapSettings>", StringComparison.Ordinal) + "</HeightmapSettings>".Length;
        using var world = new HeightmapWorld(content: HeightmapWorld.Module("example.worlds", nof.Remove(start, end - start)));
        Assert.Null(world.Generation.Generator.Settings);
        Area area = world.LoadArea(0, 0, 1);
        for (int y = 0; y <= area.Top(7, 7); y++) Assert.NotEqual(0u, area[7, y, 7]);
    }
}
