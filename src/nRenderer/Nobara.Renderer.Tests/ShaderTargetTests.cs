// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text;
using System.Xml.Linq;
using Nobara.Renderer.Build;
using Nobara.Renderer.Schemas;

namespace Nobara.Renderer.Tests;

/// <summary>One GLSL source per shader, compiled for each graphics API.</summary>
public sealed class ShaderTargetTests
{
    /// <summary>
    /// Gets every GLSL source of the modules of the engine, for each target. A
    /// new shader is found without a change here.
    /// </summary>
    public static TheoryData<string, string> EngineShaders()
    {
        string root = SourceRoot();
        var data = new TheoryData<string, string>();
        foreach (string path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            string relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (Stage(path) is null || relative.Split('/').Any(f => f is "bin" or "obj" || f.EndsWith(".Tests", StringComparison.Ordinal)))
            {
                continue;
            }

            foreach (ShaderTarget target in Enum.GetValues<ShaderTarget>())
            {
                data.Add(relative, GlslCompiler.TargetName(target));
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EngineShaders))]
    public void EveryShaderOfTheEngineCompilesForEveryTarget(string file, string targetName)
    {
        string path = Path.Combine(SourceRoot(), file);
        ShaderTarget target = Enum.Parse<ShaderTarget>(targetName, ignoreCase: true);
        byte[] source = File.ReadAllBytes(path);
        using var compiler = new GlslCompiler();
        foreach (string set in MacroSets(path))
        {
            GlslResult result = compiler.Compile(source, file, Stage(path)!, target, set.Length == 0 ? [] : set.Split('\n'));

            Assert.True(
                result.SpirV is not null && result.Messages.Count == 0,
                $"With the macros [{set.Replace('\n', ' ')}]:{Environment.NewLine}{string.Join(Environment.NewLine, result.Messages.Select(m => $"src/{file}({m.Line}): {m.Text}"))}");
        }
    }

    [Fact]
    public void TheShadersOfTheEngineAreFoundWithTheirVariants()
    {
        string[] files = [.. EngineShaders().Select(row => (string)row[0]).Distinct()];

        Assert.Contains("UNGP/Nobara.Ungp/Resources/Shaders/fullscreen.vert", files);
        Assert.Contains("nDebug/Nobara.Debug/Resources/Shaders/imgui.frag", files);
        Assert.Contains("nRenderer/Nobara.Renderer/Shaders/chunk-cull.comp", files);
        Assert.True(MacroSets(Path.Combine(SourceRoot(), "UNGP", "Nobara.Ungp", "Resources", "Shaders", "chunk.frag")).Count > 1);
    }

    [Fact]
    public void AnErrorOfOneTargetGivesItsLineAndTheTarget()
    {
        const string Source = "#version 460\nvoid main()\n{\n    gl_Position = vec4(gl_VertexID);\n}\n";

        Assert.NotNull(Compile(Source, ShaderTarget.Opengl).SpirV);
        GlslResult vulkan = Compile(Source, ShaderTarget.Vulkan);

        Assert.Null(vulkan.SpirV);
        GlslMessage error = Assert.Single(vulkan.Messages, m => m.IsError && m.Text.Contains("gl_VertexID", StringComparison.Ordinal));
        Assert.Equal(4, error.Line);
        Assert.EndsWith("(target vulkan)", error.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void ASourceSeesTheMacroOfItsTarget()
    {
        const string Source = "#version 460\n#ifdef NOBARA_VULKAN\n#error for Vulkan\n#endif\nvoid main() {}\n";

        Assert.NotNull(Compile(Source, ShaderTarget.Opengl).SpirV);
        Assert.Contains(Compile(Source, ShaderTarget.Vulkan).Messages, m => m.Text.Contains("for Vulkan", StringComparison.Ordinal));
    }

    [Fact]
    public void TheLibraryNamesTheIndicesOfVerticesAndInstancesForEveryTarget()
    {
        const string Source = "#version 460\n#include <nobara/renderer/target.glsl>\nvoid main()\n{\n    gl_Position = vec4(nobara_VertexIndex, nobara_InstanceIndex, 0.0, 1.0);\n}\n";

        foreach (ShaderTarget target in Enum.GetValues<ShaderTarget>())
        {
            GlslResult result = Compile(Source, target);
            Assert.True(result.SpirV is not null, string.Join(Environment.NewLine, result.Messages));
        }
    }

    [Fact]
    public void EachTargetHasItsVersionOfSpirV()
    {
        const string Source = "#version 460\nvoid main() {}\n";

        // The second word of a module is its version: 0x00MMmm00.
        Assert.Equal(0x00010000u, BitConverter.ToUInt32(Compile(Source, ShaderTarget.Opengl).SpirV!, 4));
        Assert.Equal(0x00010500u, BitConverter.ToUInt32(Compile(Source, ShaderTarget.Vulkan).SpirV!, 4));
    }

    private static GlslResult Compile(string source, ShaderTarget target)
    {
        using var compiler = new GlslCompiler();
        return compiler.Compile(Encoding.UTF8.GetBytes(source), "test.vert", "vertex", target, []);
    }

    private static string? Stage(string path) => Path.GetExtension(path) switch
    {
        ".vert" => "vertex",
        ".frag" => "fragment",
        ".comp" => "compute",
        _ => null,
    };

    // No macro, then the macros of each variant of the shaders that name the source in the resources of its module.
    private static SortedSet<string> MacroSets(string path)
    {
        var sets = new SortedSet<string>(StringComparer.Ordinal) { string.Empty };
        string? resources = Path.GetDirectoryName(path);
        while (resources is not null && Path.GetFileName(resources) != "Resources")
        {
            resources = Path.GetDirectoryName(resources);
        }

        if (resources is null)
        {
            return sets;
        }

        string file = Path.GetRelativePath(resources, path).Replace('\\', '/');
        foreach (XElement shader in Directory.EnumerateFiles(resources, "*.nof", SearchOption.AllDirectories).SelectMany(nof => XDocument.Load(nof).Descendants("Shader")))
        {
            if (shader.Descendants().Any(e => e.Name.LocalName is "Vertex" or "Fragment" or "Compute" && e.Value.Trim() == file))
            {
                sets.UnionWith(shader.Descendants("Variant").Select(v => RenderRules.DefinesKey(v.Elements("Define").Select(d => d.Value))));
            }
        }

        return sets;
    }

    private static string SourceRoot()
    {
        for (DirectoryInfo? folder = new(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            string candidate = Path.Combine(folder.FullName, "src");
            if (Directory.Exists(Path.Combine(candidate, "nRenderer")))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException("The sources of the engine are not found above the folder of the tests.");
    }
}
