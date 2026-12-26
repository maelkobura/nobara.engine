// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Resources;
using Nobara.World;

[assembly: ModuleEntry(typeof(Nobara.Heightmap.HeightmapModule))]
[assembly: DeterministicGeneration]

namespace Nobara.Heightmap;

/// <summary>
/// The module of the generator by height map: it defines the resource types
/// <c>HeightmapBiome</c> and <c>HeightmapSettings</c>, and registers the type
/// of generator <see cref="GeneratorTypeName"/>.
/// </summary>
public sealed class HeightmapModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.heightmap";

    /// <summary>The name of the type of generator, which the <c>&lt;Type&gt;</c> of a <c>Generator</c> gives.</summary>
    public const string GeneratorTypeName = "nobara.heightmap.terrain";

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

    /// <inheritdoc/>
    public void Initialize(ModuleContext context)
    {
        // A client loads the resource types, which a module of biomes uses, and generates nothing.
        if (!context.TryResolve(out IGeneratorRegistry? generators)) return;
        IBlockRegistry blocks = context.Resolve<IBlockRegistry>();
        generators.RegisterType(context, new GeneratorType(GeneratorTypeName)
            .WithBiomeParameters<HeightmapBiome>(BiomeType)
            .WithSettings<HeightmapSettings>(SettingsType)
            .WithStages(stages => HeightmapStages.Declare(stages, context, blocks)));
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
