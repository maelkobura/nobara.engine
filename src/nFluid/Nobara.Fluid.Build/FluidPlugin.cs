// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Xml.Linq;
using Nobara.ResourceCompiler.Plugins;
using FluidContent = Nobara.Fluid.Schemas.Fluid;

[assembly: ResourcePlugin(typeof(Nobara.Fluid.Build.FluidPlugin))]

namespace Nobara.Fluid.Build;

/// <summary>The resource plugin of the type <c>Fluid</c>: the rules that its schema cannot declare.</summary>
/// <remarks>nFluid applies the same rules again when it loads the resources, overrides applied.</remarks>
public sealed class FluidPlugin : ResourcePlugin
{
    /// <summary>The diagnostic of a color that is not one.</summary>
    public const string InvalidColor = FluidRules.InvalidColor;

    /// <summary>The diagnostic of a flow distance, or of the forming of sources, in a fluid whose mode is not <c>Levels</c>.</summary>
    public const string DistanceWithoutLevels = FluidRules.LevelsOnly;

    /// <summary>The diagnostic of a density or a fog distance that is not above 0.</summary>
    public const string OutOfRange = FluidRules.OutOfRange;

    /// <inheritdoc/>
    public override IReadOnlyCollection<string> ResourceTypes { get; } = ["Fluid"];

    /// <inheritdoc/>
    public override void Validate(ResourceContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var problems = new List<FluidRuleProblem>();
        FluidRules.Check(context.Parse(FluidContent.Parser), problems);
        foreach (FluidRuleProblem problem in problems)
        {
            context.Error(problem.Code, problem.Message, Find(context.Content, problem.Path));
        }
    }

    // The element or the attribute of a path, or the closest element that exists.
    private static XObject Find(XElement content, string path)
    {
        XElement current = content;
        foreach (string name in path.Split('/'))
        {
            if (current.Element(name) is { } child)
            {
                current = child;
            }
            else
            {
                return (XObject?)current.Attribute(char.ToLowerInvariant(name[0]) + name[1..]) ?? current;
            }
        }

        return current;
    }
}
