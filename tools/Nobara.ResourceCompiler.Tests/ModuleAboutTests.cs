// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using Nobara.ResourceCompiler.Manifests;
using F = Nobara.Formats;

namespace Nobara.ResourceCompiler.Tests;

/// <summary>The presentation of a module: the About block of module.nobara, and the images it names.</summary>
public sealed class ModuleAboutTests : IDisposable
{
    private const string FullAbout = """
        <Name>Example Blocks</Name>
        <Description>Blocks; 100% of them.</Description>
        <Logo>assets/logo.png</Logo>
        <Banner>assets/banner.png</Banner>
        <Authors><Author name="Example Studio" /><Author name="Another Author" /></Authors>
        <License>MPL-2.0</License>
        <Links>
          <Link type="website" url="https://example.com" />
          <Link type="Source" url="https://example.com/source" />
          <Link type="issues" url="https://example.com/issues" />
        </Links>
        """;

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "nobara-about-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private ModuleManifest? Read(string about, DiagnosticBag diagnostics) => ModuleManifestReader.Read(
        $"<NobaraModule format=\"1\">\n<Id>example.blocks</Id><Version>1.0.0</Version><Level>game</Level><Side>both</Side>\n{about}\n</NobaraModule>",
        Path.Combine(_folder, "module.nobara"),
        diagnostics);

    // Only the header is read, so the rest of the image is left out.
    private void WritePng(string name, int width, int height)
    {
        var png = new byte[33];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13 }.CopyTo(png, 0);
        "IHDR"u8.CopyTo(png.AsSpan(12));
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), height);
        Directory.CreateDirectory(_folder);
        File.WriteAllBytes(Path.Combine(_folder, name), png);
    }

    [Fact]
    public void Compiles_every_element()
    {
        var diagnostics = new DiagnosticBag();

        ModuleManifest? manifest = Read($"<About>{FullAbout}</About>", diagnostics);

        Assert.Empty(diagnostics.Items);
        Assert.Equal(Path.Combine(_folder, "assets", "logo.png"), manifest!.About!.Logo!.FullPath);
        Assert.Equal(Path.Combine(_folder, "assets", "banner.png"), manifest.About.Banner!.FullPath);
        F.About compiled = ManifestCompiler.Compile(manifest).About;
        Assert.Equal("Example Blocks", compiled.Name);
        Assert.Equal("Blocks; 100% of them.", compiled.Description);
        Assert.Equal(["Example Studio", "Another Author"], compiled.Authors);
        Assert.Equal("MPL-2.0", compiled.License);
        Assert.Equal("https://example.com", compiled.Website);
        Assert.Equal("https://example.com/source", compiled.Source);
        Assert.Equal("https://example.com/issues", compiled.Issues);
    }

    [Fact]
    public void Leaves_a_manifest_without_it_as_it_was()
    {
        ModuleManifest manifest = Read(string.Empty, new DiagnosticBag())!;

        Assert.Null(manifest.About);
        Assert.Null(ManifestCompiler.Compile(manifest).About);
        Assert.Null(AboutImages.ReadLogo(manifest, new DiagnosticBag()));
    }

    [Fact]
    public void Requires_no_element()
    {
        string[] elements =
        [
            string.Empty, "<Name>A</Name>", "<Description>A</Description>", "<Logo>a.png</Logo>", "<Banner>a.png</Banner>",
            "<Authors><Author name=\"A\" /></Authors>", "<License>MIT</License>", "<Links><Link type=\"issues\" url=\"https://example.com\" /></Links>",
        ];
        foreach (string element in elements)
        {
            var diagnostics = new DiagnosticBag();

            Assert.NotNull(Read($"<About>{element}</About>", diagnostics)?.About);
            Assert.Empty(diagnostics.Items);
        }
    }

    [Theory]
    [InlineData("<Title>Blocks</Title>", "NRC101")]
    [InlineData("<Name>A</Name><Name>B</Name>", "NRC103")]
    [InlineData("<Description> </Description>", "NRC102")]
    [InlineData("<License>MIT License</License>", "NRC107")]
    [InlineData("<Logo>/assets/logo.png</Logo>", "NRC107")]
    [InlineData("<Authors><Author /></Authors>", "NRC102")]
    [InlineData("<Authors><Author name=\"A\" /><Author name=\"A\" /></Authors>", "NRC103")]
    [InlineData("<Links><Link type=\"forum\" url=\"https://example.com\" /></Links>", "NRC107")]
    [InlineData("<Links><Link type=\"website\" /></Links>", "NRC102")]
    [InlineData("<Links><Link type=\"website\" url=\"http://example.com\" /></Links>", "NRC107")]
    [InlineData("<Links><Link type=\"website\" url=\"example.com\" /></Links>", "NRC107")]
    [InlineData("<Links><Link type=\"website\" url=\"https://a.example\" /><Link type=\"website\" url=\"https://b.example\" /></Links>", "NRC103")]
    public void Reports_an_invalid_element(string about, string code)
    {
        var diagnostics = new DiagnosticBag();

        Assert.Null(Read($"<About>{about}</About>", diagnostics));
        Assert.Equal(3, Assert.Single(diagnostics.Items).Line);
        Expect.Error(diagnostics.Items, code);
    }

    [Theory]
    [InlineData(256, 256)]
    [InlineData(1, 1)]
    public void Reads_a_square_logo(int width, int height)
    {
        WritePng("logo.png", width, height);
        var diagnostics = new DiagnosticBag();

        byte[]? logo = AboutImages.ReadLogo(Read("<About><Logo>logo.png</Logo></About>", diagnostics)!, diagnostics);

        Assert.Empty(diagnostics.Items);
        Assert.Equal(File.ReadAllBytes(Path.Combine(_folder, "logo.png")), logo);
    }

    [Theory]
    [InlineData(1024, 256)]
    [InlineData(400, 100)]
    public void Reads_a_banner_four_times_wider_than_high(int width, int height)
    {
        WritePng("banner.png", width, height);
        var diagnostics = new DiagnosticBag();

        byte[]? banner = AboutImages.ReadBanner(Read("<About><Banner>banner.png</Banner></About>", diagnostics)!, diagnostics);

        Assert.Empty(diagnostics.Items);
        Assert.NotNull(banner);
    }

    [Theory]
    [InlineData("Logo", 257, 257)]
    [InlineData("Logo", 128, 64)]
    [InlineData("Logo", 0, 0)]
    [InlineData("Banner", 256, 256)]
    [InlineData("Banner", 1028, 257)]
    [InlineData("Banner", 1023, 256)]
    [InlineData("Banner", 0, 1 << 30)]
    public void Leaves_out_an_image_of_the_wrong_size_with_a_warning(string element, int width, int height)
    {
        WritePng("image.png", width, height);

        Assert.Contains($"it is {width}x{height} pixels", RefusedImage(element));
    }

    [Fact]
    public void Ignores_a_missing_image()
    {
        var diagnostics = new DiagnosticBag();
        ModuleManifest manifest = Read("<About><Logo>logo.png</Logo><Banner>assets/banner.png</Banner></About>", diagnostics)!;

        Assert.Null(AboutImages.ReadLogo(manifest, diagnostics));
        Assert.Null(AboutImages.ReadBanner(manifest, diagnostics));
        Assert.Empty(diagnostics.Items);
    }

    [Theory]
    [InlineData("Logo")]
    [InlineData("Banner")]
    public void Leaves_out_a_file_that_is_not_a_png_with_a_warning(string element)
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "image.png"), "a text that is longer than the header of an image");
        Assert.Contains("it is not a PNG image", RefusedImage(element));
    }

    // Returns the message, once its code and its position are checked.
    private string RefusedImage(string element)
    {
        var diagnostics = new DiagnosticBag();
        ModuleManifest manifest = Read($"<About>\n  <{element}>image.png</{element}></About>", diagnostics)!;

        Assert.Null(element == "Logo" ? AboutImages.ReadLogo(manifest, diagnostics) : AboutImages.ReadBanner(manifest, diagnostics));

        Diagnostic warning = Assert.Single(diagnostics.Items);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.Equal("NRC111", warning.Code);
        Assert.Equal(4, warning.Line);
        Assert.Equal(manifest.File, warning.File);
        Assert.Contains("'image.png'", warning.Message);
        return warning.Message;
    }
}
