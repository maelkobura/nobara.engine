// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Voxel;
using Nobara.Voxel.Renderer;

namespace Nobara.Fluid.Renderer;

/// <summary>The colors that the biomes give to the fluids. It names no type of nWorld, which may be absent.</summary>
internal abstract class FluidBiomes : IDisposable
{
    /// <summary>The identifier of nWorld, an optional dependency.</summary>
    public const string WorldModuleId = "nobara.world";

    /// <summary>The value of the table for a fluid that keeps its own color in a biome.</summary>
    public const byte Own = 0xFF;

    /// <summary>Asks for the colors of the fluids in each biome.</summary>
    /// <param name="palette">The palette.</param>
    /// <param name="fluids">The fluids.</param>
    /// <param name="stride">The number of entries per biome: one per index of a fluid.</param>
    /// <returns>The index of the color, biome by biome, or <see cref="Own"/>; <see langword="null"/> when no fluid asks for a color of its biome.</returns>
    public abstract byte[]? Request(ITintPalette palette, IReadOnlyList<Fluid> fluids, int stride);

    /// <summary>Makes what holds the biomes of one chunk for a remesh.</summary>
    public abstract FrozenBiomes CreateFrozen();

    /// <inheritdoc/>
    public abstract void Dispose();
}

/// <summary>The biomes of one chunk, frozen for the job that meshes it.</summary>
internal abstract class FrozenBiomes
{
    /// <summary>Keeps the biomes of a chunk.</summary>
    /// <returns><see langword="false"/> when they are not known: every fluid has its own color.</returns>
    [HotPath]
    public abstract bool TryFreeze(Grid grid, ChunkCoordinate chunk);

    /// <summary>Gets the index of the biome of a cell of the chunk.</summary>
    [HotPath]
    public abstract int GetBiome(int x, int y, int z);
}
