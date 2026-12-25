// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.ResourceCompiler.Plugins;
using Nobara.World.Build;
using BiomeContent = Nobara.Heightmap.Schemas.HeightmapBiome;
using SettingsContent = Nobara.Heightmap.Schemas.HeightmapSettings;

[assembly: ResourcePlugin(typeof(Nobara.Heightmap.Build.HeightmapBiomePlugin))]
[assembly: ResourcePlugin(typeof(Nobara.Heightmap.Build.HeightmapSettingsPlugin))]

namespace Nobara.Heightmap.Build;

/// <summary>The resource plugin of the type <c>HeightmapBiome</c>: its layers, and the noise and the target that nWorld checks.</summary>
/// <remarks>The module applies the same rules again when it loads the resources, overrides applied.</remarks>
public sealed class HeightmapBiomePlugin() : BiomeParametersPlugin<BiomeContent>(BiomeContent.Parser)
{
    /// <summary>The diagnostic of the depths of the layers.</summary>
    public const string InvalidLayers = HeightmapRules.InvalidLayers;

    /// <inheritdoc/>
    protected override BiomeParametersContent Read(BiomeContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return new BiomeParametersContent(content.Biome, content.Generator, content.Target);
    }

    /// <inheritdoc/>
    protected override void Validate(ResourceContext context, BiomeContent content)
    {
        ArgumentNullException.ThrowIfNull(context);
        foreach (HeightmapProblem problem in HeightmapRules.Check(content))
        {
            context.Error(problem.Code, problem.Message, context.Content.Element("Layers")?.Elements("Layer").ElementAtOrDefault(problem.Layer) ?? context.Content);
        }
    }
}

/// <summary>The resource plugin of the type <c>HeightmapSettings</c>: the caves.</summary>
/// <remarks>The module applies the same rules again when it loads the resources, overrides applied.</remarks>
public sealed class HeightmapSettingsPlugin : ResourcePlugin
{
    /// <summary>The diagnostic of a setting out of its range, such as the threshold of the caves.</summary>
    public const string InvalidSettings = HeightmapRules.InvalidSettings;

    /// <inheritdoc/>
    public override IReadOnlyCollection<string> ResourceTypes { get; } = ["HeightmapSettings"];

    /// <inheritdoc/>
    public override void Validate(ResourceContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        SettingsContent content = context.Parse(SettingsContent.Parser);
        GenerationChecks.Check(context, content);
        foreach (HeightmapProblem problem in HeightmapRules.Check(content))
        {
            context.Error(problem.Code, problem.Message, context.Content.Element("Caves") ?? context.Content);
        }
    }
}
