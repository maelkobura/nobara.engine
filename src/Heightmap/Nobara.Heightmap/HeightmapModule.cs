// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Resources;

[assembly: ModuleEntry(typeof(Nobara.Heightmap.HeightmapModule))]
[assembly: DeterministicGeneration]

namespace Nobara.Heightmap;

/// <summary>
/// The module of the generator by height map: it defines the resource types
/// <c>HeightmapBiome</c> and <c>HeightmapSettings</c>.
/// </summary>
public sealed class HeightmapModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.heightmap";

    /// <summary>The type prefix of the identifiers of the parameters of a biome.</summary>
    public const string BiomeType = "heightmapbiome";

    /// <summary>The type prefix of the identifiers of the settings of a generator.</summary>
    public const string SettingsType = "heightmapsettings";

    /// <inheritdoc/>
    public void Register(ModuleContext context)
    {
        context.Resources.RegisterDecoder(BiomeType, data => new HeightmapBiome(data));
        context.Resources.RegisterDecoder(SettingsType, data => new HeightmapSettings(data));
        context.Resources.RegisterReloadHandler(BiomeType, KeepSettings);
        context.Resources.RegisterReloadHandler(SettingsType, KeepSettings);
    }

    // New settings in an open world would leave seams between its chunks.
    private static void KeepSettings(ResourceReload reload)
    {
        foreach (string id in reload.Added.Concat(reload.Changed).Select(r => r.ObjectId).Concat(reload.Removed))
        {
            reload.Refuse(id, "an open world keeps its generation settings; restart the context to use the new ones");
        }
    }
}
