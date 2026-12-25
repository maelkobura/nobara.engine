// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Core.Resources;
using Nobara.Fluid.Schemas;

namespace Nobara.Fluid;

/// <summary>A <c>FluidReaction</c> resource, decoded once per process.</summary>
internal sealed record FluidReactionDefinition(ResourceData Resource, Schemas.FluidReaction Content)
{
    public static FluidReactionDefinition Decode(ResourceData resource) => new(resource, Schemas.FluidReaction.Parser.ParseFrom(resource.Content.Span));
}

/// <summary>The reactions of a context: those of the resources, then those that modules register until nFluid starts.</summary>
internal sealed class FluidReactionRegistry(Logger logger) : IFluidReactions
{
    private readonly Dictionary<string, FluidReaction> _byId = new(StringComparer.Ordinal);
    private FluidReaction[]? _reactions;

    public IReadOnlyList<FluidReaction> Reactions => _reactions ?? throw new InvalidOperationException("The reactions are known once nFluid has started.");

    public void Register(ModuleContext module, FluidReaction reaction)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(reaction);
        if (_reactions is not null) throw new InvalidOperationException("The reactions are fixed once nFluid has started: register them while the module initializes.");
        string prefix = module.Module.Id + ".";
        if (!reaction.Id.StartsWith(prefix, StringComparison.Ordinal) || reaction.Id.Length == prefix.Length) throw new ArgumentException($"'{reaction.Id}' does not start with the identifier of the module: write '{prefix}' then a name.", nameof(reaction));
        if (!_byId.TryAdd(reaction.Id, reaction)) throw new ArgumentException($"The reaction '{reaction.Id}' is already registered.", nameof(reaction));
    }

    /// <summary>Adds the reactions of the resources.</summary>
    /// <exception cref="FluidLoadException">A reaction cannot be loaded.</exception>
    public void Load(IReadOnlyList<FluidReactionDefinition> definitions, IFluidRegistry fluids, IBlockRegistry blocks)
    {
        var problems = new List<FluidProblem>();
        foreach ((ResourceData resource, Schemas.FluidReaction content) in definitions)
        {
            var broken = new List<FluidRuleProblem>();
            FluidReactionRules.Check(content, broken);
            problems.AddRange(broken.Select(p => new FluidProblem(resource.ObjectId, $"{p.Path}: {p.Message}", resource.Source)));
            if (broken.Count > 0) continue;
            Fluid? fluid = FindFluid(content.Fluid);
            FluidReactionResult result = Read(content.Result);
            FluidReactionResult withResult = Read(content.WithResult);
            FluidReaction? reaction = null;
            if (content.WithFluid.Length > 0)
            {
                if (FindFluid(content.WithFluid) is { } other && fluid is not null) reaction = new FluidReaction(resource.ObjectId, fluid, other) { Resource = resource, IsSource = Source(), IsAbove = IsAbove(), Priority = content.Priority, Result = result, WithResult = withResult };
            }
            else if (content.WithBlock.Length > 0)
            {
                if (FindBlock(content.WithBlock) is { } block && fluid is not null) reaction = new FluidReaction(resource.ObjectId, fluid, block) { Resource = resource, IsSource = Source(), IsAbove = IsAbove(), Priority = content.Priority, Result = result, WithResult = withResult };
            }
            else if (blocks.TryGetTag("#" + FluidReactionRules.TagName(content.WithTag), out BlockTag? tag) && fluid is not null)
            {
                // A tag to which no module contributes has no block: nothing reacts.
                reaction = new FluidReaction(resource.ObjectId, fluid, tag) { Resource = resource, IsSource = Source(), IsAbove = IsAbove(), Priority = content.Priority, Result = result, WithResult = withResult };
            }

            if (reaction is not null) _byId.Add(reaction.Id, reaction);
            continue;

            bool? Source() => content.HasSource ? content.Source : null;

            bool? IsAbove() => content.HasAbove ? content.Above : null;

            Fluid? FindFluid(string id)
            {
                if (fluids.TryGet(id, out Fluid? found)) return found;
                problems.Add(new FluidProblem(resource.ObjectId, $"no module defines the fluid '{id}'", resource.Source));
                return null;
            }

            BlockType? FindBlock(string id)
            {
                if (blocks.TryGet(id, out BlockType? found)) return found;
                problems.Add(new FluidProblem(resource.ObjectId, $"no module defines the block '{id}'", resource.Source));
                return null;
            }

            FluidReactionResult Read(ReactionResult? read)
            {
                if (read is null) return default;
                if (read.Empty) return FluidReactionResult.Empty;
                if (read.Block.Length > 0) return FindBlock(read.Block) is { } block ? FluidReactionResult.OfBlock(block.DefaultState) : default;
                return FindFluid(read.Fluid) is { } made ? FluidReactionResult.OfFluid(made, read.Source) : default;
            }
        }

        if (problems.Count > 0) throw new FluidLoadException(problems);
    }

    /// <summary>Fixes the reactions, and compiles their table. Two reactions of the same priority that claim the same contact give a warning.</summary>
    /// <exception cref="FluidLoadException">A reaction cannot happen as written.</exception>
    public ReactionTable Build(IBlockRegistry blocks)
    {
        FluidReaction[] reactions = [.. _byId.Values.OrderByDescending(r => r.Priority).ThenBy(r => r.Id, StringComparer.Ordinal)];
        var problems = new List<FluidProblem>();
        var warnings = new List<FluidProblem>();
        var table = new ReactionTable(reactions, blocks, problems, warnings);
        if (problems.Count > 0) throw new FluidLoadException(problems);
        foreach (FluidProblem warning in warnings) logger.Warning(warning.ToString());
        _reactions = reactions;
        return table;
    }
}
