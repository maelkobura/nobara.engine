// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Resources;
using Nobara.World;

namespace Nobara.Heightmap;

/// <summary>A problem in the content of a resource of the module.</summary>
/// <param name="Code">The diagnostic code.</param>
/// <param name="Message">What is wrong, without a final period.</param>
/// <param name="Layer">The index of the layer at fault, or -1 when no layer is.</param>
internal sealed record HeightmapProblem(string Code, string Message, int Layer = -1);

/// <summary>
/// The rules that the schema cannot declare. The plugins apply them when a
/// resource is built, and the decoders when it is loaded, since an override
/// may break them.
/// </summary>
internal static class HeightmapRules
{
    public const string InvalidLayers = "NHMP001";
    public const string InvalidSettings = "NHMP002";

    public static IEnumerable<HeightmapProblem> Check(Schemas.HeightmapBiome content)
    {
        IList<Schemas.Layer> layers = content.Layers?.Layer ?? [];
        if (layers.Count == 0) yield return new HeightmapProblem(InvalidLayers, "a biome needs at least one layer");
        for (int i = 0; i < layers.Count; i++)
        {
            bool isLast = i == layers.Count - 1;
            if (isLast && layers[i].HasDepth) yield return new HeightmapProblem(InvalidLayers, "the last layer fills everything under the others: it has no depth", i);
            if (!isLast && !(layers[i].HasDepth && layers[i].Depth > 0)) yield return new HeightmapProblem(InvalidLayers, "every layer but the last needs a depth of 1 or more", i);
        }
    }

    public static IEnumerable<HeightmapProblem> Check(Schemas.HeightmapSettings content)
    {
        if (content.HasBlendRadius && content.BlendRadius is < BiomeBlend.MinRadius or > BiomeBlend.MaxRadius)
        {
            yield return new HeightmapProblem(InvalidSettings, $"the blend radius must be from {BiomeBlend.MinRadius} to {BiomeBlend.MaxRadius}");
        }

        foreach ((string name, Schemas.Pool pool) in content.Lake.Select(p => ("lake", p)).Concat(content.Pocket.Select(p => ("pocket", p))))
        {
            if (!(pool.Count is > 0 and <= PoolSettings.MaxCount)) yield return new HeightmapProblem(InvalidSettings, $"the count of a {name} must be above 0, and {PoolSettings.MaxCount} at most");
            if (pool.HasRadius && pool.Radius is < 1 or > PoolSettings.MaxRadius) yield return new HeightmapProblem(InvalidSettings, $"the radius of a {name} must be from 1 to {PoolSettings.MaxRadius}");
            if (pool.HasDepth && pool.Depth is < 1 or > PoolSettings.MaxDepth) yield return new HeightmapProblem(InvalidSettings, $"the depth of a {name} must be from 1 to {PoolSettings.MaxDepth}");
            if (pool.HasMin && pool.HasMax && pool.Min > pool.Max) yield return new HeightmapProblem(InvalidSettings, $"the min of a {name} is above its max");
        }

        if (content.Caves is not { } caves) yield break;
        if (caves.HasThreshold && !(caves.Threshold > 0 && double.IsFinite(caves.Threshold))) yield return new HeightmapProblem(InvalidSettings, "the threshold of the caves must be finite and above 0");
        if (caves.HasMin && caves.HasMax && caves.Min > caves.Max) yield return new HeightmapProblem(InvalidSettings, "the min of the caves is above their max");
        if (caves.HasCover && caves.Cover < 0) yield return new HeightmapProblem(InvalidSettings, "the cover of the caves must be 0 or more");
    }

    /// <summary>Stops the load of a resource that an override broke.</summary>
    public static void Require(ResourceData resource, IEnumerable<HeightmapProblem> problems)
    {
        WorldProblem[] found = [.. problems.Select(p => new WorldProblem(resource.ObjectId, p.Message, resource.Source))];
        if (found.Length > 0) throw new WorldLoadException(found);
    }
}
