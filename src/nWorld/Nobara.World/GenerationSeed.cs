// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.CompilerServices;
using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>
/// A seed of 64 bits from which others are derived, one by one, by hashing:
/// the seed of a dimension gives that of a stage, which gives that of a chunk,
/// then that of a feature. A random draw made so depends only on what it is
/// for, never on the order in which the chunks are generated.
/// </summary>
/// <param name="Value">The 64 bits of the seed.</param>
/// <remarks>
/// The order of the derivations matters. Deriving allocates nothing and may be
/// done from any thread. The seeds derived from a given seed never change: the
/// worlds that exist depend on them.
/// </remarks>
/// <example>
/// <code>
/// GenerationSeed trees = dimensionSeed.Derive("example.trees");   // once, at load
/// DerivedRandom random = trees.Derive(chunk).CreateRandom();      // for each chunk
/// </code>
/// </example>
[HotPath]
public readonly record struct GenerationSeed(ulong Value)
{
    // One constant for each kind of derivation, so that a number, a column, and a position give unrelated seeds.
    private const ulong NumberDomain = 0x9E3779B97F4A7C15;
    private const ulong ColumnDomain = 0xC2B2AE3D27D4EB4F;
    private const ulong PositionDomain = 0x165667B19E3779F9;
    private const ulong TextDomain = 0xD6E8FEB86659FD93;

    /// <summary>Derives the seed of a numbered element.</summary>
    /// <param name="number">A number that is the same at every run, such as the rank of an attempt. The run-time index of a resource is not: derive from its identifier.</param>
    /// <returns>The derived seed.</returns>
    public GenerationSeed Derive(ulong number) => Absorb(number, NumberDomain);

    /// <summary>
    /// Derives the seed of what an identifier names, from the characters of the
    /// identifier. The cost grows with its length: in a hot path, derive from
    /// the identifier once and keep the seed.
    /// </summary>
    /// <param name="identifier">The stable identifier, such as that of a dimension, a stage, or a resource. Its case matters.</param>
    /// <returns>The derived seed.</returns>
    public GenerationSeed Derive(ReadOnlySpan<char> identifier)
    {
        ulong hash = 0xCBF29CE484222325;
        foreach (char character in identifier)
        {
            hash = (hash ^ character) * 0x100000001B3;
        }

        return Absorb(hash, TextDomain);
    }

    /// <summary>Derives the seed of a vertical column of the grid.</summary>
    /// <param name="x">The coordinate of the column along X, in blocks or in chunks.</param>
    /// <param name="z">The coordinate of the column along Z, in the same unit.</param>
    /// <returns>The derived seed.</returns>
    public GenerationSeed Derive(int x, int z) => Absorb(Pack(x, z), ColumnDomain);

    /// <summary>Derives the seed of a position.</summary>
    /// <param name="x">The coordinate along X, in blocks or in chunks.</param>
    /// <param name="y">The coordinate along Y, in the same unit.</param>
    /// <param name="z">The coordinate along Z, in the same unit.</param>
    /// <returns>The derived seed.</returns>
    public GenerationSeed Derive(int x, int y, int z) => Absorb(Pack(x, z), PositionDomain).Absorb((uint)y, PositionDomain);

    /// <summary>Derives the seed of a chunk: that of its three coordinates.</summary>
    /// <param name="chunk">The coordinate of the chunk.</param>
    /// <returns>The derived seed.</returns>
    public GenerationSeed Derive(ChunkCoordinate chunk) => Derive(chunk.X, chunk.Y, chunk.Z);

    /// <summary>Derives the seed of a block: that of its three coordinates.</summary>
    /// <param name="block">The coordinate of the block.</param>
    /// <returns>The derived seed.</returns>
    public GenerationSeed Derive(BlockCoordinate block) => Derive(block.X, block.Y, block.Z);

    /// <summary>Creates the random number generator of this seed.</summary>
    /// <returns>A generator at its first draw.</returns>
    public DerivedRandom CreateRandom() => new(this);

    /// <summary>
    /// Mixes 64 bits so that each one changes half of the others: the finalizer
    /// of SplitMix64. Two different values never give the same result.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong Mix(ulong value)
    {
        value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9;
        value = (value ^ (value >> 27)) * 0x94D049BB133111EB;
        return value ^ (value >> 31);
    }

    private static ulong Pack(int x, int z) => ((ulong)(uint)x << 32) | (uint)z;

    private GenerationSeed Absorb(ulong value, ulong domain) => new(Mix((Value ^ Mix(value + domain)) + domain));
}
