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
/// The module of the fluids: it defines the resource type <c>Fluid</c>, and
/// holds the fluid of each cell beside its block. It publishes
/// <see cref="IFluidRegistry"/>, <see cref="IFluidLayer"/>, which only a
/// server writes, and <see cref="IFluidSimulation"/>, which moves the fluids
/// there.
/// </summary>
public sealed class FluidModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.fluid";

    /// <summary>The type prefix of the identifiers of fluids: <c>fluid</c>.</summary>
    public const string FluidType = "fluid";

    private FluidRegistry? _fluids;
    private CapacityTable? _capacities;
    private FluidLayer? _layer;
    private FluidSimulation? _simulation;

    /// <inheritdoc/>
    public void Register(ModuleContext context)
    {
        _fluids = new FluidRegistry(context.Logger);
        _capacities = new CapacityTable(context);
        _layer = new FluidLayer(_fluids, _capacities, context.Side == Side.Server);
        _simulation = new FluidSimulation(context, _layer, _capacities);
        context.Resources.RegisterDecoder(FluidType, FluidDefinition.Decode);
        context.Resources.RegisterReloadHandler(FluidType, KeepFluids);
        context.Publish<IFluidRegistry>(_fluids);
        context.Publish<IFluidLayer>(_layer);
        context.Publish<IFluidSimulation>(_simulation);
    }

    /// <inheritdoc/>
    public void Initialize(ModuleContext context)
    {
        _fluids!.Build(context.Resources.GetAll<FluidDefinition>(FluidType));
        _layer!.Initialize(context);
        _simulation!.Initialize();
        context.Logger.Info($"The fluid registry holds {_fluids.Fluids.Count} fluids.");
    }

    /// <inheritdoc/>
    /// <remarks>The capacities are computed here: nVoxel froze the shapes when it started.</remarks>
    public void Start(ModuleContext context)
    {
        _capacities!.Build(context, context.Resolve<IBlockRegistry>(), context.Resolve<IShapeRegistry>());
        _simulation!.Start(_fluids!.Fluids);
    }

    // The cells of an open world hold the indices of its fluids.
    private static void KeepFluids(ResourceReload reload)
    {
        const string Reason = "an open world keeps its fluids; restart the context to use the new ones";
        foreach (string id in reload.Added.Concat(reload.Changed).Select(r => r.ObjectId).Concat(reload.Removed).Concat(reload.ChangedTags))
        {
            reload.Refuse(id, Reason);
        }
    }
}
