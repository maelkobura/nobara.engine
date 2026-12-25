// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>
/// The biomes that the generator of a dimension chooses, and the values of its
/// axes, at any position: a stage reads them for its own chunk and beyond,
/// without waiting for another chunk (<see cref="DimensionGeneration.Biomes"/>).
/// </summary>
/// <remarks>
/// <para>
/// It answers from the seed and the position alone. A stage that changes
/// <see cref="GenerationData.Biomes"/>, or the game, changes nothing here.
/// </para>
/// <para>Instances are immutable: any thread uses them.</para>
/// </remarks>
public sealed class BiomeSampler
{
    internal const string SeedName = "nobara.world.biomes";
    private const int MaxStackAxes = 32;
    private const int LayerCells = BiomeMap.CellsPerEdge * BiomeMap.CellsPerEdge;

    private readonly Noise?[] _noises;
    private readonly IBiomeSelector _selector;
    private readonly bool _hasDepth;

    internal BiomeSampler(Generator generator, IBiomeSelector selector, GenerationSeed seed)
    {
        Generator = generator;
        Axes = generator.Selector!.Axes;
        _selector = selector;
        _hasDepth = Axes.Any(a => a.IsDepth);

        // The name of the axis, not its place: an axis that a module adds leaves the others as they are.
        GenerationSeed axes = seed.Derive(SeedName);
        _noises = [.. Axes.Select(a => a.Noise is { } noise ? new Noise(noise, axes.Derive(a.Name)) : null)];
    }

    /// <summary>Gets the generator, whose <see cref="Generator.Biomes"/> the indices refer to.</summary>
    public Generator Generator { get; }

    /// <summary>Gets the axes, sorted by name.</summary>
    public ImmutableArray<BiomeAxis> Axes { get; }

    /// <summary>Finds the index of an axis.</summary>
    /// <param name="name">The name of the axis: <c>temperature</c>.</param>
    /// <returns>Its index in <see cref="Axes"/>, or -1. Look for it when the stage is created.</returns>
    public int FindAxis(string name)
    {
        for (int i = 0; i < Axes.Length; i++)
        {
            if (string.Equals(Axes[i].Name, name, StringComparison.Ordinal)) return i;
        }

        return -1;
    }

    /// <summary>Gets the value of an axis at a block.</summary>
    /// <param name="axis">The index of the axis in <see cref="Axes"/>.</param>
    /// <param name="block">The block. Only a depth depends on its height.</param>
    /// <returns>The value: that of the noise, or the number of blocks under <see cref="BiomeAxis.DepthFrom"/>.</returns>
    [HotPath]
    public double GetValue(int axis, BlockCoordinate block) =>
        _noises[axis] is { } noise ? noise.Evaluate(block.X, block.Z) : (double)Axes[axis].DepthFrom - block.Y;

    /// <summary>Gets the biome of a block, as the first stage writes it: that of its whole cell of 4 × 4 × 4 blocks.</summary>
    /// <param name="block">The block, even in another chunk.</param>
    /// <returns>The index of the biome in <see cref="Generator.Biomes"/>.</returns>
    [HotPath]
    public int Select(BlockCoordinate block)
    {
        // The axes are read at the middle of the cell.
        var middle = new BlockCoordinate((block.X & ~3) + 2, (block.Y & ~3) + 2, (block.Z & ~3) + 2);
        Span<double> values = stackalloc double[MaxStackAxes];
        for (int axis = 0; axis < _noises.Length; axis++) values[axis] = GetValue(axis, middle);
        return Choose(values[.._noises.Length]);
    }

    /// <summary>Gets the biomes of a rectangle of cells, at the cost of far fewer calculations than one <see cref="Select"/> for each.</summary>
    /// <param name="biomes">Receives the index of the biome of each cell, X varying first, then Z.</param>
    /// <param name="corner">A block of the first cell. Its height is that of every cell.</param>
    /// <param name="cellsX">The number of cells along X, at least 1.</param>
    /// <param name="cellsZ">The number of cells along Z, at least 1.</param>
    /// <exception cref="ArgumentException">The length of <paramref name="biomes"/> is not the number of cells.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A size is less than 1, or the rectangle holds more than 4,096 cells.</exception>
    [HotPath]
    public void Fill(Span<ushort> biomes, BlockCoordinate corner, int cellsX, int cellsZ)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(cellsX, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(cellsZ, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan((long)cellsX * cellsZ, 4096, nameof(cellsX));
        if (biomes.Length != cellsX * cellsZ) throw new ArgumentException("The span must hold one biome for each cell.", nameof(biomes));
        Span<double> row = stackalloc double[Math.Min(cellsX, 64) * MaxStackAxes];
        for (int z = 0; z < cellsZ; z++)
        {
            for (int x = 0; x < cellsX; x += 64)
            {
                int count = Math.Min(64, cellsX - x);
                FillRow(biomes.Slice((z * cellsX) + x, count), row, (corner.X & ~3) + (4 * x), corner.Y, (corner.Z & ~3) + (4 * z));
            }
        }
    }

    /// <summary>Fills the cells of a chunk.</summary>
    [HotPath]
    internal void Fill(Span<ushort> cells, ChunkCoordinate chunk)
    {
        BlockCoordinate origin = VoxelCoordinates.ToBlock(chunk, default);
        int count = _noises.Length;

        // The noises are the same at every height.
        Span<double> noises = stackalloc double[LayerCells * MaxStackAxes];
        for (int axis = 0; axis < count; axis++)
        {
            _noises[axis]?.Fill(noises.Slice(axis * LayerCells, LayerCells), origin.X + 2, origin.Z + 2, BiomeMap.CellsPerEdge, BiomeMap.CellsPerEdge, BiomeMap.CellSize);
        }

        Span<double> values = stackalloc double[MaxStackAxes];
        values = values[..count];
        for (int y = 0; y < BiomeMap.CellsPerEdge; y++)
        {
            Span<ushort> layer = cells.Slice(y * LayerCells, LayerCells);
            if (y > 0 && !_hasDepth)
            {
                cells[..LayerCells].CopyTo(layer);
                continue;
            }

            for (int i = 0; i < LayerCells; i++)
            {
                for (int axis = 0; axis < count; axis++)
                {
                    values[axis] = _noises[axis] is null ? (double)Axes[axis].DepthFrom - (origin.Y + (BiomeMap.CellSize * y) + 2) : noises[(axis * LayerCells) + i];
                }

                layer[i] = (ushort)Choose(values);
            }
        }
    }

    [HotPath]
    private void FillRow(Span<ushort> biomes, Span<double> axes, int x, int y, int z)
    {
        int width = biomes.Length;
        for (int axis = 0; axis < _noises.Length; axis++)
        {
            Span<double> line = axes.Slice(axis * width, width);
            if (_noises[axis] is { } noise) noise.Fill(line, x + 2, z + 2, width, 1, BiomeMap.CellSize);
            else line.Fill((double)Axes[axis].DepthFrom - ((y & ~3) + 2));
        }

        Span<double> values = stackalloc double[MaxStackAxes];
        values = values[.._noises.Length];
        for (int i = 0; i < width; i++)
        {
            for (int axis = 0; axis < values.Length; axis++) values[axis] = axes[(axis * width) + i];
            biomes[i] = (ushort)Choose(values);
        }
    }

    [HotPath]
    private int Choose(ReadOnlySpan<double> values)
    {
        int biome = _selector.Select(values);
        if ((uint)biome >= (uint)Generator.Biomes.Length)
        {
            throw new InvalidOperationException($"The biome selector '{Generator.Selector!.Type}' chose the biome {biome}, and '{Generator}' has {Generator.Biomes.Length}.");
        }

        return biome;
    }
}

/// <summary>The first stage of a generator that chooses its biomes.</summary>
internal sealed class BiomeStage(BiomeSampler sampler) : IGenerationStage
{
    [HotPath]
    public void Run(in StageChunk chunk) => sampler.Fill(chunk.Write(GenerationData.Biomes), chunk.Coordinate);
}
