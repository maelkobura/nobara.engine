// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Resources;
using Nobara.Voxel;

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
    private readonly SortedDictionary<string, BiomeSelectorRegistration> _selectors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Generator> _byId = new(StringComparer.Ordinal);
    private readonly List<StageInsertionRegistration> _insertions = [];
    private readonly List<GenerationOutput> _outputs = [];
    private readonly FeatureRegistry _features = new();
    private readonly StructureRegistry _structures;
    private Generator[]? _generators;

    public GeneratorRegistry(StructureRegistry structures) => _structures = structures;

    public IReadOnlyList<Generator> Generators => Built;

    /// <summary>Gets what enters the world with the blocks.</summary>
    public IEnumerable<GenerationOutput> Outputs => _outputs.Where(o => o.IsActive);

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

    public BiomeSelectorRegistration RegisterSelector(ModuleContext module, string name, Func<Generator, IBiomeSelector?> create)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(create);
        if (_generators is not null)
        {
            throw new InvalidOperationException($"Module '{module.Module.Id}' registers the biome selector '{name}' after the generators were built; register selectors while modules initialize.");
        }

        StageEntry.RequireName(module, name);
        if (_selectors.TryGetValue(name, out BiomeSelectorRegistration? existing) && existing.IsActive)
        {
            throw new ArgumentException($"The biome selector '{name}' is already registered.", nameof(name));
        }

        return _selectors[name] = new BiomeSelectorRegistration(module, name, create);
    }

    public StageInsertionRegistration InsertStages(ModuleContext module, Action<StageInsertions> insert)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(insert);
        if (_generators is not null)
        {
            throw new InvalidOperationException($"Module '{module.Module.Id}' inserts stages after the generators were built; insert them while modules initialize.");
        }

        var registration = new StageInsertionRegistration(module, insert);
        _insertions.Add(registration);
        return registration;
    }

    public FeatureTypeRegistration RegisterFeatureType(ModuleContext module, FeatureType type)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(type);
        if (_generators is not null)
        {
            throw new InvalidOperationException($"Module '{module.Module.Id}' registers the type of feature '{type.Name}' after the generators were built; register types while modules initialize.");
        }

        return _features.Register(module, type);
    }

    public GenerationOutput RegisterOutput<T>(ModuleContext module, GenerationData<T> data, GenerationOutputHandler<T> handler)
        where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(handler);
        if (_generators is not null)
        {
            throw new InvalidOperationException($"Module '{module.Module.Id}' registers the output of '{data}' after the generators were built; register outputs while modules initialize.");
        }

        if (ReferenceEquals(data, GenerationData.Blocks) || ReferenceEquals(data, GenerationData.Biomes) || _outputs.Exists(o => o.IsActive && ReferenceEquals(o.Data, data)))
        {
            throw new ArgumentException($"'{data}' already enters the world.", nameof(data));
        }

        var output = new GenerationOutput<T>(module, data, handler);
        _outputs.Add(output);
        return output;
    }

    /// <summary>Builds the generators, once every module has registered its types.</summary>
    /// <exception cref="WorldLoadException">A generator, or a resource that names one, cannot be loaded.</exception>
    public void Build(ModuleContext context, IReadOnlyList<GeneratorDefinition> definitions, IReadOnlyList<FeatureDefinition> features, IReadOnlyList<StructureDefinition> structures, IBiomeRegistry biomes, IBlockRegistry blocks, IMultiBlockRegistry multiBlocks, IChunkSerialization serialization)
    {
        var problems = new List<WorldProblem>();
        GeneratorDefinition[] sorted = [.. definitions.OrderBy(d => d.Resource.ObjectId, StringComparer.Ordinal)];
        var byId = sorted.ToDictionary(d => d.Resource.ObjectId, StringComparer.Ordinal);
        Dictionary<string, List<GeneratorBiome>> parameters = ReadParameters(byId, biomes, problems);
        Dictionary<string, IGeneratorSettings> settings = ReadSettings(byId, problems);

        _features.Build(context, features, biomes, blocks, multiBlocks, problems);
        _structures.Build(context, structures, biomes, blocks, multiBlocks, serialization, problems);
        foreach ((ResourceData resource, IEnumerable<string> named) in features.Select(f => (f.Resource, (IEnumerable<string>)f.Content.Generator)).Concat(structures.Select(s => (s.Resource, (IEnumerable<string>)s.Content.Generator))))
        {
            foreach (string id in named.Where(g => !byId.ContainsKey(g)))
            {
                problems.Add(new WorldProblem(resource.ObjectId, $"it names the generator '{id}', which does not exist", resource.Source));
            }
        }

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
                CheckMissing(context, resource, "type of generator", content.Type, problems);
            }

            string selectorType = content.Selector is { Type.Length: > 0 } named ? named.Type : BiomeSelectorSettings.DefaultType;
            BiomeSelectorRegistration? selector = null;
            if (broken.Count == 0 && content.Selector is not null && !(_selectors.TryGetValue(selectorType, out selector) && selector.IsActive))
            {
                CheckMissing(context, resource, "biome selector", selectorType, problems);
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
                selector,
                settings.GetValueOrDefault(resource.ObjectId),
                [.. own.OrderBy(b => b.Parameters.ObjectId, StringComparer.Ordinal)]);
            if (generator.Biomes.Length > 0)
            {
                CheckTargets(context, _types[content.Type].Module, generator, problems);
            }

            if (problems.Count == before) AddSelector(context, generator, selector, problems);

            // Without a selector, no biome is known at any place.
            generator.SetFeatures([.. _features.Features.Where(f => f.GrowsEverywhereIn(generator) || (generator.BiomeSelector is not null && f.GrowsIn(generator)))]);
            generator.SetStructures([.. _structures.Structures.Where(s => s.IsPlacedIn(generator))]);
            AddStages(context, generator, problems);

            // Copied now: a resource reloaded later does not change a generator.
            if (generator is { IsAvailable: true, Module: { } owner }) generator.SetResources(SettingsRecords.Collect(generator, owner.Resources.Find));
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

    // What a module that its error policy turned off provides is not a mistake of the resource.
    internal static void CheckMissing(ModuleContext context, ResourceData resource, string kind, string name, List<WorldProblem> problems)
    {
        ModuleInfo? off = context.ContextModules.FirstOrDefault(m => name.StartsWith(m.Id + ".", StringComparison.Ordinal) && !context.IsModuleActive(m.Id));
        if (off is not null)
        {
            context.Logger.Warning($"'{resource.ObjectId}' is not available: the module '{off.Id}', which provides its {kind} '{name}', is off.");
            return;
        }

        problems.Add(new WorldProblem(resource.ObjectId, $"no active module registers the {kind} '{name}'", resource.Source));
    }

    // Without a biome to choose, the generator goes on and chooses none.
    private static void AddSelector(ModuleContext context, Generator generator, BiomeSelectorRegistration? registration, List<WorldProblem> problems)
    {
        if (!generator.IsAvailable || registration is null) return;
        try
        {
            if (generator.Biomes.Length > 0 && registration.Create(generator) is { } selector) generator.SetSelector(selector);
            else context.Logger.Warning($"'{generator.ObjectId}' has a biome selector, and no biome has a place on its axes: the generator chooses none.");
        }
        catch (ArgumentException exception)
        {
            problems.Add(new WorldProblem(generator.ObjectId, exception.Message, generator.Resource.Source));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            problems.Add(new WorldProblem(generator.ObjectId, $"its biome selector could not be created: {exception.Message}", generator.Resource.Source));
        }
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

    // The names of the stages are known here; the stages themselves are created for each dimension.
    private void AddStages(ModuleContext context, Generator generator, List<WorldProblem> problems)
    {
        if (!generator.IsAvailable || _types[generator.TypeName].Type.DeclareStages is not { } declare)
        {
            return;
        }

        var stages = new StageList(_types[generator.TypeName].Module, generator, _features.IsMultiBlock);
        var insertions = new List<StageInsertion>();
        var messages = new List<string>();
        Declare(() => declare(stages));
        foreach (StageInsertionRegistration registration in _insertions.Where(r => r.IsActive && r.Module.IsModuleActive(r.Module.Module.Id)))
        {
            Declare(() => registration.Insert(new StageInsertions(registration.Module, stages, insertions)));
        }

        ImmutableArray<StageEntry> ordered = messages.Count == 0 ? StageOrder.Resolve(stages, insertions, messages) : [];
        problems.AddRange(messages.Select(m => new WorldProblem(generator.ObjectId, m, generator.Resource.Source)));
        if (messages.Count > 0)
        {
            return;
        }

        foreach (string name in generator.DisabledStages.Where(n => !ordered.Any(s => string.Equals(s.Name, n, StringComparison.Ordinal))))
        {
            // The stage of a module that is not there, such as a mod that was removed, needs no turning off.
            if (context.ContextModules.Any(m => name.StartsWith(m.Id + ".", StringComparison.Ordinal) && context.IsModuleActive(m.Id)))
            {
                problems.Add(new WorldProblem(generator.ObjectId, $"it turns off the stage '{name}', which it does not have", generator.Resource.Source));
            }
            else
            {
                context.Logger.Warning($"'{generator.ObjectId}' turns off the stage '{name}', whose module is not active.");
            }
        }

        generator.SetStages(ordered);
        if (stages.Structures is { } built)
        {
            generator.SetPlacedStructures(built.Stage, built.Placed);
        }
        else if (generator.Structures.FirstOrDefault(s => s.IsEverywhereIn(generator)) is { } structure)
        {
            context.Logger.Warning($"'{structure}' names '{generator}', whose type '{generator.TypeName}' has no stage for structures: it places none.");
        }

        if (stages.Features is { } placed)
        {
            generator.SetPlacedFeatures(placed.Stage, placed.Placed);
        }
        else if (generator.Features.FirstOrDefault(f => f.GrowsEverywhereIn(generator)) is { } feature)
        {
            context.Logger.Warning($"'{feature}' names '{generator}', whose type '{generator.TypeName}' has no stage for features: it places none.");
        }

        void Declare(Action action)
        {
            try
            {
                action();
            }
            catch (ArgumentException exception)
            {
                messages.Add(exception.Message);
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

            foreach (IBiomeParameters parameters in Read(() => read(registration.Module.Resources), problems))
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

            foreach (IGeneratorSettings settings in Read(() => read(registration.Module.Resources), problems).OrderBy(s => s.ObjectId, StringComparer.Ordinal))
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
    internal static IReadOnlyList<T> Read<T>(Func<IReadOnlyList<T>> read, List<WorldProblem> problems)
    {
        try
        {
            return read();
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
