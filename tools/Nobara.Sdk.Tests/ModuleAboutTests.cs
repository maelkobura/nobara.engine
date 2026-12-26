// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.Loader;
using System.Xml.Linq;

namespace Nobara.Sdk.Tests;

/// <summary>What the SDK does with the presentation of a module: the embedded images, and the NuGet package.</summary>
public sealed class ModuleAboutTests : IDisposable
{
    private const string Identity = "<Id>example.blocks</Id><Version>1.0.0</Version>";

    private readonly SdkWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    private string WriteModule(string about) => _workspace.WriteModule(
        "Example.Blocks", Identity + $"<About>{about}</About>", "namespace Example.Blocks; public static class Marker { }");

    // Only the header is read, so the rest of the image is one byte that tells two images apart.
    private byte[] WritePng(string path, int width, int height, byte mark = 0)
    {
        var png = new byte[34];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13 }.CopyTo(png, 0);
        "IHDR"u8.CopyTo(png.AsSpan(12));
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), height);
        png[33] = mark;
        File.WriteAllBytes(_workspace.Write("Example.Blocks/" + path, string.Empty), png);
        return png;
    }

    private byte[]? Embedded(string name, string configuration = "Debug")
    {
        string path = Path.Combine(_workspace.Root, "Example.Blocks", "bin", configuration, "net10.0", "Example.Blocks.dll");
        var context = new AssemblyLoadContext(null, isCollectible: true);
        try
        {
            using var image = new MemoryStream(File.ReadAllBytes(path));
            Assembly assembly = context.LoadFromStream(image);
            using Stream? stream = assembly.GetManifestResourceStream(name);
            if (stream is null)
            {
                return null;
            }

            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        }
        finally
        {
            context.Unload();
        }
    }

    [Fact]
    public void Embeds_an_image_and_embeds_it_again_when_only_it_changes()
    {
        string project = WriteModule("<Banner>assets/wide.png</Banner>");
        byte[] first = WritePng("assets/wide.png", 400, 100, mark: 1);

        DotnetResult result = _workspace.Build(project);

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Equal(first, Embedded("nobara/banner.png"));
        Assert.Null(Embedded("nobara/logo.png"));

        byte[] second = WritePng("assets/wide.png", 400, 100, mark: 2);
        result = _workspace.Build(project);

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Equal(second, Embedded("nobara/banner.png"));

        result = _workspace.Dotnet("build", project, "--nologo", "-nodeReuse:false", "-v:detailed");

        Assert.Contains("Skipping target \"NobaraCompileResources\" because all output files are up-to-date", result.Output);
        Assert.Contains("Skipping target \"CoreCompile\"", result.Output);
    }

    [Fact]
    public void Embeds_both_images_and_drops_one_that_the_manifest_no_longer_names()
    {
        string project = WriteModule("<Logo>logo.png</Logo><Banner>banner.png</Banner>");
        byte[] logo = WritePng("logo.png", 64, 64, mark: 1);
        byte[] banner = WritePng("banner.png", 256, 64, mark: 2);

        DotnetResult result = _workspace.Build(project);

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Equal(logo, Embedded("nobara/logo.png"));
        Assert.Equal(banner, Embedded("nobara/banner.png"));

        WriteModule("<Logo>logo.png</Logo>");
        result = _workspace.Build(project);

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Equal(logo, Embedded("nobara/logo.png"));
        Assert.Null(Embedded("nobara/banner.png"));
    }

    [Fact]
    public void Leaves_missing_and_invalid_images_out_of_the_assembly_and_of_the_package()
    {
        string project = WriteModule("\n<Logo>logo.png</Logo>\n<Banner>banner.png</Banner>");
        WritePng("logo.png", 300, 300);

        (XElement metadata, byte[]? icon, string output) = Pack(project);

        Assert.Contains("module.nobara(2,2): warning NRC111: the logo 'logo.png' is left out: it is 300x300 pixels", output);
        Assert.DoesNotContain("banner.png", output);
        Assert.Null(icon);
        Assert.DoesNotContain(metadata.Elements(), e => e.Name.LocalName == "icon");
        Assert.Null(Embedded("nobara/logo.png", "Release"));
        Assert.Null(Embedded("nobara/banner.png", "Release"));
    }

    [Fact]
    public void Follows_an_image_that_appears_becomes_invalid_or_goes_away()
    {
        string project = WriteModule("<Logo>logo.png</Logo><Banner>banner.png</Banner>");
        void Build()
        {
            DotnetResult result = _workspace.Build(project);
            Assert.True(result.ExitCode == 0, result.Output);
        }

        Build();
        Assert.Null(Embedded("nobara/logo.png"));

        byte[] logo = WritePng("logo.png", 64, 64);
        byte[] banner = WritePng("banner.png", 64, 16);
        Build();
        Assert.Equal(logo, Embedded("nobara/logo.png"));
        Assert.Equal(banner, Embedded("nobara/banner.png"));

        WritePng("logo.png", 64, 32);
        File.Delete(Path.Combine(_workspace.Root, "Example.Blocks", "banner.png"));
        Build();
        Assert.Null(Embedded("nobara/logo.png"));
        Assert.Null(Embedded("nobara/banner.png"));
    }

    [Fact]
    public void Fills_the_package_from_the_manifest()
    {
        string project = WriteModule("""
            <Name>Example Blocks</Name>
            <Description>Blocks; 100%25 of $(Them) &amp; more.</Description>
            <Logo>assets/square.png</Logo>
            <Authors><Author name="Example Studio" /><Author name="Another Author" /></Authors>
            <License>MIT OR Apache-2.0</License>
            <Links>
              <Link type="website" url="https://example.com/?a=1&amp;b=2" />
              <Link type="source" url="https://example.com/source" />
            </Links>
            """);
        byte[] logo = WritePng("assets/square.png", 64, 64);

        (XElement metadata, byte[]? icon, _) = Pack(project);

        string? Value(string name) => metadata.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value;
        Assert.Equal("Example Blocks", Value("title"));
        Assert.Equal("Blocks; 100%25 of $(Them) & more.", Value("description"));
        Assert.Equal("Example Studio,Another Author", Value("authors"));
        Assert.Equal("MIT OR Apache-2.0", Value("license"));
        Assert.Equal("https://example.com/?a=1&b=2", Value("projectUrl"));
        Assert.Equal("https://example.com/source", metadata.Elements().Single(e => e.Name.LocalName == "repository").Attribute("url")?.Value);
        Assert.Equal("logo.png", Value("icon"));
        Assert.Equal(logo, icon);
    }

    [Fact]
    public void Packs_a_module_under_a_license_of_its_own()
    {
        string project = WriteModule("<License>LicenseRef-Proprietary</License>");

        (XElement metadata, byte[]? icon, string output) = Pack(project);

        // NuGet warns about a license that its own list does not have, and packs it.
        Assert.Contains("warning NU5124", output);
        Assert.Null(icon);
        Assert.Equal("LicenseRef-Proprietary", metadata.Elements().Single(e => e.Name.LocalName == "license").Value);
    }

    [Fact]
    public void Wins_over_the_project_file_only_for_what_it_gives()
    {
        string project = _workspace.WriteModule(
            "Example.Blocks",
            Identity + "<About><Name>From the manifest</Name><License>MIT</License></About>",
            "namespace Example.Blocks; public static class Marker { }",
            "<PropertyGroup><Title>From the project</Title><PackageDescription>From the project</PackageDescription><PackageLicenseFile>LICENSE</PackageLicenseFile></PropertyGroup>");

        (XElement metadata, _, _) = Pack(project);

        Assert.Equal("From the manifest", metadata.Elements().Single(e => e.Name.LocalName == "title").Value);
        Assert.Equal("From the project", metadata.Elements().Single(e => e.Name.LocalName == "description").Value);
        Assert.Equal("MIT", metadata.Elements().Single(e => e.Name.LocalName == "license").Value);
    }

    private (XElement Metadata, byte[]? Icon, string Output) Pack(string project)
    {
        string folder = Path.Combine(_workspace.Root, "packed");
        DotnetResult result = _workspace.Dotnet("pack", project, "--nologo", "-nodeReuse:false", "-o", folder);
        Assert.True(result.ExitCode == 0, result.Output);
        using ZipArchive package = ZipFile.OpenRead(Path.Combine(folder, "Example.Blocks.1.0.0.nupkg"));
        using Stream nuspec = package.Entries.Single(e => e.FullName.EndsWith(".nuspec", StringComparison.Ordinal)).Open();
        XElement metadata = XDocument.Load(nuspec).Root!.Elements().Single(e => e.Name.LocalName == "metadata");
        if (package.GetEntry("logo.png") is not { } entry)
        {
            return (metadata, null, result.Output);
        }

        using Stream icon = entry.Open();
        using var copy = new MemoryStream();
        icon.CopyTo(copy);
        return (metadata, copy.ToArray(), result.Output);
    }
}
