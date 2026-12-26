// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Voxel;
using Nobara.World;

namespace Nobara.Fluid.World;

/// <summary>
/// Fills the hollows of the terrain with fluids that are at rest from the
/// start. A pool starts from a drawn cell and takes every open cell that
/// touches it, up to its level. When that goes out of its radius, onto another
/// fluid, or out of the band, the hollow is not closed there: the level goes no
/// higher, or nothing is placed, unless the pool may leak
/// (<see cref="FluidPool.CanLeak"/>).
/// </summary>
/// <remarks>
/// <para>
/// Create a stage with <see cref="Options"/> and call <see cref="Run"/> from it, once
/// the blocks are in place: a later stage that opens a wall lets the fluid out.
/// </para>
/// <para>
/// A chunk finds by itself every pool that touches it, from the blocks that the
/// previous stage left, and fills its own part, so the order of the chunks
/// changes nothing. Two closed pools never cut each other: when the cells of two
/// of them touch, one is inside the other. Each cell goes to the highest pool
/// that takes it, whatever their fluids.
/// </para>
/// </remarks>
public sealed class FluidPools
{
    /// <summary>How far under the cell drawn a pool underground looks for a floor.</summary>
    internal const int MaxFall = 8;

    private const int Size = VoxelCoordinates.ChunkSize;

    private readonly DimensionGeneration _dimension;
    private readonly RoomTable _rooms;
    private readonly (FluidPool Pool, FluidFill Fill)[] _pools;
    private readonly GenerationData<int>? _heights;

    internal FluidPools(DimensionGeneration dimension, RoomTable rooms, (FluidPool Pool, FluidFill Fill)[] pools, GenerationData<int>? heights) =>
        (_dimension, _rooms, _pools, _heights) = (dimension, rooms, pools, heights);

    /// <summary>Gets what a stage that places pools reads and writes.</summary>
    /// <param name="heights">The heights given to <see cref="IFluidGeneration.CreatePools"/>, if any.</param>
    /// <returns>The options: one chunk around, for the blocks and the fluids.</returns>
    public static StageOptions Options(GenerationData<int>? heights = null) => new()
    {
        HorizontalRadius = 1,
        VerticalRadius = 1,
        Reads = heights is null ? [GenerationData.Blocks, FluidGeneration.Cells] : [GenerationData.Blocks, FluidGeneration.Cells, heights],
        Writes = [GenerationData.Blocks, FluidGeneration.Cells],
    };

    internal static void Check(IReadOnlyList<FluidPool> pools, GenerationData<int>? heights)
    {
        if (heights is not null && heights.Length != Size * Size) throw new ArgumentException($"'{heights}' holds {heights.Length} values, and a chunk has 1,024 columns of blocks.", nameof(heights));
        foreach (FluidPool pool in pools)
        {
            if (pool.IsOnSurface && heights is null) throw new ArgumentException($"A pool of '{pool.Fluid}' is on the surface: give the heights of the ground.", nameof(heights));
            if (!(pool.Count > 0 && pool.Count <= FluidPool.MaxCount)) throw new ArgumentException($"The count of a pool of '{pool.Fluid}' must be above 0, and {FluidPool.MaxCount} at most.", nameof(pools));
            if (pool.Radius is < 1 or > FluidPool.MaxRadius) throw new ArgumentException($"The radius of a pool of '{pool.Fluid}' must be from 1 to {FluidPool.MaxRadius} blocks.", nameof(pools));
            if (pool.Depth is < 1 or > FluidPool.MaxDepth) throw new ArgumentException($"The depth of a pool of '{pool.Fluid}' must be from 1 to {FluidPool.MaxDepth} blocks.", nameof(pools));
        }
    }

    /// <summary>Places the part of each pool that is in a chunk.</summary>
    /// <param name="chunk">The chunk.</param>
    /// <exception cref="GenerationAccessException">The stage was not declared with <see cref="Options"/>.</exception>
    [HotPath]
    public void Run(in StageChunk chunk)
    {
        Span<uint> blocks = chunk.Blocks;
        Span<FluidCell> cells = chunk.Write(FluidGeneration.Cells);

        // The level of the pool that holds each cell, counted from under the chunk; 0 without.
        Span<byte> levels = stackalloc byte[Chunk.Volume];
        levels.Clear();
        Span<ushort> found = stackalloc ushort[PoolSearch.Volume];
        Span<ulong> seen = stackalloc ulong[(PoolSearch.Volume + 63) / 64];
        var search = new PoolSearch(chunk, _rooms, _dimension, found, seen);
        foreach ((FluidPool pool, FluidFill fill) in _pools)
        {
            // Always from the lowest neighbor: where two pools have the same level, every chunk keeps the same one.
            for (int y = pool.IsOnSurface ? 0 : -1; y <= (pool.IsOnSurface ? 0 : 1); y++)
            {
                for (int z = -1; z <= 1; z++)
                {
                    for (int x = -1; x <= 1; x++) Place(chunk, pool, fill, (x, y, z), ref search, blocks, cells, levels);
                }
            }
        }
    }

    // The pools drawn in one chunk, or in one column of chunks for the surface.
    [HotPath]
    private void Place(in StageChunk chunk, FluidPool pool, FluidFill fill, (int X, int Y, int Z) from, ref PoolSearch search, Span<uint> blocks, Span<FluidCell> cells, Span<byte> levels)
    {
        (int cx, int cy, int cz) = (chunk.Coordinate.X + from.X, chunk.Coordinate.Y + from.Y, chunk.Coordinate.Z + from.Z);
        GenerationSeed seed = pool.IsOnSurface ? pool.Seed.Derive(cx, cz) : pool.Seed.Derive(cx, cy, cz);
        DerivedRandom random = seed.CreateRandom();
        int count = (int)pool.Count;
        count += random.NextBoolean(pool.Count - count) ? 1 : 0;
        ReadOnlySpan<int> heights = _heights is null ? default : chunk.Read(_heights, from.X, 0, from.Z);
        for (int attempt = 0; attempt < count; attempt++)
        {
            // Every draw is made, whatever becomes of the attempt: the next ones depend on it.
            (int dx, int dz) = (random.NextInt32(Size), random.NextInt32(Size));
            int dy = pool.IsOnSurface ? 0 : random.NextInt32(Size);
            int depth = random.NextInt32(pool.Depth) + 1;
            long ground = heights.IsEmpty ? long.MaxValue : heights[dx + (Size * dz)];
            long y = pool.IsOnSurface ? ground + 1 : ((long)cy * Size) + dy;
            if (!pool.IsOnSurface && (y > ground || !search.TryFall(((long)cx * Size) + dx, ref y, ((long)cz * Size) + dz))) continue;
            if (y < (pool.MinY ?? int.MinValue) || y > (pool.MaxY ?? int.MaxValue)) continue;
            int cellCount = search.Find(((long)cx * Size) + dx, y, ((long)cz * Size) + dz, pool.Radius, depth, false, out int level);
            if (cellCount == 0 && pool.CanLeak) cellCount = search.Find(((long)cx * Size) + dx, y, ((long)cz * Size) + dz, pool.Radius, depth, true, out level);
            for (int i = 0; i < cellCount; i++)
            {
                if (!search.TryGetLocal(i, out int index)) continue;
                byte rank = (byte)(level - chunk.Origin.Y + 1);
                if (rank <= levels[index]) continue;
                levels[index] = rank;
                fill.Fill(blocks, cells, index);
            }
        }
    }
}

/// <summary>
/// Finds the cells of a pool, wherever they are around the chunk: a box of
/// <see cref="Side"/> blocks, whose middle is the origin of the pool, that
/// touches the chunk, and the blocks around that box. All of it is at most one
/// chunk away.
/// </summary>
[HotPath]
internal ref struct PoolSearch
{
    /// <summary>The blocks of the box along each axis.</summary>
    public const int Side = (2 * FluidPool.MaxRadius) + 1;

    /// <summary>The cells of the box.</summary>
    public const int Volume = Side * Side * Side;

    private const int Reach = FluidPool.MaxRadius;

    private readonly StageChunk _chunk;
    private readonly RoomTable _rooms;
    private readonly Span<ushort> _found;
    private readonly Span<ulong> _seen;
    private readonly BlockCoordinate _corner;
    private readonly int _minY;
    private readonly int _maxY;
    private readonly bool _isClosedUnder;

    // The chunk of the last cell read: the next one is mostly in it.
    private ReadOnlySpan<uint> _blocks;
    private ReadOnlySpan<FluidCell> _cells;
    private ChunkCoordinate _near;

    private int _x;
    private int _y;
    private int _z;
    private int _radius;
    private int _count;
    private bool _leaks;

    public PoolSearch(in StageChunk chunk, RoomTable rooms, DimensionGeneration dimension, Span<ushort> found, Span<ulong> seen)
    {
        _chunk = chunk;
        _rooms = rooms;
        _found = found;
        _seen = seen;
        _corner = chunk.Origin;
        (_minY, _maxY) = (dimension.MinY, dimension.MaxY);
        _isClosedUnder = dimension.Generator.Fill is { } fill && rooms.Get(fill.DefaultState).Amount == 0;
        _near = chunk.Coordinate;
        _blocks = chunk.Read(GenerationData.Blocks, 0, 0, 0);
        _cells = chunk.Read(FluidGeneration.Cells, 0, 0, 0);
    }

    /// <summary>Goes down from a cell of a cave to its floor.</summary>
    /// <returns><see langword="false"/> when the cell is in the rock, in a fluid, or too far above a floor, or when no pool from there touches the chunk.</returns>
    public bool TryFall(long x, ref long y, long z)
    {
        if (!Touches(x, y, z, FluidPools.MaxFall) || y < _minY || y > _maxY || !Look((int)x, (int)y, (int)z, out FluidCapacity room) || room.Amount == 0) return false;
        for (int fall = 0; fall <= FluidPools.MaxFall; fall++, y--)
        {
            if (y == _minY) return _isClosedUnder;
            bool isKnown = Look((int)x, (int)y - 1, (int)z, out FluidCapacity under);
            if (!room.IsOpenTo(BlockFace.Down, under)) return true;
            if (!isKnown) return false;
            room = under;
        }

        return false;
    }

    /// <summary>Finds the cells of a pool.</summary>
    /// <param name="x">The origin along X.</param>
    /// <param name="y">The origin along Y.</param>
    /// <param name="z">The origin along Z.</param>
    /// <param name="radius">How far the pool may go.</param>
    /// <param name="depth">The most layers of cells from the origin up.</param>
    /// <param name="leaks">Whether the pool stops at the height of its origin, and leaves open what is under it.</param>
    /// <param name="level">The height of its highest cells.</param>
    /// <returns>The number of cells; 0 without a closed hollow.</returns>
    public int Find(long x, long y, long z, int radius, int depth, bool leaks, out int level)
    {
        level = 0;
        if (!Touches(x, y, z, 0) || y < _minY || y > _maxY) return 0;
        (_x, _y, _z, _radius, _count) = ((int)x, (int)y, (int)z, radius, 0);
        _leaks = leaks;
        if (!Look(_x, _y, _z, out FluidCapacity origin) || origin.Amount == 0) return 0;
        _seen.Clear();
        Add(Reach, Reach, Reach);

        // One layer more at a time. The cells of a layer that does not hold are the last ones, and are forgotten.
        int kept = 0;
        int head = 0;
        for (int layer = 0; layer < depth && _y + layer <= _maxY; layer++)
        {
            int top = Reach + layer;
            if (layer > 0 && !Rise(top)) break;
            if (_count == kept) break;
            for (; head < _count; head++)
            {
                if (!Flow(_found[head], top)) return kept;
            }

            kept = _count;
            level = _y + layer;
        }

        return kept;
    }

    /// <summary>Gets a cell of the pool found, when it is in the chunk.</summary>
    public readonly bool TryGetLocal(int cell, out int index)
    {
        (int x, int y, int z) = Split(_found[cell]);
        (x, y, z) = (_x + x - Reach - _corner.X, _y + y - Reach - _corner.Y, _z + z - Reach - _corner.Z);
        index = x + (VoxelCoordinates.ChunkSize * (z + (VoxelCoordinates.ChunkSize * y)));
        return ((x | y | z) & ~(VoxelCoordinates.ChunkSize - 1)) == 0;
    }

    private static (int X, int Y, int Z) Split(int cell) => (cell % Side, cell / (Side * Side), cell / Side % Side);

    // Whether the box around a place touches the chunk, and has coordinates with the blocks around it. A place may still go down before it is the origin.
    private readonly bool Touches(long x, long y, long z, int fall)
    {
        const int Last = VoxelCoordinates.ChunkSize - 1 + Reach;
        const long Margin = Reach + 1 + FluidPools.MaxFall;
        return x >= (long)_corner.X - Reach && x <= (long)_corner.X + Last
            && z >= (long)_corner.Z - Reach && z <= (long)_corner.Z + Last
            && y >= (long)_corner.Y - Reach && y <= (long)_corner.Y + Last + fall
            && Math.Min(x, Math.Min(y, z)) - Margin >= int.MinValue && Math.Max(x, Math.Max(y, z)) + Margin <= int.MaxValue;
    }

    // Goes from the layer under a new one up into it.
    private bool Rise(int top)
    {
        int count = _count;
        for (int i = 0; i < count; i++)
        {
            (int x, int y, int z) = Split(_found[i]);
            if (y != top - 1) continue;
            Look(_x + x - Reach, _y + y - Reach, _z + z - Reach, out FluidCapacity room);
            if (!Enter(room, BlockFace.Up, x, top, z)) return false;
        }

        return true;
    }

    // Goes from a cell to those that touch it, up to the layer of the surface.
    private bool Flow(int cell, int top)
    {
        (int x, int y, int z) = Split(cell);
        Look(_x + x - Reach, _y + y - Reach, _z + z - Reach, out FluidCapacity room);
        return Enter(room, BlockFace.North, x, y, z - 1)
            && Enter(room, BlockFace.East, x + 1, y, z)
            && Enter(room, BlockFace.South, x, y, z + 1)
            && Enter(room, BlockFace.West, x - 1, y, z)
            && Enter(room, BlockFace.Down, x, y - 1, z)
            && (y == top || Enter(room, BlockFace.Up, x, y + 1, z));
    }

    // Adds a cell that touches one of the pool. False when the pool would go where it cannot.
    private bool Enter(in FluidCapacity from, BlockFace face, int x, int y, int z)
    {
        if (_leaks && y < Reach) return true;
        bool isInside = Math.Abs(x - Reach) <= _radius && Math.Abs(z - Reach) <= _radius && y >= 0;
        if (isInside && (_seen[IndexOf(x, y, z) >> 6] & (1UL << (IndexOf(x, y, z) & 63))) != 0) return true;
        int height = _y + y - Reach;
        if (height < _minY) return _isClosedUnder;
        bool isFree = Look(_x + x - Reach, height, _z + z - Reach, out FluidCapacity room);
        if (!from.IsOpenTo(face, room)) return true;
        if (!isInside || !isFree) return false;
        Add(x, y, z);
        return true;
    }

    private static int IndexOf(int x, int y, int z) => x + (Side * (z + (Side * y)));

    private void Add(int x, int y, int z)
    {
        int index = IndexOf(x, y, z);
        _seen[index >> 6] |= 1UL << (index & 63);
        _found[_count++] = (ushort)index;
    }

    // Reads what a block leaves, before this stage. False for a cell that a pool cannot take: it holds fluid, or a block that must be broken whole.
    private bool Look(int x, int y, int z, out FluidCapacity room)
    {
        var position = new BlockCoordinate(x, y, z);
        ChunkCoordinate at = VoxelCoordinates.ToChunk(position);
        if (at != _near)
        {
            ChunkCoordinate center = _chunk.Coordinate;
            _blocks = _chunk.Read(GenerationData.Blocks, at.X - center.X, at.Y - center.Y, at.Z - center.Z);
            _cells = _chunk.Read(FluidGeneration.Cells, at.X - center.X, at.Y - center.Y, at.Z - center.Z);
            _near = at;
        }

        int index = VoxelCoordinates.ToIndex(position);
        uint state = _blocks[index];
        room = _rooms.Get(state);
        return _cells[index].IsEmpty && !_rooms.IsFragile(state);
    }
}
