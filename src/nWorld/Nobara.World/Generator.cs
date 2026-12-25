// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Resources;

namespace Nobara.World;

/// <summary>An axis on which a selector places the biomes of a generator.</summary>
/// <param name="Name">The name: <c>temperature</c>.</param>
/// <param name="Noise">The noise that gives the value at a position, whatever its height, or <see langword="null"/> for the depth.</param>
/// <param name="Weight">What a distance of 1 on the axis counts for, for a selector that measures distances.</param>
/// <param name="DepthFrom">The height of the depth 0: the depth of a block is this height minus its own. 0 for a noise.</param>
public sealed record BiomeAxis(string Name, NoiseSettings? Noise, double Weight = 1, int DepthFrom = 0)
{
    /// <summary>Gets whether the value is the depth of the position, rather than a noise.</summary>
    [MemberNotNullWhen(false, nameof(Noise))]
    public bool IsDepth => Noise is null;
}

/// <summary>How a generator chooses the biome of a position, as its <c>&lt;Selector&gt;</c> declares it.</summary>
/// <remarks>Instances are immutable.</remarks>
public sealed class BiomeSelectorSettings
{
    /// <summary>The selector of a generator that does not name one: the biome whose target is the nearest wins.</summary>
    public const string DefaultType = "nobara.world.nearest";

    /// <summary>The selector that cuts a single axis into slices: each biome gives the lowest value of its own.</summary>
    public const string ThresholdsType = "nobara.world.thresholds";

    /// <summary>The largest number of axes.</summary>
    public const int MaxAxes = 32;

    internal BiomeSelectorSettings(Schemas.BiomeSelector content)
    {
        Type = content.Type.Length > 0 ? content.Type : DefaultType;
        Axes = [.. content.Axis
            .OrderBy(a => a.Name, StringComparer.Ordinal)
            .Select(ReadAxis)];
    }

    /// <summary>Gets the name of the selector.</summary>
    public string Type { get; }

    /// <summary>Gets the axes, sorted by name: an override that adds one does not depend on the order in which the modules load.</summary>
    public ImmutableArray<BiomeAxis> Axes { get; }

    // The values of a noise go from minus its amplitude to its amplitude: by default, every noise counts alike.
    private static BiomeAxis ReadAxis(Schemas.SelectorAxis axis)
    {
        NoiseSettings? noise = axis.Noise is { } content ? NoiseSettings.Convert(content) : null;
        double weight = axis.HasWeight ? axis.Weight : noise is { Amplitude: not 0 } ? 1 / Math.Abs(noise.Amplitude) : 1;
        return new BiomeAxis(axis.Name, noise, weight, axis.Depth?.From ?? 0);
    }
}

/// <summary>A biome of a generator.</summary>
/// <param name="Biome">The biome.</param>
/// <param name="Parameters">What the generator reads for it, as the decoder of its module made it.</param>
public readonly record struct GeneratorBiome(Biome Biome, IBiomeParameters Parameters);

/// <summary>
/// A generator that a dimension may use: a <c>Generator</c> resource with its
/// overrides, the settings of its type, and the biomes that name it.
/// </summary>
/// <remarks>
/// Instances are immutable, whatever is reloaded in development mode, so any
/// thread reads them while it generates. Only <see cref="IsAvailable"/> changes.
/// </remarks>
public sealed class Generator
{
    private readonly GeneratorTypeRegistration? _registration;
    private readonly BiomeSelectorRegistration? _selectorRegistration;
    private readonly bool _lacksSelector;
    private readonly ImmutableSortedSet<string> _disabledStages;

    internal Generator(
        int index,
        ResourceData resource,
        Schemas.Generator content,
        BlockType? fill,
        GeneratorTypeRegistration? registration,
        BiomeSelectorRegistration? selectorRegistration,
        IGeneratorSettings? settings,
        ImmutableArray<GeneratorBiome> biomes)
    {
        Index = index;
        Resource = resource;
        TypeName = content.Type;
        MinY = content.Band.Min;
        MaxY = content.Band.Max;
        Fill = fill;
        Selector = content.Selector is { } selector ? new BiomeSelectorSettings(selector) : null;
        Settings = settings;
        Biomes = biomes;
        _registration = registration;
        _selectorRegistration = selectorRegistration;
        _lacksSelector = Selector is not null && selectorRegistration is null;
        _disabledStages = [.. content.Stage.Where(s => !s.Enabled).Select(s => s.Name).ToImmutableSortedSet(StringComparer.Ordinal)];
    }

    /// <summary>Gets the object identifier: <c>generator:example.worlds.overworld</c>.</summary>
    public string ObjectId => Resource.ObjectId;

    /// <summary>
    /// Gets the place of the generator in <see cref="IGeneratorRegistry.Generators"/>.
    /// It changes when a module adds a generator: never save it or derive a seed from it.
    /// </summary>
    public int Index { get; }

    /// <summary>Gets the resource, from which a module reads the free properties it declared.</summary>
    public ResourceData Resource { get; }

    /// <summary>Gets the name of its type of generator: <c>example.terrain.hills</c>.</summary>
    public string TypeName { get; }

    /// <summary>Gets whether it can generate: <see langword="false"/> once its type or its biome selector is withdrawn, or the module of one of them is off.</summary>
    public bool IsAvailable => _registration is { IsActive: true } && !_lacksSelector && _selectorRegistration is not { IsActive: false };

    /// <summary>Gets the height of the lowest blocks that the generator fills.</summary>
    public int MinY { get; }

    /// <summary>Gets the height of the highest blocks that the generator fills: above it, there is only air.</summary>
    public int MaxY { get; }

    /// <summary>Gets the block that fills everything under <see cref="MinY"/>, in its default state, or <see langword="null"/> for nothing.</summary>
    public BlockType? Fill { get; }

    /// <summary>Gets how the generator chooses the biome of a position, or <see langword="null"/> when it does not declare it.</summary>
    public BiomeSelectorSettings? Selector { get; }

    /// <summary>Gets the settings that the type of generator adds, or <see langword="null"/> when no resource gives them.</summary>
    public IGeneratorSettings? Settings { get; }

    /// <summary>
    /// Gets the biomes that name the generator, sorted by the identifier of
    /// their parameters, which does not depend on the order in which the
    /// modules load. A biome is there once for each of its parameters.
    /// </summary>
    public ImmutableArray<GeneratorBiome> Biomes { get; }

    /// <summary>
    /// Gets the stages that a chunk goes through, in order: those of the type,
    /// and those that other modules insert, without those that the resource
    /// turns off. Empty when the type declares none, and nothing can be generated.
    /// </summary>
    public ImmutableArray<GenerationStage> Stages { get; private set; } = [];

    internal ImmutableArray<StageEntry> StageEntries { get; private set; } = [];

    /// <summary>
    /// Gets the features that may grow in the generator, from the one that
    /// wins over all the others: by priority, then by identifier. They are
    /// placed only when the type of the generator has a stage for them
    /// (<see cref="StageList.AddFeatures"/>).
    /// </summary>
    public ImmutableArray<Feature> Features { get; private set; } = [];

    /// <summary>Gets the compiled resources that decide what it generates, sorted by identifier; empty while its type is not available.</summary>
    internal ImmutableArray<Schemas.GenerationResource> Resources { get; private set; } = [];

    /// <summary>Gets the names of the stages that the resource turns off, sorted.</summary>
    internal ImmutableSortedSet<string> DisabledStages => _disabledStages;

    internal ModuleContext? Module => _registration?.Module;

    /// <summary>Gets what chooses the biomes, or <see langword="null"/> when nothing does.</summary>
    internal IBiomeSelector? BiomeSelector { get; private set; }

    /// <summary>Gets the module of the selector.</summary>
    internal ModuleContext? SelectorModule => _selectorRegistration?.Module;

    /// <summary>Tells whether the resource leaves a stage on.</summary>
    /// <param name="name">The name of the stage: <c>example.terrain.caves</c>.</param>
    /// <returns><see langword="false"/> when the resource turns the stage off.</returns>
    public bool IsStageEnabled(string name) => !_disabledStages.Contains(name);

    /// <summary>Returns the object identifier.</summary>
    /// <returns>The object identifier.</returns>
    public override string ToString() => ObjectId;

    /// <summary>Gives the generator the content that it was built from, once.</summary>
    internal void SetResources(ImmutableArray<Schemas.GenerationResource> resources) => Resources = resources;

    /// <summary>
    /// Gets the features that a stage of the generator places. The others
    /// change nothing in the world, and do not count in its settings.
    /// </summary>
    internal ImmutableArray<Feature> PlacedFeatures { get; private set; } = [];

    /// <summary>Tells the generator which features its stages place, once.</summary>
    internal void SetPlacedFeatures(string stage, ImmutableArray<Feature> features) => PlacedFeatures = IsStageEnabled(stage) ? features : [];

    /// <summary>
    /// Gets the structures that name this generator or one of its biomes, in
    /// the order in which they win over each other. Those that the generator
    /// does place are chosen by <see cref="StageList.AddStructures"/>.
    /// </summary>
    public ImmutableArray<Structure> Structures { get; private set; } = [];

    /// <summary>Gets the structures that a stage places: they decide the blocks, so they are part of the settings.</summary>
    internal ImmutableArray<Structure> PlacedStructures { get; private set; } = [];

    internal void SetStructures(ImmutableArray<Structure> structures) => Structures = structures;

    internal void SetPlacedStructures(string stage, ImmutableArray<Structure> structures) => PlacedStructures = IsStageEnabled(stage) ? structures : [];

    /// <summary>Gives the generator its features, once.</summary>
    internal void SetFeatures(ImmutableArray<Feature> features) => Features = features;

    /// <summary>Gives the generator what chooses its biomes, once.</summary>
    internal void SetSelector(IBiomeSelector selector) => BiomeSelector = selector;

    /// <summary>Gives the generator its stages, once, before any other module sees it.</summary>
    internal void SetStages(IEnumerable<StageEntry> stages)
    {
        StageEntries = [.. stages.Where(s => IsStageEnabled(s.Name))];
        Stages = [.. StageEntries.Select(s => new GenerationStage(s.Name, s.Module.Module.Id, s.Options!))];
    }
}
