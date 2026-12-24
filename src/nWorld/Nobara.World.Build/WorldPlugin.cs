// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.ResourceCompiler.Plugins;
using BiomeContent = Nobara.World.Schemas.Biome;
using GeneratorContent = Nobara.World.Schemas.Generator;

[assembly: ResourcePlugin(typeof(Nobara.World.Build.WorldPlugin))]

namespace Nobara.World.Build;

/// <summary>
/// The resource plugin of the types <c>Biome</c> and <c>Generator</c>: the
/// rules that their schemas cannot declare.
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

    /// <inheritdoc/>
    public override IReadOnlyCollection<string> ResourceTypes { get; } = ["Biome", "Generator"];

    /// <inheritdoc/>
    public override void Validate(ResourceContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var problems = new List<WorldRuleProblem>();
        if (string.Equals(context.Message.Name, "Biome", StringComparison.Ordinal))
        {
            WorldRules.CheckBiome(context.Parse(BiomeContent.Parser), problems);
        }
        else
        {
            WorldRules.CheckGenerator(context.Parse(GeneratorContent.Parser), problems);
        }

        GenerationChecks.Report(context, problems);
    }
}
