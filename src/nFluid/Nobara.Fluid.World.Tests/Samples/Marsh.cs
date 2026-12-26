// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Fluid.World;
using Nobara.World;

namespace Nobara.Fluid.World.Tests.Samples;

/// <summary>The stages of the guide "Add a lake to a generator".</summary>
public static class Marsh
{
    /// <summary>Adds the lakes and the sea to a generator that writes the heights of its ground.</summary>
    public static void AddFluids(StageList stages, ModuleContext context, GenerationData<int> heights)
    {
        IFluidGeneration tools = context.Resolve<IFluidGeneration>();
        IFluidRegistry fluids = context.Resolve<IFluidRegistry>();
        stages.Add(
            "example.game.sea",
            new StageOptions { Reads = [heights], Writes = [GenerationData.Blocks, FluidGeneration.Cells] },
            stage => new Sea(tools.CreateFill(stage.Dimension, fluids.Get("fluid:example.game.water")), heights));
        stages.Add("example.game.lakes", FluidPools.Options(heights), stage =>
        {
            var lake = new FluidPool(fluids.Get("fluid:example.game.water"), stage.StageSeed.Derive("lake"))
            {
                IsOnSurface = true,
                Count = 6,
                Radius = 12,
                Depth = 5,
            };
            var lava = new FluidPool(fluids.Get("fluid:example.game.lava"), stage.StageSeed.Derive("lava")) { Count = 2, MaxY = -10 };
            return new Lakes(tools.CreatePools(stage.Dimension, [lake, lava], heights));
        });
    }
}

/// <summary>Fills what is over the ground, up to the height 4.</summary>
public sealed class Sea(FluidFill fill, GenerationData<int> heights) : IGenerationStage
{
    /// <inheritdoc/>
    [HotPath]
    public void Run(in StageChunk chunk) => fill.FillUnder(chunk, 4, chunk.Read(heights));
}

/// <summary>Fills the hollows.</summary>
public sealed class Lakes(FluidPools pools) : IGenerationStage
{
    /// <inheritdoc/>
    [HotPath]
    public void Run(in StageChunk chunk) => pools.Run(chunk);
}
