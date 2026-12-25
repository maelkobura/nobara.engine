// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Xml.Linq;
using Nobara.ResourceCompiler.Plugins;
using FluidContent = Nobara.Fluid.Schemas.Fluid;
using ReactionContent = Nobara.Fluid.Schemas.FluidReaction;

[assembly: ResourcePlugin(typeof(Nobara.Fluid.Build.FluidPlugin))]
[assembly: ResourcePlugin(typeof(Nobara.Fluid.Build.FluidReactionPlugin))]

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
        Report(context, problems);
    }

    internal static void Report(ResourceContext context, List<FluidRuleProblem> problems)
    {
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

/// <summary>The resource plugin of the type <c>FluidReaction</c>: its partner, its results, and the reactions that claim the same contact.</summary>
/// <remarks>nFluid applies the same rules again when it loads the resources, overrides applied.</remarks>
public sealed class FluidReactionPlugin : ResourcePlugin
{
    /// <summary>The diagnostic of a reaction without a partner, with several, or with one that is not allowed.</summary>
    public const string InvalidPartner = FluidReactionRules.InvalidPartner;

    /// <summary>The diagnostic of a result that is not a block, a fluid, or nothing, or of a reaction without a result.</summary>
    public const string InvalidResult = FluidReactionRules.InvalidResult;

    /// <summary>The warning about two reactions of the same priority for the same contact, which the first identifier wins.</summary>
    public const string SameContact = FluidReactionRules.SameContact;

    /// <inheritdoc/>
    public override IReadOnlyCollection<string> ResourceTypes { get; } = ["FluidReaction"];

    /// <inheritdoc/>
    public override void Validate(ResourceContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var problems = new List<FluidRuleProblem>();
        FluidReactionRules.Check(context.Parse(ReactionContent.Parser), problems);
        FluidPlugin.Report(context, problems);
    }

    /// <inheritdoc/>
    /// <remarks>An override may change a priority: the reactions that have one are checked when the game loads.</remarks>
    public override void ValidateTogether(ResourceSetContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        (SetResource Resource, ReactionContent Content)[] reactions = [.. context.OfType("FluidReaction").Where(r => !r.IsOverridden).Select(r => (r, r.Parse(ReactionContent.Parser)))];
        for (int i = 0; i < reactions.Length; i++)
        {
            for (int j = i + 1; j < reactions.Length; j++)
            {
                (SetResource first, SetResource second) = (reactions[i].Resource, reactions[j].Resource);
                if ((!first.IsOwn && !second.IsOwn) || !FluidReactionRules.Overlap(reactions[i].Content, reactions[j].Content)) continue;
                (SetResource at, SetResource other) = second.IsOwn ? (second, first) : (first, second);
                SetResource winner = string.CompareOrdinal(at.ObjectId, other.ObjectId) < 0 ? at : other;
                context.Warning(SameContact, $"'{at}' and '{other}' claim the same contact with the same priority: '{winner}' wins, by its identifier; give one of them a higher <Priority>", at);
            }
        }
    }
}
