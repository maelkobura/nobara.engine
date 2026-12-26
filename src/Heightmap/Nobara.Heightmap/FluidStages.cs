// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Fluid;
using Nobara.Fluid.World;
using Nobara.World;

namespace Nobara.Heightmap;

/// <summary>The stages of the fluids. Only what calls this class loads the types of nFluid.</summary>
[UsesOptionalDependency("nobara.fluid")]
[UsesOptionalDependency(ModuleId)]
internal static class FluidStages
{
    /// <summary>The module that places fluids during generation.</summary>
    public const string ModuleId = "nobara.fluid.world";

    public static void AddSea(StageList stages, ModuleContext context, SeaSettings sea)
    {
        (IFluidGeneration tools, IFluidRegistry fluids) = (context.Resolve<IFluidGeneration>(), context.Resolve<IFluidRegistry>());
        var options = new StageOptions { Reads = [HeightmapStages.Heights], Writes = [GenerationData.Blocks, FluidGeneration.Cells] };
        stages.Add(HeightmapStages.Sea, options, stage => new SeaStage(tools.CreateFill(stage.Dimension, fluids.Get(sea.FluidId), sea.IsReservoir), sea));
    }

    public static void AddPools(StageList stages, ModuleContext context, HeightmapSettings settings)
    {
        (IFluidGeneration tools, IFluidRegistry fluids) = (context.Resolve<IFluidGeneration>(), context.Resolve<IFluidRegistry>());
        stages.Add(HeightmapStages.Pools, FluidPools.Options(HeightmapStages.Heights), stage =>
        {
            // The rank of a kind gives its draws: one added after the others moves none of them.
            FluidPool Create(PoolSettings pool, int rank, string kind, bool isOnSurface) => new(fluids.Get(pool.FluidId), stage.StageSeed.Derive(kind).Derive((ulong)rank))
            {
                IsOnSurface = isOnSurface,
                Count = pool.Count,
                Radius = pool.Radius,
                Depth = pool.Depth,
                MinY = pool.MinY,
                MaxY = pool.MaxY,
                IsReservoir = pool.IsReservoir,
                CanLeak = pool.CanLeak,
            };
            FluidPool[] pools = [.. settings.Lakes.Select((p, i) => Create(p, i, "lakes", true)), .. settings.Pockets.Select((p, i) => Create(p, i, "pockets", false))];
            return new PoolStage(tools.CreatePools(stage.Dimension, pools, HeightmapStages.Heights));
        });
    }

    private sealed class SeaStage(FluidFill fill, SeaSettings sea) : IGenerationStage
    {
        [HotPath]
        public void Run(in StageChunk chunk) => fill.FillUnder(chunk, sea.Level, sea.FloodsCaves ? default : chunk.Read(HeightmapStages.Heights));
    }

    private sealed class PoolStage(FluidPools pools) : IGenerationStage
    {
        [HotPath]
        public void Run(in StageChunk chunk) => pools.Run(chunk);
    }
}
