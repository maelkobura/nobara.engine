// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Resources;
using Nobara.Voxel;
using Nobara.Voxel.Renderer;

namespace Nobara.World;

/// <summary>
/// The colors of the biomes on the blocks, for nVoxel.Renderer: a block that
/// asks for it takes the color of the biome of its cell. Used only when
/// nVoxel.Renderer is active.
/// </summary>
[UsesOptionalDependency(RendererModuleId)]
internal sealed class BiomeTints : IDisposable
{
    /// <summary>The identifier of nVoxel.Renderer, an optional dependency.</summary>
    public const string RendererModuleId = "nobara.voxel.renderer";

    /// <summary>The free property of a block that asks for a color of its biome.</summary>
    public const string PropertyName = "RenderBiomeTint";

    private readonly TintRegistration _registration;
    private readonly BiomeChangeSubscription _changes;

    private BiomeTints(ModuleContext context, BiomeRegistry registry, BiomeMaps maps, FreeProperty property)
    {
        _registration = context.Resolve<IVoxelMeshing>().RegisterBlockTints(context, new Source(context, registry, maps, context.Resolve<IBlockRegistry>(), property));
        IVoxelWorlds worlds = context.Resolve<IVoxelWorlds>();
        _changes = maps.SubscribeChanged(context, change =>
        {
            if (worlds.TryGetTerrain(change.Dimension, out Grid? terrain)) _registration.MarkChanged(terrain!, change.Chunk);
        });
    }

    /// <summary>Gives the colors of the biomes of a client to its blocks.</summary>
    /// <param name="context">The context of nWorld, which initializes.</param>
    /// <param name="registry">The biomes.</param>
    /// <param name="maps">The biomes of the chunks.</param>
    /// <param name="property">The property <see cref="PropertyName"/>.</param>
    public static BiomeTints Add(ModuleContext context, BiomeRegistry registry, BiomeMaps maps, FreeProperty property) => new(context, registry, maps, property);

    /// <summary>Uses the new colors of the biomes, after a hot reload.</summary>
    public void Refresh() => _registration.Refresh();

    /// <inheritdoc/>
    public void Dispose()
    {
        _changes.Dispose();
        _registration.Dispose();
    }

    /// <summary>What nVoxel.Renderer asks.</summary>
    private sealed class Source(ModuleContext context, BiomeRegistry registry, BiomeMaps maps, IBlockRegistry blocks, FreeProperty property) : IBlockTintSource
    {
        private TintTable _table = new([], [], 0);
        private TintTable? _requested;

        /// <inheritdoc/>
        /// <remarks>The states that take the same colors share a column of the table: a color that no block shows is not asked for.</remarks>
        public void RequestTints(ITintPalette palette)
        {
            GenericElement?[] asked = blocks.ResolveProperty(context, property);
            bool[] overridden = new bool[blocks.Types.Count];
            foreach (Biome biome in registry.Biomes)
            {
                foreach (BlockTint tint in biome.BlockTints) overridden[tint.Block.Index] = true;
            }

            ushort[] columns = new ushort[asked.Length];
            var used = new List<(BiomeTintKind Kind, BlockType? Block)>();
            for (uint state = 0; state < (uint)asked.Length; state++)
            {
                BlockType type = blocks.TypeOf(state);
                (BiomeTintKind Kind, BlockType? Block) column = (ReadKind(asked[state], palette), overridden[type.Index] ? type : null);
                if (column == default) continue;
                int index = used.IndexOf(column);
                if (index < 0)
                {
                    index = used.Count;
                    used.Add(column);
                }

                columns[state] = (ushort)(index + 1);
            }

            byte[] tints = new byte[registry.Biomes.Count * used.Count];
            foreach (Biome biome in registry.Biomes)
            {
                for (int i = 0; i < used.Count; i++)
                {
                    tints[(biome.Index * used.Count) + i] = biome.GetTint(used[i].Kind, used[i].Block) is { } color
                        ? (byte)palette.Request(color.R, color.G, color.B, biome.ObjectId)
                        : TintTable.Own;
                }
            }

            _requested = new TintTable(columns, tints, used.Count);
        }

        /// <inheritdoc/>
        public void ApplyTints() => _table = _requested ?? _table;

        /// <inheritdoc/>
        public bool DependsOnPosition(uint state) => _table.Columns[state] != 0;

        /// <inheritdoc/>
        public ChunkTints CreateChunkTints() => new FrozenTints();

        /// <inheritdoc/>
        [HotPath]
        public bool TryFreeze(Grid grid, ChunkCoordinate chunk, ChunkTints tints)
        {
            if (_table.ColumnCount == 0 || !grid.IsTerrain || !maps.TryGetMap(grid.Dimension, chunk, out BiomeMap? map)) return false;

            // Both are immutable: a change makes another map, or another table.
            ((FrozenTints)tints).Set(map, _table);
            return true;
        }

        private static BiomeTintKind ReadKind(GenericElement? value, ITintPalette palette)
        {
            if (value is null) return BiomeTintKind.None;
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
    }

    /// <summary>The tint of each state in each biome.</summary>
    /// <param name="columns">The column of each state, from 1; 0 for a state that takes no color of a biome.</param>
    /// <param name="tints">The indices in the palette, biome by biome.</param>
    /// <param name="columnCount">The number of columns.</param>
    private sealed class TintTable(ushort[] columns, byte[] tints, int columnCount)
    {
        /// <summary>The value for a block that keeps its own tint in a biome.</summary>
        public const byte Own = 0xFF;

        public ushort[] Columns { get; } = columns;

        public int ColumnCount { get; } = columnCount;

        [HotPath]
        public int Get(int biome, uint state)
        {
            byte tint = tints[(biome * ColumnCount) + Columns[state] - 1];
            return tint == Own ? ChunkTints.Own : tint;
        }
    }

    /// <summary>The biomes of a chunk, for the job that meshes it.</summary>
    private sealed class FrozenTints : ChunkTints
    {
        private BiomeMap _map = null!;
        private TintTable _table = null!;

        [HotPath]
        public void Set(BiomeMap map, TintTable table) => (_map, _table) = (map, table);

        [HotPath]
        public override int GetTint(uint state, LocalBlockCoordinate cell) =>
            _table.Get(_map.GetBiome(BiomeMap.ToCell(cell.X >> 2, cell.Y >> 2, cell.Z >> 2)).Index, state);
    }
}
