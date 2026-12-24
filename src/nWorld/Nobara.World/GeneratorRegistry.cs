// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Resources;

namespace Nobara.World;

/// <summary>A <c>Generator</c> resource, decoded once per process.</summary>
internal sealed record GeneratorDefinition(ResourceData Resource, Schemas.Generator Content)
{
    public static GeneratorDefinition Decode(ResourceData resource) => new(resource, Schemas.Generator.Parser.ParseFrom(resource.Content.Span));
}

/// <summary>The types of generator and the generators of a server.</summary>
internal sealed class GeneratorRegistry : IGeneratorRegistry
{
    // Sorted: what is read from it must not depend on the order of registration.
    private readonly SortedDictionary<string, GeneratorTypeRegistration> _types = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Generator> _byId = new(StringComparer.Ordinal);
    private Generator[]? _generators;

    public IReadOnlyList<Generator> Generators => Built;

    private Generator[] Built => _generators ?? throw new InvalidOperationException("The generators are built when nWorld starts; a module that depends on nobara.world reads them from its own start on.");

    public Generator Get(string objectId) =>
        TryGet(objectId, out Generator? generator) ? generator : throw new KeyNotFoundException($"No generator has the identifier '{objectId}'.");

    public bool TryGet(string objectId, [NotNullWhen(true)] out Generator? generator)
    {
        ArgumentNullException.ThrowIfNull(objectId);
        _ = Built;
        return _byId.TryGetValue(objectId, out generator);
    }

    public GeneratorTypeRegistration RegisterType(ModuleContext module, GeneratorType type)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(type);
        if (_generators is not null)
        {
            throw new InvalidOperationException($"Module '{module.Module.Id}' registers the type of generator '{type.Name}' after the generators were built; register types while modules initialize.");
        }

        string prefix = module.Module.Id + ".";
        if (!type.Name.StartsWith(prefix, StringComparison.Ordinal) || !type.Name[prefix.Length..].Split('.').All(WorldRules.IsSimpleName))
        {
            throw new ArgumentException($"The type of generator '{type.Name}' of module '{module.Module.Id}' must be named '{prefix}' followed by lowercase letters, digits, and underscores.", nameof(type));
        }

        // A withdrawn type may be registered again until the generators are built.
        if (_types.TryGetValue(type.Name, out GeneratorTypeRegistration? existing) && existing.IsActive)
        {
            throw new ArgumentException($"The type of generator '{type.Name}' is already registered.", nameof(type));
        }

        return _types[type.Name] = new GeneratorTypeRegistration(module, type);
    }

    /// <summary>Builds the generators, once every module has registered its types.</summary>
    /// <exception cref="WorldLoadException">A generator, or a resource that names one, cannot be loaded.</exception>
    public void Build(ModuleContext context, IReadOnlyList<GeneratorDefinition> definitions, IBiomeRegistry biomes, IBlockRegistry blocks)
    {
        var problems = new List<WorldProblem>();
        GeneratorDefinition[] sorted = [.. definitions.OrderBy(d => d.Resource.ObjectId, StringComparer.Ordinal)];
        var byId = sorted.ToDictionary(d => d.Resource.ObjectId, StringComparer.Ordinal);
        Dictionary<string, List<GeneratorBiome>> parameters = ReadParameters(byId, biomes, problems);
        Dictionary<string, IGeneratorSettings> settings = ReadSettings(byId, problems);

        var generators = new List<Generator>(sorted.Length);
        foreach ((ResourceData resource, Schemas.Generator content) in sorted)
        {
            int before = problems.Count;
            var broken = new List<WorldRuleProblem>();
            WorldRules.CheckGenerator(content, broken);
            problems.AddRange(broken.Select(p => new WorldProblem(resource.ObjectId, p.Message, resource.Source)));
            BlockType? fill = null;
            if (content.Fill.Length > 0 && !blocks.TryGet(content.Fill, out fill))
            {
                problems.Add(new WorldProblem(resource.ObjectId, $"it fills the blocks under its band with '{content.Fill}', which does not exist", resource.Source));
            }

            if (broken.Count == 0 && !(_types.TryGetValue(content.Type, out GeneratorTypeRegistration? type) && type.IsActive))
            {
                CheckMissingType(context, resource, content.Type, problems);
            }

            if (problems.Count > before)
            {
                continue;
            }

            List<GeneratorBiome> own = parameters.GetValueOrDefault(resource.ObjectId) ?? [];
            var generator = new Generator(
                generators.Count,
                resource,
                content,
                fill,
                _types.GetValueOrDefault(content.Type),
                settings.GetValueOrDefault(resource.ObjectId),
                [.. own.OrderBy(b => b.Parameters.ObjectId, StringComparer.Ordinal)]);
            if (generator.Biomes.Length > 0)
            {
                CheckTargets(context, _types[content.Type].Module, generator, problems);
            }

            generators.Add(generator);
        }

        if (problems.Count > 0)
        {
            throw new WorldLoadException(problems);
        }

        foreach (Generator generator in generators)
        {
            _byId.Add(generator.ObjectId, generator);
        }

        _generators = [.. generators];
    }

    // The type of a module that its error policy turned off is not a mistake of the resource.
    private static void CheckMissingType(ModuleContext context, ResourceData resource, string type, List<WorldProblem> problems)
    {
        ModuleInfo? off = context.ContextModules.FirstOrDefault(m => type.StartsWith(m.Id + ".", StringComparison.Ordinal) && !context.IsModuleActive(m.Id));
        if (off is not null)
        {
            context.Logger.Warning($"'{resource.ObjectId}' is not available: the module '{off.Id}', which provides its type '{type}', is off.");
            return;
        }

        problems.Add(new WorldProblem(resource.ObjectId, $"no active module registers the type of generator '{type}'", resource.Source));
    }

    // The owner is the module of the type: nWorld itself may not read the resources of that module.
    private static void CheckTargets(ModuleContext context, ModuleContext owner, Generator generator, List<WorldProblem> problems)
    {
        var targets = new Dictionary<BiomeTarget, GeneratorBiome>();
        foreach (GeneratorBiome biome in generator.Biomes)
        {
            foreach (AxisRange axis in biome.Parameters.Target.Axes)
            {
                if (generator.Selector is null || !generator.Selector.Axes.Any(a => string.Equals(a.Name, axis.Axis, StringComparison.Ordinal)))
                {
                    problems.Add(new WorldProblem(biome.Parameters.ObjectId, $"it aims at the axis '{axis.Axis}', which '{generator.ObjectId}' does not have", SourceOf(owner, biome.Parameters.ObjectId)));
                }
            }

            // Two modules that do not know each other may choose the same place: the game still starts.
            if (biome.Parameters.Target != BiomeTarget.Empty && !targets.TryAdd(biome.Parameters.Target, biome))
            {
                context.Logger.Warning($"'{targets[biome.Parameters.Target].Parameters.ObjectId}' and '{biome.Parameters.ObjectId}' have the same place in '{generator.ObjectId}' ({biome.Parameters.Target}): the first one hides the other.");
            }
        }
    }

    private static SourcePosition SourceOf(ModuleContext module, string objectId) => module.Resources.Find(objectId)?.Source ?? default;

    private Dictionary<string, List<GeneratorBiome>> ReadParameters(Dictionary<string, GeneratorDefinition> generators, IBiomeRegistry biomes, List<WorldProblem> problems)
    {
        var result = new Dictionary<string, List<GeneratorBiome>>(StringComparer.Ordinal);
        foreach (GeneratorTypeRegistration registration in _types.Values)
        {
            if (!registration.IsActive || registration.Type.ReadBiomeParameters is not { } read)
            {
                continue;
            }

            foreach (IBiomeParameters parameters in Read(registration, read, problems))
            {
                bool known = CheckGenerator(registration, registration.Type.BiomeParametersType!, parameters.ObjectId, parameters.GeneratorId, generators, problems);
                if (!biomes.TryGet(parameters.BiomeId, out Biome? biome))
                {
                    problems.Add(new WorldProblem(parameters.ObjectId, $"it names the biome '{parameters.BiomeId}', which does not exist", SourceOf(registration.Module, parameters.ObjectId)));
                }
                else if (known && string.Equals(generators[parameters.GeneratorId].Content.Type, registration.Type.Name, StringComparison.Ordinal))
                {
                    if (!result.TryGetValue(parameters.GeneratorId, out List<GeneratorBiome>? own))
                    {
                        result[parameters.GeneratorId] = own = [];
                    }

                    own.Add(new GeneratorBiome(biome, parameters));
                }
            }
        }

        return result;
    }

    private Dictionary<string, IGeneratorSettings> ReadSettings(Dictionary<string, GeneratorDefinition> generators, List<WorldProblem> problems)
    {
        var result = new Dictionary<string, IGeneratorSettings>(StringComparer.Ordinal);
        foreach (GeneratorTypeRegistration registration in _types.Values)
        {
            if (!registration.IsActive || registration.Type.ReadSettings is not { } read)
            {
                continue;
            }

            foreach (IGeneratorSettings settings in Read(registration, read, problems).OrderBy(s => s.ObjectId, StringComparer.Ordinal))
            {
                if (CheckGenerator(registration, registration.Type.SettingsType!, settings.ObjectId, settings.GeneratorId, generators, problems)
                    && string.Equals(generators[settings.GeneratorId].Content.Type, registration.Type.Name, StringComparison.Ordinal)
                    && !result.TryAdd(settings.GeneratorId, settings))
                {
                    problems.Add(new WorldProblem(settings.ObjectId, $"'{settings.GeneratorId}' already has the settings '{result[settings.GeneratorId].ObjectId}'; change them with an override", SourceOf(registration.Module, settings.ObjectId)));
                }
            }
        }

        return result;
    }

    // The resources are decoded here: a decoder that refuses one names it.
    private static IReadOnlyList<T> Read<T>(GeneratorTypeRegistration registration, Func<ModuleResources, IReadOnlyList<T>> read, List<WorldProblem> problems)
    {
        try
        {
            return read(registration.Module.Resources);
        }
        catch (WorldLoadException exception)
        {
            problems.AddRange(exception.Problems.Where(p => !problems.Contains(p)));
            return [];
        }
    }

    // Whether the generator exists and a type that reads the resource provides it.
    // Several types of a module may read the same resource type.
    private bool CheckGenerator(GeneratorTypeRegistration registration, string resourceType, string objectId, string generatorId, Dictionary<string, GeneratorDefinition> generators, List<WorldProblem> problems)
    {
        if (!generators.TryGetValue(generatorId, out GeneratorDefinition? generator))
        {
            AddOnce($"it names the generator '{generatorId}', which does not exist");
            return false;
        }

        if (_types.TryGetValue(generator.Content.Type, out GeneratorTypeRegistration? type)
            && !string.Equals(type.Type.BiomeParametersType, resourceType, StringComparison.Ordinal)
            && !string.Equals(type.Type.SettingsType, resourceType, StringComparison.Ordinal))
        {
            AddOnce($"it names '{generatorId}', whose type '{generator.Content.Type}' does not read resources of type '{resourceType}'");
            return false;
        }

        return true;

        void AddOnce(string message)
        {
            var problem = new WorldProblem(objectId, message, SourceOf(registration.Module, objectId));
            if (!problems.Contains(problem))
            {
                problems.Add(problem);
            }
        }
    }
}
