// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Voxel;
using Nobara.World;

namespace Nobara.Heightmap;

/// <summary>Places the layers of the biome of each column, from the surface down.</summary>
internal sealed class SurfaceStage : IGenerationStage
{
    private const int LayerSize = VoxelCoordinates.ChunkSize * VoxelCoordinates.ChunkSize;

    private readonly SurfaceBiomes _surface;
    private readonly BiomeLayers[] _layers;

    public SurfaceStage(StageContext context, IBlockRegistry blocks)
    {
        _surface = new SurfaceBiomes(context);
        _layers = [.. _surface.Biomes.Select(b => new BiomeLayers(b, blocks))];
    }

    [HotPath]
    public void Run(in StageChunk chunk)
    {
        BlockCoordinate origin = chunk.Origin;
        ReadOnlySpan<int> heights = chunk.Read(HeightmapStages.Heights);
        Span<ushort> cells = stackalloc ushort[BiomeMap.CellsPerEdge * BiomeMap.CellsPerEdge];
        _surface.Fill(cells, origin);
        Span<uint> blocks = chunk.Blocks;
        for (int column = 0; column < LayerSize; column++)
        {
            BiomeLayers layers = _layers[cells[SurfaceBiomes.CellOf(column)]];
            int y = Math.Min(heights[column] - origin.Y, VoxelCoordinates.ChunkSize - 1);
            for (int layer = 0; layer < layers.States.Length && y >= 0; layer++)
            {
                int bottom = heights[column] - layers.Ends[layer] - origin.Y;
                for (; y > bottom && y >= 0; y--)
                {
                    // Never in the air, nor over what an inserted stage placed: only the ground of the previous stage changes.
                    ref uint block = ref blocks[(y * LayerSize) + column];
                    if (block == layers.Filler) block = layers.States[layer];
                }
            }
        }
    }

    /// <summary>The layers of a biome but the last, with the depth where each ends.</summary>
    private sealed class BiomeLayers
    {
        public readonly uint Filler;
        public readonly uint[] States;
        public readonly int[] Ends;

        public BiomeLayers(HeightmapBiome biome, IBlockRegistry blocks)
        {
            Filler = blocks.Get(biome.Layers[^1].BlockId).DefaultState;
            States = [.. biome.Layers[..^1].Select(l => blocks.Get(l.BlockId).DefaultState)];
            Ends = new int[States.Length];
            int depth = 0;
            for (int i = 0; i < Ends.Length; i++) Ends[i] = depth += biome.Layers[i].Depth!.Value;
        }
    }
}
