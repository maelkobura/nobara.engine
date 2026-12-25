// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Voxel;
using Nobara.World;

namespace Nobara.Heightmap;

/// <summary>The biomes at the surface of a dimension, by their index in <see cref="Generator.Biomes"/>.</summary>
internal sealed class SurfaceBiomes
{
    public SurfaceBiomes(StageContext context)
    {
        Generator generator = context.Dimension.Generator;
        Sampler = context.Dimension.Biomes
            ?? throw new InvalidOperationException($"'{generator}' needs a <Selector> and at least one HeightmapBiome with a <Target>.");
        Biomes = [.. generator.Biomes.Select(b => (HeightmapBiome)b.Parameters)];

        // The surface is where the depth starts, on the highest axis if there are several: a biome of caves, whose target has a min on the depth, is not there.
        // The axes are read at the middle of a cell: the lowest cell whose middle is not under the start.
        int from = int.MinValue;
        foreach (BiomeAxis axis in Sampler.Axes)
        {
            if (axis.IsDepth) from = Math.Max(from, axis.DepthFrom);
        }

        if (from > int.MinValue) Y = (Math.Min(from, int.MaxValue - BiomeMap.CellSize) + 1) & ~(BiomeMap.CellSize - 1);
    }

    public BiomeSampler Sampler { get; }

    public HeightmapBiome[] Biomes { get; }

    /// <summary>Gets the height at which the biomes of the surface are read.</summary>
    public int Y { get; }

    /// <summary>Gets the biome of each of the 8 × 8 cells of a chunk.</summary>
    [HotPath]
    public void Fill(Span<ushort> cells, BlockCoordinate origin) =>
        Sampler.Fill(cells, new BlockCoordinate(origin.X, Y, origin.Z), BiomeMap.CellsPerEdge, BiomeMap.CellsPerEdge);

    /// <summary>Gets the cell of a column of blocks.</summary>
    [HotPath]
    public static int CellOf(int column) => ((column >> 7) << 3) | ((column & 31) >> 2);
}

/// <summary>
/// The height of the ground, mixed near the borders of the biomes: that of a
/// whole column of chunks for the terrain, that of a single column of blocks
/// for the structures, which are decided before the terrain is there.
/// </summary>
internal sealed class SurfaceHeights : IGroundHeight
{
    private const int LayerSize = VoxelCoordinates.ChunkSize * VoxelCoordinates.ChunkSize;

    private readonly SurfaceBiomes _surface;
    private readonly BiomeBlend _blend;
    private readonly Noise?[] _noises;
    private readonly double _lowest;
    private readonly double _highest;

    public SurfaceHeights(DimensionGeneration dimension, SurfaceBiomes surface)
    {
        _surface = surface;
        _blend = new BiomeBlend(surface.Sampler, (dimension.Generator.Settings as HeightmapSettings)?.BlendRadius ?? HeightmapSettings.DefaultBlendRadius);

        // The seed of the terrain stage, whichever stage asks. By identifier: a biome that a module adds leaves the noises of the others as they are.
        GenerationSeed seed = dimension.Seed.Derive(HeightmapStages.Terrain);
        _noises = [.. surface.Biomes.Select(b => b.Noise is { } noise ? new Noise(noise, seed.Derive(b.ObjectId)) : null)];
        _lowest = (double)dimension.MinY - 1;
        _highest = dimension.MaxY;
    }

    public int GetHeight(int x, int z)
    {
        var block = new BlockCoordinate(x, 0, z);
        ChunkCoordinate chunk = VoxelCoordinates.ToChunk(block);
        Span<int> heights = stackalloc int[LayerSize];
        Fill(heights, chunk, VoxelCoordinates.ToBlock(chunk, default));
        return heights[(x & 31) + (VoxelCoordinates.ChunkSize * (z & 31))];
    }

    /// <summary>Gets the height of each column of blocks of a chunk.</summary>
    [HotPath]
    public void Fill(Span<int> heights, ChunkCoordinate chunk, BlockCoordinate origin)
    {
        Span<ushort> around = stackalloc ushort[_blend.CellCount];
        _blend.FillBiomes(around, chunk, _surface.Y);
        Span<double> sums = stackalloc double[LayerSize];
        Span<double> weights = stackalloc double[LayerSize];
        Span<double> relief = stackalloc double[LayerSize];
        sums.Clear();
        for (int biome = 0; biome < _surface.Biomes.Length; biome++)
        {
            // Few biomes meet in one chunk: the noises of the others are not calculated.
            if (!around.Contains((ushort)biome)) continue;
            _blend.FillWeights(weights, around, biome);
            if (_noises[biome] is { } noise) noise.Fill(relief, origin.X, origin.Z, VoxelCoordinates.ChunkSize, VoxelCoordinates.ChunkSize);
            else relief.Clear();
            double baseHeight = _surface.Biomes[biome].BaseHeight;
            for (int column = 0; column < LayerSize; column++) sums[column] += weights[column] * (baseHeight + relief[column]);
        }

        // Half a block hides the last bits of the sum of the weights: flat ground stays flat across a border.
        for (int column = 0; column < LayerSize; column++) heights[column] = (int)Math.Clamp(Math.Floor(sums[column] + 0.5), _lowest, _highest);
    }
}

/// <summary>Finds the height of the ground and fills what is under it.</summary>
internal sealed class TerrainStage : IGenerationStage
{
    private const int LayerSize = VoxelCoordinates.ChunkSize * VoxelCoordinates.ChunkSize;

    private readonly SurfaceBiomes _surface;
    private readonly SurfaceHeights _heights;
    private readonly uint[] _fillers;

    public TerrainStage(StageContext context, IBlockRegistry blocks)
    {
        _surface = new SurfaceBiomes(context);
        _heights = new SurfaceHeights(context.Dimension, _surface);
        _fillers = [.. _surface.Biomes.Select(b => blocks.Get(b.Layers[^1].BlockId).DefaultState)];
    }

    [HotPath]
    public void Run(in StageChunk chunk)
    {
        BlockCoordinate origin = chunk.Origin;
        Span<int> heights = chunk.Write(HeightmapStages.Heights);
        _heights.Fill(heights, chunk.Coordinate, origin);

        Span<ushort> cells = stackalloc ushort[BiomeMap.CellsPerEdge * BiomeMap.CellsPerEdge];
        _surface.Fill(cells, origin);
        Span<uint> fillers = stackalloc uint[LayerSize];
        int highest = int.MinValue;
        for (int column = 0; column < LayerSize; column++)
        {
            fillers[column] = _fillers[cells[SurfaceBiomes.CellOf(column)]];
            highest = Math.Max(highest, heights[column]);
        }

        Span<uint> blocks = chunk.Blocks;
        for (int y = 0; y < VoxelCoordinates.ChunkSize && origin.Y + y <= highest; y++)
        {
            Span<uint> layer = blocks.Slice(y * LayerSize, LayerSize);
            for (int column = 0; column < LayerSize; column++)
            {
                if (origin.Y + y <= heights[column]) layer[column] = fillers[column];
            }
        }
    }
}
