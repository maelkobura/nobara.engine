// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Resources;
using Nobara.Voxel;

[assembly: ModuleEntry(typeof(Nobara.Fluid.FluidModule))]

namespace Nobara.Fluid;

/// <summary>
/// The module of the fluids: it defines the resource types <c>Fluid</c> and
/// <c>FluidReaction</c>, and holds the fluid of each cell beside its block. It
/// publishes <see cref="IFluidRegistry"/>, <see cref="IFluidReactions"/>,
/// <see cref="IFluidLayer"/>, which only a server writes, and
/// <see cref="IFluidSimulation"/>, which moves the fluids there.
/// </summary>
public sealed class FluidModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.fluid";

    /// <summary>The type prefix of the identifiers of fluids: <c>fluid</c>.</summary>
    public const string FluidType = "fluid";

    /// <summary>The type prefix of the identifiers of reactions: <c>fluidreaction</c>.</summary>
    public const string ReactionType = "fluidreaction";

    private FluidRegistry? _fluids;
    private FluidReactionRegistry? _reactions;
    private CapacityTable? _capacities;
    private FluidLayer? _layer;
    private FluidSimulation? _simulation;
    private IDisposable? _inspection;
    private IDisposable? _replication;
    private IDisposable? _light;
    private IDisposable? _debug;

    /// <summary>Gets what asks the server about its simulation; <see langword="null"/> without nNetwork.</summary>
    internal IDisposable? Inspection => _inspection;

    /// <summary>Gets what sends the changes to the clients, or receives them; <see langword="null"/> without nNetwork.Voxel.</summary>
    internal IDisposable? Replication => _replication;

    /// <summary>Gets what gives the fluids to the light; <see langword="null"/> without nLighting, or when no fluid emits or filters light.</summary>
    internal IDisposable? Light => _light;

    /// <inheritdoc/>
    public void Register(ModuleContext context)
    {
        _fluids = new FluidRegistry(context.Logger);
        _reactions = new FluidReactionRegistry(context.Logger);
        _capacities = new CapacityTable(context);
        _layer = new FluidLayer(_fluids, _capacities, context.Side == Side.Server);
        _simulation = new FluidSimulation(context, _layer, _capacities, _fluids);
        context.Resources.RegisterDecoder(FluidType, FluidDefinition.Decode);
        context.Resources.RegisterReloadHandler(FluidType, KeepFluids);
        context.Resources.RegisterDecoder(ReactionType, FluidReactionDefinition.Decode);
        context.Resources.RegisterReloadHandler(ReactionType, KeepFluids);
        context.Publish<IFluidRegistry>(_fluids);
        context.Publish<IFluidReactions>(_reactions);
        context.Publish<IFluidLayer>(_layer);
        context.Publish<IFluidSimulation>(_simulation);
    }

    /// <inheritdoc/>
    public void Initialize(ModuleContext context)
    {
        _fluids!.Build(context.Resources.GetAll<FluidDefinition>(FluidType));
        _reactions!.Load(context.Resources.GetAll<FluidReactionDefinition>(ReactionType), _fluids, context.Resolve<IBlockRegistry>());
        _layer!.Initialize(context);
        _simulation!.Initialize();
        if (context.IsModuleActive(FluidInspection.NetworkModuleId)) _inspection = Inspect(context, _simulation);
        if (context.IsModuleActive(FluidReplication.ModuleId)) _replication = Replicate(context, _layer, _fluids);
        if (context.IsModuleActive(FluidLight.ModuleId)) _light = AddLight(context, _layer, _fluids);
        if (context.IsModuleActive(FluidDebugWindow.DebugModuleId)) _debug = AddDebugWindow(context, _inspection, _fluids, context.IsModuleActive(FluidDebugWindow.RendererModuleId));
        context.Logger.Info($"The fluid registry holds {_fluids.Fluids.Count} fluids.");
    }

    /// <inheritdoc/>
    /// <remarks>The capacities are computed here: nVoxel froze the shapes when it started.</remarks>
    public void Start(ModuleContext context)
    {
        _capacities!.Build(context, context.Resolve<IBlockRegistry>(), context.Resolve<IShapeRegistry>());
        _simulation!.Start(_fluids!.Fluids, _reactions!.Build(context.Resolve<IBlockRegistry>()));
    }

    /// <inheritdoc/>
    public void Release(ModuleContext context)
    {
        _debug?.Dispose();
        _light?.Dispose();
        _replication?.Dispose();
        _inspection?.Dispose();
    }

    /// <inheritdoc/>
    public void OnDependencyDisabled(ModuleContext context, ModuleInfo dependency)
    {
        if (dependency.Id is FluidDebugWindow.DebugModuleId or FluidInspection.NetworkModuleId)
        {
            _debug?.Dispose();
            _debug = null;
        }
        else if (dependency.Id == FluidDebugWindow.RendererModuleId && _debug is not null)
        {
            DropDrawing(_debug);
        }

        if (dependency.Id == FluidLight.ModuleId)
        {
            _light?.Dispose();
            _light = null;
        }

        if (dependency.Id is FluidReplication.ModuleId or FluidInspection.NetworkModuleId)
        {
            _replication?.Dispose();
            _replication = null;
        }

        if (dependency.Id == FluidInspection.NetworkModuleId)
        {
            _inspection?.Dispose();
            _inspection = null;
        }
    }

    // Methods of their own, so that the types of the optional dependencies load only when they run.
    private static IDisposable? Inspect(ModuleContext context, FluidSimulation simulation) => FluidInspection.Create(context, simulation);

    private static IDisposable Replicate(ModuleContext context, FluidLayer layer, FluidRegistry fluids) => FluidReplication.Create(context, layer, fluids);

    private static IDisposable? AddLight(ModuleContext context, FluidLayer layer, FluidRegistry fluids) => FluidLight.Create(context, layer, fluids);

    private static IDisposable? AddDebugWindow(ModuleContext context, IDisposable? inspection, FluidRegistry fluids, bool hasRenderer) =>
        FluidDebugWindow.Add(context, inspection as FluidInspection, fluids, hasRenderer);

    private static void DropDrawing(IDisposable window) => (window as FluidDebugWindow)?.DropDrawing();

    // The cells of an open world hold the indices of its fluids, and its reactions are compiled for these.
    private static void KeepFluids(ResourceReload reload)
    {
        const string Reason = "an open world keeps its fluids and their reactions; restart the context to use the new ones";
        foreach (string id in reload.Added.Concat(reload.Changed).Select(r => r.ObjectId).Concat(reload.Removed).Concat(reload.ChangedTags))
        {
            reload.Refuse(id, Reason);
        }
    }
}
