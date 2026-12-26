// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.World;

namespace Nobara.Fluid.World;

/// <summary>
/// A kind of pool: a fluid at rest in the hollows of the terrain, such as the
/// lakes of a plain or the lava at the bottom of caves (<see cref="FluidPools"/>).
/// </summary>
/// <param name="Fluid">The fluid.</param>
/// <param name="Seed">The seed of its draws. Derive it from that of the stage and from a name of its own, so that adding a kind of pool leaves the others where they are.</param>
public sealed record FluidPool(Fluid Fluid, GenerationSeed Seed)
{
    /// <summary>The largest <see cref="Radius"/>.</summary>
    public const int MaxRadius = 15;

    /// <summary>The largest <see cref="Depth"/>.</summary>
    public const int MaxDepth = 16;

    /// <summary>The largest <see cref="Count"/>.</summary>
    public const double MaxCount = 1024;

    /// <summary>Gets whether the pools start on the ground, under the sky; otherwise, they start in a cave.</summary>
    public bool IsOnSurface { get; init; }

    /// <summary>
    /// Gets the number of attempts, above 0: for each area of 32 × 32 blocks on
    /// the surface, for each cube of 32 blocks underground. A fraction is a
    /// chance. An attempt that finds no closed hollow, or that falls in the
    /// rock, places nothing.
    /// </summary>
    public double Count { get; init; } = 1;

    /// <summary>Gets how far a pool goes from its origin along X and Z, from 1 to <see cref="MaxRadius"/> blocks. A larger hollow stays dry.</summary>
    public int Radius { get; init; } = MaxRadius;

    /// <summary>Gets the most blocks between the origin of a pool and its surface, from 1 to <see cref="MaxDepth"/>. Each pool draws its own, up to this one.</summary>
    public int Depth { get; init; } = 4;

    /// <summary>Gets the lowest height where a pool starts, or <see langword="null"/> for that of the band.</summary>
    public int? MinY { get; init; }

    /// <summary>Gets the greatest height where a pool starts, or <see langword="null"/> for that of the band.</summary>
    public int? MaxY { get; init; }

    /// <summary>Gets whether its cells are marked as a reservoir: they give fluid and never empty.</summary>
    public bool IsReservoir { get; init; }

    /// <summary>
    /// Gets whether a hollow with a hole in its bottom, such as one over a
    /// cave, is filled too, from the origin of the pool up. Its fluid runs out
    /// through the hole once the chunks are loaded: the world is not at rest
    /// there. Otherwise, such a hollow stays dry.
    /// </summary>
    public bool CanLeak { get; init; }
}
