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

namespace Nobara.World;

/// <summary>The generators of the dimensions of a server, and the generation of the world of each session.</summary>
internal sealed class WorldGeneration : IWorldGeneration, ITickSystem
{
    private const string DimensionSeed = "nobara.world.dimension";

    private readonly ModuleContext _module;
    private readonly List<DimensionGeneratorHandle> _generators = [];
    private readonly List<GeneratedDimension> _dimensions = [];
    private GenerationSeed? _nextSeed;
    private GenerationSeed? _seed;
    private ImmutableArray<bool> _opaque = [];

    // Known once the module initializes.
    private IWorldSessions _sessions = null!;
    private IVoxelWorlds _worlds = null!;
    private IHeightMaps _heights = null!;
    private IBlockRegistry _blocks = null!;

    public WorldGeneration(ModuleContext module)
    {
        _module = module;
        Generator = new ChunkGenerator(module);
    }

    public ChunkGenerator Generator { get; }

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
        _sessions.RegisterWorldStateCounter(module, "chunks being generated", () => Generator.Held);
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
        generation = _dimensions.Find(d => d.Generation.Dimension == dimension)?.Generation;
        return generation is not null;
    }

    [HotPath]
    public void Run(in TickTime time)
    {
        if (_dimensions.Count > 0) Update();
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
        if (_generators.Count == 0) return;
        _seed = _nextSeed ?? new GenerationSeed(session.RandomSeed);
        _nextSeed = null;
        if (_opaque.IsEmpty) _opaque = [.. Enumerable.Range(0, _blocks.StateCount).Select(s => _heights.IsOpaque((uint)s))];
        Generator.Start(_module.Settings.GetInt(WorldSettings.ProtoChunkLimit), _module.Settings.GetInt(WorldSettings.JobsPerWorker));
        foreach (DimensionGeneratorHandle handle in _generators.OrderBy(g => g.Dimension))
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
                handle.Options.Seed ?? _seed.Value.Derive(DimensionSeed).Derive(handle.Dimension.Value),
                handle.Options.MinY ?? generator.MinY,
                handle.Options.MaxY ?? generator.MaxY);
            GeneratedDimension dimension = Build(generation, terrain);
            _dimensions.Add(dimension);
            Generator.Add(dimension);

            // Its stages are known only now.
            if (dimension.Pipeline is { } pipeline) generation.Fingerprint = SettingsRecords.FingerprintOf(SettingsRecords.Create(_seed.Value, generation, pipeline.StageNames));
        }
    }

    private void OnEnded(WorldSession session)
    {
        Generator.Stop();
        _dimensions.Clear();
        _seed = null;
    }

    private bool IsActive(ModuleContext module) => _module.IsModuleActive(module.Module.Id);

    // Whether a module whose stages run went off.
    private bool LacksModule(GeneratedDimension dimension)
    {
        if (dimension.Pipeline is null) return false;
        if (!dimension.Generation.Generator.IsAvailable) return true;
        foreach (PipelineStage stage in dimension.Pipeline.Stages)
        {
            if (stage.Module is { } module && !IsActive(module)) return true;
        }

        return false;
    }

    private void Rebuild(int index)
    {
        GeneratedDimension old = _dimensions[index];
        GeneratedDimension replacement = Build(old.Generation, old.Grid);
        if (replacement.Pipeline is not null)
        {
            _module.Logger.Warning($"The dimension {old.Generation.Dimension.Value} goes on without the generation stages of the modules that are off: its new chunks may not match the others.");
        }

        Generator.Replace(old, replacement);
        _dimensions[index] = replacement;
    }

    // Creates the stages. One that cannot be created leaves the dimension without a generator: its chunks are refused, with the reason.
    private GeneratedDimension Build(DimensionGeneration generation, Grid terrain)
    {
        Generator generator = generation.Generator;
        if (!generator.IsAvailable) return new GeneratedDimension(generation, terrain, null, $"the type of generator '{generator.TypeName}' is no longer available");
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
                return new GeneratedDimension(generation, terrain, null, message);
            }
        }

        return new GeneratedDimension(generation, terrain, new ChunkPipeline(generation, stages, generator.Fill?.DefaultState ?? 0, _opaque), null);
    }
}
