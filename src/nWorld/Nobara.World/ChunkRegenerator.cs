// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System.Buffers.Binary;
using System.Security.Cryptography;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>What a chunk gave when it was generated again, apart from the world (<see cref="IWorldGeneration.RegenerateAsync"/>).</summary>
public sealed record ChunkRegeneration
{
    /// <summary>Gets the dimension.</summary>
    public required DimensionId Dimension { get; init; }

    /// <summary>Gets the chunk.</summary>
    public required ChunkCoordinate Chunk { get; init; }

    /// <summary>Gets whether nothing differs: neither the two generations, nor the natural blocks of the chunk in memory.</summary>
    public bool IsIdentical => Problem is null && DivergentStage is null && DifferentBlocks is null or 0;

    /// <summary>Gets the first stage whose result differs from one generation to the other, or <see langword="null"/>.</summary>
    public string? DivergentStage { get; init; }

    /// <summary>Gets a chunk where this stage differs: the one asked for, or one that it reads.</summary>
    public ChunkCoordinate? DivergentChunk { get; init; }

    /// <summary>
    /// Gets how many blocks of the chunk in memory are natural
    /// (<see cref="Voxel.Chunk.IsNatural"/>) and are not those generated
    /// again: other settings, or another version of a stage, made them.
    /// <see langword="null"/> when the chunk is not in memory.
    /// </summary>
    public int? DifferentBlocks { get; init; }

    /// <summary>Gets why the chunk could not be generated again, or <see langword="null"/>.</summary>
    public string? Problem { get; init; }
}

/// <summary>
/// Generates chunks twice, apart from the world and from its proto-chunks,
/// and compares them stage by stage. The second time, the chunks that a stage
/// needs go through it in the opposite order: a result that depends on the
/// order shows too.
/// </summary>
internal sealed class ChunkRegenerator(ModuleContext module, IVoxelWorlds worlds)
{
    private readonly Queue<Regeneration> _waiting = new();
    private readonly LoopAccess _access = module.Jobs.DeclareLoopAccess("comparison of a chunk generated again", [worlds.ChunkAccess], []);
    private Regeneration? _current;

    /// <summary>Gets what is kept of the session.</summary>
    public long Held => _waiting.Count + (_current is null ? 0 : 1);

    /// <summary>Generates a chunk again, after those asked for before.</summary>
    /// <param name="first">The dimension, with stages of its own.</param>
    /// <param name="second">The same, with other instances of the stages.</param>
    /// <param name="chunk">The chunk, in the band.</param>
    public Task<ChunkRegeneration> Add(GeneratedDimension first, GeneratedDimension second, ChunkCoordinate chunk)
    {
        var regeneration = new Regeneration(first, second, chunk);
        _waiting.Enqueue(regeneration);
        return regeneration.Result.Task;
    }

    /// <summary>Starts the next chunk, and compares the one that is ready. Call it at each tick.</summary>
    [HotPath]
    public void Update()
    {
        if (_current is not null || _waiting.Count > 0) Step();
    }

    /// <summary>Forgets the session.</summary>
    public void End()
    {
        _current?.Last.Complete();
        _current?.Result.TrySetCanceled();
        _current = null;
        while (_waiting.TryDequeue(out Regeneration? waiting)) waiting.Result.TrySetCanceled();
    }

    [AllocatingWork("Runs once for each chunk that a developer asks to generate again.")]
    private void Step()
    {
        if (_current is { } current)
        {
            if (!current.Last.IsCompleted) return;
            _current = null;
            current.Result.TrySetResult(Compare(current));
        }

        if (!_waiting.TryDequeue(out Regeneration? next)) return;
        _current = next;
        foreach (RegenerationRun run in next.Runs)
        {
            foreach (PipelineStage stage in run.Dimension.Pipeline!.Stages)
            {
                // As a job of the module of the stage: the engine waits for it before it releases that module.
                ModuleContext owner = stage.Module ?? module;

                // A stage left without its module would not run in the world either.
                if (!module.IsModuleActive(owner.Module.Id)) break;
                next.Last = owner.Jobs.Schedule(new RunStageJob(run, stage), next.Last, JobPriority.Background);
            }
        }
    }

    private ChunkRegeneration Compare(Regeneration regeneration)
    {
        (RegenerationRun first, RegenerationRun second) = (regeneration.Runs[0], regeneration.Runs[1]);
        var result = new ChunkRegeneration { Dimension = first.Dimension.Generation.Dimension, Chunk = regeneration.Chunk };
        if ((first.Failure ?? second.Failure) is { } failure) return result with { Problem = failure };
        PipelineStage[] stages = first.Dimension.Pipeline!.Stages;
        if (first.Results.Count != stages.Length || second.Results.Count != stages.Length) return result with { Problem = "one of its stages did not run: a module of its generator may be off" };
        for (int stage = 0; stage < stages.Length; stage++)
        {
            foreach (ChunkCoordinate chunk in first.Order)
            {
                if (!first.Results[stage].TryGetValue(chunk, out UInt128 one) || one == second.Results[stage][chunk]) continue;
                return result with { DivergentStage = stages[stage].Name, DivergentChunk = chunk };
            }
        }

        return result with { DifferentBlocks = CountDifferent(first, regeneration.Chunk) };
    }

    private int? CountDifferent(RegenerationRun run, ChunkCoordinate coordinate)
    {
        using LoopAccessScope scope = _access.Enter();
        if (!run.Dimension.Grid.Storage.TryGetChunk(coordinate, out Chunk? chunk) || chunk is null) return null;
        int different = 0;
        for (int i = 0; i < run.Blocks.Length; i++)
        {
            if (chunk.IsNatural(i) && chunk.GetState(i) != run.Blocks[i]) different++;
        }

        return different;
    }

    private sealed class Regeneration(GeneratedDimension first, GeneratedDimension second, ChunkCoordinate chunk)
    {
        public ChunkCoordinate Chunk { get; } = chunk;

        public RegenerationRun[] Runs { get; } = [new(first, chunk, isReversed: false), new(second, chunk, isReversed: true)];

        public JobHandle Last;

        public TaskCompletionSource<ChunkRegeneration> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>One generation of a chunk, with those around that it needs. Its jobs own it, one after the other.</summary>
    private sealed class RegenerationRun
    {
        private readonly Dictionary<ChunkCoordinate, int> _wanted = [];
        private readonly Dictionary<ChunkCoordinate, ProtoChunk> _chunks = [];
        private readonly JobsUnderWay _underWay = new();
        private readonly ChunkCoordinate _middle;

        public RegenerationRun(GeneratedDimension dimension, ChunkCoordinate middle, bool isReversed)
        {
            (Dimension, _middle) = (dimension, middle);
            ChunkPipeline pipeline = dimension.Pipeline!;
            _wanted[middle] = pipeline.Stages.Length - 1;
            Order.Add(middle);
            for (int index = pipeline.Stages.Length - 1; index > 0; index--)
            {
                PipelineStage stage = pipeline.Stages[index];
                foreach (ChunkCoordinate chunk in Order.FindAll(c => _wanted[c] >= index)) Want(chunk, stage);
            }

            if (isReversed) Order.Reverse();
        }

        public GeneratedDimension Dimension { get; }

        /// <summary>Gets the chunks, in the order in which each stage takes them.</summary>
        public List<ChunkCoordinate> Order { get; } = [];

        /// <summary>Gets a digest of what each stage left in each chunk.</summary>
        public List<Dictionary<ChunkCoordinate, UInt128>> Results { get; } = [];

        /// <summary>Gets the finished blocks.</summary>
        public uint[] Blocks { get; private set; } = [];

        /// <summary>Gets why a stage could not run.</summary>
        public string? Failure { get; private set; }

        public void Run(PipelineStage stage)
        {
            // A job that stops before its end leaves a stage without a result.
            if (Failure is not null || Results.Count != stage.Index) return;
            var results = new Dictionary<ChunkCoordinate, UInt128>();
            foreach (ChunkCoordinate coordinate in Order)
            {
                if (_wanted[coordinate] < stage.Index) continue;
                if (!_chunks.TryGetValue(coordinate, out ProtoChunk? chunk)) _chunks.Add(coordinate, chunk = Dimension.RentChunk(coordinate));
                Gather(chunk, stage);
                Dimension.RentValues(chunk, stage);
                _underWay.Add();
                new StageJob(chunk, stage, _underWay).Execute();
                chunk.Scheduled = stage.Index;
                if (chunk.HasFailed)
                {
                    Failure = chunk.Failure!.Reason;
                    return;
                }

                results.Add(coordinate, Digest(chunk, stage));
            }

            Results.Add(results);
            if (stage.Index < stage.Pipeline.Stages.Length - 1) return;
            Blocks = _chunks[_middle].Blocks.ToArray();

            // The second generation needs the room.
            _chunks.Clear();
        }

        private void Want(ChunkCoordinate chunk, PipelineStage stage)
        {
            for (int y = -stage.VerticalRadius; y <= stage.VerticalRadius; y++)
            {
                for (int z = -stage.HorizontalRadius; z <= stage.HorizontalRadius; z++)
                {
                    for (int x = -stage.HorizontalRadius; x <= stage.HorizontalRadius; x++)
                    {
                        if (!stage.Pipeline.Generates((long)chunk.X + x, (long)chunk.Y + y, (long)chunk.Z + z)) continue;
                        var source = new ChunkCoordinate(chunk.X + x, chunk.Y + y, chunk.Z + z);
                        if (!_wanted.TryGetValue(source, out int wanted)) Order.Add(source);
                        _wanted[source] = Math.Max(wanted, stage.Index - 1);
                    }
                }
            }
        }

        private void Gather(ProtoChunk chunk, PipelineStage stage)
        {
            for (int y = -stage.VerticalRadius; y <= stage.VerticalRadius; y++)
            {
                for (int z = -stage.HorizontalRadius; z <= stage.HorizontalRadius; z++)
                {
                    for (int x = -stage.HorizontalRadius; x <= stage.HorizontalRadius; x++)
                    {
                        ProtoChunk? source = null;
                        if (stage.Index > 0 && stage.Pipeline.Generates((long)chunk.Coordinate.X + x, (long)chunk.Coordinate.Y + y, (long)chunk.Coordinate.Z + z))
                        {
                            source = _chunks[new ChunkCoordinate(chunk.Coordinate.X + x, chunk.Coordinate.Y + y, chunk.Coordinate.Z + z)];
                        }

                        chunk.Around[stage.Pipeline.AroundIndex(x, y, z)] = source;
                    }
                }
            }
        }

        // The values that the stage may have written, whatever their type.
        private static UInt128 Digest(ProtoChunk chunk, PipelineStage stage)
        {
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (int slot in stage.WriteSlots) hash.AppendData(stage.Pipeline.Slots[slot].AsBytes(chunk.Values[slot]!));
            return BinaryPrimitives.ReadUInt128LittleEndian(hash.GetHashAndReset());
        }
    }

    private readonly struct RunStageJob(RegenerationRun run, PipelineStage stage) : IJob
    {
        [HotPath]
        public void Execute() => Run();

        [AllocatingWork("Runs once for each stage, for a chunk that a developer asks to generate again.")]
        private void Run() => run.Run(stage);
    }
}
