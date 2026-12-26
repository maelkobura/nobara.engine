// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Context;
using Nobara.Game;
using Nobara.Voxel;
using Nobara.World.Tests.Support;
using F = Nobara.Formats;

namespace Nobara.World.Tests;

/// <summary>A chunk generated again apart from the world, to check that it is the same.</summary>
public sealed class ChunkRegenerationTests
{
    private static readonly ChunkCoordinate Middle = new(0, 0, 0);
    private int _calls;

    [Fact]
    public void AChunkIsTheSameAndTheWorldDoesNotChange()
    {
        using var world = new GeneratedWorld();
        string before = world.Load(Middle)[Middle];
        uint version = Resident(world).Version;
        WorldGenerationStatistics statistics = world.Statistics;

        ChunkRegeneration loaded = Regenerate(world, Middle);
        Assert.True(loaded.IsIdentical, loaded.ToString());
        Assert.Equal((DimensionId.Default, Middle, 0), (loaded.Dimension, loaded.Chunk, loaded.DifferentBlocks));
        Assert.Equal((before, version), (world.Fingerprint(Middle), Resident(world).Version));
        Assert.Equal(statistics.StagesScheduled, world.Statistics.StagesScheduled);

        // At the bottom of the band, far away, and not in memory.
        var far = new ChunkCoordinate(31_250_000, -2, -31_250_000);
        ChunkRegeneration absent = Regenerate(world, far);
        Assert.True(absent.IsIdentical, absent.ToString());
        Assert.Null(absent.DifferentBlocks);
        Assert.False(world.Loading.GetStatus(world.Terrain, far).IsLoaded);
    }

    [Fact]
    public void TheFirstStageThatDivergesIsNamed()
    {
        using var world = new GeneratedWorld(w => w.Declare = stages =>
        {
            HillsStages.Declare(stages);
            stages.Add("example.terrain.count", new StageOptions { Writes = [GenerationData.Blocks] }, _ => new ActionStage((in StageChunk chunk) => chunk.Blocks[0] = (uint)(Interlocked.Increment(ref _calls) & 1023) % 3));
            stages.Add("example.terrain.after", new StageOptions { Reads = [GenerationData.Blocks], Writes = [GenerationData.Blocks], HorizontalRadius = 1 }, _ => new ActionStage((in StageChunk chunk) => chunk.Blocks[1] = chunk.Blocks[0]));
        });
        ChunkRegeneration result = Regenerate(world, Middle);
        Assert.False(result.IsIdentical);
        Assert.Equal("example.terrain.count", result.DivergentStage);
        Assert.InRange(result.DivergentChunk!.Value.X, -1, 1);
        Assert.Null(result.Problem);
    }

    [Fact]
    public void AResultThatDependsOnTheOrderOfTheChunksDiverges()
    {
        // Each generation creates its stages once: only the order of the chunks changes.
        using var world = new GeneratedWorld(w => w.Declare = stages =>
        {
            stages.Add("example.terrain.order", new StageOptions { Writes = [GenerationData.Blocks] }, _ =>
            {
                int count = 0;
                return new ActionStage((in StageChunk chunk) => chunk.Blocks[0] = (uint)Interlocked.Increment(ref count) & 1);
            });
            stages.Add("example.terrain.after", new StageOptions { Reads = [GenerationData.Blocks], Writes = [GenerationData.Blocks], HorizontalRadius = 1, VerticalRadius = 1 }, _ => new ActionStage((in StageChunk _) => { }));
        });
        Assert.Equal("example.terrain.order", Regenerate(world, new ChunkCoordinate(0, 2, 0)).DivergentStage);
    }

    [Fact]
    public void TheNaturalBlocksThatDifferInMemoryAreCounted()
    {
        uint state = 0;
        using var world = new GeneratedWorld(w => w.Declare = stages => stages.Add(
            "example.terrain.flat",
            new StageOptions { Writes = [GenerationData.Blocks] },
            _ => new ActionStage((in StageChunk chunk) => chunk.Blocks[..100].Fill(state))));
        state = world.Block("stone");
        world.Load(Middle);

        // What the game changed is not a difference.
        var broken = new BlockCoordinate(5, 0, 0);
        world.Context.Resolve<IVoxelBatches>().Break(world.Terrain, BlockActor.OfCommand("test"), BlockCause.Command, [broken]);
        world.RunUntil(() => Resident(world).GetState(VoxelCoordinates.ToIndex(broken)) == 0);
        Assert.True(Regenerate(world, Middle).IsIdentical);
        state = world.Block("grass");
        ChunkRegeneration result = Regenerate(world, Middle);
        Assert.Equal((false, 99), (result.IsIdentical, result.DifferentBlocks));
        Assert.Null(result.DivergentStage);
    }

    [Fact]
    public void WhatCannotBeGeneratedAgainIsTold()
    {
        using (var broken = new GeneratedWorld(w =>
        {
            w.Harness.TerrainPolicy = F.Policy.Log;
            w.Declare = stages => stages.Add("example.terrain.broken", new StageOptions { Writes = [GenerationData.Blocks] }, _ => new ActionStage((in StageChunk _) => throw new InvalidOperationException("Broken stone.")));
        }))
        {
            Assert.Contains("Broken stone.", Regenerate(broken, Middle).Problem, StringComparison.Ordinal);
        }

        using var world = new GeneratedWorld();
        Assert.Throws<ArgumentException>(() => { _ = world.Generation.RegenerateAsync(new DimensionId(9), Middle); });
        Assert.Throws<ArgumentException>(() => { _ = world.Generation.RegenerateAsync(DimensionId.Default, new ChunkCoordinate(0, 3, 0)); });

        // The end of the session cancels those that wait.
        Task<ChunkRegeneration>[] waiting = [.. Enumerable.Range(0, 3).Select(i => world.Generation.RegenerateAsync(DimensionId.Default, new ChunkCoordinate(i, 0, 0)))];
        world.Sessions.End();
        world.RunUntil(() => world.Sessions.State == SessionState.None);
        Assert.True(waiting[2].IsCanceled);
    }

    private static Chunk Resident(GeneratedWorld world)
    {
        Assert.True(world.Terrain.Storage.TryGetChunk(Middle, out Chunk? chunk));
        return chunk!;
    }

    private static ChunkRegeneration Regenerate(GeneratedWorld world, ChunkCoordinate chunk)
    {
        Task<ChunkRegeneration> task = world.Generation.RegenerateAsync(DimensionId.Default, chunk);
        ChunkRegeneration? result = null;
        world.RunUntil(() => task.IsCompleted);
        _ = task.ContinueWith(t => result = t.Result, TaskContinuationOptions.ExecuteSynchronously);
        return result!;
    }
}
