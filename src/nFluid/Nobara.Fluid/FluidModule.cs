// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Resources;

[assembly: ModuleEntry(typeof(Nobara.Fluid.FluidModule))]

namespace Nobara.Fluid;

/// <summary>
/// The module of the fluids: it defines the resource type <c>Fluid</c>, and
/// publishes <see cref="IFluidRegistry"/>.
/// </summary>
public sealed class FluidModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.fluid";

    /// <summary>The type prefix of the identifiers of fluids: <c>fluid</c>.</summary>
    public const string FluidType = "fluid";

    private FluidRegistry? _fluids;

    /// <inheritdoc/>
    public void Register(ModuleContext context)
    {
        _fluids = new FluidRegistry(context.Logger);
        context.Resources.RegisterDecoder(FluidType, FluidDefinition.Decode);
        context.Resources.RegisterReloadHandler(FluidType, KeepFluids);
        context.Publish<IFluidRegistry>(_fluids);
    }

    /// <inheritdoc/>
    public void Initialize(ModuleContext context)
    {
        _fluids!.Build(context.Resources.GetAll<FluidDefinition>(FluidType));
        context.Logger.Info($"The fluid registry holds {_fluids.Fluids.Count} fluids.");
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
