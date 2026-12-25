// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using Nobara.Core.Resources;
using Nobara.World;

namespace Nobara.Heightmap;

/// <summary>A layer of blocks under the surface of a biome.</summary>
/// <param name="BlockId">The object identifier of the block, placed in its default state.</param>
/// <param name="Depth">The number of blocks, or <see langword="null"/> for the last layer, which fills the rest.</param>
public readonly record struct HeightmapLayer(string BlockId, int? Depth);

/// <summary>What the generator reads for a biome: the content of a <c>HeightmapBiome</c> resource.</summary>
/// <remarks>Instances are immutable: any thread reads them.</remarks>
public sealed class HeightmapBiome : IBiomeParameters
{
    internal HeightmapBiome(ResourceData resource)
    {
        Schemas.HeightmapBiome content = Schemas.HeightmapBiome.Parser.ParseFrom(resource.Content.Span);
        HeightmapRules.Require(resource, HeightmapRules.Check(content));
        ObjectId = resource.ObjectId;
        BiomeId = content.Biome;
        GeneratorId = content.Generator;
        Target = BiomeTarget.Read(resource, content.Target);
        BaseHeight = content.BaseHeight;
        Noise = content.Noise is { } noise ? NoiseSettings.Read(resource, noise) : null;
        Layers = [.. content.Layers.Layer.Select(l => new HeightmapLayer(l.Block, l.HasDepth ? l.Depth : null))];
    }

    /// <inheritdoc/>
    public string ObjectId { get; }

    /// <inheritdoc/>
    public string BiomeId { get; }

    /// <inheritdoc/>
    public string GeneratorId { get; }

    /// <inheritdoc/>
    public BiomeTarget Target { get; }

    /// <summary>Gets the height of the ground before the noise, in blocks.</summary>
    public int BaseHeight { get; }

    /// <summary>Gets the noise that is added to the base height, or <see langword="null"/> for flat ground.</summary>
    public NoiseSettings? Noise { get; }

    /// <summary>Gets the layers, from the surface down, at least one.</summary>
    public ImmutableArray<HeightmapLayer> Layers { get; }
}
