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
    private IDisposable? _export;
    private IDisposable? _exportWindow;
    private IDisposable? _view;
    private IDisposable? _tints;
    private FreeProperty? _tintProperty;
    private IDisposable? _viewWindow;

    /// <inheritdoc/>
    public void Register(ModuleContext context)
    {
        _biomes = new BiomeRegistry();
        context.Resources.RegisterDecoder(BiomeType, BiomeDefinition.Decode);
        context.Resources.RegisterDecoder(GeneratorType, GeneratorDefinition.Decode);
        context.Resources.RegisterDecoder(FeatureType, FeatureDefinition.Decode);
        context.Resources.RegisterDecoder(StructureType, StructureDefinition.Decode);
        context.Resources.RegisterReloadHandler(BiomeType, reload => ReloadBiomes(context, reload));
        context.Resources.RegisterReloadHandler(GeneratorType, KeepSettings);
        context.Resources.RegisterReloadHandler(FeatureType, KeepSettings);
        context.Resources.RegisterReloadHandler(StructureType, KeepSettings);
        context.Publish<IBiomeRegistry>(_biomes);
        _maps = new BiomeMaps(context, _biomes);
        context.Publish<IBiomeMaps>(_maps);

        if (context.Side == Side.Client) _tintProperty = context.Resources.DeclareProperty(BiomeTints.PropertyName, PropertyType.String);

        // A client never generates: a call that needs a generator fails there instead of giving another world.
        if (context.Side == Side.Server)
        {
            var structures = new StructureRegistry();
            _generators = new GeneratorRegistry(structures);
            _generation = new WorldGeneration(context, _maps, _generators, structures);
            _generators.RegisterSelector(context, BiomeSelectorSettings.DefaultType, NearestSelector.Create);
            _generators.RegisterSelector(context, BiomeSelectorSettings.ThresholdsType, ThresholdSelector.Create);
            context.Publish<IGeneratorRegistry>(_generators);
            context.Publish<IWorldGeneration>(_generation);
            context.Publish<IStructures>(_generation.Structures);
            context.Publish<IPregeneration>(_generation.Pregenerator);
        }
    }

    /// <inheritdoc/>
    public void Initialize(ModuleContext context)
    {
        _biomes!.Build(context.Resources.GetAll<BiomeDefinition>(BiomeType), context.Resources.GetTags(BiomeType), context.Resolve<IBlockRegistry>());
        _maps!.Initialize();
        if (context.IsModuleActive(SavedGeneration.SaveModuleId)) SavedBiomes.Add(context, _maps);
        if (context.IsModuleActive(SentBiomes.ChunksModuleId)) BiomeAttachment.Add(context, _biomes, _maps);
        if (_tintProperty is not null && context.IsModuleActive(BiomeTints.RendererModuleId)) _tints = AddTints(context, _biomes, _maps, _tintProperty);
        _generation?.Initialize();
        if (_generation is not null && context.IsModuleActive(SavedGeneration.SaveModuleId))
        {
            _generation.Follow(SavedStructures.Follow(context));
            _generation.Follow(SavedGeneration.Follow(context, _generation.OnWorldOpened));
        }

        if (_generation is not null && context.IsModuleActive(TemplateExportLink.NetworkModuleId)) _generation.Pregenerator.HasPlayers = FollowPlayers(context);
        if (context.IsModuleActive(TemplateExportLink.NetworkModuleId)) _export = LinkExport(context, _generation?.Structures);
        if (context.IsModuleActive(TemplateExportLink.NetworkModuleId)) _view = LinkView(context, _generation);
        if (context.IsModuleActive(TemplateExportWindow.DebugModuleId))
        {
            bool hasRenderer = context.IsModuleActive(TemplateExportWindow.RendererModuleId);
            _exportWindow = AddExportWindow(context, _export, hasRenderer);
            _viewWindow = AddViewWindow(context, _view, hasRenderer);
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

    /// <inheritdoc/>
    public void Release(ModuleContext context)
    {
        _tints?.Dispose();
        _exportWindow?.Dispose();
        _viewWindow?.Dispose();
        _export?.Dispose();
        _view?.Dispose();
    }

    /// <inheritdoc/>
    public void OnDependencyDisabled(ModuleContext context, ModuleInfo dependency)
    {
        if (dependency.Id is TemplateExportWindow.DebugModuleId or TemplateExportLink.NetworkModuleId)
        {
            _exportWindow?.Dispose();
            _exportWindow = null;
            _viewWindow?.Dispose();
            _viewWindow = null;
        }
        else if (dependency.Id == TemplateExportWindow.RendererModuleId && _exportWindow is not null)
        {
            DropDrawing(_exportWindow, _viewWindow);
        }

        if (dependency.Id == BiomeTints.RendererModuleId)
        {
            _tints?.Dispose();
            _tints = null;
        }

        if (dependency.Id == TemplateExportLink.NetworkModuleId)
        {
            _export?.Dispose();
            _export = null;
            _view?.Dispose();
            _view = null;
            if (_generation is not null) _generation.Pregenerator.HasPlayers = null;
        }
    }

    // Methods of their own, so that the types of the optional dependencies load only when they run.
    private static Func<bool>? FollowPlayers(ModuleContext context) => ConnectedPlayers.Follow(context);

    private static IDisposable AddTints(ModuleContext context, BiomeRegistry biomes, BiomeMaps maps, FreeProperty property) => BiomeTints.Add(context, biomes, maps, property);

    private static void RefreshTints(IDisposable tints) => (tints as BiomeTints)?.Refresh();

    private static IDisposable? LinkExport(ModuleContext context, IStructures? structures) => TemplateExportLink.Create(context, structures);

    private static IDisposable? AddExportWindow(ModuleContext context, IDisposable? link, bool hasRenderer) => TemplateExportWindow.Add(context, link as TemplateExportLink, hasRenderer);

    private static IDisposable? LinkView(ModuleContext context, WorldGeneration? generation) => GenerationViewLink.Create(context, generation);

    private static IDisposable? AddViewWindow(ModuleContext context, IDisposable? link, bool hasRenderer) => GenerationWindow.Add(context, link as GenerationViewLink, hasRenderer);

    private static void DropDrawing(IDisposable export, IDisposable? view)
    {
        (export as TemplateExportWindow)?.DropDrawing();
        (view as GenerationWindow)?.DropDrawing();
    }

    // The colors of a biome decide no block: they change at once, on both sides.
    private void ReloadBiomes(ModuleContext context, ResourceReload reload)
    {
        foreach (string id in reload.Added.Select(r => r.ObjectId).Concat(reload.Removed).Concat(reload.ChangedTags)) reload.Refuse(id, WorldRules.KeptSettings);
        if (_biomes!.ReloadColors(reload, context.Resources.GetAll<BiomeDefinition>(BiomeType), context.Resolve<IBlockRegistry>()) && _tints is not null) RefreshTints(_tints);
    }

    // New settings in an open world would leave seams between its chunks.
    private static void KeepSettings(ResourceReload reload)
    {
        foreach (string id in reload.Added.Concat(reload.Changed).Select(r => r.ObjectId).Concat(reload.Removed).Concat(reload.ChangedTags))
        {
            reload.Refuse(id, WorldRules.KeptSettings);
        }
    }
}
