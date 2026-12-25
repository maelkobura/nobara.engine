// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.World;

[assembly: ModuleEntry(typeof(Nobara.Fluid.World.FluidWorldModule))]
[assembly: DeterministicGeneration]

namespace Nobara.Fluid.World;

/// <summary>
/// The extension of nFluid for world generation: the stages of nWorld write
/// <see cref="FluidGeneration.Cells"/>, with the tools of
/// <see cref="IFluidGeneration"/>, and the chunks enter the world with that
/// fluid. A client loads it and generates nothing.
/// </summary>
public sealed class FluidWorldModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.fluid.world";

    private FluidGenerationTools? _tools;

    /// <inheritdoc/>
    public void Register(ModuleContext context)
    {
        if (context.Side != Side.Server) return;
        _tools = new FluidGenerationTools();
        context.Publish<IFluidGeneration>(_tools);
    }

    /// <inheritdoc/>
    public void Initialize(ModuleContext context)
    {
        if (_tools is null) return;
        IFluidLayer layer = context.Resolve<IFluidLayer>();
        _tools.Initialize(layer, context.Resolve<IBlockRegistry>());
        _ = context.Resolve<IGeneratorRegistry>().RegisterOutput(context, FluidGeneration.Cells, (cells, content) => layer.SetContent(content, cells));
    }
}
