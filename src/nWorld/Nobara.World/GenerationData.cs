// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.InteropServices;
using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>
/// A kind of value that the stages of a generator write in each chunk that
/// they generate: the blocks (<see cref="Blocks"/>), or what a module adds,
/// such as a coarse density that a later stage reads.
/// </summary>
/// <remarks>Instances are immutable and compared by reference: keep one in a static field, and use it for every generator.</remarks>
public abstract class GenerationData
{
    private protected GenerationData(string name, int length)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        Name = name;
        Length = length;
    }

    /// <summary>Gets the state of each block of the chunk, by local index (<see cref="VoxelCoordinates.ToIndex(LocalBlockCoordinate)"/>). Everything is air before the first stage.</summary>
    public static GenerationData<uint> Blocks { get; } = new("nobara.world.blocks", Chunk.Volume);

    /// <summary>
    /// Gets the biome of each cell of 4 × 4 × 4 blocks of the chunk, by its
    /// index in <see cref="Generator.Biomes"/>: X varies first, then Z, then Y
    /// (<see cref="BiomeMap.ToCell(BlockCoordinate)"/>). The selector of the generator fills it
    /// before the first stage. A stage that knows better, such as one that
    /// finds caves, writes other indices; one that is not in the list gives
    /// the placeholder.
    /// </summary>
    public static GenerationData<ushort> Biomes { get; } = new("nobara.world.biomes", BiomeMap.CellCount);

    /// <summary>Gets the layer of the highest opaque block in each column of a finished chunk, or <see cref="NoTop"/>.</summary>
    internal static GenerationData<sbyte> Tops { get; } = new("nobara.world.tops", VoxelCoordinates.ChunkSize * VoxelCoordinates.ChunkSize);

    internal const sbyte NoTop = -1;

    /// <summary>Gets the name, for messages: the identifier of the module, a dot, and a name.</summary>
    public string Name { get; }

    /// <summary>Gets the number of values in each chunk.</summary>
    public int Length { get; }

    internal abstract Array CreateValues();

    /// <summary>Gets the bytes of an array that <see cref="CreateValues"/> made.</summary>
    internal abstract ReadOnlySpan<byte> AsBytes(Array values);

    /// <summary>Returns the name.</summary>
    /// <returns>The name.</returns>
    public override string ToString() => Name;
}

/// <summary>A kind of value of type <typeparamref name="T"/> that the stages of a generator write in each chunk.</summary>
/// <typeparam name="T">The type of a value; every value is its default before the first stage that writes it.</typeparam>
/// <example>
/// <code>
/// // One value for each block of 4 × 4 × 4, corners included.
/// private static readonly GenerationData&lt;float&gt; s_density = new("example.terrain.density", 9 * 9 * 9);
/// </code>
/// </example>
public sealed class GenerationData<T> : GenerationData
    where T : unmanaged
{
    /// <summary>Declares a kind of value.</summary>
    /// <param name="name">The identifier of the module, a dot, and a name: <c>example.terrain.density</c>.</param>
    /// <param name="length">The number of values in each chunk.</param>
    public GenerationData(string name, int length)
        : base(name, length)
    {
    }

    internal override Array CreateValues() => new T[Length];

    internal override ReadOnlySpan<byte> AsBytes(Array values) => MemoryMarshal.AsBytes<T>((T[])values);
}
