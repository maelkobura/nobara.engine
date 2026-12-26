// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Nobara.Blocks;
using Nobara.Context;
using Nobara.Core;
using Nobara.Game;
using Nobara.Voxel;
using Nobara.World.Schemas;

namespace Nobara.World;

/// <summary>The generators of the dimensions of a server, and the generation of the world of each session.</summary>
internal sealed class WorldGeneration : IWorldGeneration, ITickSystem
{
    private const string DimensionSeed = "nobara.world.dimension";

    private readonly ModuleContext _module;
    private readonly BiomeMaps _biomes;
    private readonly GeneratorRegistry _registry;
    private readonly List<DimensionGeneratorHandle> _generators = [];
    private readonly List<GeneratedDimension> _dimensions = [];
    private readonly List<GenerationSettingsSubscription> _settingsChanged = [];
    private readonly StructureRegistry _structures;
    private ChunkRegenerator _regenerator = null!;
    private IGenerationStore? _store;
    private IStructureStore? _startedStructures;
    private WorldSession? _session;
    private GenerationSeed? _nextSeed;
    private GenerationSeed? _seed;
    private ImmutableArray<bool> _opaque = [];

    // Known once the module initializes.
    private IWorldSessions _sessions = null!;
    private IVoxelWorlds _worlds = null!;
    private IHeightMaps _heights = null!;
    private IBlockRegistry _blocks = null!;

    public WorldGeneration(ModuleContext module, BiomeMaps biomes, GeneratorRegistry registry, StructureRegistry structures)
    {
        _registry = registry;
        _structures = structures;
        Structures = new StructureService(module, this, structures);
        Pregenerator = new Pregenerator(module, this);
        _module = module;
        _biomes = biomes;
        Generator = new ChunkGenerator(module, biomes) { StructuresDelivered = OnStructuresDelivered };
    }

    public StructureService Structures { get; }

    public Pregenerator Pregenerator { get; }

    public ChunkGenerator Generator { get; }

    /// <summary>Raised when a session ends, on the loop thread.</summary>
    public event Action? Ended;

    public WorldGenerationStatistics Statistics => Generator.Statistics;

    public GenerationSeed? WorldSeed => _seed ?? _nextSeed;

    /// <summary>Connects the generation to nVoxel and to the sessions.</summary>
    public void Initialize()
    {
        ModuleContext module = _module;
        _sessions = module.Resolve<IWorldSessions>();
        _worlds = module.Resolve<IVoxelWorlds>();
        _heights = module.Resolve<IHeightMaps>();
        _blocks = module.Resolve<IBlockRegistry>();
        Generator.Handle = module.Resolve<IChunkLoading>().AddProvider(module, Generator);
        module.Resolve<ITickSchedule>().AddSystem(module, "nobara.world.generation", TickStages.World, this, new TickSystemOptions { Before = ["nobara.voxel.loading"] });
        _sessions.SubscribeStarting(module, OnStarting);
        _sessions.SubscribeEnded(module, OnEnded);
        _sessions.RegisterWorldStateCounter(module, "chunks being generated", () => Generator.Held + _regenerator.Held);
        _sessions.RegisterWorldStateCounter(module, "areas generated in advance", () => Pregenerator.Held);
        _biomes.Generate = ChooseBiomes;
        Structures.Initialize();
        Pregenerator.Initialize();
        _regenerator = new ChunkRegenerator(module, _worlds);
    }

    /// <summary>Takes what keeps the generation of saved worlds.</summary>
    public void Follow(IGenerationStore store) => _store = Pregenerator.Store = store;

    /// <summary>Takes what keeps the structures of saved worlds.</summary>
    public void Follow(IStructureStore store) => _startedStructures = store;

    /// <summary>Starts the generation, once the world that the session opened tells how it was generated.</summary>
    public void OnWorldOpened()
    {
        if (_session is { } session) Begin(session);
    }

    public GenerationSettingsSubscription SubscribeSettingsChanged(ModuleContext module, Action<GenerationSettingsChange> handler)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(handler);
        var subscription = new GenerationSettingsSubscription(module, handler);
        _settingsChanged.Add(subscription);
        return subscription;
    }

    public void SetWorldSeed(GenerationSeed seed)
    {
        RequireNoSession();
        _nextSeed = seed;
    }

    public DimensionGeneratorHandle SetGenerator(ModuleContext owner, DimensionId dimension, Generator generator, DimensionGeneratorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(generator);
        RequireNoSession();
        options ??= new DimensionGeneratorOptions();
        if (_generators.Exists(g => g.Dimension == dimension)) throw new ArgumentException($"The dimension {dimension.Value} already has a generator.", nameof(dimension));
        if (generator.Stages.IsEmpty) throw new ArgumentException($"'{generator}' has no stage: it generates nothing.", nameof(generator));
        if ((options.MinY ?? generator.MinY) > (options.MaxY ?? generator.MaxY)) throw new ArgumentException($"The band of the dimension {dimension.Value} is empty.", nameof(options));
        var handle = new DimensionGeneratorHandle(owner, dimension, generator, options, h => _generators.Remove(h));
        _generators.Add(handle);
        return handle;
    }

    public bool TryGet(DimensionId dimension, [NotNullWhen(true)] out DimensionGeneration? generation)
    {
        generation = Find(dimension)?.Generation;
        return generation is not null;
    }

    /// <summary>Finds a dimension that is generated in the session.</summary>
    public GeneratedDimension? Find(DimensionId dimension) => _dimensions.Find(d => d.Generation.Dimension == dimension);

    public Task<ChunkRegeneration> RegenerateAsync(DimensionId dimension, ChunkCoordinate chunk)
    {
        if (Find(dimension) is not { Pipeline: { } pipeline } current) throw new ArgumentException($"The {dimension} has no generator that runs.", nameof(dimension));
        if (!pipeline.Generates(chunk.X, chunk.Y, chunk.Z)) throw new ArgumentException($"The chunk {chunk} is out of the band: no stage generates it.", nameof(chunk));
        (GeneratedDimension first, GeneratedDimension second) = (Copy(), Copy());
        return (first.Failure ?? second.Failure) is { } failure
            ? Task.FromResult(new ChunkRegeneration { Dimension = dimension, Chunk = chunk, Problem = failure })
            : _regenerator.Add(first, second, chunk);

        // With stages, a biome sampler, and a structure planner of its own: nothing that they keep in memory is shared.
        GeneratedDimension Copy()
        {
            DimensionGeneration from = current.Generation;
            return Build(new DimensionGeneration(from.Dimension, from.Generator, from.Seed, from.MinY, from.MaxY) { WorldSeed = from.WorldSeed, StartedStructures = from.StartedStructures }, current.Grid);
        }
    }

    [HotPath]
    public void Run(in TickTime time)
    {
        if (_dimensions.Count == 0) return;
        Pregenerator.Update(time.Delta);
        Update();
        _regenerator.Update();
    }

    [AllocatingWork("Reuses what it allocates once as many chunks are under way as ever before; replacing the stages of a module that went off is rare.")]
    private void Update()
    {
        Generator.Collect();

        // Creating stages again may turn off another module: until every stage has its module.
        for (int i = _dimensions.FindIndex(LacksModule); i >= 0; i = _dimensions.FindIndex(LacksModule)) Rebuild(i);
        Generator.Advance();
    }

    private void RequireNoSession()
    {
        if (_sessions.State != SessionState.None) throw new InvalidOperationException("The generation of a world is chosen before its session starts.");
    }

    private void OnStarting(WorldSession session)
    {
        // Until the world is open, nSave keeps the chunks waiting.
        _session = session;
        if (_store is not { IsOpening: true }) Begin(session);
    }

    private void Begin(WorldSession session)
    {
        if (_generators.Count == 0) return;
        DimensionGeneratorHandle[] generators = [.. _generators.OrderBy(g => g.Dimension)];
        GenerationSeed? savedSeed = _worlds.Dimensions
            .Order()
            .Select(d => _store?.Find(d) is { } record ? new GenerationSeed(record.WorldSeed) : (GenerationSeed?)null)
            .FirstOrDefault(s => s is not null);
        _seed = savedSeed ?? _nextSeed ?? new GenerationSeed(session.RandomSeed);
        _nextSeed = null;
        if (_opaque.IsEmpty) _opaque = [.. Enumerable.Range(0, _blocks.StateCount).Select(s => _heights.IsOpaque((uint)s))];
        Generator.Start(_module.Settings.GetInt(WorldSettings.ProtoChunkLimit), _module.Settings.GetInt(WorldSettings.JobsPerWorker));
        var changes = new List<GenerationSettingsChange>();
        foreach (DimensionGeneratorHandle handle in generators)
        {
            if (!IsActive(handle.Owner))
            {
                _module.Logger.Warning($"The dimension {handle.Dimension.Value} has no generator any longer: the module '{handle.Owner.Module.Id}', which gave it one, is off.");
                continue;
            }

            if (!_worlds.TryGetTerrain(handle.Dimension, out Grid? terrain) || terrain is null)
            {
                _module.Logger.Warning($"The dimension {handle.Dimension.Value} has the generator '{handle.Generator}' and is not declared to nVoxel: nothing is generated for it.");
                continue;
            }

            Generator generator = handle.Generator;
            var generation = new DimensionGeneration(
                handle.Dimension,
                generator,
                _store?.FindSeed(handle.Dimension) ?? handle.Options.Seed ?? _seed.Value.Derive(DimensionSeed).Derive(handle.Dimension.Value),
                handle.Options.MinY ?? generator.MinY,
                handle.Options.MaxY ?? generator.MaxY)
            {
                WorldSeed = _seed.Value,
                StartedStructures = () => ReadStarted(handle.Dimension),
            };
            GeneratedDimension dimension = Build(generation, terrain);
            _dimensions.Add(dimension);
            Generator.Add(dimension);

            // A generator that cannot run leaves the record of the save as it is.
            if (dimension.Pipeline is null) continue;
            GenerationRecord record = SettingsRecords.Create(_seed.Value, generation, dimension.Pipeline.StageNames);
            generation.Fingerprint = SettingsRecords.FingerprintOf(record);
            if (_store?.Find(handle.Dimension) is { } saved && SettingsRecords.Compare(handle.Dimension, saved, record) is { } change) changes.Add(change);
            _store?.Record(generation, record);
        }

        foreach (GenerationSettingsChange change in changes) Publish(change);
    }

    private void Publish(GenerationSettingsChange change)
    {
        _module.Logger.Info($"The generation settings of the dimension {change.Dimension.Value} changed since its world was generated ({change.OldFingerprint} to {change.NewFingerprint}): {string.Join(", ", change.Resources.Concat(change.Stages).DefaultIfEmpty("its band or the order of its stages"))}. The chunks that the save holds stay as they are.");
        _settingsChanged.RemoveAll(static s => !s.IsActive);
        foreach (GenerationSettingsSubscription subscription in _settingsChanged.ToArray())
        {
            if (!subscription.IsActive || !IsActive(subscription.Module)) continue;
            try
            {
                subscription.Handler(change);
            }
            catch (Exception exception) when (exception is not (OutOfMemoryException or EngineStopException))
            {
                subscription.Module.ReportFault(exception);
            }
        }
    }

    private void OnEnded(WorldSession session)
    {
        Pregenerator.End();
        _regenerator.End();
        Ended?.Invoke();
        Generator.Stop();
        _dimensions.Clear();
        _store?.Clear();
        _startedStructures?.Clear();
        Structures.End();
        _session = null;
        _seed = null;
        _nextSeed = null;
    }

    // A chunk that enters the world with a part of a structure starts it.
    private void OnStructuresDelivered(DimensionId dimension, DeliveredStructures delivered)
    {
        foreach (StructurePlan plan in delivered.Plans) _startedStructures?.Add(dimension, plan);
        Structures.Add(delivered.Markers);
    }

    // The structures that the save started, as they were decided then.
    private ImmutableArray<StructurePlan> ReadStarted(DimensionId dimension)
    {
        if (_startedStructures is null) return [];
        var plans = ImmutableArray.CreateBuilder<StructurePlan>();
        var lost = new SortedSet<string>(StringComparer.Ordinal);
        foreach (StartedStructure record in _startedStructures.Find(dimension))
        {
            Structure? structure = _structures.Structures.FirstOrDefault(s => string.Equals(s.ObjectId, record.Id, StringComparison.Ordinal));
            if (structure is not null && StructurePlan.Read(record, structure) is { } plan)
            {
                plans.Add(plan);
                lost.UnionWith(plan.Pieces.Where(p => p.Variant is null).Select(p => $"{record.Id} ({p.File})"));
            }
            else
            {
                lost.Add(record.Id);
            }
        }

        if (lost.Count > 0) _module.Logger.Warning($"The dimension {dimension.Value} started structures that no longer exist: {string.Join(", ", lost)}. Their chunks that are not generated yet go without them.");
        return plans.ToImmutable();
    }

    private bool IsActive(ModuleContext module) => _module.IsModuleActive(module.Module.Id);

    // Whether a module whose stages run went off.
    private bool LacksModule(GeneratedDimension dimension)
    {
        if (dimension.Pipeline is null) return false;
        if (!dimension.Generation.Generator.IsAvailable) return true;
        foreach (PipelineStage stage in dimension.Pipeline.Stages)
        {
            if ((stage.Module is { } module && !IsActive(module)) || stage.Stage is FeatureStage { LacksModule: true }) return true;
        }

        return Array.Exists(dimension.Pipeline.Outputs, o => !o.Output.IsActive);
    }

    private void Rebuild(int index)
    {
        GeneratedDimension old = _dimensions[index];
        GeneratedDimension replacement = Build(old.Generation, old.Grid);
        if (replacement.Pipeline is not null)
        {
            _module.Logger.Warning($"The dimension {old.Generation.Dimension.Value} goes on without what was withdrawn from its generation, or whose module is off: its new chunks may not match the others.");
        }

        Pregenerator.GiveUp(old);
        Generator.Replace(old, replacement);
        if (!old.Generation.Generator.IsAvailable) old.Generation.Biomes = null;
        _dimensions[index] = replacement;
    }

    // Creates the stages. One that cannot be created leaves the dimension without a generator: its chunks are refused, with the reason.
    private GeneratedDimension Build(DimensionGeneration generation, Grid terrain)
    {
        Generator generator = generation.Generator;
        MapBiome[] biomes = [.. generator.Biomes.Select(b => _biomes.Biomes[b.Biome.Index]), _biomes.Placeholder];
        if (!generator.IsAvailable) return Fail($"the type of generator '{generator.TypeName}', or its biome selector, is no longer available");

        // A stage of the pipeline that this one replaces may still read it.
        if (generation.Biomes is null && generator.BiomeSelector is { } selector) generation.Biomes = new BiomeSampler(generator, selector, generation.Seed);
        var stages = new List<(StageEntry, IGenerationStage)>();
        foreach (StageEntry entry in generator.StageEntries.Where(e => IsActive(e.Module)))
        {
            try
            {
                IGenerationStage stage = entry.Factory!(new StageContext(generation, entry.Name));
                stages.Add((entry, stage ?? throw new InvalidOperationException("Its factory returned null.")));
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                string message = $"the generation stage '{entry.Name}' could not be created: {exception.Message}";
                entry.Module.ReportFault(new InvalidOperationException(message, exception));

                // The error policy turned the module off: the dimension does without its stages.
                if (!IsActive(entry.Module)) return Build(generation, terrain);
                return Fail(message);
            }
        }

        ModuleContext? selectorModule = ReferenceEquals(generator.SelectorModule, _module) ? null : generator.SelectorModule;
        return new GeneratedDimension(generation, terrain, new ChunkPipeline(generation, stages, selectorModule, generator.Fill?.DefaultState ?? 0, _opaque, _registry.Outputs, _module.Profiler), null, biomes);

        GeneratedDimension Fail(string reason) => new(generation, terrain, null, reason, biomes);
    }

    // For a chunk that came without biomes: the air above the band, or a save without them.
    private BiomeMap? ChooseBiomes(Grid terrain, ChunkCoordinate chunk)
    {
        if (_dimensions.Find(d => ReferenceEquals(d.Grid, terrain)) is not { } dimension) return null;
        try
        {
            return Generator.ChooseBiomes(dimension, chunk);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The wrapper has no stack of its own: the module of the selector answers for it, not the code of nWorld that asked.
            (dimension.Generation.Generator.SelectorModule ?? _module).ReportFault(new GenerationStageException(ChunkPipeline.BiomeStageName, chunk, exception));
            return null;
        }
    }
}
