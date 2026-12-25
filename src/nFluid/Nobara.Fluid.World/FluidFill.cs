// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Voxel;
using Nobara.World;

namespace Nobara.Fluid.World;

/// <summary>
/// Fills cells of a chunk that a stage generates, each up to the capacity that
/// its block leaves. The cells of a fluid of the mode
/// <see cref="FluidMode.Levels"/> are sources.
/// </summary>
/// <remarks>
/// <para>
/// The stage declares that it writes <see cref="GenerationData.Blocks"/> and
/// <see cref="FluidGeneration.Cells"/>. A block that fluids destroy, such as a
/// flower, leaves its cell to the fluid; one of several cells stays, in a dry
/// cell, and the fluid destroys it once it is in the world.
/// </para>
/// <para>
/// A cell that already holds fluid keeps it. nFluid looks at a chunk that
/// loads: what is closed on its sides and under it sleeps, and the rest runs.
/// </para>
/// </remarks>
public sealed class FluidFill
{
    private const int Layer = VoxelCoordinates.ChunkSize * VoxelCoordinates.ChunkSize;

    private readonly RoomTable _rooms;
    private readonly FluidCell _full;
    private readonly int _minY;
    private readonly int _maxY;

    internal FluidFill(DimensionGeneration dimension, RoomTable rooms, Fluid fluid, bool isReservoir)
    {
        _rooms = rooms;
        _full = new FluidCell(fluid, FluidCell.Full, fluid.Mode == FluidMode.Levels, isReservoir);
        (_minY, _maxY) = (dimension.MinY, dimension.MaxY);
        (Fluid, IsReservoir) = (fluid, isReservoir);
    }

    /// <summary>Gets the fluid.</summary>
    public Fluid Fluid { get; }

    /// <summary>Gets whether the cells are marked as a reservoir.</summary>
    public bool IsReservoir { get; }

    /// <summary>Fills one cell when it is in this chunk, such as a spring in the wall of a cave: its fluid runs once the chunk is loaded.</summary>
    /// <param name="chunk">The chunk.</param>
    /// <param name="position">The cell.</param>
    /// <returns>Whether the cell was filled: it is in the chunk and in the band, its block leaves room, and it held nothing.</returns>
    /// <exception cref="GenerationAccessException">The stage does not declare what the tool writes.</exception>
    [HotPath]
    public bool TryPlace(in StageChunk chunk, BlockCoordinate position)
    {
        Span<uint> blocks = chunk.Blocks;
        Span<FluidCell> cells = chunk.Write(FluidGeneration.Cells);
        if (VoxelCoordinates.ToChunk(position) != chunk.Coordinate || position.Y < _minY || position.Y > _maxY) return false;
        int index = VoxelCoordinates.ToIndex(position);
        return cells[index].IsEmpty && Fill(blocks, cells, index);
    }

    /// <summary>Fills every cell of the chunk up to a height, caves included: nothing there is left open, so the mass is at rest.</summary>
    /// <param name="chunk">The chunk.</param>
    /// <param name="level">The height of the highest cells.</param>
    /// <exception cref="GenerationAccessException">The stage does not declare what the tool writes.</exception>
    [HotPath]
    public void FillUnder(in StageChunk chunk, int level) => FillUnder(chunk, level, default);

    /// <summary>
    /// Fills the cells over the ground up to a height, such as a sea whose caves
    /// stay dry. The mass is at rest if no cave opens on it: the stage that
    /// carves them keeps the blocks that touch it.
    /// </summary>
    /// <param name="chunk">The chunk.</param>
    /// <param name="level">The height of the highest cells.</param>
    /// <param name="ground">The height of the highest block of the ground in each of the 1,024 columns of blocks of the chunk, X varying first, then Z; the cells at that height or lower stay dry. Empty: every cell is filled.</param>
    /// <exception cref="ArgumentException"><paramref name="ground"/> does not hold 1,024 values.</exception>
    /// <exception cref="GenerationAccessException">The stage does not declare what the tool writes.</exception>
    [HotPath]
    public void FillUnder(in StageChunk chunk, int level, ReadOnlySpan<int> ground)
    {
        if (!ground.IsEmpty && ground.Length != Layer) throw new ArgumentException("A chunk has 1,024 columns of blocks.", nameof(ground));
        Span<uint> blocks = chunk.Blocks;
        Span<FluidCell> cells = chunk.Write(FluidGeneration.Cells);
        int bottom = chunk.Origin.Y;
        long last = Math.Min((long)Math.Min(level, _maxY) - bottom, VoxelCoordinates.ChunkSize - 1);
        for (int y = (int)Math.Clamp((long)_minY - bottom, 0, VoxelCoordinates.ChunkSize); y <= last; y++)
        {
            for (int column = 0; column < Layer; column++)
            {
                if (!ground.IsEmpty && ground[column] >= bottom + y) continue;
                int index = (y * Layer) + column;
                if (cells[index].IsEmpty) Fill(blocks, cells, index);
            }
        }
    }

    /// <summary>Fills a cell of the chunk, whatever it holds.</summary>
    [HotPath]
    internal bool Fill(Span<uint> blocks, Span<FluidCell> cells, int index)
    {
        uint state = blocks[index];
        int amount = _rooms.IsFragile(state) ? 0 : _rooms.Get(state).Amount;
        if (amount == 0) return false;
        if (_rooms.IsSwept(state)) blocks[index] = 0;
        cells[index] = _full.WithAmount(amount);
        return true;
    }
}
