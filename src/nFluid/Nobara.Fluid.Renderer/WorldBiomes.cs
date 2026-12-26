// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Resources;
using Nobara.Voxel;
using Nobara.Voxel.Renderer;
using Nobara.World;

namespace Nobara.Fluid.Renderer;

/// <summary>The colors that the biomes of nWorld give to the fluids that ask for one. Used only when nWorld is active.</summary>
[UsesOptionalDependency(WorldModuleId)]
internal sealed class WorldBiomes : FluidBiomes
{
    private readonly IBiomeRegistry _registry;
    private readonly IBiomeMaps _maps;
    private readonly FreeProperty _property;
    private readonly BiomeChangeSubscription _changes;

    private WorldBiomes(ModuleContext context, FreeProperty property, Action<Grid, ChunkCoordinate> changed)
    {
        _registry = context.Resolve<IBiomeRegistry>();
        _maps = context.Resolve<IBiomeMaps>();
        _property = property;
        IVoxelWorlds worlds = context.Resolve<IVoxelWorlds>();
        _changes = _maps.SubscribeChanged(context, change =>
        {
            if (worlds.TryGetTerrain(change.Dimension, out Grid? terrain)) changed(terrain!, change.Chunk);
        });
    }

    /// <summary>Uses the biomes of nWorld.</summary>
    /// <param name="context">The context of nFluid.Renderer, which initializes.</param>
    /// <param name="property">The property <see cref="FluidRendererModule.BiomeTintProperty"/>.</param>
    /// <param name="changed">Called when the biomes of a chunk changed.</param>
    public static FluidBiomes Create(ModuleContext context, FreeProperty property, Action<Grid, ChunkCoordinate> changed) => new WorldBiomes(context, property, changed);

    /// <inheritdoc/>
    public override byte[]? Request(ITintPalette palette, IReadOnlyList<Fluid> fluids, int stride)
    {
        byte[]? tints = null;
        foreach (Fluid fluid in fluids)
        {
            if (fluid.Resource is not { } resource || !_property.TryGet(resource, out GenericElement? value)) continue;
            BiomeTintKind kind = ReadKind(value, palette);
            if (kind == BiomeTintKind.None) continue;
            if (tints is null)
            {
                tints = new byte[_registry.Biomes.Count * stride];
                Array.Fill(tints, Own);
            }

            foreach (Biome biome in _registry.Biomes)
            {
                if (biome.GetTint(kind) is { } color) tints[(biome.Index * stride) + fluid.Index] = (byte)palette.Request(color.R, color.G, color.B, biome.ObjectId);
            }
        }

        return tints;
    }

    /// <inheritdoc/>
    public override FrozenBiomes CreateFrozen() => new Frozen(_maps);

    /// <inheritdoc/>
    public override void Dispose() => _changes.Dispose();

    private static BiomeTintKind ReadKind(GenericElement value, ITintPalette palette)
    {
        string text = value.Value?.Text.Trim() ?? string.Empty;
        switch (text)
        {
            case "grass": return BiomeTintKind.Grass;
            case "foliage": return BiomeTintKind.Foliage;
            case "water": return BiomeTintKind.Water;
            default:
                palette.AddProblem($"{value.Source}: <{value.Name}> is '{text}'; the colors of a biome are grass, foliage, and water.");
                return BiomeTintKind.None;
        }
    }

    // A map never changes: a change of the biomes makes another one.
    private sealed class Frozen(IBiomeMaps maps) : FrozenBiomes
    {
        private BiomeMap _map = null!;

        [HotPath]
        public override bool TryFreeze(Grid grid, ChunkCoordinate chunk)
        {
            if (!grid.IsTerrain || !maps.TryGetMap(grid.Dimension, chunk, out BiomeMap? map)) return false;
            _map = map;
            return true;
        }

        [HotPath]
        public override int GetBiome(int x, int y, int z) => _map.GetBiome(BiomeMap.ToCell(new BlockCoordinate(x, y, z))).Index;
    }
}
