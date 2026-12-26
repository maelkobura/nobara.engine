// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using Google.Protobuf;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Mathematics;
using Nobara.Core.Profiling;
using Nobara.Game;
using Nobara.Voxel;
using Nobara.World.Schemas;

namespace Nobara.World;

/// <summary>Tells what the generation of a dimension does, for the debug window. Use it on the loop thread of the server.</summary>
internal sealed class GenerationObserver(ModuleContext module, WorldGeneration generation)
{
    /// <summary>The chunks shown on each side of the one in the middle.</summary>
    public const int Radius = 16;

    /// <summary>The number of chunks on each side of the square.</summary>
    public const int Side = (2 * Radius) + 1;

    /// <summary>The value of a chunk that waits to be generated; the one of a chunk that a stage left is the number of the stage, plus this, plus 1.</summary>
    public const byte Waiting = 1;

    /// <summary>The value of a chunk that failed.</summary>
    public const byte Failed = 254;

    /// <summary>The value of a chunk in memory.</summary>
    public const byte Loaded = 255;

    private readonly IChunkLoading _loading = module.Resolve<IChunkLoading>();

    /// <summary>Describes the generation of a dimension.</summary>
    /// <param name="id">The dimension.</param>
    /// <param name="player">Where the player is.</param>
    /// <param name="middle">The block in the middle of the chunks shown.</param>
    /// <param name="isVertical">Whether these chunks are in a cut along X and Y.</param>
    public GenerationViewStatus Describe(DimensionId id, BlockCoordinate player, BlockCoordinate middle, bool isVertical)
    {
        if (generation.Find(id) is not { } dimension) return new GenerationViewStatus { Problem = $"The {id} has no generator." };
        ChunkCoordinate chunk = VoxelCoordinates.ToChunk(middle);
        WorldGenerationStatistics statistics = generation.Statistics;
        var status = new GenerationViewStatus
        {
            Dimension = id.Value,
            Generator = dimension.Generation.Generator.ObjectId,
            Player = new GenerationViewBlock { X = player.X, Y = player.Y, Z = player.Z },
            PendingChunks = (uint)statistics.PendingChunks,
            ProtoChunks = (uint)statistics.ProtoChunks,
            Columns = (uint)statistics.Columns,
            StagesScheduled = (ulong)statistics.StagesScheduled,
            IsProfiled = module.Profiler.Enabled,
            Middle = new GenerationViewChunk { X = chunk.X, Y = chunk.Y, Z = chunk.Z },
            Vertical = isVertical,
            Chunks = UnsafeByteOperations.UnsafeWrap(GetChunks(dimension, chunk, isVertical)),
        };
        if (dimension.Failure is { } failure) status.Problem = $"Its chunks are refused: {failure}.";
        AddBiome(status, dimension.Generation, player);
        AddStages(status, dimension);
        foreach (Pregeneration area in generation.Pregenerator.Areas)
        {
            status.Areas.Add(new GenerationViewArea
            {
                Dimension = area.Dimension.Value,
                State = area.State.ToString(),
                Total = (ulong)area.Total,
                Generated = (ulong)area.Generated,
                Skipped = (ulong)area.Skipped,
                Failed = (ulong)area.Failed,
            });
        }

        return status;
    }

    private static void AddBiome(GenerationViewStatus status, DimensionGeneration dimension, BlockCoordinate player)
    {
        if (dimension.Biomes is not { } sampler) return;
        for (int axis = 0; axis < sampler.Axes.Length; axis++)
        {
            status.Axes.Add(new GenerationViewAxis { Name = sampler.Axes[axis].Name, Value = sampler.GetValue(axis, player) });
        }

        try
        {
            status.Biome = sampler.Generator.Biomes[sampler.Select(player)].Biome.ObjectId;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The selector fails in the generation too, where its module answers for it.
            status.Biome = exception.Message;
        }
    }

    private void AddStages(GenerationViewStatus status, GeneratedDimension dimension)
    {
        IReadOnlyList<ProfileEntry> entries = status.IsProfiled ? module.Profiler.Snapshot() : [];
        foreach (PipelineStage stage in dimension.Pipeline?.Stages ?? [])
        {
            ProfileEntry? entry = entries.FirstOrDefault(e =>
                e.Kind == ProfileKind.Scope
                && string.Equals(e.Context, "server", StringComparison.Ordinal)
                && string.Equals(e.Module, (stage.Module ?? module).Module.Id, StringComparison.Ordinal)
                && string.Equals(e.Name, PipelineStage.MarkerPrefix + stage.Name, StringComparison.Ordinal));
            status.Stages.Add(new GenerationViewStage
            {
                Name = stage.Name,
                Runs = (ulong)(entry?.Calls ?? 0),
                TotalMilliseconds = entry?.Time.TotalMilliseconds ?? 0,
                MaxMilliseconds = entry?.MaxTime.TotalMilliseconds ?? 0,
            });
        }
    }

    private byte[] GetChunks(GeneratedDimension dimension, ChunkCoordinate middle, bool isVertical)
    {
        byte[] chunks = new byte[Side * Side];
        for (int i = 0; i < chunks.Length; i++)
        {
            (int u, int v) = ((i % Side) - Radius, (i / Side) - Radius);
            chunks[i] = GetState(dimension, new ChunkCoordinate(middle.X + u, isVertical ? middle.Y - v : middle.Y, isVertical ? middle.Z : middle.Z + v));
        }

        return chunks;
    }

    private byte GetState(GeneratedDimension dimension, ChunkCoordinate coordinate)
    {
        ChunkLoadState state = _loading.GetStatus(dimension.Grid, coordinate).State;
        if (state == ChunkLoadState.Loaded) return Loaded;
        if (state == ChunkLoadState.Failed) return Failed;
        if (dimension.Chunks.TryGetValue(coordinate, out ProtoChunk? chunk))
        {
            for (int stage = chunk.Scheduled; stage >= 0; stage--)
            {
                if (chunk.Handles[stage].IsCompleted) return (byte)Math.Min(Waiting + 1 + stage, Failed - 1);
            }

            return Waiting;
        }

        return state == ChunkLoadState.Loading ? Waiting : (byte)0;
    }
}
