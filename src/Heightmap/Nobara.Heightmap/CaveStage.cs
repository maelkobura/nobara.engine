// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Voxel;
using Nobara.World;

namespace Nobara.Heightmap;

/// <summary>
/// Carves tunnels. Each of the two noises is 0 on a surface that winds through
/// the ground; two such surfaces cross along lines that go on from chunk to
/// chunk, where a single noise would only make closed pockets.
/// </summary>
internal sealed class CaveStage : IGenerationStage
{
    private const int LayerSize = VoxelCoordinates.ChunkSize * VoxelCoordinates.ChunkSize;

    /// <summary>The number of blocks over which the tunnels narrow before a limit, instead of ending on a flat wall.</summary>
    private const double Taper = 8;

    private readonly CaveSettings? _settings;
    private readonly Noise? _first;
    private readonly Noise? _second;
    private readonly int _lowest;
    private readonly int _seaLevel = int.MinValue;

    public CaveStage(StageContext context)
    {
        if ((context.Dimension.Generator.Settings as HeightmapSettings)?.Caves is not { } settings) return;
        _settings = settings;
        _first = new Noise(settings.Noise, context.StageSeed.Derive("first"));
        _second = new Noise(settings.Noise, context.StageSeed.Derive("second"));

        // The lowest blocks of the band stay: nothing opens on what is under it.
        _lowest = Math.Max(settings.MinY ?? int.MinValue, context.Dimension.MinY + 1);
        if (AvoidsSea(context.Dimension.Generator.Settings as HeightmapSettings)) _seaLevel = ((HeightmapSettings)context.Dimension.Generator.Settings!).Sea!.Level;
    }

    /// <summary>Tells whether the caves leave a wall between them and the sea, for which the stage reads the heights around. The modules that are there change nothing: the caves are the same without the fluids.</summary>
    public static bool AvoidsSea(HeightmapSettings? settings) => settings is { Caves: not null, Sea.FloodsCaves: false };

    [HotPath]
    public void Run(in StageChunk chunk)
    {
        if (_settings is null) return;
        BlockCoordinate origin = chunk.Origin;
        ReadOnlySpan<int> heights = chunk.Read(HeightmapStages.Heights);
        int highest = int.MinValue;
        foreach (int height in heights) highest = Math.Max(highest, height);
        Span<uint> blocks = chunk.Blocks;

        // For each column, the lowest cell of the sea that touches it: the caves stay under that height.
        Span<int> shores = stackalloc int[LayerSize];
        if (_seaLevel == int.MinValue) shores.Fill(int.MaxValue);
        else FindShores(chunk, heights, shores);
        Span<double> first = stackalloc double[LayerSize];
        Span<double> second = stackalloc double[LayerSize];
        for (int layer = 0; layer < VoxelCoordinates.ChunkSize; layer++)
        {
            int y = origin.Y + layer;
            if (y < _lowest || y > _settings.MaxY || (long)highest - y < _settings.Cover) continue;
            double width = Math.Min(1, ((double)y - _lowest + 1) / Taper);
            if (_settings.MaxY is { } max) width = Math.Min(width, ((double)max - y + 1) / Taper);

            // One layer at a time: the noises of a whole chunk do not fit on the stack.
            var corner = new BlockCoordinate(origin.X, y, origin.Z);
            _first!.Fill(first, corner, VoxelCoordinates.ChunkSize, 1, VoxelCoordinates.ChunkSize);
            _second!.Fill(second, corner, VoxelCoordinates.ChunkSize, 1, VoxelCoordinates.ChunkSize);
            Span<uint> states = blocks.Slice(layer * LayerSize, LayerSize);
            for (int column = 0; column < LayerSize; column++)
            {
                long depth = (long)heights[column] - y;
                if (depth < _settings.Cover || (y >= shores[column] && y <= _seaLevel)) continue;
                double reach = _settings.Cover > 0 ? Math.Min(width, (depth - _settings.Cover + 1) / Taper) : width;
                reach *= _settings.Threshold;
                if ((first[column] * first[column]) + (second[column] * second[column]) < reach * reach) states[column] = 0;
            }
        }
    }

    // The sea is over the ground of each column, up to its level: it touches a block from above, or from the side when the column beside is lower.
    [HotPath]
    private void FindShores(in StageChunk chunk, ReadOnlySpan<int> heights, Span<int> shores)
    {
        const int Size = VoxelCoordinates.ChunkSize;
        ReadOnlySpan<int> north = chunk.Read(HeightmapStages.Heights, 0, 0, -1);
        ReadOnlySpan<int> south = chunk.Read(HeightmapStages.Heights, 0, 0, 1);
        ReadOnlySpan<int> west = chunk.Read(HeightmapStages.Heights, -1, 0, 0);
        ReadOnlySpan<int> east = chunk.Read(HeightmapStages.Heights, 1, 0, 0);
        for (int z = 0; z < Size; z++)
        {
            for (int x = 0; x < Size; x++)
            {
                int column = x + (Size * z);
                int beside = Math.Min(
                    Math.Min(z > 0 ? heights[column - Size] : north[column + (Size * (Size - 1))], z < Size - 1 ? heights[column + Size] : south[x]),
                    Math.Min(x > 0 ? heights[column - 1] : west[column + Size - 1], x < Size - 1 ? heights[column + 1] : east[column - Size + 1]));

                // A block at the level is not under the sea, but the sea may be beside it.
                shores[column] = Math.Min(beside + 1, heights[column] < _seaLevel ? heights[column] : int.MaxValue);
            }
        }
    }
}
