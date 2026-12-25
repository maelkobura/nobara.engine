// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Resources;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>A <c>Feature</c> resource, decoded once per process.</summary>
internal sealed record FeatureDefinition(ResourceData Resource, Schemas.Feature Content)
{
    public static FeatureDefinition Decode(ResourceData resource) => new(resource, Schemas.Feature.Parser.ParseFrom(resource.Content.Span));
}

/// <summary>The types of feature that modules register, and the features built with them.</summary>
internal sealed class FeatureRegistry
{
    // Sorted: what is read from it must not depend on the order of registration.
    private readonly SortedDictionary<string, FeatureTypeRegistration> _types = new(StringComparer.Ordinal);

    /// <summary>Gets the features, in the order in which they win over each other: by priority, then by identifier.</summary>
    public ImmutableArray<Feature> Features { get; private set; } = [];

    /// <summary>Gets whether each state is a cell of a block that occupies several.</summary>
    public bool[] IsMultiBlock { get; private set; } = [];

    public FeatureTypeRegistration Register(ModuleContext module, FeatureType type)
    {
        StageEntry.RequireName(module, type.Name);
        if (_types.TryGetValue(type.Name, out FeatureTypeRegistration? existing) && existing.IsActive)
        {
            throw new ArgumentException($"The type of feature '{type.Name}' is already registered.", nameof(type));
        }

        return _types[type.Name] = new FeatureTypeRegistration(module, type);
    }

    /// <summary>Builds the features, before the generators that place them.</summary>
    /// <param name="context">The context of nWorld.</param>
    /// <param name="definitions">The resources.</param>
    /// <param name="biomes">The biomes.</param>
    /// <param name="blocks">The blocks.</param>
    /// <param name="multiBlocks">The cells of the blocks that occupy several.</param>
    /// <param name="problems">Receives what is wrong.</param>
    public void Build(ModuleContext context, IReadOnlyList<FeatureDefinition> definitions, IBiomeRegistry biomes, IBlockRegistry blocks, IMultiBlockRegistry multiBlocks, List<WorldProblem> problems)
    {
        IsMultiBlock = [.. Enumerable.Range(0, blocks.StateCount).Select(s => multiBlocks.IsMultiBlock((uint)s))];
        FeatureDefinition[] sorted = [.. definitions.OrderBy(d => d.Resource.ObjectId, StringComparer.Ordinal)];
        Dictionary<string, IFeatureSettings> settings = ReadSettings(sorted, problems);
        var features = new List<Feature>(sorted.Length);
        foreach ((ResourceData resource, Schemas.Feature content) in sorted)
        {
            int before = problems.Count;
            var broken = new List<WorldRuleProblem>();
            WorldRules.CheckFeature(content, broken);
            foreach (WorldRuleProblem problem in broken) Report(problem.Message);
            if (broken.Count > 0) continue;

            FeatureTypeRegistration? registration = null;
            if (content.Custom is { } custom && !(_types.TryGetValue(custom.Type, out registration) && registration.IsActive))
            {
                GeneratorRegistry.CheckMissing(context, resource, "type of feature", custom.Type, problems);
                continue;
            }

            foreach (string id in BlocksOf(content).Where(b => !blocks.TryGet(b, out _))) Report($"it names the block '{id}', which does not exist");
            foreach (string id in content.Biome.Where(b => !biomes.TryGet(b, out _))) Report($"it names the biome '{id}', which does not exist");
            if (problems.Count > before) continue;

            var tags = new SortedDictionary<string, ImmutableArray<string>>(StringComparer.Ordinal);
            bool[]? support = content.Placement.Support.Count > 0 ? States(content.Placement.Support) : null;
            bool[] replace = content.Placement.Replace.Count > 0 ? States(content.Placement.Replace) : [.. Enumerable.Range(0, blocks.StateCount).Select(s => s == 0)];

            // On the surface, nothing grows over a hole that a stage dug after the heights were found.
            if (content.Placement.Place == Schemas.FeaturePlace.Surface) support ??= [.. Enumerable.Range(0, blocks.StateCount).Select(s => s != 0)];
            bool[] places = new bool[biomes.Biomes.Count];
            foreach (string id in content.Biome) places[biomes.Get(id).Index] = true;
            foreach (string id in content.BiomeTag)
            {
                if (!biomes.TryGetTag(id, out BiomeTag? tag))
                {
                    context.Logger.Warning($"'{resource.ObjectId}' names the tag of biomes '{id}', which has no member.");
                    continue;
                }

                foreach (Biome biome in tag.Members) places[biome.Index] = true;
                tags[tag.Id] = [.. tag.Members.Select(b => b.ObjectId)];
            }

            if (CreateShape(resource, content, registration, settings.GetValueOrDefault(resource.ObjectId)) is not { } shape) continue;
            features.Add(new Feature(resource, content, registration, settings.GetValueOrDefault(resource.ObjectId), shape)
            {
                Support = support,
                Replace = replace,
                Biomes = places,
                Tags = [.. tags.Select(t => (t.Key, t.Value))],
            });

            void Report(string message) => problems.Add(new WorldProblem(resource.ObjectId, message, resource.Source));

            bool[] States(IEnumerable<Schemas.FeatureBlocks> filters)
            {
                bool[] states = new bool[blocks.StateCount];
                foreach (Schemas.FeatureBlocks filter in filters)
                {
                    if (filter.Block.Length > 0)
                    {
                        Add(blocks.Get(filter.Block));
                    }
                    else if (blocks.TryGetTag(filter.Tag, out BlockTag? tag))
                    {
                        foreach (BlockType member in tag.Members) Add(member);
                        tags[tag.Id] = [.. tag.Members.Select(b => b.ObjectId).Order(StringComparer.Ordinal)];
                    }
                    else
                    {
                        context.Logger.Warning($"'{resource.ObjectId}' names the tag of blocks '{filter.Tag}', which has no member.");
                    }
                }

                return states;

                void Add(BlockType type) => states.AsSpan((int)type.FirstState, type.StateCount).Fill(true);
            }

            IFeatureShape? CreateShape(ResourceData resource, Schemas.Feature content, FeatureTypeRegistration? registration, IFeatureSettings? settings)
            {
                var shapeContext = new FeatureShapeContext(resource, settings, blocks, multiBlocks);
                try
                {
                    IFeatureShape shape = content.ShapeCase switch
                    {
                        Schemas.Feature.ShapeOneofCase.Tree => new TreeShape(content.Tree, blocks),
                        Schemas.Feature.ShapeOneofCase.Vein => new EllipsoidShape(content.Vein, blocks),
                        Schemas.Feature.ShapeOneofCase.Boulder => new EllipsoidShape(content.Boulder, blocks),
                        Schemas.Feature.ShapeOneofCase.Plant => new PlantShape(content.Plant, shapeContext),
                        _ => registration!.Type.Create(shapeContext) ?? throw new InvalidOperationException("Its type returned no shape."),
                    };
                    if (shape.Extent.IsValid) return shape;
                    Report($"its extent, {shape.Extent}, is not from 0 to {FeatureExtent.Max} blocks in each direction");
                }
                catch (ArgumentException exception)
                {
                    Report(exception.Message);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    Report($"its shape could not be created: {exception.Message}");
                }

                return null;
            }
        }

        Features = [.. features.OrderByDescending(f => f.Priority).ThenBy(f => f.ObjectId, StringComparer.Ordinal)];
    }

    private static IEnumerable<string> BlocksOf(Schemas.Feature content)
    {
        string[] own = content.ShapeCase switch
        {
            Schemas.Feature.ShapeOneofCase.Tree => [content.Tree.Log, content.Tree.Leaves],
            Schemas.Feature.ShapeOneofCase.Vein => [content.Vein.Block],
            Schemas.Feature.ShapeOneofCase.Boulder => [content.Boulder.Block],
            Schemas.Feature.ShapeOneofCase.Plant => [content.Plant.Block],
            _ => [],
        };
        return own.Concat(content.Placement.Support.Concat(content.Placement.Replace).Select(f => f.Block)).Where(b => b.Length > 0);
    }

    private Dictionary<string, IFeatureSettings> ReadSettings(FeatureDefinition[] definitions, List<WorldProblem> problems)
    {
        var types = definitions.ToDictionary(d => d.Resource.ObjectId, d => d.Content.Custom?.Type, StringComparer.Ordinal);
        var result = new Dictionary<string, IFeatureSettings>(StringComparer.Ordinal);
        foreach (FeatureTypeRegistration registration in _types.Values)
        {
            if (!registration.IsActive || registration.Type.ReadSettings is not { } read) continue;
            ModuleResources resources = registration.Module.Resources;
            foreach (IFeatureSettings settings in GeneratorRegistry.Read(() => read(resources), problems).OrderBy(s => s.ObjectId, StringComparer.Ordinal))
            {
                if (!types.TryGetValue(settings.FeatureId, out string? type))
                {
                    Report($"it names the feature '{settings.FeatureId}', which does not exist");
                }
                else if (type is null || !ReadsSettings(type, registration.Type.SettingsType!))
                {
                    Report($"it names '{settings.FeatureId}', whose type does not read resources of type '{registration.Type.SettingsType}'");
                }
                else if (string.Equals(type, registration.Type.Name, StringComparison.Ordinal) && !result.TryAdd(settings.FeatureId, settings))
                {
                    Report($"'{settings.FeatureId}' already has the settings '{result[settings.FeatureId].ObjectId}'; change them with an override");
                }

                void Report(string message)
                {
                    var problem = new WorldProblem(settings.ObjectId, message, resources.Find(settings.ObjectId)?.Source ?? default);
                    if (!problems.Contains(problem)) problems.Add(problem);
                }
            }
        }

        return result;
    }

    // Several types of a module may read the same resource type. A type that is not there is reported with its feature.
    private bool ReadsSettings(string type, string resourceType) =>
        !_types.TryGetValue(type, out FeatureTypeRegistration? registration) || string.Equals(registration.Type.SettingsType, resourceType, StringComparison.Ordinal);
}
