// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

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
    }

    /// <inheritdoc/>
    public string ObjectId { get; }

    /// <inheritdoc/>
    public string GeneratorId { get; }

    /// <summary>Gets how far a biome weighs on the height of the ground around it, in blocks.</summary>
    public int BlendRadius { get; }

    /// <summary>Gets the caves, or <see langword="null"/> when the generator has none.</summary>
    public CaveSettings? Caves { get; }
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
