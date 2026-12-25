// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>
/// The insertion points that generators share, so that a module inserts a
/// stage in all of them without knowing their stages. A generator declares
/// those that make sense for it with <see cref="StageList.AddInsertionPoint"/>.
/// </summary>
public static class InsertionPoints
{
    /// <summary>The ground has its shape and its base blocks; nothing is dug, and nothing stands on it.</summary>
    public const string Terrain = "nobara.world.terrain";

    /// <summary>The surface and the caves are done: the place of ores and of other changes to the ground.</summary>
    public const string Ground = "nobara.world.ground";

    /// <summary>Everything that the generator places is in place.</summary>
    public const string Decoration = "nobara.world.decoration";
}

/// <summary>A stage of a generator.</summary>
/// <param name="Name">Its name: <c>example.terrain.caves</c>.</param>
/// <param name="ModuleId">The module that provides it.</param>
/// <param name="Options">What it reads and writes.</param>
public sealed record GenerationStage(string Name, string ModuleId, StageOptions Options);

/// <summary>
/// The stages that a type of generator declares, in the order in which a
/// chunk goes through them (<see cref="GeneratorType.WithStages"/>).
/// </summary>
/// <remarks>nWorld asks for them once for each generator, when it starts; it creates the stages later, for each dimension.</remarks>
public sealed class StageList
{
    private readonly ModuleContext _module;

    private readonly bool[] _isMultiBlock;

    internal StageList(ModuleContext module, Generator generator, bool[] isMultiBlock) => (_module, Generator, _isMultiBlock) = (module, generator, isMultiBlock);

    /// <summary>Gets the generator, whose settings may choose the stages.</summary>
    public Generator Generator { get; }

    internal List<StageEntry> Entries { get; } = [];

    /// <summary>Adds a stage after those already declared.</summary>
    /// <param name="name">The identifier of the module, a dot, and a name in lowercase: <c>example.terrain.caves</c>. The name is also an insertion point, and the <c>&lt;Stage&gt;</c> of a <c>Generator</c> resource turns the stage off by it.</param>
    /// <param name="options">What the stage reads and writes.</param>
    /// <param name="create">Creates the stage for a dimension, on the loop thread.</param>
    /// <returns>The list.</returns>
    /// <exception cref="ArgumentException">The name is not that of the module, is already used, or the options are not valid.</exception>
    public StageList Add(string name, StageOptions options, Func<StageContext, IGenerationStage> create)
    {
        StageEntry entry = StageEntry.Create(_module, name, options, create);
        RequireNew(name);
        Entries.Add(entry);
        return this;
    }

    /// <summary>
    /// Adds the stage that places the <see cref="World.Generator.Features"/>
    /// of the generator: trees, ores, boulders. Put it once the ground is
    /// finished, since a feature sees only what the stages before it did. Its
    /// radii are those that the features need.
    /// </summary>
    /// <param name="name">The name of the stage, as for <see cref="Add"/>.</param>
    /// <param name="heights">
    /// The height of the highest block of the ground in each of the 1,024
    /// columns of blocks of a chunk, X varying first, then Z, the same in
    /// every chunk of a column. Without it, the features of the surface are
    /// left out, with a warning, and those underground may be at any height.
    /// </param>
    /// <returns>The list.</returns>
    /// <exception cref="ArgumentException">The name is not that of the module or is already used, <paramref name="heights"/> does not hold 1,024 values, or a stage already places the features.</exception>
    public StageList AddFeatures(string name, GenerationData<int>? heights = null)
    {
        if (heights is not null && heights.Length != VoxelCoordinates.ChunkSize * VoxelCoordinates.ChunkSize)
        {
            throw new ArgumentException($"'{heights}' holds {heights.Length} values, and a chunk has 1,024 columns of blocks.", nameof(heights));
        }

        if (Features is { } existing) throw new ArgumentException($"The stage '{existing.Stage}' already places the features.", nameof(name));
        Feature[] features = [.. Generator.Features.Where(f => heights is not null || !f.IsOnSurface)];
        foreach (Feature feature in Generator.Features.Except(features))
        {
            _module.Logger.Warning($"'{feature}' grows on the surface, and '{Generator}' does not tell where it is: the feature is not placed.");
        }

        var reads = new List<GenerationData>();
        if (features.Length > 0) reads.Add(GenerationData.Blocks);
        if (features.Length > 0 && heights is not null) reads.Add(heights);
        if (features.Any(f => !f.GrowsEverywhereIn(Generator))) reads.Add(GenerationData.Biomes);
        (int horizontal, int vertical) = FeatureReach.Of(features).ToChunks();
        Features = (name, [.. features]);
        return Add(name, new StageOptions { HorizontalRadius = horizontal, VerticalRadius = vertical, Reads = reads, Writes = [GenerationData.Blocks] }, context => new FeatureStage(context, features, heights, _isMultiBlock));
    }

    /// <summary>
    /// Adds the stage that places the <see cref="World.Generator.Structures"/>
    /// of the generator. Put it once the ground is finished and before the
    /// features, which stay away from the structures. It has no radius: a
    /// structure is decided from the seed, and each chunk places its part.
    /// </summary>
    /// <param name="name">The name of the stage, as for <see cref="Add"/>.</param>
    /// <param name="ground">
    /// Creates, for a dimension, what tells where the ground is without
    /// generating it. A height that comes from the draws of another stage
    /// derives its seed as that stage does, from
    /// <see cref="DimensionGeneration.Seed"/> and its name. Without it, the
    /// structures on the ground or under it are left out, with a warning.
    /// </param>
    /// <returns>The list.</returns>
    /// <exception cref="ArgumentException">The name is not that of the module or is already used, or a stage already places the structures.</exception>
    public StageList AddStructures(string name, Func<StageContext, IGroundHeight>? ground = null)
    {
        if (Structures is { } existing) throw new ArgumentException($"The stage '{existing.Stage}' already places the structures.", nameof(name));
        Structure[] structures = [.. Generator.Structures.Where(s => ground is not null || !s.NeedsGround)];
        foreach (Structure structure in Generator.Structures.Except(structures))
        {
            _module.Logger.Warning($"'{structure}' needs the height of the ground, and '{Generator}' does not tell where it is: the structure is not placed.");
        }

        Structures = (name, [.. structures]);
        return Add(name, new StageOptions { Writes = [GenerationData.Blocks] }, context =>
        {
            var planner = new StructurePlanner(context, structures, ground?.Invoke(context), context.Dimension.StartedStructures());
            context.Dimension.Structures = planner;
            return new StructureStage(planner);
        });
    }

    /// <summary>Gets the stage of the structures and those that it places, or <see langword="null"/> without such a stage.</summary>
    internal (string Stage, ImmutableArray<Structure> Placed)? Structures { get; private set; }

    /// <summary>Gets the stage of the features and those that it places, or <see langword="null"/> without such a stage.</summary>
    internal (string Stage, ImmutableArray<Feature> Placed)? Features { get; private set; }

    /// <summary>Names the place between the stages already declared and the next ones, for the modules that insert stages.</summary>
    /// <param name="name">One of <see cref="InsertionPoints"/>, or a name of the module.</param>
    /// <returns>The list.</returns>
    /// <exception cref="ArgumentException">The name is already used, or is neither shared nor that of the module.</exception>
    public StageList AddInsertionPoint(string name)
    {
        if (name is not (InsertionPoints.Terrain or InsertionPoints.Ground or InsertionPoints.Decoration))
        {
            StageEntry.RequireName(_module, name);
        }

        RequireNew(name);
        Entries.Add(new StageEntry(_module, name, null, null));
        return this;
    }

    internal bool Has(string name) => Entries.Exists(e => string.Equals(e.Name, name, StringComparison.Ordinal));

    private void RequireNew(string name)
    {
        if (Has(name)) throw new ArgumentException($"The generator '{Generator}' already has a stage or an insertion point named '{name}'.", nameof(name));
    }
}

/// <summary>
/// The stages that a module inserts in a generator that another one provides
/// (<see cref="IGeneratorRegistry.InsertStages"/>).
/// </summary>
/// <remarks>
/// Stages inserted at the same place follow the order of their names, so the
/// load order of the modules changes nothing.
/// </remarks>
public sealed class StageInsertions
{
    private readonly ModuleContext _module;
    private readonly StageList _stages;
    private readonly List<StageInsertion> _insertions;

    internal StageInsertions(ModuleContext module, StageList stages, List<StageInsertion> insertions) =>
        (_module, _stages, _insertions) = (module, stages, insertions);

    /// <summary>Gets the generator.</summary>
    public Generator Generator => _stages.Generator;

    /// <summary>Tells whether the generator itself declares a stage or an insertion point.</summary>
    /// <param name="name">The name.</param>
    /// <returns>Whether a stage may be inserted before or after it.</returns>
    public bool Contains(string name) => _stages.Has(name);

    /// <summary>Inserts a stage before another one or before an insertion point.</summary>
    /// <param name="place">The name of the stage or of the insertion point, even one that another module inserts. A stage that is turned off keeps its place.</param>
    /// <param name="name">The identifier of the module, a dot, and a name in lowercase.</param>
    /// <param name="options">What the stage reads and writes.</param>
    /// <param name="create">Creates the stage for a dimension, on the loop thread.</param>
    /// <returns>The insertions.</returns>
    /// <exception cref="ArgumentException">The name is not that of the module, or the options are not valid.</exception>
    public StageInsertions InsertBefore(string place, string name, StageOptions options, Func<StageContext, IGenerationStage> create) => Insert(place, false, name, options, create);

    /// <summary>Inserts a stage after another one or after an insertion point.</summary>
    /// <param name="place">The name of the stage or of the insertion point, even one that another module inserts. A stage that is turned off keeps its place.</param>
    /// <param name="name">The identifier of the module, a dot, and a name in lowercase.</param>
    /// <param name="options">What the stage reads and writes.</param>
    /// <param name="create">Creates the stage for a dimension, on the loop thread.</param>
    /// <returns>The insertions.</returns>
    /// <exception cref="ArgumentException">The name is not that of the module, or the options are not valid.</exception>
    public StageInsertions InsertAfter(string place, string name, StageOptions options, Func<StageContext, IGenerationStage> create) => Insert(place, true, name, options, create);

    private StageInsertions Insert(string place, bool after, string name, StageOptions options, Func<StageContext, IGenerationStage> create)
    {
        ArgumentException.ThrowIfNullOrEmpty(place);
        _insertions.Add(new StageInsertion(place, after, StageEntry.Create(_module, name, options, create)));
        return this;
    }
}

/// <summary>The stages that a module inserts in the generators. Dispose it before nWorld starts to withdraw them.</summary>
public sealed class StageInsertionRegistration : IDisposable
{
    internal StageInsertionRegistration(ModuleContext module, Action<StageInsertions> insert) => (Module, Insert) = (module, insert);

    /// <summary>Gets whether the stages are inserted when nWorld starts.</summary>
    public bool IsActive { get; private set; } = true;

    internal ModuleContext Module { get; }

    internal Action<StageInsertions> Insert { get; }

    /// <summary>Withdraws the stages. Once nWorld has started, the generators keep them, and this does nothing.</summary>
    public void Dispose() => IsActive = false;
}

/// <summary>A stage, or an insertion point when it has no options.</summary>
internal sealed record StageEntry(ModuleContext Module, string Name, StageOptions? Options, Func<StageContext, IGenerationStage>? Factory)
{
    public static StageEntry Create(ModuleContext module, string name, StageOptions options, Func<StageContext, IGenerationStage> create)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(create);
        RequireName(module, name);
        if (options.HorizontalRadius is < 0 or > StageOptions.MaxRadius || options.VerticalRadius is < 0 or > StageOptions.MaxRadius)
        {
            throw new ArgumentException($"The radii of the stage '{name}' must be from 0 to {StageOptions.MaxRadius} chunks.", nameof(options));
        }

        if (options.Writes.Count == 0)
        {
            throw new ArgumentException($"The stage '{name}' writes nothing: declare what it writes in StageOptions.Writes.", nameof(options));
        }

        return new StageEntry(module, name, options, create);
    }

    public static void RequireName(ModuleContext module, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        string prefix = module.Module.Id + ".";
        if (!name.StartsWith(prefix, StringComparison.Ordinal) || !name[prefix.Length..].Split('.').All(WorldRules.IsSimpleName))
        {
            throw new ArgumentException($"'{name}', of module '{module.Module.Id}', must be named '{prefix}' followed by lowercase letters, digits, and underscores.", nameof(name));
        }
    }
}

/// <summary>A stage to insert before or after a place.</summary>
internal sealed record StageInsertion(string Place, bool After, StageEntry Entry);

/// <summary>Puts the inserted stages at their place among those of a generator.</summary>
internal static class StageOrder
{
    /// <summary>Gets every stage in order, without the insertion points.</summary>
    /// <param name="stages">What the generator declares.</param>
    /// <param name="insertions">What the other modules insert, in any order.</param>
    /// <param name="problems">Receives what is wrong.</param>
    public static ImmutableArray<StageEntry> Resolve(StageList stages, List<StageInsertion> insertions, List<string> problems)
    {
        StageInsertion[] sorted = [.. insertions.OrderBy(i => i.Entry.Name, StringComparer.Ordinal)];
        var names = new HashSet<string>(stages.Entries.Select(e => e.Name), StringComparer.Ordinal);
        foreach (StageInsertion insertion in sorted)
        {
            if (!names.Add(insertion.Entry.Name)) problems.Add($"the stage '{insertion.Entry.Name}' is declared twice");
        }

        if (problems.Count > 0) return [];
        var result = ImmutableArray.CreateBuilder<StageEntry>();
        var placed = new HashSet<string>(StringComparer.Ordinal);
        foreach (StageEntry entry in stages.Entries) Place(entry);
        foreach (StageInsertion insertion in sorted)
        {
            if (!placed.Contains(insertion.Entry.Name))
            {
                problems.Add($"the module '{insertion.Entry.Module.Module.Id}' inserts the stage '{insertion.Entry.Name}' at '{insertion.Place}', which the generator does not have");
            }
        }

        return result.ToImmutable();

        void Place(StageEntry entry)
        {
            placed.Add(entry.Name);
            PlaceAll(entry.Name, after: false);
            if (entry.Options is not null) result.Add(entry);
            PlaceAll(entry.Name, after: true);
        }

        void PlaceAll(string place, bool after)
        {
            foreach (StageInsertion insertion in sorted)
            {
                if (insertion.After == after && string.Equals(insertion.Place, place, StringComparison.Ordinal)) Place(insertion.Entry);
            }
        }
    }
}
