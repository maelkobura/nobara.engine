// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.Save;

/// <summary>
/// The keys of the save format: where each record of a world is stored, the
/// same with every backend. A world holds its metadata in the group
/// <c>world</c>, each dimension in <c>dimensions/&lt;number&gt;</c>, the
/// chunks of the terrain of a dimension in regions of 8 × 8 × 8 chunks, the
/// heights of its columns of chunks in regions of 8 × 8 columns, the other
/// grids of the dimension with its metadata and their chunks in its grid pack
/// or in regions of their own, and each player in
/// <c>players/&lt;uuid&gt;</c>.
/// </summary>
public static class SaveKeys
{
    /// <summary>The number of chunks along each axis of a region.</summary>
    public const int RegionSize = 8;

    /// <summary>The number of slots of a region, one per chunk.</summary>
    public const int RegionSlots = RegionSize * RegionSize * RegionSize;

    /// <summary>The number of slots of a region of columns, one per column of chunks.</summary>
    public const int ColumnRegionSlots = RegionSize * RegionSize;

    /// <summary>The slot of the metadata of a world in <see cref="World"/>.</summary>
    public const string WorldSlot = "world";

    /// <summary>The slot of the metadata of a dimension in its group.</summary>
    public const string DimensionSlot = "dimension";

    /// <summary>The slot of a player in its group.</summary>
    public const string PlayerSlot = "player";

    /// <summary>The prefix of the slots of the records of the grids in the group of their dimension.</summary>
    internal const string GridPrefix = "grid/";

    private const string SectionPrefix = "section/";

    /// <summary>Gets the group of the metadata of a world and of its global sections.</summary>
    public static StorageGroup World { get; } = StorageGroup.Named("world");

    /// <summary>Gets the key of the metadata of a world (<c>WorldRecord</c>).</summary>
    public static StorageKey WorldMetadata { get; } = StorageKey.Named(World, WorldSlot);

    /// <summary>Gets the group of a dimension: its metadata and its sections.</summary>
    /// <param name="dimension">The dimension.</param>
    /// <returns>The group <c>dimensions/&lt;number&gt;</c>.</returns>
    public static StorageGroup Dimension(DimensionId dimension) =>
        StorageGroup.Named("dimensions/" + dimension.Value.ToString(CultureInfo.InvariantCulture));

    /// <summary>Gets the key of the metadata of a dimension (<c>DimensionRecord</c>).</summary>
    /// <param name="dimension">The dimension.</param>
    /// <returns>The key.</returns>
    public static StorageKey DimensionMetadata(DimensionId dimension) => StorageKey.Named(Dimension(dimension), DimensionSlot);

    /// <summary>Gets the region of the terrain that holds a chunk.</summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="chunk">The coordinate of the chunk in the terrain.</param>
    /// <returns>The indexed group <c>dimensions/&lt;number&gt;/terrain/&lt;x&gt;.&lt;y&gt;.&lt;z&gt;</c>, of <see cref="RegionSlots"/> slots, where each coordinate is the one of the chunk shifted right by 3.</returns>
    public static StorageGroup TerrainRegion(DimensionId dimension, ChunkCoordinate chunk) =>
        StorageGroup.Indexed(
            string.Create(CultureInfo.InvariantCulture, $"dimensions/{dimension.Value}/terrain/{chunk.X >> 3}.{chunk.Y >> 3}.{chunk.Z >> 3}"),
            RegionSlots);

    /// <summary>Gets the key of a chunk of the terrain (<c>ChunkRecord</c>).</summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="chunk">The coordinate of the chunk in the terrain.</param>
    /// <returns>The key: in its region, the slot <see cref="RegionSlot"/>.</returns>
    public static StorageKey TerrainChunk(DimensionId dimension, ChunkCoordinate chunk) =>
        StorageKey.Indexed(TerrainRegion(dimension, chunk), RegionSlot(chunk));

    /// <summary>Gets the slot of a chunk in its region: X first, then Y, then Z.</summary>
    /// <param name="chunk">The coordinate of the chunk.</param>
    /// <returns><c>(x &amp; 7) + 8 × (y &amp; 7) + 64 × (z &amp; 7)</c>.</returns>
    public static int RegionSlot(ChunkCoordinate chunk) =>
        (chunk.X & (RegionSize - 1)) + (RegionSize * (chunk.Y & (RegionSize - 1))) + (RegionSize * RegionSize * (chunk.Z & (RegionSize - 1)));

    /// <summary>Gets the key of the heights of a column of chunks of the terrain (<c>ColumnRecord</c>).</summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="x">The X coordinate of the chunks of the column.</param>
    /// <param name="z">Their Z coordinate.</param>
    /// <returns>The key: in the indexed group <c>dimensions/&lt;number&gt;/columns/&lt;x&gt;.&lt;z&gt;</c>, of <see cref="ColumnRegionSlots"/> slots, where each coordinate is the one of the chunks shifted right by 3, the slot <c>(x &amp; 7) + 8 × (z &amp; 7)</c>.</returns>
    public static StorageKey TerrainColumn(DimensionId dimension, int x, int z) =>
        StorageKey.Indexed(
            StorageGroup.Indexed(string.Create(CultureInfo.InvariantCulture, $"dimensions/{dimension.Value}/columns/{x >> 3}.{z >> 3}"), ColumnRegionSlots),
            (x & (RegionSize - 1)) + (RegionSize * (z & (RegionSize - 1))));

    /// <summary>Gets the key of the record of a grid other than the terrain (<c>GridRecord</c>): together, they are the index of the grids of a dimension.</summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="grid">The persistent identifier of the grid.</param>
    /// <returns>The key: in the group of the dimension, the slot <c>grid/&lt;id&gt;</c>, the identifier in decimal.</returns>
    public static StorageKey Grid(DimensionId dimension, ulong grid) =>
        StorageKey.Named(Dimension(dimension), GridPrefix + grid.ToString(CultureInfo.InvariantCulture));

    /// <summary>Gets the key of a chunk of a grid (<c>ChunkRecord</c>) in the grid pack of its dimension.</summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="grid">The persistent identifier of the grid.</param>
    /// <param name="chunk">The coordinate of the chunk in the grid.</param>
    /// <returns>The key: in the named group <c>dimensions/&lt;number&gt;/grids</c>, the slot <c>&lt;id&gt;/&lt;x&gt;.&lt;y&gt;.&lt;z&gt;</c>.</returns>
    public static StorageKey PackedGridChunk(DimensionId dimension, ulong grid, ChunkCoordinate chunk) =>
        StorageKey.Named(
            StorageGroup.Named(string.Create(CultureInfo.InvariantCulture, $"dimensions/{dimension.Value}/grids")),
            string.Create(CultureInfo.InvariantCulture, $"{grid}/{chunk.X}.{chunk.Y}.{chunk.Z}"));

    /// <summary>Gets the key of a chunk of a grid (<c>ChunkRecord</c>) that has regions of its own.</summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="grid">The persistent identifier of the grid.</param>
    /// <param name="chunk">The coordinate of the chunk in the grid.</param>
    /// <returns>The key: in the indexed group <c>dimensions/&lt;number&gt;/grids/&lt;id&gt;/&lt;x&gt;.&lt;y&gt;.&lt;z&gt;</c>, of <see cref="RegionSlots"/> slots, where each coordinate is the one of the chunk shifted right by 3, the slot <see cref="RegionSlot"/>.</returns>
    public static StorageKey GridRegionChunk(DimensionId dimension, ulong grid, ChunkCoordinate chunk) =>
        StorageKey.Indexed(
            StorageGroup.Indexed(
                string.Create(CultureInfo.InvariantCulture, $"dimensions/{dimension.Value}/grids/{grid}/{chunk.X >> 3}.{chunk.Y >> 3}.{chunk.Z >> 3}"),
                RegionSlots),
            RegionSlot(chunk));

    /// <summary>Gets the group of a player: its record and its sections.</summary>
    /// <param name="player">The UUID of the player.</param>
    /// <returns>The group <c>players/&lt;uuid&gt;</c>, the UUID in lowercase, with hyphens.</returns>
    public static StorageGroup Player(Guid player) => StorageGroup.Named("players/" + player.ToString("D", CultureInfo.InvariantCulture));

    /// <summary>Gets the key of the record of a player (<c>PlayerRecord</c>).</summary>
    /// <param name="player">The UUID of the player.</param>
    /// <returns>The key.</returns>
    public static StorageKey PlayerRecord(Guid player) => StorageKey.Named(Player(player), PlayerSlot);

    /// <summary>Gets the slot of a section in the group of a world, a dimension, or a player.</summary>
    /// <param name="module">The identifier of the module, such as <c>example.weather</c>.</param>
    /// <param name="name">The name of the section in the module.</param>
    /// <returns>The slot <c>section/&lt;module&gt;/&lt;name&gt;</c>.</returns>
    /// <exception cref="ArgumentException">The module or the name is empty or holds a <c>/</c>, or the slot is not a valid slot name.</exception>
    public static string SectionSlot(string module, string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(module);
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (module.Contains('/', StringComparison.Ordinal)) throw new ArgumentException("A module identifier holds no '/'.", nameof(module));
        if (name.Contains('/', StringComparison.Ordinal)) throw new ArgumentException("A section name holds no '/'.", nameof(name));
        string slot = SectionPrefix + module + "/" + name;
        if (!StorageKey.IsValidName(slot)) throw new ArgumentException($"'{slot}' is not a valid slot name.", nameof(name));
        return slot;
    }

    /// <summary>Reads the module and the name of a section from its slot.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="module">The module.</param>
    /// <param name="name">The name.</param>
    /// <returns><see langword="false"/> when the slot is not the one of a section.</returns>
    public static bool TryParseSectionSlot(string slot, out string module, out string name)
    {
        ArgumentNullException.ThrowIfNull(slot);
        module = name = string.Empty;
        if (!slot.StartsWith(SectionPrefix, StringComparison.Ordinal)) return false;
        int separator = slot.IndexOf('/', SectionPrefix.Length);
        if (separator <= SectionPrefix.Length || separator == slot.Length - 1 || slot.IndexOf('/', separator + 1) >= 0) return false;
        module = slot[SectionPrefix.Length..separator];
        name = slot[(separator + 1)..];
        return true;
    }
}
