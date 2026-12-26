// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using Nobara.Blocks;
using Nobara.Core.Collections;
using Nobara.Core.Resources;

namespace Nobara.World;

/// <summary>The color that a biome gives one type of block.</summary>
/// <param name="Block">The type of block.</param>
/// <param name="Color">The color.</param>
public readonly record struct BlockTint(BlockType Block, BiomeColor Color);

/// <summary>Which of the colors of a biome a block or a fluid takes.</summary>
public enum BiomeTintKind
{
    /// <summary>None: it has its own tint.</summary>
    None,

    /// <summary><see cref="Biome.GrassColor"/>.</summary>
    Grass,

    /// <summary><see cref="Biome.FoliageColor"/>.</summary>
    Foliage,

    /// <summary><see cref="Biome.WaterColor"/>.</summary>
    Water,
}

/// <summary>The colors of a biome, <see langword="null"/> for those that it does not give.</summary>
internal sealed record BiomeColors(BiomeColor? Grass, BiomeColor? Foliage, BiomeColor? Water, ImmutableArray<BlockTint> Blocks)
{
    public static BiomeColors Read(Schemas.Biome content, ImmutableArray<BlockTint> blocks) =>
        new(Read(content.Tints?.Grass), Read(content.Tints?.Foliage), Read(content.Tints?.Water), blocks);

    // An ImmutableArray compares its reference: the colors of the blocks are compared one by one.
    public bool Equals(BiomeColors? other) =>
        other is not null && (Grass, Foliage, Water) == (other.Grass, other.Foliage, other.Water) && Blocks.AsSpan().SequenceEqual(other.Blocks.AsSpan());

    public override int GetHashCode() => HashCode.Combine(Grass, Foliage, Water, Blocks.Length);

    private static BiomeColor? Read(string? text) => BiomeColor.TryParse(text, out BiomeColor color) ? color : null;
}

/// <summary>
/// A biome: what every module may know of it, whatever the generator that
/// places it. It comes from a <c>Biome</c> resource, with its overrides.
/// </summary>
/// <remarks>
/// There is one instance per biome in a context. Nothing in it changes, except
/// its colors after a hot reload in development mode.
/// </remarks>
public sealed class Biome
{
    // Any thread may read the colors while a reload replaces them as a whole.
    private volatile BiomeColors _colors;

    internal Biome(int index, ResourceData resource, Schemas.Biome content, ImmutableArray<BlockTint> blockTints)
    {
        Index = index;
        Resource = resource;
        _colors = BiomeColors.Read(content, blockTints);
        (Temperature, Humidity) = ReadClimate(content);
    }

    /// <summary>Gets the object identifier: <c>biome:example.biomes.plains</c>.</summary>
    public string ObjectId => Resource.ObjectId;

    /// <summary>
    /// Gets the place of the biome in <see cref="IBiomeRegistry.Biomes"/>. It
    /// changes when a module adds a biome: never save it, send it, or derive a
    /// seed from it.
    /// </summary>
    public int Index { get; }

    /// <summary>Gets the resource, from which a module reads the free properties it declared.</summary>
    public ResourceData Resource { get; }

    /// <summary>Gets the color of the grass; white when the biome does not give one.</summary>
    public BiomeColor GrassColor => _colors.Grass ?? BiomeColor.White;

    /// <summary>Gets the color of the foliage; white when the biome does not give one.</summary>
    public BiomeColor FoliageColor => _colors.Foliage ?? BiomeColor.White;

    /// <summary>Gets the color of the water; white when the biome does not give one.</summary>
    public BiomeColor WaterColor => _colors.Water ?? BiomeColor.White;

    /// <summary>Gets the colors of single types of blocks, which replace the three others, sorted by the identifier of the block.</summary>
    public ImmutableArray<BlockTint> BlockTints => _colors.Blocks;

    /// <summary>Gets the temperature, from the coldest, 0, to the hottest, 1; 0.5 when the biome does not give one.</summary>
    public float Temperature { get; }

    /// <summary>Gets the humidity, from the driest, 0, to the wettest, 1; 0.5 when the biome does not give one.</summary>
    public float Humidity { get; }

    /// <summary>Returns the object identifier.</summary>
    /// <returns>The object identifier.</returns>
    public override string ToString() => ObjectId;

    /// <summary>Reads the climate, with the values of a biome that does not give one.</summary>
    internal static (float Temperature, float Humidity) ReadClimate(Schemas.Biome content) =>
        (content.Climate is { HasTemperature: true } warm ? warm.Temperature : 0.5f, content.Climate is { HasHumidity: true } wet ? wet.Humidity : 0.5f);

    /// <summary>Replaces the colors, after a hot reload.</summary>
    /// <returns><see langword="true"/> when one of them changed.</returns>
    internal bool SetColors(BiomeColors colors)
    {
        if (_colors.Equals(colors)) return false;
        _colors = colors;
        return true;
    }

    /// <summary>Gets a color of the biome, or that it gives none, for what then keeps a color of its own.</summary>
    /// <param name="kind">Which color.</param>
    /// <returns>The color, or <see langword="null"/>.</returns>
    public BiomeColor? GetTint(BiomeTintKind kind) => GetTint(kind, null);

    /// <summary>Gets the color that a block takes in this biome: the one of its type, else the one that it asks for.</summary>
    /// <param name="kind">The color that the block asks for.</param>
    /// <param name="block">The type of the block, or <see langword="null"/> when no biome names it.</param>
    /// <returns>The color, or <see langword="null"/> when the biome gives none: the block keeps its own.</returns>
    internal BiomeColor? GetTint(BiomeTintKind kind, BlockType? block)
    {
        BiomeColors colors = _colors;
        foreach (BlockTint tint in colors.Blocks)
        {
            if (ReferenceEquals(tint.Block, block)) return tint.Color;
        }

        return kind switch
        {
            BiomeTintKind.Grass => colors.Grass,
            BiomeTintKind.Foliage => colors.Foliage,
            BiomeTintKind.Water => colors.Water,
            _ => null,
        };
    }
}

/// <summary>A tag of biomes, resolved: every member, nested tags expanded.</summary>
public sealed class BiomeTag
{
    private readonly BitSet _members;

    internal BiomeTag(string id, IReadOnlyList<Biome> members, int capacity)
    {
        Id = id;
        Members = members;
        _members = new BitSet(Math.Max(capacity, 1));
        foreach (Biome biome in members)
        {
            _members.Add(biome.Index);
        }
    }

    /// <summary>Gets the identifier in full form: <c>#biome:example.cold</c>.</summary>
    public string Id { get; }

    /// <summary>Gets the members, sorted by identifier.</summary>
    public IReadOnlyList<Biome> Members { get; }

    /// <summary>Tells whether a biome is a member of the tag.</summary>
    /// <param name="biome">The biome.</param>
    /// <returns><see langword="true"/> when the biome is a member.</returns>
    [Nobara.Core.HotPath]
    public bool Contains(Biome biome)
    {
        ArgumentNullException.ThrowIfNull(biome);
        return _members.Contains(biome.Index);
    }

    /// <summary>Returns the identifier.</summary>
    /// <returns>The identifier in full form.</returns>
    public override string ToString() => Id;
}
