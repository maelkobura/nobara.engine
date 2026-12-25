// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;

namespace Nobara.Voxel;

/// <summary>
/// The height maps of one context: for each column of blocks, the highest
/// opaque block known. Resolve it with <c>context.Resolve&lt;IHeightMaps&gt;()</c>.
/// </summary>
/// <remarks>
/// A block is opaque for the height map when its <c>&lt;Opacity&gt;</c> is
/// <c>opaque</c> and its oriented shape is opaque on its top or bottom face:
/// a full cube or a bottom slab stops the sky, a fence post does not.
/// nVoxel keeps one map of 32 × 32 heights per column of chunks for every
/// grid without bounds, updated when chunks load and when batches apply; the
/// map of a column is released once none of its chunks is in memory. A
/// bounded grid computes a height on demand.
/// </remarks>
public interface IHeightMaps
{
    /// <summary>Gets the highest opaque block known in a column of blocks.</summary>
    /// <param name="grid">The grid.</param>
    /// <param name="x">The block coordinate along X, in the grid.</param>
    /// <param name="z">The block coordinate along Z, in the grid.</param>
    /// <param name="height">The coordinate along Y of the highest opaque block, or <see cref="int.MinValue"/>.</param>
    /// <returns><see langword="true"/> when an opaque block is known in the column: in a loaded chunk, or in a bounded grid.</returns>
    bool TryGetHeight(Grid grid, int x, int z, out int height);

    /// <summary>
    /// Copies the map of a column of chunks of a grid without bounds, such as
    /// for a server that sends it to its clients with the chunks of the column.
    /// </summary>
    /// <param name="grid">The grid, without bounds.</param>
    /// <param name="chunkX">The coordinate of the column along X, in chunks.</param>
    /// <param name="chunkZ">The coordinate of the column along Z, in chunks.</param>
    /// <param name="heights">Receives the 32 × 32 heights, X first, <see cref="int.MinValue"/> where none is known.</param>
    /// <returns><see langword="false"/> when the grid has bounds or nVoxel keeps no map for the column; <paramref name="heights"/> is then left alone.</returns>
    /// <exception cref="ArgumentException"><paramref name="heights"/> does not hold 1,024 values.</exception>
    bool CopyColumn(Grid grid, int chunkX, int chunkZ, Span<int> heights);

    /// <summary>
    /// Copies the heights that the generation of the world gave to a column
    /// of chunks (<see cref="ChunkContent.SetGeneratedColumnHeights"/>), less
    /// those of the blocks that were dug since. A save keeps them with those
    /// of <see cref="CopyColumn"/>, which do not tell a column dug through
    /// from one that was never generated.
    /// </summary>
    /// <param name="grid">The grid, without bounds.</param>
    /// <param name="chunkX">The coordinate of the column along X, in chunks.</param>
    /// <param name="chunkZ">The coordinate of the column along Z, in chunks.</param>
    /// <param name="heights">Receives the 32 × 32 heights, X first, <see cref="int.MinValue"/> where the generation made no opaque block, or where it was dug.</param>
    /// <returns><see langword="false"/> when no generation gave heights to the column, which are then unknown; <paramref name="heights"/> is left alone.</returns>
    /// <exception cref="ArgumentException"><paramref name="heights"/> does not hold 1,024 values.</exception>
    bool CopyGeneratedColumn(Grid grid, int chunkX, int chunkZ, Span<int> heights);

    /// <summary>
    /// Tells whether a block counts in the height map, by its state alone, for
    /// a generator that works out the heights of a column before its chunks
    /// are in memory. A state whose shape depends on block data is read as a
    /// block without data.
    /// </summary>
    /// <param name="state">The index of the state.</param>
    /// <returns><see langword="true"/> when the block stops the sky.</returns>
    /// <remarks>The answers are known once nVoxel has started, and never change afterward: any thread may ask.</remarks>
    bool IsOpaque(uint state);
}

/// <summary>The height maps of the grids without bounds, and the opacity of each state for them.</summary>
internal sealed class HeightMaps : IHeightMaps, IVoxelChangeObserver
{
    /// <summary>A state that the height map does not see.</summary>
    internal const byte Clear = 0;

    /// <summary>A state that is opaque for the height map.</summary>
    internal const byte Opaque = 1;

    /// <summary>A state whose block data tells whether it is opaque.</summary>
    internal const byte Instance = 2;

    private const int Unknown = int.MinValue;

    private readonly Dictionary<Grid, Dictionary<(int X, int Z), Column>> _maps = [];
    private IShapeRegistry _shapes = null!;
    private IBlockRegistry _blocks = null!;

    // Per state: Clear, Opaque, or Instance.
    private byte[] _opaque = [];

    /// <summary>Gets what each state does to the height map, by state index; read by the jobs that prepare chunks.</summary>
    internal ReadOnlySpan<byte> Opacity
    {
        [HotPath]
        get => _opaque;
    }

    public void Start(IShapeRegistry shapes, IBlockRegistry blocks)
    {
        _shapes = shapes;
        _blocks = blocks;
        _opaque = new byte[blocks.StateCount];
        for (uint state = 0; state < (uint)_opaque.Length; state++)
        {
            BlockType type = blocks.TypeOf(state);
            if (type.IsAir || blocks.GetOpacity(state) != BlockOpacity.Opaque) continue;
            if (shapes.TryGet(type.Shape, out IBlockShape? shape) && shape!.IsInstanceDependent)
            {
                _opaque[state] = Instance;
                continue;
            }

            _opaque[state] = StopsSky(state, BlockDataView.Empty) ? Opaque : Clear;
        }
    }

    public bool IsOpaque(uint state)
    {
        byte opaque = state < (uint)_opaque.Length ? _opaque[state] : Clear;
        return opaque == Instance ? StopsSky(state, BlockDataView.Empty) : opaque == Opaque;
    }

    public bool TryGetHeight(Grid grid, int x, int z, out int height)
    {
        ArgumentNullException.ThrowIfNull(grid);
        if (grid.Bounds is { } bounds)
        {
            height = Unknown;
            if (x < bounds.Minimum.X || x > bounds.Maximum.X || z < bounds.Minimum.Z || z > bounds.Maximum.Z) return false;
            for (int y = bounds.Maximum.Y; y >= bounds.Minimum.Y; y--)
            {
                var cell = new BlockCoordinate(x, y, z);
                if (!grid.Storage.TryGetChunk(VoxelCoordinates.ToChunk(cell), out Chunk? chunk))
                {
                    // Skip the rest of an absent chunk: its cells are air.
                    y = (int)Math.Max((long)bounds.Minimum.Y, (long)(y >> 5) * VoxelCoordinates.ChunkSize);
                    continue;
                }

                if (IsOpaque(chunk!, VoxelCoordinates.ToIndex(cell)))
                {
                    height = y;
                    return true;
                }
            }

            return false;
        }

        height = Unknown;
        if (!_maps.TryGetValue(grid, out Dictionary<(int X, int Z), Column>? columns)) return false;
        if (!columns.TryGetValue((x >> 5, z >> 5), out Column? column)) return false;
        height = column.Get((x & 31) + ((z & 31) * 32));
        return height != Unknown;
    }

    public bool CopyColumn(Grid grid, int chunkX, int chunkZ, Span<int> heights)
    {
        ArgumentNullException.ThrowIfNull(grid);
        if (heights.Length != ColumnSize) throw new ArgumentException("A column has 32 × 32 heights.", nameof(heights));
        if (grid.Bounds is not null || !_maps.TryGetValue(grid, out Dictionary<(int X, int Z), Column>? columns)) return false;
        if (!columns.TryGetValue((chunkX, chunkZ), out Column? column)) return false;
        for (int i = 0; i < ColumnSize; i++) heights[i] = column.Get(i);
        return true;
    }

    public bool CopyGeneratedColumn(Grid grid, int chunkX, int chunkZ, Span<int> heights)
    {
        ArgumentNullException.ThrowIfNull(grid);
        if (heights.Length != ColumnSize) throw new ArgumentException("A column has 32 × 32 heights.", nameof(heights));
        if (!_maps.TryGetValue(grid, out Dictionary<(int X, int Z), Column>? columns)) return false;
        if (!columns.TryGetValue((chunkX, chunkZ), out Column? column) || column.Generated is not { } generated) return false;
        generated.CopyTo(heights);
        return true;
    }

    /// <summary>Keeps heights known from elsewhere, such as from a server, for a column: the map gives the highest of these and of the blocks in memory.</summary>
    /// <param name="grid">The grid.</param>
    /// <param name="chunk">A chunk of the column, about to count as in memory.</param>
    /// <param name="heights">The heights.</param>
    /// <param name="use">The columns that take them.</param>
    internal void SetKnown(Grid grid, ChunkCoordinate chunk, ReadOnlySpan<int> heights, ChunkContent.ColumnHeightsUse use)
    {
        if (grid.Bounds is not null) return;
        Column column = GetColumn(grid, chunk);
        if (use != ChunkContent.ColumnHeightsUse.Always && column.Known is not null) return;
        if (use == ChunkContent.ColumnHeightsUse.NoChunkInMemory && column.Resident > 0) return;
        heights.CopyTo(column.Known ??= new int[ColumnSize]);
    }

    /// <summary>Keeps the heights that the generation gave to a column, those of a save first, then those that come with a chunk just generated.</summary>
    /// <param name="grid">The grid.</param>
    /// <param name="chunk">The chunk of the column that brings them, about to count as in memory.</param>
    /// <param name="restored">The heights that a save kept, or nothing.</param>
    /// <param name="fresh">The heights of the generation of the chunk, or nothing.</param>
    internal void SetGenerated(Grid grid, ChunkCoordinate chunk, ReadOnlySpan<int> restored, ReadOnlySpan<int> fresh)
    {
        if (grid.Bounds is not null || (restored.IsEmpty && fresh.IsEmpty)) return;
        Column column = GetColumn(grid, chunk);
        if (column.Generated is null && !restored.IsEmpty) column.Generated = restored.ToArray();
        if (fresh.IsEmpty) return;
        if (column.Generated is not { } generated)
        {
            generated = new int[ColumnSize];
            for (int at = 0; at < generated.Length; at++)
            {
                generated[at] = fresh[at];

                // A lower block in the column proves nothing: only the chunk that holds the ground tells that it was dug.
                if (fresh[at] != Unknown && grid.Storage.TryGetChunk(new ChunkCoordinate(chunk.X, fresh[at] >> 5, chunk.Z), out Chunk? ground) && !IsOpaque(ground!, IndexIn(at, fresh[at]))) generated[at] = Unknown;
            }

            column.Generated = generated;
            return;
        }

        // Other settings may have given the heights before: in this chunk, just made, only its blocks count.
        for (int at = 0; at < generated.Length; at++)
        {
            if (generated[at] >> 5 == chunk.Y) generated[at] = fresh[at];
            if (column.Known is { } known && known[at] >> 5 == chunk.Y) known[at] = Unknown;
        }
    }

    /// <summary>Counts a chunk that entered memory in the map of its column.</summary>
    /// <param name="grid">The grid.</param>
    /// <param name="chunk">The chunk, with its blocks.</param>
    /// <param name="prepared">What a job worked out from the blocks of the chunk, or <see langword="null"/> to read them here.</param>
    internal void OnLoaded(Grid grid, Chunk chunk, PreparedChunk? prepared = null)
    {
        if (grid.Bounds is not null) return;
        Column column = GetColumn(grid, chunk.Coordinate);
        column.Resident++;
        if (column.Generated is { } generated)
        {
            // A save may hold a chunk that was dug, or made by hand, before the generation gave heights.
            for (int at = 0; at < generated.Length; at++)
            {
                if (generated[at] >> 5 == chunk.Coordinate.Y && !IsOpaque(chunk, IndexIn(at, generated[at]))) generated[at] = Unknown;
            }
        }

        int baseY = chunk.Coordinate.Y * VoxelCoordinates.ChunkSize;
        if (prepared is { HasTops: true })
        {
            ReadOnlySpan<sbyte> tops = prepared.Tops;
            for (int at = 0; at < tops.Length; at++)
            {
                if (tops[at] != PreparedChunk.NoTop && baseY + tops[at] > column.Heights[at]) column.Heights[at] = baseY + tops[at];
            }

            return;
        }

        for (int z = 0; z < 32; z++)
        {
            for (int x = 0; x < 32; x++)
            {
                int at = x + (z * 32);
                if (column.Heights[at] >= baseY + 31) continue;
                for (int y = 31; y >= 0; y--)
                {
                    if (baseY + y <= column.Heights[at]) break;
                    if (IsOpaque(chunk, x + (32 * (z + (32 * y)))))
                    {
                        column.Heights[at] = baseY + y;
                        break;
                    }
                }
            }
        }
    }

    internal void OnUnloading(Grid grid, Chunk chunk)
    {
        if (grid.Bounds is not null || !_maps.TryGetValue(grid, out Dictionary<(int X, int Z), Column>? columns)) return;
        (int, int) key = (chunk.Coordinate.X, chunk.Coordinate.Z);
        if (columns.TryGetValue(key, out Column? column) && --column.Resident <= 0) columns.Remove(key);
    }

    internal void OnGridDestroying(Grid grid) => _maps.Remove(grid);

    public void OnApplied(Grid grid, Chunk chunk, List<VoxelBlockChange> changes)
    {
        if (grid.Bounds is not null || changes.Count == 0) return;
        Column column = GetColumn(grid, chunk.Coordinate);
        int baseY = chunk.Coordinate.Y * VoxelCoordinates.ChunkSize;
        foreach (VoxelBlockChange change in changes)
        {
            int x = change.LocalIndex & 31;
            int z = (change.LocalIndex >> 5) & 31;
            int y = baseY + (change.LocalIndex >> 10);
            int at = x + (z * 32);
            if (IsOpaque(chunk, change.LocalIndex))
            {
                if (y > column.Heights[at]) column.Heights[at] = y;
            }
            else
            {
                // The block that gave a height known from elsewhere is gone: what is below and not in memory is not known.
                if (column.Known is { } known && y == known[at]) known[at] = Unknown;
                if (column.Generated is { } generated && y == generated[at]) generated[at] = Unknown;
                if (y == column.Heights[at]) column.Heights[at] = Scan(grid, chunk.Coordinate, x, z, y - 1);
            }
        }
    }

    // The cell, in its chunk, of a height of a column.
    private static int IndexIn(int at, int height) => at | ((height & 31) << 10);

    private bool IsOpaque(Chunk chunk, int localIndex)
    {
        uint state = chunk.GetState(localIndex);
        byte opaque = state < (uint)_opaque.Length ? _opaque[state] : Clear;
        return opaque == Instance ? StopsSky(state, new BlockDataView(chunk, localIndex)) : opaque == Opaque;
    }

    private bool StopsSky(uint state, in BlockDataView data)
    {
        FaceMask faces = _shapes.Get(state, data).Opacity;
        return faces[BlockFace.Up] || faces[BlockFace.Down];
    }

    // The highest opaque block at or below a height, through the chunks of the column in memory.
    private int Scan(Grid grid, ChunkCoordinate from, int x, int z, int top)
    {
        int chunkY = top >> 5;
        int lowest = LowestResident(grid, from);
        for (; chunkY >= lowest; chunkY--)
        {
            if (!grid.Storage.TryGetChunk(new ChunkCoordinate(from.X, chunkY, from.Z), out Chunk? chunk)) continue;
            int start = Math.Min(31, top - (chunkY * VoxelCoordinates.ChunkSize));
            for (int y = start; y >= 0; y--)
            {
                if (IsOpaque(chunk!, x + (32 * (z + (32 * y))))) return (chunkY * VoxelCoordinates.ChunkSize) + y;
            }
        }

        return Unknown;
    }

    private static int LowestResident(Grid grid, ChunkCoordinate column)
    {
        int lowest = int.MaxValue;
        foreach (KeyValuePair<ChunkCoordinate, Chunk> pair in grid.Storage.ResidentChunks)
        {
            if (pair.Key.X == column.X && pair.Key.Z == column.Z && pair.Key.Y < lowest) lowest = pair.Key.Y;
        }

        return lowest;
    }

    private Column GetColumn(Grid grid, ChunkCoordinate chunk)
    {
        if (!_maps.TryGetValue(grid, out Dictionary<(int X, int Z), Column>? columns))
        {
            columns = [];
            _maps.Add(grid, columns);
        }

        if (!columns.TryGetValue((chunk.X, chunk.Z), out Column? column))
        {
            column = new Column();
            columns.Add((chunk.X, chunk.Z), column);
        }

        return column;
    }

    private const int ColumnSize = 32 * 32;

    private sealed class Column
    {
        public Column() => Array.Fill(Heights, Unknown);

        // The heights of the blocks in memory.
        public int[] Heights { get; } = new int[ColumnSize];

        // The heights known from elsewhere, such as a server.
        public int[]? Known;

        // The heights that the generation made, less what was dug; null while no generation gave any.
        public int[]? Generated;

        public int Resident;

        public int Get(int at) => Math.Max(Heights[at], Math.Max(Known is null ? Unknown : Known[at], Generated is null ? Unknown : Generated[at]));
    }
}
