// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Voxel;
using Nobara.World;

namespace Nobara.Fluid.World;

/// <summary>What the generation stages write for the fluids.</summary>
public static class FluidGeneration
{
    /// <summary>
    /// Gets the fluid of each cell of a chunk, by local index
    /// (<see cref="VoxelCoordinates.ToIndex(LocalBlockCoordinate)"/>); empty before the
    /// first stage that writes it. It enters the world with the blocks, and
    /// what a later stage left no room for is cut.
    /// </summary>
    /// <remarks>
    /// nWorld cuts the blocks beyond the band, and not these cells: a stage
    /// that writes them without the tools of <see cref="IFluidGeneration"/> stays
    /// inside the band by itself.
    /// </remarks>
    public static GenerationData<FluidCell> Cells { get; } = new("nobara.fluid.world.cells", Chunk.Volume);
}

/// <summary>
/// The tools with which a generation stage places fluids. It exists on the
/// server only: resolve it with <c>context.TryResolve</c> in a module that also
/// runs on the client.
/// </summary>
/// <remarks>
/// Create the tools when a stage is created: nFluid has started then. A tool is
/// immutable, and any thread uses it.
/// </remarks>
public interface IFluidGeneration
{
    /// <summary>Creates what fills cells with a fluid.</summary>
    /// <param name="dimension">The dimension, whose band the fluid never leaves.</param>
    /// <param name="fluid">The fluid.</param>
    /// <param name="isReservoir">Whether the cells are marked as a reservoir: they give fluid and never empty.</param>
    /// <returns>The tool.</returns>
    /// <exception cref="ArgumentException">No module defines the fluid any longer.</exception>
    FluidFill CreateFill(DimensionGeneration dimension, Fluid fluid, bool isReservoir = false);

    /// <summary>Creates what fills the hollows of the terrain: lakes, and pockets in caves.</summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="pools">The kinds of pool.</param>
    /// <param name="heights">
    /// The height of the highest block of the ground in each of the 1,024
    /// columns of blocks of a chunk, X varying first, then Z, the same in every
    /// chunk of a column. The pools of the surface need it; without it, those
    /// underground may be at any height.
    /// </param>
    /// <returns>The tool.</returns>
    /// <exception cref="ArgumentException">A pool is on the surface and there are no heights, or these do not hold 1,024 values.</exception>
    FluidPools CreatePools(DimensionGeneration dimension, IReadOnlyList<FluidPool> pools, GenerationData<int>? heights = null);
}
