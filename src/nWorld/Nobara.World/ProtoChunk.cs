// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Profiling;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>
/// A chunk that goes through the stages of its generator, outside the world.
/// The loop thread owns it; the jobs of its stages, which follow one another,
/// write its values.
/// </summary>
internal sealed class ProtoChunk
{
    /// <summary>The value of <see cref="FailedStage"/> when no stage failed.</summary>
    public const int NoFailure = int.MaxValue;

    public ProtoChunk(ChunkPipeline pipeline)
    {
        Pipeline = pipeline;
        Values = new Array?[pipeline.Slots.Length];
        Handles = new JobHandle[pipeline.Stages.Length];
        Around = new ProtoChunk?[pipeline.AroundCount];
        Unused = new LinkedListNode<ProtoChunk>(this);
    }

    public ChunkPipeline Pipeline { get; }

    public ChunkCoordinate Coordinate { get; set; }

    /// <summary>Gets the values by slot; <see langword="null"/> until the stage that writes a slot is scheduled.</summary>
    public Array?[] Values { get; }

    /// <summary>Gets the job of each stage.</summary>
    public JobHandle[] Handles { get; }

    /// <summary>Gets the chunks around, as far as a stage may read; <see langword="null"/> outside the band.</summary>
    public ProtoChunk?[] Around { get; }

    /// <summary>The last stage scheduled, -1 before the first.</summary>
    public int Scheduled = -1;

    /// <summary>What needs the chunk: chunks being generated, and those who read its result.</summary>
    public int References;

    /// <summary>The generation under way that ends with this chunk, or <see langword="null"/>.</summary>
    public GenerationTarget? Target;

    /// <summary>The first stage that could not run, written by its job before the next ones start.</summary>
    public int FailedStage = NoFailure;

    /// <summary>Why, when <see cref="FailedStage"/> tells that a stage failed, here or in a chunk that it reads.</summary>
    public StageFailure? Failure;

    /// <summary>Gets the place of the chunk among those that nothing needs.</summary>
    public LinkedListNode<ProtoChunk> Unused { get; }

    public bool IsFinished => Scheduled == Pipeline.Stages.Length - 1 && Target is null;

    public bool HasFailed
    {
        [HotPath]
        get => FailedStage != NoFailure;
    }

    public Span<uint> Blocks
    {
        [HotPath]
        get => (uint[])Values[Pipeline.BlockSlot]!;
    }

    /// <summary>Gets the biome of each cell, empty when no stage chooses them.</summary>
    public ReadOnlySpan<ushort> Biomes => Pipeline.BiomeSlot >= 0 ? (ushort[])Values[Pipeline.BiomeSlot]! : [];

    public ReadOnlySpan<sbyte> Tops => (sbyte[])Values[Pipeline.TopSlot]!;

    public void Reset()
    {
        Array.Clear(Handles);
        Array.Clear(Around);
        Scheduled = -1;
        References = 0;
        Target = null;
        FailedStage = NoFailure;
        Failure = null;
    }
}

/// <summary>A stage that threw.</summary>
internal sealed class StageFailure(PipelineStage stage, ChunkCoordinate chunk, Exception exception)
{
    public PipelineStage Stage { get; } = stage;

    public ChunkCoordinate Chunk { get; } = chunk;

    public Exception Exception { get; } = exception;

    /// <summary>Whether the module of the stage was told: many chunks may depend on the one that failed.</summary>
    public bool Reported;

    public string Reason => $"the generation stage '{Stage.Name}' failed in chunk {Chunk}: {Exception.Message}";
}

/// <summary>A chunk being brought to its last stage, with every chunk that its stages need.</summary>
internal sealed class GenerationTarget
{
    public ProtoChunk Chunk = null!;

    public List<ProtoChunk> Needs { get; } = [];
}

/// <summary>The stage jobs that are scheduled and not done, counted by the jobs themselves.</summary>
internal sealed class JobsUnderWay
{
    private int _count;
    private volatile bool _isCanceled;

    public int Count => Volatile.Read(ref _count);

    /// <summary>Gets or sets whether the jobs that have not started do nothing: nobody will read their chunks.</summary>
    public bool IsCanceled
    {
        [HotPath]
        get => _isCanceled;
        set => _isCanceled = value;
    }

    public void Add() => Interlocked.Increment(ref _count);

    [HotPath]
    public void Remove() => Interlocked.Decrement(ref _count);
}

/// <summary>Runs one stage of one chunk, once the chunks that it reads have reached the previous stage.</summary>
internal readonly struct StageJob(ProtoChunk chunk, PipelineStage stage, JobsUnderWay underWay) : IJob
{
    private readonly ProtoChunk _chunk = chunk;
    private readonly PipelineStage _stage = stage;
    private readonly JobsUnderWay _underWay = underWay;

    [HotPath]
    public void Execute()
    {
        try
        {
            if (_underWay.IsCanceled || InheritsFailure()) return;
            foreach (SlotPreparation slot in _stage.Preparations)
            {
                Array values = _chunk.Values[slot.To]!;
                if (slot.From >= 0) Array.Copy(_chunk.Values[slot.From]!, values, values.Length);
                else Array.Clear(values);
            }

            using ProfilerScope scope = _stage.Marker is { } marker ? marker.Begin() : default;
            _stage.Stage.Run(new StageChunk(_chunk, _stage));
        }
        catch (Exception exception)
        {
            Fail(exception);
        }
        finally
        {
            _underWay.Remove();
        }
    }

    // A stage does not run on what a failed one left, in this chunk or in those that it reads.
    [HotPath]
    private bool InheritsFailure()
    {
        if (_chunk.HasFailed) return true;
        ChunkPipeline pipeline = _stage.Pipeline;
        for (int y = -_stage.VerticalRadius; y <= _stage.VerticalRadius; y++)
        {
            for (int z = -_stage.HorizontalRadius; z <= _stage.HorizontalRadius; z++)
            {
                for (int x = -_stage.HorizontalRadius; x <= _stage.HorizontalRadius; x++)
                {
                    ProtoChunk? source = _chunk.Around[pipeline.AroundIndex(x, y, z)];

                    // A stage that failed further on left the values that this one reads.
                    if (source is null || Volatile.Read(ref source.FailedStage) >= _stage.Index) continue;
                    Fail(source.Failure!);
                    return true;
                }
            }
        }

        return false;
    }

    [AllocatingWork("Runs once for a stage that failed, which stops the generation of its chunk.")]
    private void Fail(Exception exception) => Fail(new StageFailure(_stage, _chunk.Coordinate, exception));

    [HotPath]
    private void Fail(StageFailure failure)
    {
        _chunk.Failure = failure;
        Volatile.Write(ref _chunk.FailedStage, _stage.Index);
    }
}
