// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using Nobara.Core.Resources;
using Nobara.World;

namespace Nobara.Heightmap;

/// <summary>The settings of a generator: the content of a <c>HeightmapSettings</c> resource.</summary>
/// <remarks>Instances are immutable: any thread reads them.</remarks>
public sealed class HeightmapSettings : IGeneratorSettings
{
    /// <summary>The blend radius of a generator that does not give one, in blocks.</summary>
    public const int DefaultBlendRadius = 16;

    internal HeightmapSettings(ResourceData resource)
    {
        Schemas.HeightmapSettings content = Schemas.HeightmapSettings.Parser.ParseFrom(resource.Content.Span);
        HeightmapRules.Require(resource, HeightmapRules.Check(content));
        ObjectId = resource.ObjectId;
        GeneratorId = content.Generator;
        BlendRadius = content.HasBlendRadius ? content.BlendRadius : DefaultBlendRadius;
        Caves = content.Caves is { } caves
            ? new CaveSettings
            {
                Noise = caves.Noise is { } noise ? NoiseSettings.Read(resource, noise) : CaveSettings.DefaultNoise,
                Threshold = caves.HasThreshold ? caves.Threshold : CaveSettings.DefaultThreshold,
                MinY = caves.HasMin ? caves.Min : null,
                MaxY = caves.HasMax ? caves.Max : null,
                Cover = caves.Cover,
            }
            : null;
        Sea = content.Sea is { } sea ? new SeaSettings(sea.Fluid, sea.Level) { IsReservoir = sea.Reservoir, FloodsCaves = sea.FloodCaves } : null;
        Lakes = [.. content.Lake.Select(Read)];
        Pockets = [.. content.Pocket.Select(Read)];
    }

    /// <inheritdoc/>
    public string ObjectId { get; }

    /// <inheritdoc/>
    public string GeneratorId { get; }

    /// <summary>Gets how far a biome weighs on the height of the ground around it, in blocks.</summary>
    public int BlendRadius { get; }

    /// <summary>Gets the caves, or <see langword="null"/> when the generator has none.</summary>
    public CaveSettings? Caves { get; }

    /// <summary>Gets the sea, or <see langword="null"/> when the generator has none.</summary>
    public SeaSettings? Sea { get; }

    /// <summary>Gets the kinds of lake, on the ground.</summary>
    public ImmutableArray<PoolSettings> Lakes { get; }

    /// <summary>Gets the kinds of pocket, on the floor of the caves.</summary>
    public ImmutableArray<PoolSettings> Pockets { get; }

    private static PoolSettings Read(Schemas.Pool pool) => new(pool.Fluid, pool.Count)
    {
        Radius = pool.HasRadius ? pool.Radius : PoolSettings.MaxRadius,
        Depth = pool.HasDepth ? pool.Depth : PoolSettings.DefaultDepth,
        MinY = pool.HasMin ? pool.Min : null,
        MaxY = pool.HasMax ? pool.Max : null,
        IsReservoir = pool.Reservoir,
        CanLeak = pool.CanLeak,
    };
}

/// <summary>The sea of a generator: a fluid over all the ground under a level.</summary>
/// <param name="FluidId">The object identifier of the fluid.</param>
/// <param name="Level">The height of its highest cells.</param>
public sealed record SeaSettings(string FluidId, int Level)
{
    /// <summary>Gets whether its cells are a reservoir: they give fluid and never empty.</summary>
    public bool IsReservoir { get; init; }

    /// <summary>Gets whether the caves under the level are full of the sea. Otherwise they are dry, and none is carved next to the sea.</summary>
    public bool FloodsCaves { get; init; }
}

/// <summary>A kind of lake or of pocket: a fluid at rest in the closed hollows of the ground or of the caves.</summary>
/// <param name="FluidId">The object identifier of the fluid.</param>
/// <param name="Count">The attempts, above 0: for each area of 32 × 32 blocks for a lake, for each cube of 32 blocks for a pocket. A fraction is a chance.</param>
public sealed record PoolSettings(string FluidId, double Count)
{
    /// <summary>The largest <see cref="Count"/>.</summary>
    public const double MaxCount = 256;

    /// <summary>The largest <see cref="Radius"/>, which is also the default one.</summary>
    public const int MaxRadius = 15;

    /// <summary>The largest <see cref="Depth"/>.</summary>
    public const int MaxDepth = 16;

    /// <summary>The depth of a pool that does not give one.</summary>
    public const int DefaultDepth = 4;

    /// <summary>Gets how far it goes from its origin along X and Z, in blocks. A larger hollow stays dry.</summary>
    public int Radius { get; init; } = MaxRadius;

    /// <summary>Gets the most blocks between its origin and its surface. Each one draws its own, up to this one.</summary>
    public int Depth { get; init; } = DefaultDepth;

    /// <summary>Gets the lowest height where it starts, or <see langword="null"/> for no limit but the band.</summary>
    public int? MinY { get; init; }

    /// <summary>Gets the greatest height where it starts, or <see langword="null"/> for no limit but the band.</summary>
    public int? MaxY { get; init; }

    /// <summary>Gets whether a hollow with a hole in its bottom, such as one over a cave, is filled too, and runs out through it. Otherwise it stays dry.</summary>
    public bool CanLeak { get; init; }

    /// <summary>Gets whether its cells are a reservoir: they give fluid and never empty.</summary>
    public bool IsReservoir { get; init; }
}

/// <summary>
/// The tunnels that a generator carves: they follow the lines where two noises
/// of the same shape are both close to 0.
/// </summary>
public sealed record CaveSettings
{
    /// <summary>The threshold of caves that do not give one.</summary>
    public const double DefaultThreshold = 0.08;

    /// <summary>Gets the noise of caves that do not give one.</summary>
    public static NoiseSettings DefaultNoise { get; } = new() { Frequency = 0.015, Octaves = 2 };

    /// <summary>Gets the shape of the two noises. A higher frequency gives more tunnels, narrower and closer together.</summary>
    public NoiseSettings Noise { get; init; } = DefaultNoise;

    /// <summary>Gets the largest length of the vector that the two noises make inside a tunnel. A higher threshold gives wider tunnels.</summary>
    public double Threshold { get; init; } = DefaultThreshold;

    /// <summary>Gets the height of the lowest blocks carved, or <see langword="null"/> for no limit but the band.</summary>
    public int? MinY { get; init; }

    /// <summary>Gets the height of the highest blocks carved, or <see langword="null"/> for no limit but the surface.</summary>
    public int? MaxY { get; init; }

    /// <summary>Gets the number of blocks kept under the surface of each column; 0 lets the tunnels open on it.</summary>
    public int Cover { get; init; }
}
