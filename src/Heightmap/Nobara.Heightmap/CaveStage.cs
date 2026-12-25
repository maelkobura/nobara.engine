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

    public CaveStage(StageContext context)
    {
        if ((context.Dimension.Generator.Settings as HeightmapSettings)?.Caves is not { } settings) return;
        _settings = settings;
        _first = new Noise(settings.Noise, context.StageSeed.Derive("first"));
        _second = new Noise(settings.Noise, context.StageSeed.Derive("second"));

        // The lowest blocks of the band stay: nothing opens on what is under it.
        _lowest = Math.Max(settings.MinY ?? int.MinValue, context.Dimension.MinY + 1);
    }

    [HotPath]
    public void Run(in StageChunk chunk)
    {
        if (_settings is null) return;
        BlockCoordinate origin = chunk.Origin;
        ReadOnlySpan<int> heights = chunk.Read(HeightmapStages.Heights);
        int highest = int.MinValue;
        foreach (int height in heights) highest = Math.Max(highest, height);
        Span<uint> blocks = chunk.Blocks;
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
                if (depth < _settings.Cover) continue;
                double reach = _settings.Cover > 0 ? Math.Min(width, (depth - _settings.Cover + 1) / Taper) : width;
                reach *= _settings.Threshold;
                if ((first[column] * first[column]) + (second[column] * second[column]) < reach * reach) states[column] = 0;
            }
        }
    }
}
