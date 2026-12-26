// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>
/// Brings the chunks that nVoxel asks for through the stages of their
/// generators, and hands them over. It runs on the loop thread; only the
/// stages, and the copy of a finished chunk, run in jobs.
/// </summary>
/// <remarks>
/// <para>
/// A demand first needs the heights of its column, then its own chunk. Each
/// chunk to finish is a <see cref="GenerationTarget"/>: the jobs of every
/// stage of every chunk that it needs are scheduled at once, each after those
/// that it reads, so a chunk does not wait for a tick between two stages.
/// </para>
/// <para>
/// A target holds the chunks that it needs until it ends, and waits for no
/// other target: whatever the limit on the chunks kept, one target at least
/// makes progress, and nothing blocks.
/// </para>
/// </remarks>
internal sealed class ChunkGenerator : IChunkContentProvider
{
    /// <summary>The chunks of a column finished together: enough not to wait a tick for each, few enough not to go far under the ground.</summary>
    private const int ColumnStep = 4;

    /// <summary>The heights of columns kept after their last demand.</summary>
    private const int KeptColumns = 1024;

    /// <summary>The demands whose tickets are read again at each tick.</summary>
    private const int CheckedPerTick = 256;

    /// <summary>The ticks before a finished chunk that nVoxel does not take is checked again.</summary>
    private const int Patience = 60;

    /// <summary>
    /// The ticks without a demand before the memory is let go: a minute at 30
    /// ticks per second. A player who walks asks for chunks every few seconds,
    /// and the chunks at the border of the area serve again.
    /// </summary>
    private const int IdleTicks = 1800;

    private readonly ModuleContext _module;
    private readonly List<GeneratedDimension> _dimensions = [];
    private readonly List<ChunkDemand> _demands = [];
    private readonly List<ChunkDemand> _new = [];
    private readonly PriorityQueue<DemandTicket, DemandKey> _queue = new();
    private readonly List<DemandTicket> _generating = [];
    private readonly List<ColumnHeights> _columns = [];
    private readonly List<GenerationTarget> _targets = [];
    private readonly Queue<StageFailure> _failures = new();
    private readonly Queue<(GenerationOutput Output, ChunkCoordinate Chunk, Exception Exception)> _outputFailures = new();
    private readonly List<ChunkDelivery> _deliveries = [];
    private readonly Lock _deliveryLock = new();
    private readonly LinkedList<ProtoChunk> _unusedChunks = new();
    private readonly LinkedList<ColumnHeights> _unusedColumns = new();
    private readonly Stack<ChunkDemand> _spareDemands = new();
    private readonly Stack<ColumnHeights> _spareColumns = new();
    private readonly Stack<GenerationTarget> _spareTargets = new();
    private readonly Stack<ChunkDelivery> _spareDeliveries = new();
    private readonly JobsUnderWay _underWay = new();

    // The chunks around the one to finish, while its jobs are scheduled.
    private ProtoChunk?[] _around = [];
    private int[] _wanted = [];
    private JobHandle[] _handles = [];
    private int _handleCount;

    private long _tick;
    private long _sequence;
    private long _stamp;
    private long _lastDemand;
    private long _stagesScheduled;
    private int _chunkCount;
    private int _columnCount;
    private int _checked;
    private int _chunkLimit = 1;
    private int _jobLimit = 1;

    private readonly BiomeMaps _biomes;

    public ChunkGenerator(ModuleContext module, BiomeMaps biomes) => (_module, _biomes) = (module, biomes);

    public ChunkProviderHandle Handle { get; set; } = null!;

    /// <summary>Gets or sets what is told, on the loop thread, the structures of a chunk that enters the world.</summary>
    public Action<DimensionId, DeliveredStructures>? StructuresDelivered { get; set; }

    /// <summary>Gets what the generator keeps of the world of the session: nothing once it has ended.</summary>
    public long Held => _chunkCount + _columnCount + _demands.Count + _targets.Count + _deliveries.Count;

    public WorldGenerationStatistics Statistics => new(_demands.Count + _deliveries.Count, _chunkCount, _columnCount, _stagesScheduled);

    public void Start(int chunkLimit, int jobsPerWorker)
    {
        _chunkLimit = chunkLimit;
        _jobLimit = jobsPerWorker * _module.Jobs.WorkerCount;
        _stagesScheduled = 0;
    }

    public void Add(GeneratedDimension dimension) => _dimensions.Add(dimension);

    /// <summary>Waits for the jobs under way and forgets every chunk.</summary>
    public void Stop()
    {
        _underWay.IsCanceled = true;
        CompleteJobs();
        _underWay.IsCanceled = false;
        lock (_deliveryLock)
        {
            // A job that takes one of them now finds nothing: the chunks of the session are dropped.
            _deliveries.Clear();
        }

        _dimensions.Clear();
        _demands.Clear();
        _new.Clear();
        _queue.Clear();
        _generating.Clear();
        _columns.Clear();
        _targets.Clear();
        _failures.Clear();
        _outputFailures.Clear();
        _unusedChunks.Clear();
        _unusedColumns.Clear();
        _spareDemands.Clear();
        _spareColumns.Clear();
        _spareTargets.Clear();
        _spareDeliveries.Clear();
        Array.Clear(_around);
        _chunkCount = 0;
        _columnCount = 0;
        _checked = 0;
    }

    /// <summary>Gives a dimension other stages, such as when the module of one of them is off: what is under way starts again.</summary>
    public void Replace(GeneratedDimension old, GeneratedDimension replacement)
    {
        CompleteJobs();
        foreach (GenerationTarget target in _targets)
        {
            // The chunks of the other dimensions go on.
            if (!ReferenceEquals(target.Chunk.Pipeline, old.Pipeline)) continue;
            target.Chunk.Target = null;
        }

        _targets.RemoveAll(t => ReferenceEquals(t.Chunk.Pipeline, old.Pipeline));
        _columns.RemoveAll(c => ReferenceEquals(c.Dimension, old));
        for (LinkedListNode<ProtoChunk>? node = _unusedChunks.First; node is not null;)
        {
            LinkedListNode<ProtoChunk>? next = node.Next;
            if (ReferenceEquals(node.Value.Pipeline, old.Pipeline)) _unusedChunks.Remove(node);
            node = next;
        }

        for (LinkedListNode<ColumnHeights>? node = _unusedColumns.First; node is not null;)
        {
            LinkedListNode<ColumnHeights>? next = node.Next;
            if (ReferenceEquals(node.Value.Dimension, old)) _unusedColumns.Remove(node);
            node = next;
        }

        _chunkCount -= old.Chunks.Count;
        _columnCount -= old.Columns.Count;
        _dimensions[_dimensions.IndexOf(old)] = replacement;
        foreach (ChunkDemand demand in _demands)
        {
            if (!ReferenceEquals(demand.Dimension, old)) continue;
            demand.Dimension = replacement;
            demand.Chunk = null;
            demand.Column = null;
            demand.Failure = null;
            replacement.Demands.Add(demand.Coordinate, demand);
            if (!_new.Contains(demand)) Queue(demand);
        }
    }

    public ChunkOffer Offer(in ChunkRequest request)
    {
        if (!request.IsTerrain || Find(request.Dimension) is not { } dimension) return ChunkOffer.Declined;
        ChunkCoordinate chunk = request.Chunk;

        // Above the band there is only air, which is what nVoxel makes of a chunk that nobody takes.
        if (chunk.Y > VoxelCoordinates.ToChunk(new BlockCoordinate(0, dimension.Generation.MaxY, 0)).Y || !ChunkPipeline.HasBlocks(chunk.X) || !ChunkPipeline.HasBlocks(chunk.Z)) return ChunkOffer.Declined;
        if (dimension.Pipeline is null)
        {
            if (dimension.Demands.TryGetValue(chunk, out ChunkDemand? broken)) Forget(broken);
            Deliver(dimension, chunk, null, null, dimension.Failure);
            return ChunkOffer.Accepted;
        }

        if (!dimension.Demands.TryGetValue(chunk, out ChunkDemand? demand))
        {
            Ask(dimension, chunk);
            return ChunkOffer.Later;
        }

        if (demand.State != DemandState.Ready) return ChunkOffer.Later;
        Deliver(dimension, chunk, demand.Chunk, demand.Column, demand.Failure);
        Forget(demand);
        return ChunkOffer.Accepted;
    }

    [HotPath]
    public void Produce(in ChunkRequest request, ChunkContent content)
    {
        if (FindDelivery(request) is not { } delivery)
        {
            // The session ended: nobody sees the chunk.
            content.Decline();
            return;
        }

        if (delivery.Failure is { } failure)
        {
            content.Refuse(failure);
        }
        else
        {
            if (delivery.Chunk is { } chunk) chunk.Blocks.CopyTo(content.States);
            else if (delivery.FillState != 0) content.States.Fill(delivery.FillState);
            content.SetGeneratedColumnHeights(delivery.Column!.Heights);
            GiveRest(delivery, content);
            if (delivery.Chunk is { } made && content.Refusal is null) GiveOutputs(delivery, made, content);
        }

        delivery.IsTaken = true;
    }

    /// <summary>
    /// Takes back what the jobs have finished, and reports the failures. A
    /// module may go off here: the stages are checked before <see cref="Advance"/>.
    /// </summary>
    public void Collect()
    {
        _tick++;
        if (Held == 0) return;
        TakeBackDeliveries();
        EndTargets();
        ReportFailures();
    }

    /// <summary>Starts what comes next, with the stages of modules that are all active.</summary>
    public void Advance()
    {
        if (Held == 0) return;
        CheckDemands();
        StepColumns();
        EndDemands();
        StartDemands();
        if (_demands.Count > 0 || _targets.Count > 0 || _deliveries.Count > 0) _lastDemand = _tick;
        else if (_tick - _lastDemand >= IdleTicks) Trim();
    }

    private void CompleteJobs()
    {
        // The job of a target follows every other job of its chunks.
        foreach (GenerationTarget target in _targets) target.Chunk.Handles[^1].Complete();
    }

    private GeneratedDimension? Find(DimensionId id)
    {
        foreach (GeneratedDimension dimension in _dimensions)
        {
            if (dimension.Generation.Dimension == id) return dimension;
        }

        return null;
    }

    private void Ask(GeneratedDimension dimension, ChunkCoordinate chunk)
    {
        ChunkDemand demand = _spareDemands.Count > 0 ? _spareDemands.Pop() : new ChunkDemand();
        demand.Dimension = dimension;
        demand.Coordinate = chunk;
        demand.State = DemandState.Queued;
        demand.Sequence = ++_sequence;
        demand.Stamp = ++_stamp;
        demand.Index = _demands.Count;
        _demands.Add(demand);
        dimension.Demands.Add(chunk, demand);

        // Its urgency is known once nVoxel keeps it for later, at the next tick.
        _new.Add(demand);
    }

    private void Queue(ChunkDemand demand)
    {
        demand.State = DemandState.Queued;
        demand.Stamp = ++_stamp;
        _queue.Enqueue(new DemandTicket(demand, demand.Stamp), new DemandKey(demand.Urgency, demand.Sequence));
    }

    private void Forget(ChunkDemand demand)
    {
        demand.Dimension.Demands.Remove(demand.Coordinate);
        ChunkDemand last = _demands[^1];
        _demands[demand.Index] = last;
        last.Index = demand.Index;
        _demands.RemoveAt(_demands.Count - 1);
        if (demand.Chunk is { } chunk) Release(demand.Dimension, chunk);
        if (demand.Column is { } column) Release(column);
        demand.Chunk = null;
        demand.Column = null;
        demand.Failure = null;
        demand.Stamp = ++_stamp;
        _spareDemands.Push(demand);
    }

    // Gives up the demands that no ticket holds any longer, and follows the urgency of the others.
    private void CheckDemands()
    {
        foreach (ChunkDemand demand in _new)
        {
            if (Handle.IsWaiting(demand.Dimension.Grid, demand.Coordinate, out demand.Urgency)) Queue(demand);
            else Forget(demand);
        }

        _new.Clear();
        int count = Math.Min(CheckedPerTick, _demands.Count);
        for (int i = 0; i < count && _demands.Count > 0; i++)
        {
            _checked = _checked >= _demands.Count ? 0 : _checked;
            ChunkDemand demand = _demands[_checked];
            if (Check(demand)) _checked++;
        }
    }

    private bool Check(ChunkDemand demand)
    {
        bool waits = Handle.IsWaiting(demand.Dimension.Grid, demand.Coordinate, out ChunkUrgency urgency);
        if (demand.State == DemandState.Ready)
        {
            // nVoxel asks the providers before this one again: it takes the chunk a few ticks later.
            if (_tick - demand.ReadySince < Patience) return true;
            if (waits) return MakeReady(demand);
        }

        if (!waits)
        {
            Forget(demand);
            return false;
        }

        if (urgency != demand.Urgency)
        {
            demand.Urgency = urgency;
            if (demand.State == DemandState.Queued) Queue(demand);
        }

        return true;
    }

    private bool MakeReady(ChunkDemand demand)
    {
        demand.State = DemandState.Ready;
        demand.Stamp = ++_stamp;
        demand.ReadySince = _tick;
        if (Handle.Wake(demand.Dimension.Grid, demand.Coordinate)) return true;
        Forget(demand);
        return false;
    }

    private void StartDemands()
    {
        while (_underWay.Count < _jobLimit && _queue.TryDequeue(out DemandTicket ticket, out _))
        {
            if (!ticket.IsCurrent) continue;
            ChunkDemand demand = ticket.Demand;
            GeneratedDimension dimension = demand.Dimension;
            demand.Stamp = ++_stamp;
            if (dimension.Pipeline is null)
            {
                MakeReady(demand);
                continue;
            }

            demand.Column ??= Hold(dimension, demand.Coordinate.X, demand.Coordinate.Z);
            ColumnHeights column = demand.Column;
            if (column.Failure is not null)
            {
                demand.Failure = column.Failure;
                MakeReady(demand);
                continue;
            }

            if (!column.IsComplete)
            {
                demand.State = DemandState.WaitingForColumn;
                column.Waiting.Add(new DemandTicket(demand, demand.Stamp));
                Step(column);
                continue;
            }

            if (demand.Coordinate.Y < dimension.Pipeline.MinChunkY)
            {
                MakeReady(demand);
                continue;
            }

            if (!TryFinish(dimension, demand.Coordinate, out ProtoChunk? chunk))
            {
                Queue(demand);
                return;
            }

            demand.Chunk = chunk;
            demand.State = DemandState.Generating;
            _generating.Add(new DemandTicket(demand, demand.Stamp));
        }
    }

    private void EndDemands()
    {
        int kept = 0;
        for (int i = 0; i < _generating.Count; i++)
        {
            DemandTicket ticket = _generating[i];
            if (!ticket.IsCurrent) continue;
            ProtoChunk chunk = ticket.Demand.Chunk!;
            if (!chunk.IsFinished)
            {
                _generating[kept++] = ticket;
                continue;
            }

            if (chunk.HasFailed) ticket.Demand.Failure = chunk.Failure!.Reason;
            MakeReady(ticket.Demand);
        }

        _generating.RemoveRange(kept, _generating.Count - kept);
    }

    private ColumnHeights Hold(GeneratedDimension dimension, int x, int z)
    {
        if (!dimension.Columns.TryGetValue((x, z), out ColumnHeights? column))
        {
            column = _spareColumns.Count > 0 ? _spareColumns.Pop() : new ColumnHeights();
            column.Start(dimension, x, z);
            dimension.Columns.Add((x, z), column);
            _columnCount++;
            _columns.Add(column);
        }

        if (column.References++ == 0 && column.Unused.List is not null) _unusedColumns.Remove(column.Unused);
        return column;
    }

    private void Release(ColumnHeights column)
    {
        if (--column.References > 0) return;
        if (column.IsComplete) _unusedColumns.AddLast(column.Unused);

        // A search that nobody waits for any longer, or that failed, starts again if it is asked for.
        else Remove(column);
        while (_unusedColumns.Count > KeptColumns) Remove(_unusedColumns.First!.Value);
    }

    private void Remove(ColumnHeights column)
    {
        if (column.Unused.List is not null) _unusedColumns.Remove(column.Unused);
        if (!column.IsComplete) _columns.Remove(column);
        foreach (ProtoChunk chunk in column.Chunks) Release(column.Dimension, chunk);
        column.Chunks.Clear();
        column.Waiting.Clear();
        column.Dimension.Columns.Remove((column.X, column.Z));
        _columnCount--;
        _spareColumns.Push(column);
    }

    private void StepColumns()
    {
        for (int i = _columns.Count - 1; i >= 0; i--)
        {
            // A step may end several searches: those of a failed chunk.
            if (i < _columns.Count) Step(_columns[i]);
        }
    }

    // Reads the chunks of a column that are finished, and asks for the next ones.
    private void Step(ColumnHeights column)
    {
        if (column.IsComplete || column.Failure is not null) return;
        GeneratedDimension dimension = column.Dimension;
        ChunkPipeline pipeline = dimension.Pipeline!;
        while (column.Missing > 0)
        {
            while (column.Chunks.Count < ColumnStep && column.NextY >= pipeline.MinChunkY
                && TryFinish(dimension, new ChunkCoordinate(column.X, column.NextY, column.Z), out ProtoChunk? next))
            {
                column.Chunks.Add(next);
                column.NextY--;
            }

            if (column.Chunks.Count == 0)
            {
                if (column.NextY >= pipeline.MinChunkY) return;
                break;
            }

            ProtoChunk highest = column.Chunks[0];
            if (!highest.IsFinished) return;
            if (highest.HasFailed)
            {
                column.Failure = highest.Failure!.Reason;
                break;
            }

            column.Take(highest);
            column.Chunks.RemoveAt(0);
            Release(dimension, highest);
        }

        foreach (ProtoChunk chunk in column.Chunks) Release(dimension, chunk);
        column.Chunks.Clear();
        _columns.Remove(column);
        if (column.Failure is null) column.Complete(pipeline.FillIsOpaque ? dimension.Generation.MinY - 1 : int.MinValue);
        foreach (DemandTicket ticket in column.Waiting)
        {
            if (ticket.IsCurrent) Queue(ticket.Demand);
        }

        column.Waiting.Clear();
    }

    /// <summary>Holds a chunk that goes through every stage, starting what is missing for it.</summary>
    /// <returns><see langword="false"/> when too many chunks are kept already: ask again at a later tick.</returns>
    private bool TryFinish(GeneratedDimension dimension, ChunkCoordinate coordinate, [NotNullWhen(true)] out ProtoChunk? chunk)
    {
        if (!dimension.Chunks.TryGetValue(coordinate, out chunk) || chunk.Scheduled < dimension.Pipeline!.Stages.Length - 1)
        {
            if (!Start(dimension, coordinate)) return false;
            chunk = dimension.Chunks[coordinate];
        }

        Hold(chunk);
        return true;
    }

    private bool Start(GeneratedDimension dimension, ChunkCoordinate coordinate)
    {
        ChunkPipeline pipeline = dimension.Pipeline!;
        (int horizontal, int vertical) = pipeline.Reach[0];
        int width = (2 * horizontal) + 1;
        int count = width * width * ((2 * vertical) + 1);
        if (_around.Length < count)
        {
            _around = new ProtoChunk?[count];
            _wanted = new int[count];
        }

        FindWanted(dimension, coordinate, count);

        // Held first, so that making room does not take them.
        GenerationTarget target = _spareTargets.Count > 0 ? _spareTargets.Pop() : new GenerationTarget();
        int missing = 0;
        for (int i = 0; i < count; i++)
        {
            if (_wanted[i] < 0) continue;
            if (_around[i] is not { } known)
            {
                missing++;
                continue;
            }

            Hold(known);
            target.Needs.Add(known);
        }

        while (_chunkCount + missing > _chunkLimit && _unusedChunks.First is { } oldest) Remove(oldest.Value);
        if (_chunkCount + missing > _chunkLimit && _targets.Count > 0)
        {
            End(target, dimension);
            return false;
        }

        for (int y = -vertical, i = 0; y <= vertical; y++)
        {
            for (int z = -horizontal; z <= horizontal; z++)
            {
                for (int x = -horizontal; x <= horizontal; x++, i++)
                {
                    if (_wanted[i] < 0 || _around[i] is not null) continue;
                    ProtoChunk created = dimension.RentChunk(new ChunkCoordinate(coordinate.X + x, coordinate.Y + y, coordinate.Z + z));
                    dimension.Chunks.Add(created.Coordinate, created);
                    _chunkCount++;
                    _around[i] = created;
                    created.References = 1;
                    target.Needs.Add(created);
                }
            }
        }

        target.Chunk = _around[count / 2]!;
        target.Chunk.Target = target;
        _targets.Add(target);
        foreach (PipelineStage stage in pipeline.Stages) Schedule(dimension, stage);
        return true;
    }

    // Finds the stage that each chunk around must reach for the one in the middle to be finished: -1 for those that it does not need.
    private void FindWanted(GeneratedDimension dimension, ChunkCoordinate center, int count)
    {
        ChunkPipeline pipeline = dimension.Pipeline!;
        (int horizontal, int vertical) = pipeline.Reach[0];
        int width = (2 * horizontal) + 1;
        for (int y = -vertical, i = 0; y <= vertical; y++)
        {
            for (int z = -horizontal; z <= horizontal; z++)
            {
                for (int x = -horizontal; x <= horizontal; x++, i++)
                {
                    _around[i] = dimension.Chunks.GetValueOrDefault(new ChunkCoordinate(center.X + x, center.Y + y, center.Z + z));
                    _wanted[i] = -1;
                }
            }
        }

        _wanted[count / 2] = pipeline.Stages.Length - 1;
        for (int index = pipeline.Stages.Length - 1; index > 0; index--)
        {
            PipelineStage stage = pipeline.Stages[index];
            if (stage.HorizontalRadius == 0 && stage.VerticalRadius == 0) continue;
            (int reachX, int reachY) = pipeline.Reach[index];
            for (int y = -reachY; y <= reachY; y++)
            {
                for (int z = -reachX; z <= reachX; z++)
                {
                    for (int x = -reachX; x <= reachX; x++)
                    {
                        int at = x + horizontal + (width * (z + horizontal + (width * (y + vertical))));
                        if (_wanted[at] < index || _around[at] is { } known && known.Scheduled >= index) continue;
                        Want(center, x, y, z, stage);
                    }
                }
            }
        }

        void Want(ChunkCoordinate middle, int fromX, int fromY, int fromZ, PipelineStage stage)
        {
            for (int y = fromY - stage.VerticalRadius; y <= fromY + stage.VerticalRadius; y++)
            {
                for (int z = fromZ - stage.HorizontalRadius; z <= fromZ + stage.HorizontalRadius; z++)
                {
                    for (int x = fromX - stage.HorizontalRadius; x <= fromX + stage.HorizontalRadius; x++)
                    {
                        if (!pipeline.Generates((long)middle.X + x, (long)middle.Y + y, (long)middle.Z + z)) continue;
                        int at = x + horizontal + (width * (z + horizontal + (width * (y + vertical))));
                        _wanted[at] = Math.Max(_wanted[at], stage.Index - 1);
                    }
                }
            }
        }
    }

    // Schedules a stage in every chunk found by FindWanted that needs it and has not reached it.
    private void Schedule(GeneratedDimension dimension, PipelineStage stage)
    {
        ChunkPipeline pipeline = dimension.Pipeline!;
        (int horizontal, int vertical) = pipeline.Reach[0];
        (int reachX, int reachY) = pipeline.Reach[stage.Index];
        int width = (2 * horizontal) + 1;
        for (int y = -reachY; y <= reachY; y++)
        {
            for (int z = -reachX; z <= reachX; z++)
            {
                for (int x = -reachX; x <= reachX; x++)
                {
                    int at = x + horizontal + (width * (z + horizontal + (width * (y + vertical))));
                    if (_wanted[at] < stage.Index) continue;
                    ProtoChunk chunk = _around[at]!;
                    if (chunk.Scheduled >= stage.Index) continue;
                    _handleCount = 0;
                    if (stage.Index > 0) Gather(chunk, stage, x, y, z);
                    JobHandle after = _handleCount switch
                    {
                        0 => default,
                        1 => _handles[0],
                        _ => _module.Jobs.Combine(_handles.AsSpan(0, _handleCount)),
                    };
                    dimension.RentValues(chunk, stage);
                    _underWay.Add();
                    _stagesScheduled++;

                    // As a job of the module of the stage: the engine waits for it before it releases that module.
                    chunk.Handles[stage.Index] = (stage.Module ?? _module).Jobs.Schedule(new StageJob(chunk, stage, _underWay), after, JobPriority.Background);
                    chunk.Scheduled = stage.Index;
                }
            }
        }
    }

    // Gives a chunk those that its stage reads, and collects the jobs that bring them to the previous stage.
    private void Gather(ProtoChunk chunk, PipelineStage stage, int fromX, int fromY, int fromZ)
    {
        ChunkPipeline pipeline = stage.Pipeline;
        (int horizontal, int vertical) = pipeline.Reach[0];
        int width = (2 * horizontal) + 1;
        if (_handles.Length < pipeline.AroundCount) _handles = new JobHandle[pipeline.AroundCount];
        for (int y = -stage.VerticalRadius; y <= stage.VerticalRadius; y++)
        {
            for (int z = -stage.HorizontalRadius; z <= stage.HorizontalRadius; z++)
            {
                for (int x = -stage.HorizontalRadius; x <= stage.HorizontalRadius; x++)
                {
                    int at = fromX + x + horizontal + (width * (fromZ + z + horizontal + (width * (fromY + y + vertical))));
                    ProtoChunk? source = _wanted[at] >= stage.Index - 1 ? _around[at] : null;
                    chunk.Around[pipeline.AroundIndex(x, y, z)] = source;
                    if (source is not null) _handles[_handleCount++] = source.Handles[stage.Index - 1];
                }
            }
        }
    }

    private void EndTargets()
    {
        int kept = 0;
        for (int i = 0; i < _targets.Count; i++)
        {
            GenerationTarget target = _targets[i];
            if (!target.Chunk.Handles[^1].IsCompleted)
            {
                _targets[kept++] = target;
                continue;
            }

            ProtoChunk chunk = target.Chunk;
            chunk.Target = null;
            if (chunk.Failure is { Reported: false } failure)
            {
                failure.Reported = true;
                _failures.Enqueue(failure);
            }

            End(target, Find(chunk.Pipeline.Dimension.Dimension)!);
        }

        _targets.RemoveRange(kept, _targets.Count - kept);
    }

    // Once everything is in order: reporting a failure may stop the engine.
    private void ReportFailures()
    {
        while (_outputFailures.TryDequeue(out (GenerationOutput Output, ChunkCoordinate Chunk, Exception Exception) lost))
        {
            lost.Output.Module.ReportFault(new InvalidOperationException($"The values of '{lost.Output.Data}' could not enter the chunk {lost.Chunk}: {lost.Exception.Message}", lost.Exception));
        }

        while (_failures.TryDequeue(out StageFailure? failure))
        {
            // A feature that another module provides is not a mistake of the generator that places it.
            ((failure.Exception as FeatureBuildException)?.Module ?? failure.Stage.Module ?? _module).ReportFault(new GenerationStageException(failure.Stage.Name, failure.Chunk, failure.Exception));
        }
    }

    private void End(GenerationTarget target, GeneratedDimension dimension)
    {
        foreach (ProtoChunk chunk in target.Needs) Release(dimension, chunk);
        target.Needs.Clear();
        target.Chunk = null!;
        _spareTargets.Push(target);
    }

    private void Hold(ProtoChunk chunk)
    {
        if (chunk.References++ == 0 && chunk.Unused.List is not null) _unusedChunks.Remove(chunk.Unused);
    }

    private void Release(GeneratedDimension dimension, ProtoChunk chunk)
    {
        // Those of a pipeline that was replaced are left to the garbage collector.
        if (--chunk.References > 0 || !ReferenceEquals(chunk.Pipeline, dimension.Pipeline)) return;
        _unusedChunks.AddLast(chunk.Unused);

        // A failed chunk is made again when it is asked for again.
        if (chunk.HasFailed) Remove(chunk);
    }

    private void Remove(ProtoChunk chunk)
    {
        GeneratedDimension dimension = Find(chunk.Pipeline.Dimension.Dimension)!;
        _unusedChunks.Remove(chunk.Unused);
        dimension.Chunks.Remove(chunk.Coordinate);
        _chunkCount--;
        dimension.Return(chunk);
    }

    private void Trim()
    {
        while (_unusedChunks.First is { } chunk) Remove(chunk.Value);
        while (_unusedColumns.First is { } column) Remove(column.Value);
        foreach (GeneratedDimension dimension in _dimensions) dimension.Trim();
    }

    private void Deliver(GeneratedDimension dimension, ChunkCoordinate coordinate, ProtoChunk? chunk, ColumnHeights? column, string? failure)
    {
        ChunkDelivery delivery = _spareDeliveries.Count > 0 ? _spareDeliveries.Pop() : new ChunkDelivery();
        delivery.Dimension = dimension;
        delivery.Coordinate = coordinate;
        delivery.Chunk = chunk;
        delivery.Column = column;
        delivery.FillState = dimension.Pipeline?.FillState ?? 0;
        delivery.Failure = failure;
        delivery.IsTaken = false;
        if (chunk is not null) Hold(chunk);
        if (column is not null) column.References++;
        lock (_deliveryLock) _deliveries.Add(delivery);
    }

    [HotPath]
    private ChunkDelivery? FindDelivery(in ChunkRequest request)
    {
        lock (_deliveryLock)
        {
            for (int i = 0; i < _deliveries.Count; i++)
            {
                ChunkDelivery delivery = _deliveries[i];
                if (!delivery.IsTaken && delivery.Coordinate == request.Chunk && delivery.Dimension.Generation.Dimension == request.Dimension) return delivery;
            }
        }

        return null;
    }

    [HotPath]
    private static void GiveOutputs(ChunkDelivery delivery, ProtoChunk chunk, ChunkContent content)
    {
        foreach ((GenerationOutput output, int slot) in chunk.Pipeline.Outputs)
        {
            try
            {
                output.Write(chunk.Values[slot]!, content);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Refuse(delivery, output, exception, content);
                return;
            }
        }
    }

    [AllocatingWork("Runs once for a handler that throws, which stops the load of its chunk.")]
    private static void Refuse(ChunkDelivery delivery, GenerationOutput output, Exception exception, ChunkContent content)
    {
        delivery.OutputFailure = (output, exception);
        content.Refuse($"the values of '{output.Data}' could not enter the chunk: {exception.Message}");
    }

    // Done in the job; what is found enters the world with the blocks, on the loop thread.
    [AllocatingWork("The map of a chunk lives as long as the chunk, and few chunks have a structure.")]
    private void GiveRest(ChunkDelivery delivery, ChunkContent content)
    {
        GeneratedDimension dimension = delivery.Dimension;
        ChunkCoordinate coordinate = delivery.Coordinate;
        BiomeMap? map = FindBiomes(delivery);
        DeliveredStructures? structures = null;
        if (delivery.Chunk is not null && dimension.Generation.Structures is { IsEmpty: false } planner)
        {
            try
            {
                structures = DeliveredStructures.Take(planner, dimension.Grid, coordinate, content);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                content.Refuse($"the block data of its structures cannot be placed: {exception.Message}");
                return;
            }
        }

        if (map is null && structures is null) return;
        content.Applied = () =>
        {
            if (map is not null) _biomes.Set(dimension.Grid, coordinate, map);
            if (structures is not null) StructuresDelivered?.Invoke(dimension.Generation.Dimension, structures);
        };
    }

    private BiomeMap? FindBiomes(ChunkDelivery delivery)
    {
        GeneratedDimension dimension = delivery.Dimension;
        try
        {
            return delivery.Chunk is { } chunk ? MakeMap(dimension, chunk.Biomes) : ChooseBiomes(dimension, delivery.Coordinate);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The loop thread asks the selector again as the chunk loads, and reports the failure to its module.
            return null;
        }
    }

    /// <summary>Makes the biomes of a chunk that no stage generates, as its generator chooses them.</summary>
    /// <returns>The map, or <see langword="null"/> when the generator chooses none.</returns>
    public BiomeMap? ChooseBiomes(GeneratedDimension dimension, ChunkCoordinate chunk)
    {
        if (dimension.Generation.Biomes is not { } sampler || !ChunkPipeline.HasBlocks(chunk.X) || !ChunkPipeline.HasBlocks(chunk.Y) || !ChunkPipeline.HasBlocks(chunk.Z)) return null;
        Span<ushort> cells = stackalloc ushort[BiomeMap.CellCount];
        sampler.Fill(cells, chunk);
        return _biomes.Create(cells, dimension.Biomes);
    }

    private BiomeMap? MakeMap(GeneratedDimension dimension, ReadOnlySpan<ushort> biomes)
    {
        if (biomes.IsEmpty) return null;
        int placeholder = dimension.Biomes.Length - 1;
        Span<ushort> cells = stackalloc ushort[BiomeMap.CellCount];
        for (int i = 0; i < cells.Length; i++) cells[i] = (ushort)Math.Min(biomes[i], placeholder);
        return _biomes.Create(cells, dimension.Biomes);
    }

    private void TakeBackDeliveries()
    {
        lock (_deliveryLock)
        {
            for (int i = _deliveries.Count - 1; i >= 0; i--)
            {
                ChunkDelivery delivery = _deliveries[i];
                if (!delivery.IsTaken) continue;
                _deliveries[i] = _deliveries[^1];
                _deliveries.RemoveAt(_deliveries.Count - 1);
                if (delivery.Chunk is { } chunk) Release(Find(delivery.Dimension.Generation.Dimension)!, chunk);
                if (delivery.Column is { } column && ReferenceEquals(Find(delivery.Dimension.Generation.Dimension), column.Dimension)) Release(column);
                delivery.Chunk = null;
                delivery.Column = null;
                if (delivery.OutputFailure is { } failure) _outputFailures.Enqueue((failure.Output, delivery.Coordinate, failure.Exception));
                delivery.OutputFailure = null;
                _spareDeliveries.Push(delivery);
            }
        }
    }
}
