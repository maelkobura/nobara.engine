// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>
/// Mixes what a terrain stage reads in its biomes near the border between two
/// of them: without it, a plain at height 60 next to a mountain at height 120
/// ends on a cliff.
/// </summary>
/// <remarks>
/// <para>
/// Each biome weighs what it covers around a column of blocks, less and less
/// up to the radius. The weights of a column are 0 or more, their sum is 1,
/// and they change little from a column to the next.
/// </para>
/// <para>
/// It reads the choice of the generator (<see cref="BiomeSampler"/>), even in
/// the chunks around: a stage needs no radius of its own for it. Create it
/// with the stage. Any thread uses it.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// // When the stage is created.
/// _blend = new BiomeBlend(context.Dimension.Biomes!, radius: 16);
///
/// // For a chunk: the height that each biome gives, mixed for every column.
/// Span&lt;ushort&gt; biomes = stackalloc ushort[_blend.CellCount];
/// Span&lt;double&gt; heights = stackalloc double[1024];
/// _blend.FillBiomes(biomes, chunk.Coordinate, surface);
/// _blend.Mix(heights, biomes, _heightOfEachBiome);
/// </code>
/// </example>
public sealed class BiomeBlend
{
    /// <summary>The largest radius, in blocks.</summary>
    public const int MaxRadius = 64;

    /// <summary>The smallest radius, in blocks: that of a cell of the biomes.</summary>
    public const int MinRadius = BiomeMap.CellSize;

    private const int Edge = VoxelCoordinates.ChunkSize;

    private readonly BiomeSampler _sampler;
    private readonly int _margin;

    // For each block along an axis, the weight of each cell along it. Their sum is 1.
    private readonly double[] _kernel;

    /// <summary>Prepares the weights.</summary>
    /// <param name="sampler">The biomes of the dimension.</param>
    /// <param name="radius">How far a biome weighs along X and along Z, in blocks, from <see cref="MinRadius"/> to <see cref="MaxRadius"/>. A larger radius gives longer slopes, and costs more.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="radius"/> is out of range.</exception>
    public BiomeBlend(BiomeSampler sampler, int radius)
    {
        ArgumentNullException.ThrowIfNull(sampler);
        ArgumentOutOfRangeException.ThrowIfLessThan(radius, MinRadius);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(radius, MaxRadius);
        _sampler = sampler;
        Radius = radius;
        _margin = (radius + BiomeMap.CellSize - 1) / BiomeMap.CellSize;
        CellsPerEdge = BiomeMap.CellsPerEdge + (2 * _margin);
        _kernel = new double[Edge * CellsPerEdge];
        for (int block = 0; block < Edge; block++)
        {
            Span<double> weights = _kernel.AsSpan(block * CellsPerEdge, CellsPerEdge);
            double sum = 0;
            for (int cell = 0; cell < CellsPerEdge; cell++)
            {
                // From the middle of the block to the middle of the cell.
                double distance = (((cell - _margin) * BiomeMap.CellSize) + 2 - (block + 0.5)) / radius;
                double inside = Math.Max(0, 1 - (distance * distance));
                weights[cell] = inside * inside;
                sum += weights[cell];
            }

            foreach (ref double weight in weights) weight /= sum;
        }
    }

    /// <summary>Gets the radius, in blocks.</summary>
    public int Radius { get; }

    /// <summary>Gets the number of cells that <see cref="FillBiomes"/> gives: those of a layer of the chunk, and those around it up to the radius.</summary>
    public int CellCount
    {
        [HotPath]
        get => CellsPerEdge * CellsPerEdge;
    }

    private int CellsPerEdge
    {
        [HotPath]
        get;
    }

    /// <summary>Gets the biomes of a layer of a chunk and of what surrounds it.</summary>
    /// <param name="biomes">Receives the index of the biome of each cell in <see cref="Generator.Biomes"/>, <see cref="CellCount"/> of them.</param>
    /// <param name="chunk">The chunk. Its height plays no part.</param>
    /// <param name="y">The height at which the biomes are read, in blocks: that of the surface, for the heights of a terrain whose generator also has biomes of caves.</param>
    [HotPath]
    public void FillBiomes(Span<ushort> biomes, ChunkCoordinate chunk, int y)
    {
        BlockCoordinate origin = VoxelCoordinates.ToBlock(chunk, default);
        _sampler.Fill(biomes, new BlockCoordinate(origin.X - (_margin * BiomeMap.CellSize), y, origin.Z - (_margin * BiomeMap.CellSize)), CellsPerEdge, CellsPerEdge);
    }

    /// <summary>Gets the weight of a biome for each column of blocks of the chunk, for what a single value for each biome does not describe, such as its own noise.</summary>
    /// <param name="weights">Receives the 1,024 weights, X varying first, then Z. The sum over every biome is 1.</param>
    /// <param name="biomes">What <see cref="FillBiomes"/> gave.</param>
    /// <param name="biome">The index of the biome. One that <paramref name="biomes"/> does not hold weighs 0.</param>
    [HotPath]
    public void FillWeights(Span<double> weights, ReadOnlySpan<ushort> biomes, int biome)
    {
        Check(weights, biomes);
        Span<double> cells = stackalloc double[CellCount];
        for (int i = 0; i < cells.Length; i++) cells[i] = biomes[i] == biome ? 1 : 0;
        Smooth(weights, cells);
    }

    /// <summary>Mixes a value of the biomes for each column of blocks of the chunk, such as their base height.</summary>
    /// <param name="values">Receives the 1,024 values, X varying first, then Z.</param>
    /// <param name="biomes">What <see cref="FillBiomes"/> gave.</param>
    /// <param name="valueOfBiome">The value of each biome, by its index in <see cref="Generator.Biomes"/>.</param>
    [HotPath]
    public void Mix(Span<double> values, ReadOnlySpan<ushort> biomes, ReadOnlySpan<double> valueOfBiome)
    {
        Check(values, biomes);
        Span<double> cells = stackalloc double[CellCount];
        for (int i = 0; i < cells.Length; i++) cells[i] = valueOfBiome[biomes[i]];
        Smooth(values, cells);
    }

    [HotPath]
    private void Check(Span<double> columns, ReadOnlySpan<ushort> biomes)
    {
        if (columns.Length != Edge * Edge) throw new ArgumentException("The span must hold one value for each of the 1,024 columns of a chunk.", nameof(columns));
        if (biomes.Length != CellCount) throw new ArgumentException("The span must hold the cells that FillBiomes gives.", nameof(biomes));
    }

    // The weight of a cell is the product of its weights along X and along Z: one axis after the other.
    [HotPath]
    private void Smooth(Span<double> columns, ReadOnlySpan<double> cells)
    {
        Span<double> rows = stackalloc double[Edge * CellsPerEdge];
        for (int row = 0; row < CellsPerEdge; row++)
        {
            ReadOnlySpan<double> line = cells.Slice(row * CellsPerEdge, CellsPerEdge);
            for (int x = 0; x < Edge; x++)
            {
                ReadOnlySpan<double> kernel = _kernel.AsSpan(x * CellsPerEdge, CellsPerEdge);
                double sum = 0;
                for (int i = 0; i < line.Length; i++) sum += kernel[i] * line[i];
                rows[(row * Edge) + x] = sum;
            }
        }

        for (int z = 0; z < Edge; z++)
        {
            ReadOnlySpan<double> kernel = _kernel.AsSpan(z * CellsPerEdge, CellsPerEdge);
            Span<double> line = columns.Slice(z * Edge, Edge);
            line.Clear();
            for (int row = 0; row < CellsPerEdge; row++)
            {
                double weight = kernel[row];
                if (weight == 0) continue;
                ReadOnlySpan<double> source = rows.Slice(row * Edge, Edge);
                for (int x = 0; x < Edge; x++) line[x] += weight * source[x];
            }
        }
    }
}
