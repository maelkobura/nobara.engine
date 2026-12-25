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
/// <param name="Noise">The noise that gives the value at a position, or <see langword="null"/> for the depth.</param>
public sealed record BiomeAxis(string Name, NoiseSettings? Noise)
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

    internal BiomeSelectorSettings(Schemas.BiomeSelector content)
    {
        Type = content.Type.Length > 0 ? content.Type : DefaultType;
        Axes = [.. content.Axis
            .OrderBy(a => a.Name, StringComparer.Ordinal)
            .Select(a => new BiomeAxis(a.Name, a.Noise is { } noise ? NoiseSettings.Convert(noise) : null))];
    }

    /// <summary>Gets the name of the selector.</summary>
    public string Type { get; }

    /// <summary>Gets the axes, sorted by name: an override that adds one does not depend on the order in which the modules load.</summary>
    public ImmutableArray<BiomeAxis> Axes { get; }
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
    private readonly ImmutableSortedSet<string> _disabledStages;

    internal Generator(
        int index,
        ResourceData resource,
        Schemas.Generator content,
        BlockType? fill,
        GeneratorTypeRegistration? registration,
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

    /// <summary>Gets whether its type can generate: <see langword="false"/> once the type is withdrawn or its module is off.</summary>
    public bool IsAvailable => _registration is { IsActive: true };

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

    /// <summary>Gets the compiled resources that decide what it generates, sorted by identifier; empty while its type is not available.</summary>
    internal ImmutableArray<Schemas.GenerationResource> Resources { get; private set; } = [];

    /// <summary>Gets the names of the stages that the resource turns off, sorted.</summary>
    internal ImmutableSortedSet<string> DisabledStages => _disabledStages;

    internal ModuleContext? Module => _registration?.Module;

    /// <summary>Tells whether the resource leaves a stage on.</summary>
    /// <param name="name">The name of the stage: <c>example.terrain.caves</c>.</param>
    /// <returns><see langword="false"/> when the resource turns the stage off.</returns>
    public bool IsStageEnabled(string name) => !_disabledStages.Contains(name);

    /// <summary>Returns the object identifier.</summary>
    /// <returns>The object identifier.</returns>
    public override string ToString() => ObjectId;

    /// <summary>Gives the generator the content that it was built from, once.</summary>
    internal void SetResources(ImmutableArray<Schemas.GenerationResource> resources) => Resources = resources;

    /// <summary>Gives the generator its stages, once, before any other module sees it.</summary>
    internal void SetStages(IEnumerable<StageEntry> stages)
    {
        StageEntries = [.. stages.Where(s => IsStageEnabled(s.Name))];
        Stages = [.. StageEntries.Select(s => new GenerationStage(s.Name, s.Module.Module.Id, s.Options!))];
    }
}
