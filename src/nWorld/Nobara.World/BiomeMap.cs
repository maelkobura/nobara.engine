// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>A biome in a map: the one that the context shows, and the one that the world holds.</summary>
/// <param name="Shown">The biome, the placeholder when no module defines it.</param>
/// <param name="Id">Its object identifier, kept as the world holds it.</param>
internal sealed record MapBiome(Biome Shown, string Id);

/// <summary>
/// The biomes of a chunk: one for each cell of 4 × 4 × 4 blocks, so a cave may
/// have another biome than the ground above it.
/// </summary>
/// <remarks>
/// Instances are immutable: any thread reads one, and a change makes another
/// map. A map whose cells all have the same biome holds no array.
/// </remarks>
public sealed class BiomeMap
{
    /// <summary>The length of the edge of a cell, in blocks.</summary>
    public const int CellSize = 4;

    /// <summary>The number of cells along the edge of a chunk.</summary>
    public const int CellsPerEdge = VoxelCoordinates.ChunkSize / CellSize;

    /// <summary>The number of cells of a chunk.</summary>
    public const int CellCount = CellsPerEdge * CellsPerEdge * CellsPerEdge;

    private readonly MapBiome[] _palette;
    private readonly ulong[] _cells;

    private BiomeMap(MapBiome[] palette, ulong[] cells, bool isKnown = true)
    {
        _palette = palette;
        _cells = cells;
        BitsPerCell = BitsFor(palette.Length);
        IsKnown = isKnown;
    }

    /// <summary>Gets whether every cell has the same biome.</summary>
    public bool IsUniform => _palette.Length == 1;

    /// <summary>
    /// Gets whether something gave the chunk its biomes: its generator, its
    /// save, the game, or the server. Otherwise every cell has
    /// <see cref="IBiomeRegistry.Placeholder"/>, and nothing is saved.
    /// </summary>
    public bool IsKnown { get; }

    /// <summary>Gets the different biomes of the chunk. A biome that no module defines is in it, with the placeholder in its place.</summary>
    internal ReadOnlySpan<MapBiome> Palette
    {
        [HotPath]
        get => _palette;
    }

    /// <summary>Gets the place of each cell in the palette, packed from the lowest bits; empty when the map is uniform.</summary>
    internal ReadOnlySpan<ulong> Cells
    {
        [HotPath]
        get => _cells;
    }

    internal int BitsPerCell
    {
        [HotPath]
        get;
    }

    /// <summary>Gets the bytes of the array of the cells, 0 for a uniform map.</summary>
    internal int StorageBytes => _cells.Length * sizeof(ulong);

    /// <summary>Gets the biome of a cell.</summary>
    /// <param name="cell">The index of the cell (<see cref="ToCell(BlockCoordinate)"/>), from 0 to 511.</param>
    /// <returns>The biome; the placeholder for one that no module defines.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="cell"/> is not the index of a cell.</exception>
    [HotPath]
    public Biome GetBiome(int cell) => _palette[GetPlace(cell)].Shown;

    /// <summary>Gets the object identifier of the biome of a cell, even when no module of the context defines the biome.</summary>
    /// <param name="cell">The index of the cell.</param>
    /// <returns>The identifier, which the save keeps: <c>biome:example.biomes.plains</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="cell"/> is not the index of a cell.</exception>
    public string GetObjectId(int cell) => _palette[GetPlace(cell)].Id;

    /// <summary>Gets the index of the cell of a block in the map of its chunk: X varies first, then Z, then Y.</summary>
    /// <param name="block">The block.</param>
    /// <returns>The index, from 0 to 511.</returns>
    [HotPath]
    public static int ToCell(BlockCoordinate block) => ToCell((block.X & 31) >> 2, (block.Y & 31) >> 2, (block.Z & 31) >> 2);

    [HotPath]
    internal static int ToCell(int x, int y, int z) => x + (CellsPerEdge * (z + (CellsPerEdge * y)));

    /// <summary>Gets the bits that a place in a palette takes.</summary>
    [HotPath]
    internal static int BitsFor(int paletteLength) => paletteLength switch
    {
        <= 1 => 0,
        2 => 1,
        <= 4 => 2,
        <= 16 => 4,
        <= 256 => 8,
        _ => 16,
    };

    /// <summary>Gets the words that the cells take.</summary>
    [HotPath]
    internal static int WordsFor(int paletteLength) => CellCount * BitsFor(paletteLength) / 64;

    /// <summary>Makes a map with a single biome.</summary>
    internal static BiomeMap CreateUniform(MapBiome biome, bool isKnown = true) => new([biome], [], isKnown);

    /// <summary>Makes a map from the place of each cell in a table, which may hold far more biomes than the chunk.</summary>
    /// <param name="cells">The place of each cell.</param>
    /// <param name="table">The biomes.</param>
    internal static BiomeMap Create(ReadOnlySpan<ushort> cells, ReadOnlySpan<MapBiome> table)
    {
        if (!cells.ContainsAnyExcept(cells[0])) return CreateUniform(table[cells[0]]);
        Span<ushort> used = stackalloc ushort[CellCount];
        Span<ushort> places = stackalloc ushort[CellCount];
        int count = 0;
        int last = 0;
        for (int i = 0; i < CellCount; i++)
        {
            // Neighbors are nearly always alike.
            if (count == 0 || used[last] != cells[i])
            {
                last = used[..count].IndexOf(cells[i]);
                if (last < 0)
                {
                    last = count;
                    used[count++] = cells[i];
                }
            }

            places[i] = (ushort)last;
        }

        var palette = new MapBiome[count];
        for (int i = 0; i < count; i++) palette[i] = table[used[i]];
        ulong[] words = new ulong[WordsFor(count)];
        int bits = BitsFor(count);
        for (int i = 0; i < CellCount; i++) words[i * bits >> 6] |= (ulong)places[i] << (i * bits & 63);
        return new BiomeMap(palette, words);
    }

    /// <summary>Makes a map from a palette and packed cells.</summary>
    /// <returns>The map, or <see langword="null"/> when the cells do not fit the palette.</returns>
    internal static BiomeMap? TryCreate(MapBiome[] palette, ulong[] cells)
    {
        if (!Fits(palette.Length, cells)) return null;
        return new BiomeMap(palette, cells);
    }

    /// <summary>Tells whether packed cells all have a place in a palette.</summary>
    internal static bool Fits(int paletteLength, ReadOnlySpan<ulong> cells)
    {
        if (paletteLength is < 1 or > CellCount || cells.Length != WordsFor(paletteLength)) return false;
        int bits = BitsFor(paletteLength);
        if (bits == 0) return true;
        for (int i = 0; i < CellCount; i++)
        {
            if (Unpack(cells, bits, i) >= paletteLength) return false;
        }

        return true;
    }

    /// <summary>Makes the map after a change of some cells.</summary>
    /// <param name="biome">The new biome.</param>
    /// <param name="from">The lowest cell of the box, by its coordinates.</param>
    /// <param name="to">The highest cell of the box, included.</param>
    /// <returns>The new map, or this one when nothing changes.</returns>
    internal BiomeMap With(MapBiome biome, (int X, int Y, int Z) from, (int X, int Y, int Z) to)
    {
        // The palette, and the new biome after it, whether it is there already or not.
        Span<ushort> cells = stackalloc ushort[CellCount];
        MapBiome[] table = [.. _palette, biome];
        for (int i = 0; i < CellCount; i++) cells[i] = (ushort)GetPlace(i);
        int place = Array.FindIndex(_palette, b => string.Equals(b.Id, biome.Id, StringComparison.Ordinal));
        if (place < 0) place = _palette.Length;
        bool changes = !IsKnown;
        for (int y = from.Y; y <= to.Y; y++)
        {
            for (int z = from.Z; z <= to.Z; z++)
            {
                for (int x = from.X; x <= to.X; x++)
                {
                    ref ushort cell = ref cells[ToCell(x, y, z)];
                    changes |= cell != place;
                    cell = (ushort)place;
                }
            }
        }

        return changes ? Create(cells, table) : this;
    }

    /// <summary>Tells whether two maps give the same biomes to the same cells.</summary>
    internal bool HasSameBiomes(BiomeMap other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (IsKnown != other.IsKnown) return false;
        for (int i = 0; i < CellCount; i++)
        {
            if (!string.Equals(GetObjectId(i), other.GetObjectId(i), StringComparison.Ordinal)) return false;
        }

        return true;
    }

    [HotPath]
    private static int Unpack(ReadOnlySpan<ulong> cells, int bits, int cell) => (int)(cells[cell * bits >> 6] >> (cell * bits & 63)) & ((1 << bits) - 1);

    [HotPath]
    private int GetPlace(int cell)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)cell, (uint)CellCount, nameof(cell));
        return _cells.Length == 0 ? 0 : Unpack(_cells, BitsPerCell, cell);
    }
}
