// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.ResourceCompiler;
using Nobara.ResourceCompiler.Nof;
using static Nobara.World.Tests.Support.WorldHarness;

namespace Nobara.World.Tests;

/// <summary>What the build reports in the resources of world generation.</summary>
public sealed class ResourceCompilationTests
{
    private const string Header = "<Nobara version=\"1.0.0\" namespace=\"Example\">\n";

    private const string Overworld = """
        <Generator><Name>Overworld</Name><Content>
        <Type>example.terrain.hills</Type><Band min="0" max="9"/>
        <Selector><Axis name="heat"><Noise/></Axis><Axis name="depth"><Depth/></Axis></Selector>
        </Content></Generator>
        <Biome><Name>Plains</Name><Content/></Biome>
        <Biome><Name>Dunes</Name><Content/></Biome>
        """;

    private const string Place = "<Generator>generator:example.overworld</Generator>";

    // The resource starts at line 2 of the file, and its content at line 3.
    private static string Generator(string content) => $"{Header}<Generator><Name>Overworld</Name>\n<Content>{content}</Content></Generator></Nobara>";

    private static string Biome(string content) => $"{Header}<Biome><Name>Plains</Name>\n<Content>{content}</Content></Biome></Nobara>";

    private static string Hills(string name, string biome, string content) =>
        $"<HillsBiome><Name>{name}</Name><Content><Biome>biome:example.{biome}</Biome><Generator>generator:example.overworld</Generator>{content}</Content></HillsBiome>";

    private static Diagnostic Error(CompilationResult result, string code)
    {
        Assert.False(result.Success);
        Diagnostic error = Assert.Single(result.Diagnostics);
        Assert.Equal(code, error.Code);
        return error;
    }

    [Theory]
    [InlineData("<Type>hills</Type><Band min=\"0\" max=\"9\"/>", "NWLD005")]
    [InlineData("<Type>example.Hills</Type><Band min=\"0\" max=\"9\"/>", "NWLD005")]
    [InlineData("<Type>a.b</Type>", "NRC308")]
    [InlineData("<Type>a.b</Type><Band min=\"10\" max=\"9\"/>", "NWLD004")]
    [InlineData("<Type>a.b</Type><Band min=\"0\"/>", "NRC308")]
    [InlineData("<Type>a.b</Type><Band min=\"0\" max=\"9\"/><Fill>block:example.unknown</Fill>", "NRC401")]
    [InlineData("<Type>a.b</Type><Band min=\"0\" max=\"9\"/><Stage name=\"caves\" enabled=\"false\"/>", "NWLD005")]
    [InlineData("<Type>a.b</Type><Band min=\"0\" max=\"9\"/><Stage name=\"a.b\" enabled=\"false\"/><Stage name=\"a.b\" enabled=\"true\"/>", "NWLD005")]
    [InlineData("<Type>a.b</Type><Band min=\"0\" max=\"9\"/><Selector/>", "NRC308")]
    [InlineData("<Type>a.b</Type><Band min=\"0\" max=\"9\"/><Selector type=\"near\"><Axis name=\"heat\"><Noise/></Axis></Selector>", "NWLD005")]
    [InlineData("<Type>a.b</Type><Band min=\"0\" max=\"9\"/><Selector><Axis name=\"Heat\"><Noise/></Axis></Selector>", "NWLD006")]
    [InlineData("<Type>a.b</Type><Band min=\"0\" max=\"9\"/><Selector><Axis name=\"heat\"/></Selector>", "NWLD006")]
    [InlineData("<Type>a.b</Type><Band min=\"0\" max=\"9\"/><Selector><Axis name=\"heat\"><Noise/></Axis><Axis name=\"heat\"><Depth/></Axis></Selector>", "NWLD006")]
    [InlineData("<Type>a.b</Type><Band min=\"0\" max=\"9\"/><Selector><Axis name=\"heat\" weight=\"0\"><Depth/></Axis></Selector>", "NWLD006")]
    [InlineData("<Type>a.b</Type><Band min=\"0\" max=\"9\"/><Selector><Axis name=\"heat\" weight=\"-1\"><Depth/></Axis></Selector>", "NWLD006")]
    [InlineData("<Type>a.b</Type><Band min=\"0\" max=\"9\"/><Selector><Axis name=\"a0\"><Depth/></Axis><Axis name=\"a1\"><Depth/></Axis><Axis name=\"a2\"><Depth/></Axis><Axis name=\"a3\"><Depth/></Axis><Axis name=\"a4\"><Depth/></Axis><Axis name=\"a5\"><Depth/></Axis><Axis name=\"a6\"><Depth/></Axis><Axis name=\"a7\"><Depth/></Axis><Axis name=\"a8\"><Depth/></Axis><Axis name=\"a9\"><Depth/></Axis><Axis name=\"a10\"><Depth/></Axis><Axis name=\"a11\"><Depth/></Axis><Axis name=\"a12\"><Depth/></Axis><Axis name=\"a13\"><Depth/></Axis><Axis name=\"a14\"><Depth/></Axis><Axis name=\"a15\"><Depth/></Axis><Axis name=\"a16\"><Depth/></Axis><Axis name=\"a17\"><Depth/></Axis><Axis name=\"a18\"><Depth/></Axis><Axis name=\"a19\"><Depth/></Axis><Axis name=\"a20\"><Depth/></Axis><Axis name=\"a21\"><Depth/></Axis><Axis name=\"a22\"><Depth/></Axis><Axis name=\"a23\"><Depth/></Axis><Axis name=\"a24\"><Depth/></Axis><Axis name=\"a25\"><Depth/></Axis><Axis name=\"a26\"><Depth/></Axis><Axis name=\"a27\"><Depth/></Axis><Axis name=\"a28\"><Depth/></Axis><Axis name=\"a29\"><Depth/></Axis><Axis name=\"a30\"><Depth/></Axis><Axis name=\"a31\"><Depth/></Axis><Axis name=\"a32\"><Depth/></Axis></Selector>", "NWLD006")]
    [InlineData("<Type>a.b</Type><Band min=\"0\" max=\"9\"/><Selector><Axis name=\"heat\"><Noise/><Depth/></Axis></Selector>", "NRC307")]
    [InlineData("<Type>a.b</Type><Band min=\"0\" max=\"9\"/><Selector><Axis name=\"heat\"><Noise><Frequency>0</Frequency></Noise></Axis></Selector>", "NWLD001")]
    public void AnInvalidGeneratorIsReportedAtItsLine(string content, string code) => Assert.Equal(3, Error(Compile("example.worlds", Generator(content)), code).Line);

    [Theory]
    [InlineData("<Tints grass=\"green\"/>", "NWLD002")]
    [InlineData("<Tints water=\"#12345\"/>", "NWLD002")]
    [InlineData("<Tints><Block block=\"block:nobara.air\" color=\"#+12345\"/></Tints>", "NWLD002")]
    [InlineData("<Tints><Block block=\"block:nobara.air\" color=\"#123456\"/><Block block=\"block:nobara.air\" color=\"#123456\"/></Tints>", "NWLD002")]
    [InlineData("<Tints><Block block=\"block:example.unknown\" color=\"#123456\"/></Tints>", "NRC401")]
    [InlineData("<Climate temperature=\"1.5\"/>", "NRC310")]
    public void AnInvalidBiomeIsReportedAtItsLine(string content, string code) => Assert.Equal(3, Error(Compile("example.worlds", Biome(content)), code).Line);

    [Theory]
    [InlineData("<Placement count=\"1\"/><Generator>generator:example.overworld</Generator>", "NWLD010")]
    [InlineData("<Tree log=\"block:nobara.air\" minHeight=\"5\" maxHeight=\"4\"/><Placement count=\"1\"/><Generator>generator:example.overworld</Generator>", "NWLD010")]
    [InlineData("<Tree log=\"block:nobara.air\" minHeight=\"5\" maxHeight=\"25\"/><Placement count=\"1\"/><Generator>generator:example.overworld</Generator>", "NRC310")]
    [InlineData("<Boulder block=\"block:nobara.air\" minRadius=\"2\" maxRadius=\"1\"/><Placement count=\"1\"/><Generator>generator:example.overworld</Generator>", "NWLD010")]
    [InlineData("<Vein block=\"block:nobara.air\" size=\"8\"/><Placement count=\"1\"/><Generator>generator:example.overworld</Generator>", "NWLD010")]
    [InlineData("<Custom type=\"crystal\"/><Placement count=\"1\"/><Generator>generator:example.overworld</Generator>", "NWLD005")]
    [InlineData("<Plant block=\"block:nobara.air\"/><Placement count=\"1\"/>", "NWLD012")]
    [InlineData("<Plant block=\"block:nobara.air\"/><Placement count=\"1\"/><BiomeTag>cold</BiomeTag>", "NWLD012")]
    [InlineData("<Plant block=\"block:nobara.air\"/><Placement count=\"1\"/><BiomeTag>#block:example.cold</BiomeTag>", "NWLD012")]
    [InlineData("<Plant block=\"block:nobara.air\"/><Placement count=\"1\"/><Biome>biome:example.unknown</Biome>", "NRC401")]
    [InlineData("<Plant block=\"block:nobara.air\"/><Generator>generator:example.overworld</Generator>", "NRC308")]
    [InlineData("<Plant block=\"block:nobara.air\"/><Placement count=\"257\"/><Generator>generator:example.overworld</Generator>", "NRC310")]
    [InlineData("<Plant block=\"block:nobara.air\"/><Placement count=\"1\" min=\"5\" max=\"4\"/><Generator>generator:example.overworld</Generator>", "NWLD011")]
    [InlineData("<Plant block=\"block:nobara.air\"/><Placement count=\"1\"><Support/></Placement><Generator>generator:example.overworld</Generator>", "NWLD011")]
    [InlineData("<Plant block=\"block:nobara.air\"/><Placement count=\"1\"><Replace block=\"block:nobara.air\" tag=\"#example.soil\"/></Placement><Generator>generator:example.overworld</Generator>", "NWLD011")]
    [InlineData("<Plant block=\"block:nobara.air\"/><Placement count=\"1\"><Support tag=\"soil\"/></Placement><Generator>generator:example.overworld</Generator>", "NWLD011")]
    public void AnInvalidFeatureIsReportedAtItsLine(string content, string code) =>
        Assert.Equal(3, Error(Compile("example.worlds", $"{Header}<Feature><Name>Fern</Name>\n<Content>{content}</Content></Feature>{Overworld}</Nobara>"), code).Line);

    [Fact]
    public void AFeatureMayNameTheTagsOfAnyModule()
    {
        const string Content = "<Plant block=\"block:nobara.air\"/><Placement count=\"0.5\"><Support tag=\"#block:other.soil\"/></Placement><BiomeTag>#other.cold</BiomeTag>";
        CompilationResult result = Compile("example.worlds", $"{Header}<Feature><Name>Fern</Name><Content>{Content}</Content></Feature></Nobara>");

        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
    }

    [Theory]
    [InlineData("<Surface/>", "", "NWLD012", Place)]
    [InlineData("", "", "NWLD013")]
    [InlineData("<Surface/><Fixed y=\"1\"/>", "", "NRC307")]
    [InlineData("<Buried minDepth=\"5\" maxDepth=\"4\"/>", "", "NWLD013")]
    [InlineData("<Surface/>", "", "NWLD011", "separation=\"8\"", "separation=\"64\"")]
    [InlineData("<Surface/>", "", "NWLD011", "separation=\"8\"", "separation=\"8\" min=\"5\" max=\"4\"")]
    [InlineData("<Surface/>", "", "NRC310", "separation=\"8\"", "separation=\"8\" chance=\"2\"")]
    [InlineData("<Surface/>", "", "NRC308", "separation=\"8\"", "")]
    [InlineData("<Surface/>", "", "NWLD005", "separation=\"8\"", "separation=\"8\" seed=\"gates\"")]
    [InlineData("<Surface/>", "<Marker name=\"chest\"/>", "NWLD005")]
    [InlineData("<Surface/>", "<Marker name=\"a.b\" y=\"256\"/>", "NRC310")]
    [InlineData("<Surface/>", "", "NWLD013", "weight=\"1\"", "weight=\"0\"")]
    [InlineData("<Surface/>", "", "NRC310", "turns=\"1\"", "turns=\"4\"")]
    [InlineData("<Surface/>", "", "NRC310", "x=\"5\"", "x=\"2049\"")]
    public void AnInvalidStructureIsReportedAtItsLine(string height, string marker, string code, string old = "", string changed = "")
    {
        string content = $"<Placement spacing=\"64\" separation=\"8\"/>{height}<Piece x=\"5\" turns=\"1\"><Template file=\"a.nbst\" weight=\"1\">{marker}</Template></Piece>{Place}";
        if (old.Length > 0) content = content.Replace(old, changed, StringComparison.Ordinal);
        Assert.Equal(3, Error(Compile("example.worlds", $"{Header}<Structure><Name>Ruin</Name>\n<Content>{content}</Content></Structure>{Overworld}</Nobara>", ["a.nbst"], []), code).Line);
    }

    [Theory]
    [InlineData("<Target><Axis name=\"heat\"/></Target>", "NWLD007")]
    [InlineData("<Target><Axis name=\"heat\" value=\"1\" min=\"0\"/></Target>", "NWLD007")]
    [InlineData("<Target><Axis name=\"heat\" min=\"1\" max=\"0\"/></Target>", "NWLD007")]
    [InlineData("<Target><Axis name=\"heat\" value=\"1\"/><Axis name=\"heat\" value=\"2\"/></Target>", "NWLD007")]
    [InlineData("<Target><Axis name=\"wind\" value=\"1\"/></Target>", "NWLD009")]
    [InlineData("<Relief><Noise><Octaves>17</Octaves></Noise></Relief>", "NRC310")]
    [InlineData("<Relief><Noise type=\"Fractal\"/></Relief>", "NRC309")]
    [InlineData("<Relief><Noise><Lacunarity>0</Lacunarity></Noise></Relief>", "NWLD001")]
    [InlineData("<Relief><Noise><Frequency>1000000</Frequency><Octaves>3</Octaves></Noise></Relief>", "NWLD001")]
    public void InvalidBiomeParametersAreReportedAtTheirLine(string content, string code) =>
        Assert.Equal(8, Error(Compile("example.worlds", $"{Header}{Overworld}\n{Hills("Plains", "plains", content)}</Nobara>"), code).Line);

    [Fact]
    public void AProblemIsReportedAtTheElementAtFault()
    {
        const string Relief = "<Relief><Noise/></Relief>\n<Relief><Noise>\n<Lacunarity>-1</Lacunarity></Noise></Relief>";

        Diagnostic error = Error(Compile("example.worlds", $"{Header}{Overworld}\n{Hills("Plains", "plains", Relief)}</Nobara>"), "NWLD001");

        Assert.Equal(10, error.Line);
        Assert.Contains("lacunarity", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("biome:example.unknown", "generator:example.overworld")]
    [InlineData("biome:example.plains", "generator:example.unknown")]
    public void AnUnknownBiomeOrGeneratorIsReported(string biome, string generator) =>
        Error(Compile("example.worlds", $"{Header}{Overworld}<HillsBiome><Name>A</Name><Content><Biome>{biome}</Biome><Generator>{generator}</Generator></Content></HillsBiome></Nobara>"), "NRC401");

    [Fact]
    public void TwoBiomesAtTheSamePlaceAreReported()
    {
        string plains = Hills("Plains", "plains", "<Target><Axis name=\"heat\" value=\"0.5\"/><Axis name=\"depth\" min=\"2\"/></Target>");
        string dunes = Hills("Dunes", "dunes", "<Target><Axis name=\"depth\" min=\"2\"/><Axis name=\"heat\" min=\"0.5\" max=\"0.5\"/></Target>");

        Diagnostic error = Error(Compile("example.worlds", $"{Header}{Overworld}\n{dunes}\n{plains}</Nobara>"), "NWLD008");

        Assert.Equal(9, error.Line);
        Assert.Contains("hillsbiome:example.dunes", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ABiomeAtThePlaceOfABiomeOfADependencyIsReportedUnlessAnOverrideMovesIt()
    {
        const string Target = "<Target><Axis name=\"heat\" value=\"0.5\"/></Target>";
        CompiledModule worlds = Module("example.worlds", $"{Header}{Overworld}{Hills("Plains", "plains", Target)}</Nobara>");
        string dunes = Hills("Hot", "dunes", Target);

        Error(Compile("example.more", $"{Header}{dunes}</Nobara>", worlds), "NWLD008");
        CompilationResult moved = Compile("example.more", $"""
            {Header}{dunes}<HillsBiome override="true"><Name>Plains</Name><Content>
            <Query field="name" value="heat"><Set field="value" value="0.1"/></Query>
            </Content></HillsBiome></Nobara>
            """, worlds);

        Assert.True(moved.Success, string.Join(Environment.NewLine, moved.Diagnostics));
    }
}
