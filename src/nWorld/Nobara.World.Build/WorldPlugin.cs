// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.ResourceCompiler.Plugins;
using BiomeContent = Nobara.World.Schemas.Biome;
using FeatureContent = Nobara.World.Schemas.Feature;
using GeneratorContent = Nobara.World.Schemas.Generator;
using StructureContent = Nobara.World.Schemas.Structure;

[assembly: ResourcePlugin(typeof(Nobara.World.Build.WorldPlugin))]

namespace Nobara.World.Build;

/// <summary>
/// The resource plugin of the types <c>Biome</c>, <c>Generator</c>, and
/// <c>Feature</c>: the rules that their schemas cannot declare.
/// </summary>
/// <remarks>nWorld applies the same rules again when it loads the resources, overrides applied.</remarks>
public sealed class WorldPlugin : ResourcePlugin
{
    /// <summary>The diagnostic of a <c>&lt;Noise&gt;</c> with a setting out of its range.</summary>
    public const string InvalidNoise = WorldRules.InvalidNoise;

    /// <summary>The diagnostic of a tint: not a color, or two for the same block.</summary>
    public const string InvalidTint = WorldRules.InvalidTint;

    /// <summary>The diagnostic of a <c>&lt;Band&gt;</c> that holds no block.</summary>
    public const string InvalidBand = WorldRules.InvalidBand;

    /// <summary>The diagnostic of the name of a type of generator, a selector, or a stage.</summary>
    public const string InvalidName = WorldRules.InvalidName;

    /// <summary>The diagnostic of an axis of a <c>&lt;Selector&gt;</c>.</summary>
    public const string InvalidSelector = WorldRules.InvalidSelector;

    /// <summary>The diagnostic of what a <c>Feature</c> places.</summary>
    public const string InvalidFeature = WorldRules.InvalidFeature;

    /// <summary>The diagnostic of the <c>&lt;Placement&gt;</c> of a <c>Feature</c> or of a <c>Structure</c>.</summary>
    public const string InvalidPlacement = WorldRules.InvalidPlacement;

    /// <summary>The diagnostic of a <c>Feature</c> or a <c>Structure</c> that names neither a biome nor a generator, or a tag that is not valid.</summary>
    public const string MissingPlace = WorldRules.MissingPlace;

    /// <summary>The diagnostic of the height or of the pieces of a <c>Structure</c>.</summary>
    public const string InvalidStructure = WorldRules.InvalidStructure;

    /// <inheritdoc/>
    public override IReadOnlyCollection<string> ResourceTypes { get; } = ["Biome", "Generator", "Feature", "Structure"];

    /// <inheritdoc/>
    public override void Validate(ResourceContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var problems = new List<WorldRuleProblem>();
        if (string.Equals(context.Message.Name, "Biome", StringComparison.Ordinal))
        {
            WorldRules.CheckBiome(context.Parse(BiomeContent.Parser), problems);
        }
        else if (string.Equals(context.Message.Name, "Feature", StringComparison.Ordinal))
        {
            WorldRules.CheckFeature(context.Parse(FeatureContent.Parser), problems);
        }
        else if (string.Equals(context.Message.Name, "Structure", StringComparison.Ordinal))
        {
            WorldRules.CheckStructure(context.Parse(StructureContent.Parser), problems);
        }
        else
        {
            WorldRules.CheckGenerator(context.Parse(GeneratorContent.Parser), problems);
        }

        GenerationChecks.Report(context, problems);
    }
}
