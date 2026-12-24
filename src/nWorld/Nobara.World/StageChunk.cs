// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>
/// The chunk that a stage generates, and those around it. The stage writes in
/// its own chunk only; it sees the others exactly as the previous stage left
/// them, however far they have advanced since.
/// </summary>
/// <remarks>
/// A chunk around that the stages do not generate, above or under the band,
/// is there too: air above, the fill of the generator under, and default
/// values for the other data.
/// </remarks>
[HotPath]
public readonly ref struct StageChunk
{
    private readonly ProtoChunk _chunk;
    private readonly PipelineStage _stage;

    internal StageChunk(ProtoChunk chunk, PipelineStage stage) => (_chunk, _stage) = (chunk, stage);

    /// <summary>Gets the coordinate of the chunk.</summary>
    public ChunkCoordinate Coordinate => _chunk.Coordinate;

    /// <summary>Gets the block of the chunk whose three coordinates are the lowest.</summary>
    public BlockCoordinate Origin => VoxelCoordinates.ToBlock(_chunk.Coordinate, default);

    /// <summary>Gets the blocks of the chunk, to change them: <see cref="Write"/> of <see cref="GenerationData.Blocks"/>.</summary>
    public Span<uint> Blocks => Write(GenerationData.Blocks);

    /// <summary>Gets the values of the chunk, to change them. They hold what the previous stages wrote.</summary>
    /// <typeparam name="T">The type of a value.</typeparam>
    /// <param name="data">The kind of value.</param>
    /// <returns>The values, <see cref="GenerationData.Length"/> of them.</returns>
    /// <exception cref="GenerationAccessException">The stage does not declare that it writes them.</exception>
    public Span<T> Write<T>(GenerationData<T> data)
        where T : unmanaged
    {
        int slot = _stage.WriteSlotOf(data);
        if (slot < 0) throw new GenerationAccessException($"The stage '{_stage.Name}' writes '{data}' without declaring it in StageOptions.Writes.");
        return (T[])_chunk.Values[slot]!;
    }

    /// <summary>Gets the values of the chunk, to read them. When the stage writes them too, they show what it has written so far.</summary>
    /// <typeparam name="T">The type of a value.</typeparam>
    /// <param name="data">The kind of value.</param>
    /// <returns>The values.</returns>
    /// <exception cref="GenerationAccessException">The stage does not declare that it reads or writes them.</exception>
    public ReadOnlySpan<T> Read<T>(GenerationData<T> data)
        where T : unmanaged
    {
        int slot = _stage.WriteSlotOf(data);
        return slot >= 0 ? (T[])_chunk.Values[slot]! : Read(data, 0, 0, 0);
    }

    /// <summary>Gets the values of a chunk around this one, as the previous stage left them.</summary>
    /// <typeparam name="T">The type of a value.</typeparam>
    /// <param name="data">The kind of value.</param>
    /// <param name="x">The offset along X, in chunks. The offset 0, 0, 0 is this chunk before the stage.</param>
    /// <param name="y">The offset along Y, in chunks.</param>
    /// <param name="z">The offset along Z, in chunks.</param>
    /// <returns>The values.</returns>
    /// <exception cref="GenerationAccessException">The stage does not declare that it reads them, or that it reads that far.</exception>
    public ReadOnlySpan<T> Read<T>(GenerationData<T> data, int x, int y, int z)
        where T : unmanaged
    {
        if (!_stage.TryGetReadSlot(data, out int slot)) throw new GenerationAccessException($"The stage '{_stage.Name}' reads '{data}' without declaring it in StageOptions.Reads.");
        if (!_stage.Reaches(x, y, z))
        {
            throw new GenerationAccessException($"The stage '{_stage.Name}' reads the chunk at ({x}, {y}, {z}) from its own, farther than the radii of its StageOptions: {_stage.HorizontalRadius} horizontally, {_stage.VerticalRadius} vertically.");
        }

        return (T[])_stage.Pipeline.Read(_chunk, data, slot, x, y, z);
    }

    /// <summary>Gets a block of this chunk or of one around it, as the previous stage left it.</summary>
    /// <param name="block">The block.</param>
    /// <returns>The index of its state.</returns>
    /// <exception cref="GenerationAccessException">The stage does not declare that it reads the blocks, or that it reads that far.</exception>
    /// <remarks>To go through many blocks, read the values of each chunk instead.</remarks>
    public uint GetBlock(BlockCoordinate block)
    {
        ChunkCoordinate chunk = VoxelCoordinates.ToChunk(block);
        return Read(GenerationData.Blocks, chunk.X - Coordinate.X, chunk.Y - Coordinate.Y, chunk.Z - Coordinate.Z)[VoxelCoordinates.ToIndex(block)];
    }

    /// <summary>Changes a block when it is in this chunk, and does nothing otherwise: each chunk places its own part of what crosses its border.</summary>
    /// <param name="block">The block.</param>
    /// <param name="state">The index of its new state.</param>
    /// <returns>Whether the block is in this chunk.</returns>
    /// <exception cref="GenerationAccessException">The stage does not declare that it writes the blocks.</exception>
    public bool TrySetBlock(BlockCoordinate block, uint state)
    {
        Span<uint> blocks = Blocks;
        if (VoxelCoordinates.ToChunk(block) != Coordinate) return false;
        blocks[VoxelCoordinates.ToIndex(block)] = state;
        return true;
    }
}
