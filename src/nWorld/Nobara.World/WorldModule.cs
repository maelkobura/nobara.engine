// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Resources;

[assembly: ModuleEntry(typeof(Nobara.World.WorldModule))]
[assembly: DeterministicGeneration]

namespace Nobara.World;

/// <summary>
/// The module of world generation: it provides the calculations that a
/// generator is written with, and defines the resource type <c>Biome</c>. It
/// publishes <see cref="IBiomeRegistry"/>.
/// </summary>
public sealed class WorldModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.world";

    /// <summary>The type prefix of the identifiers of biomes: <c>biome</c>.</summary>
    public const string BiomeType = "biome";

    private BiomeRegistry? _biomes;

    /// <inheritdoc/>
    public void Register(ModuleContext context)
    {
        _biomes = new BiomeRegistry();
        context.Resources.RegisterDecoder(BiomeType, BiomeDefinition.Decode);
        context.Resources.RegisterReloadHandler(BiomeType, KeepSettings);
        context.Publish<IBiomeRegistry>(_biomes);
    }

    /// <inheritdoc/>
    public void Initialize(ModuleContext context)
    {
        _biomes!.Build(context.Resources.GetAll<BiomeDefinition>(BiomeType), context.Resources.GetTags(BiomeType), context.Resolve<IBlockRegistry>());
        context.Logger.Info($"The biome registry holds {_biomes.Biomes.Count} biomes and {_biomes.Tags.Count} tags.");
    }

    // New settings in an open world would leave seams between its chunks.
    private static void KeepSettings(ResourceReload reload)
    {
        const string Reason = "an open world keeps its generation settings; restart the context to use the new ones";
        foreach (string id in reload.Added.Concat(reload.Changed).Select(r => r.ObjectId).Concat(reload.Removed).Concat(reload.ChangedTags))
        {
            reload.Refuse(id, Reason);
        }
    }
}
