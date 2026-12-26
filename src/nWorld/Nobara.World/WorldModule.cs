// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Resources;
using Nobara.Voxel;

[assembly: ModuleEntry(typeof(Nobara.World.WorldModule))]
[assembly: DeterministicGeneration]

namespace Nobara.World;

/// <summary>
/// The module of world generation: it provides the calculations that a
/// generator is written with, and defines the resource types <c>Biome</c>,
/// <c>Generator</c>, and <c>Feature</c>. It publishes <see cref="IBiomeRegistry"/> and
/// <see cref="IBiomeMaps"/>, and, on the server, <see cref="IGeneratorRegistry"/> and <see cref="IWorldGeneration"/>,
/// with which it generates the chunks that nVoxel asks for.
/// </summary>
public sealed class WorldModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.world";

    /// <summary>The type prefix of the identifiers of biomes: <c>biome</c>.</summary>
    public const string BiomeType = "biome";

    /// <summary>The type prefix of the identifiers of generators: <c>generator</c>.</summary>
    public const string GeneratorType = "generator";

    /// <summary>The type prefix of the identifiers of features: <c>feature</c>.</summary>
    public const string FeatureType = "feature";

    /// <summary>The type prefix of the identifiers of structures: <c>structure</c>.</summary>
    public const string StructureType = "structure";

    private BiomeRegistry? _biomes;
    private BiomeMaps? _maps;
    private GeneratorRegistry? _generators;
    private WorldGeneration? _generation;

    /// <inheritdoc/>
    public void Register(ModuleContext context)
    {
        _biomes = new BiomeRegistry();
        context.Resources.RegisterDecoder(BiomeType, BiomeDefinition.Decode);
        context.Resources.RegisterDecoder(GeneratorType, GeneratorDefinition.Decode);
        context.Resources.RegisterDecoder(FeatureType, FeatureDefinition.Decode);
        context.Resources.RegisterDecoder(StructureType, StructureDefinition.Decode);
        context.Resources.RegisterReloadHandler(BiomeType, KeepSettings);
        context.Resources.RegisterReloadHandler(GeneratorType, KeepSettings);
        context.Resources.RegisterReloadHandler(FeatureType, KeepSettings);
        context.Resources.RegisterReloadHandler(StructureType, KeepSettings);
        context.Publish<IBiomeRegistry>(_biomes);
        _maps = new BiomeMaps(context, _biomes);
        context.Publish<IBiomeMaps>(_maps);

        // A client never generates: a call that needs a generator fails there instead of giving another world.
        if (context.Side == Side.Server)
        {
            var structures = new StructureRegistry();
            _generators = new GeneratorRegistry(structures);
            _generation = new WorldGeneration(context, _maps, structures);
            _generators.RegisterSelector(context, BiomeSelectorSettings.DefaultType, NearestSelector.Create);
            _generators.RegisterSelector(context, BiomeSelectorSettings.ThresholdsType, ThresholdSelector.Create);
            context.Publish<IGeneratorRegistry>(_generators);
            context.Publish<IWorldGeneration>(_generation);
            context.Publish<IStructures>(_generation.Structures);
        }
    }

    /// <inheritdoc/>
    public void Initialize(ModuleContext context)
    {
        _biomes!.Build(context.Resources.GetAll<BiomeDefinition>(BiomeType), context.Resources.GetTags(BiomeType), context.Resolve<IBlockRegistry>());
        _maps!.Initialize();
        if (context.IsModuleActive(SavedGeneration.SaveModuleId)) SavedBiomes.Add(context, _maps);
        if (context.IsModuleActive(SentBiomes.ChunksModuleId)) BiomeAttachment.Add(context, _biomes, _maps);
        _generation?.Initialize();
        if (_generation is not null && context.IsModuleActive(SavedGeneration.SaveModuleId))
        {
            _generation.Follow(SavedStructures.Follow(context));
            _generation.Follow(SavedGeneration.Follow(context, _generation.OnWorldOpened));
        }

        context.Logger.Info($"The biome registry holds {_biomes.Biomes.Count} biomes and {_biomes.Tags.Count} tags.");
    }

    /// <inheritdoc/>
    /// <remarks>The generators are built here: the modules that depend on nWorld register their types while they initialize.</remarks>
    public void Start(ModuleContext context)
    {
        if (_generators is not null)
        {
            _generators.Build(
                context,
                context.Resources.GetAll<GeneratorDefinition>(GeneratorType),
                context.Resources.GetAll<FeatureDefinition>(FeatureType),
                context.Resources.GetAll<StructureDefinition>(StructureType),
                _biomes!,
                context.Resolve<IBlockRegistry>(),
                context.Resolve<IMultiBlockRegistry>(),
                context.Resolve<IChunkSerialization>());
            context.Logger.Info($"The generator registry holds {_generators.Generators.Count} generators.");
        }
    }

    // New settings in an open world would leave seams between its chunks.
    private static void KeepSettings(ResourceReload reload)
    {
        const string Reason = "an open world keeps its generation settings; restart the context to use the new ones";
        foreach (string id in reload.Added.Concat(reload.Changed).Select(r => r.ObjectId).Concat(reload.Removed).Concat(reload.ChangedTags))
        {
            reload.Refuse(id, Reason);
        }
    }
}
