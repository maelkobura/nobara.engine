// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Numerics;
using Nobara.Blocks;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.Fluid;

/// <summary>
/// The execution of the fluids: the active cells of each chunk, what wakes
/// them, and the pass of each tick. A pass computes the cells that are due
/// while nothing changes, then each chunk writes its own, then the wakes that
/// cross a face are handed to the chunk on that side.
/// </summary>
/// <remarks>
/// The cells of a pass are chosen on the loop thread, so that neither the
/// number of workers nor their order changes what a tick does.
/// </remarks>
internal sealed class FluidSimulation : IFluidSimulation, ITickSystem
{
    public const string SystemName = "nobara.fluid.flow";

    /// <summary>The system that submits the blocks that the last pass changes.</summary>
    public const string BatchSystemName = "nobara.fluid.blocks";

    /// <summary>The operations that the search of a chunk that has just loaded counts for.</summary>
    public const int ScanOperations = 256;

    private static readonly Comparison<FlowChunk> ByPriority = static (a, b) =>
    {
        int order = a.Priority.CompareTo(b.Priority);
        if (order == 0) order = a.Chunk.Coordinate.CompareTo(b.Chunk.Coordinate);
        return order != 0 ? order : a.Grid.Handle.Index.CompareTo(b.Grid.Handle.Index);
    };

    private static readonly Comparison<FlowChunk> ByRound = static (a, b) =>
    {
        int order = a.Chunk.Coordinate.Y.CompareTo(b.Chunk.Coordinate.Y);
        if (order == 0) order = VolumeRule.ColorOf(a.Chunk.Coordinate).CompareTo(VolumeRule.ColorOf(b.Chunk.Coordinate));
        return order != 0 ? order : ByPriority(a, b);
    };

    private readonly ModuleContext _context;
    private readonly FluidLayer _layer;
    private readonly CapacityTable _capacities;
    private readonly Dictionary<Chunk, FlowChunk> _chunks = new(ReferenceEqualityComparer.Instance);
    private readonly List<FlowChunk> _running = [];
    private readonly List<FlowChunk> _pass = [];
    private readonly List<FlowChunk> _volumes = [];

    // The chunks that hold a fluid of the mode Levels, or held one: elsewhere, a volume that moves concerns no other fluid.
    private readonly HashSet<Chunk> _levels = new(ReferenceEqualityComparer.Instance);
    private readonly DisplacedVolumes _displaced;
    private readonly SweptBlocks _swept = new();
    private readonly FluidReactor _reactor;
    private readonly FluidCensus _census;
    private readonly Stack<FlowChunk> _pool = [];
    private readonly Stack<FluidCell[]> _copies = [];
    private readonly List<(Grid Grid, ChunkCoordinate Chunk)> _points = [];
    private readonly ulong[] _rows = new ulong[32 + (2 * (FlowRule.MaximumReach + 1))];
    private readonly ulong[] _next = new ulong[32 + (2 * (FlowRule.MaximumReach + 1))];
    private readonly Action _stepCallback;
    private IVoxelWorlds _worlds = null!;
    private IChunkLoading _loading = null!;
    private IGameTime _time = null!;
    private LoopAccess _eventAccess = null!;
    private FlowRule _rule = null!;
    private VolumeRule _volume = null!;
    private FluidBalance _balance;
    private FlowChunk? _looked;
    private ulong _reducedInterval = 1;
    private ulong _tick;
    private long _lastOperations;
    private TimeSpan _lastDuration;

    // The busiest tick since the last report: a window that asks from time to time would miss it.
    private long _peakOperations;
    private TimeSpan _peakDuration;

    public FluidSimulation(ModuleContext context, FluidLayer layer, CapacityTable capacities, IFluidRegistry fluids)
    {
        _context = context;
        _layer = layer;
        _capacities = capacities;
        _displaced = new DisplacedVolumes(layer);
        _reactor = new FluidReactor(layer, capacities, fluids);
        _census = new FluidCensus(layer, fluids);
        _stepCallback = Step;
    }

    public FluidActivity Activity
    {
        get
        {
            int chunks = 0;
            long active = 0;
            long waiting = 0;
            foreach (FlowChunk work in _chunks.Values)
            {
                if (work.HasWork) chunks++;
                active += work.DueCount;
                foreach (FlowWave wave in work.Waves)
                {
                    if (wave.HasWaiting) active += Count(wave.Waiting);
                }

                if (work.HasBlocked) waiting += Count(work.Blocked);
            }

            return new FluidActivity(chunks, active + _displaced.ActiveCount + _swept.Count + _reactor.Count, waiting + _displaced.WaitingCount);
        }
    }

    public FluidBacklog Backlog
    {
        get
        {
            int chunks = 0;
            long cells = 0;
            ulong oldest = 0;
            foreach (FlowChunk work in _running)
            {
                int due = work.DueCount;
                if (due == 0 && !work.NeedsScan) continue;
                chunks++;
                if (due == 0) continue;
                cells += due;
                oldest = Math.Max(oldest, _tick - work.LateSince);
            }

            return new FluidBacklog(chunks, cells, oldest, Budget, _lastOperations, _lastDuration);
        }
    }

    public FluidBalance Balance => _balance;

    /// <summary>Gets the number of chunks that hold storage of the simulation.</summary>
    internal int Tracked => _chunks.Count;

    /// <summary>Gets the number of cells that reactions change in the next tick.</summary>
    internal int PendingReactions => _reactor.Count;

    /// <summary>Gets or sets the operations allowed per tick.</summary>
    internal long Budget { get; set; }

    public void Initialize()
    {
        _worlds = _context.Resolve<IVoxelWorlds>();
        _loading = _context.Resolve<IChunkLoading>();
        _time = _context.Resolve<IGameTime>();
        if (_context.Side != Side.Server) return;

        _eventAccess = _context.Jobs.DeclareLoopAccess("voxel events of nFluid", [_worlds.ChunkAccess], []);
        _context.Resolve<ITickSchedule>().AddSystem(_context, SystemName, TickStages.World, this, new TickSystemOptions
        {
            After = ["nobara.voxel.random_ticks"],
            Writes = [_worlds.ChunkAccess],
        });
        _context.Resolve<ITickSchedule>().AddSystem(_context, BatchSystemName, TickStages.World, new BatchSystem(this), new TickSystemOptions
        {
            After = ["nobara.voxel.loading"],
            Before = ["nobara.voxel.batches"],
            Reads = [_worlds.ChunkAccess],
        });
        IVoxelBatches batches = _context.Resolve<IVoxelBatches>();
        batches.Subscribe(_context, OnBatch);
        _reactor.Initialize(batches);
        _swept.Initialize(batches, _context.Resolve<IMultiBlockRegistry>());
        _loading.SubscribeResidency(_context, OnResidency);
        IWorldSessions sessions = _context.Resolve<IWorldSessions>();
        sessions.SubscribeEnded(_context, _ => Clear());
        _layer.Displacing = Displace;
        sessions.RegisterWorldStateCounter(_context, "chunks with active fluids", () => _chunks.Count);
        _layer.Written = Disturb;
    }

    public void Start(IReadOnlyList<Fluid> fluids, ReactionTable reactions)
    {
        _reactor.Start(reactions);
        _rule = new FlowRule(fluids, _capacities, _layer);
        _volume = new VolumeRule(fluids, _rule.Viscosities, _capacities, _layer);
        if (_context.Side != Side.Server) return;
        Budget = _context.Settings.GetInt(FluidSettings.OperationsPerTick);
        _reducedInterval = (ulong)_context.Settings.GetInt(VoxelSettings.ReducedTickInterval);
    }

    // The pass is not hot path code as a whole (it sorts and takes storage), but allocates nothing once warm, which a test checks.
    public void Run(in TickTime time)
    {
        _tick = time.Tick;
        _stepCallback();
    }

    public int GetDirections(Grid grid, BlockCoordinate position)
    {
        ArgumentNullException.ThrowIfNull(grid);
        if (!grid.Storage.TryGetChunk(VoxelCoordinates.ToChunk(position), out Chunk? chunk)) return 0;
        FlowChunk work = _looked ??= new FlowChunk(0);
        work.Grid = grid;
        work.Chunk = chunk!;
        FindNear(work);
        int directions = _rule.GetDirections(work, VoxelCoordinates.ToIndex(position));
        work.Clear();
        return directions;
    }

    /// <summary>Tells what the simulation does, and what the cells around a place hold; for the debug window.</summary>
    /// <param name="grid">The terrain whose fluid is counted, or <see langword="null"/> for none.</param>
    /// <param name="center">The cell from which the nearest ones are taken.</param>
    /// <param name="withCells">Whether the report holds these cells.</param>
    /// <returns>The report.</returns>
    public FluidReport Report(Grid? grid, BlockCoordinate center, bool withCells = true)
    {
        ReportedChunk[] chunks =
        [
            .. _chunks.Values.Select(w => new ReportedChunk(w.Chunk.Coordinate, w.DueCount + w.Waves.Sum(v => v.HasWaiting ? Count(v.Waiting) : 0)))
                .Where(c => c.ActiveCells > 0)
                .OrderByDescending(c => c.ActiveCells)
                .ThenBy(c => (c.Chunk.X, c.Chunk.Y, c.Chunk.Z))
                .Take(FluidReport.MaximumChunks),
        ];
        var cells = new List<ReportedCell>();
        if (withCells && grid is not null)
        {
            for (int distance = 0; distance <= FluidReport.Radius; distance++) ReportShell(grid, center, distance, cells);
        }

        FluidBacklog backlog = Backlog with { LastTickOperations = _peakOperations, LastTickDuration = _peakDuration };
        (_peakOperations, _peakDuration) = (0, TimeSpan.Zero);
        (long volume, long reservoirs) = grid is null ? default : _census.Count(grid);
        return new FluidReport { Activity = Activity, Backlog = backlog, Balance = Balance, Volume = volume, Reservoirs = reservoirs, Chunks = chunks, Cells = cells };
    }

    // The cells at a distance along the farthest axis: the faces of a cube.
    private void ReportShell(Grid grid, BlockCoordinate center, int distance, List<ReportedCell> cells)
    {
        for (int y = -distance; y <= distance; y++)
        {
            for (int z = -distance; z <= distance; z++)
            {
                int step = Math.Abs(y) == distance || Math.Abs(z) == distance || distance == 0 ? 1 : 2 * distance;
                for (int x = -distance; x <= distance; x += step)
                {
                    if (cells.Count == FluidReport.MaximumCells) return;
                    var position = new BlockCoordinate(center.X + x, center.Y + y, center.Z + z);
                    FluidCell cell = _layer.Get(grid, position);
                    FlowState state = StateOf(grid, position);
                    if (!cell.IsEmpty || state != FlowState.Asleep) cells.Add(new ReportedCell(position, cell, GetDirections(grid, position), state));
                }
            }
        }
    }

    private FlowState StateOf(Grid grid, BlockCoordinate position)
    {
        if (!grid.Storage.TryGetChunk(VoxelCoordinates.ToChunk(position), out Chunk? chunk) || !_chunks.TryGetValue(chunk!, out FlowChunk? work)) return FlowState.Asleep;
        int index = VoxelCoordinates.ToIndex(position);
        (int word, ulong bit) = (index >> 6, 1UL << (index & 63));
        foreach (FlowWave wave in work.Waves)
        {
            if (((wave.Due[word] | wave.Waiting[word]) & bit) != 0) return FlowState.Active;
        }

        return (work.Blocked[word] & bit) != 0 ? FlowState.Waiting : FlowState.Asleep;
    }

    /// <summary>Notes that a cell changed other than by the simulation: what depends on it wakes at the next pass.</summary>
    [HotPath]
    private void Disturb(Grid grid, Chunk chunk, int index)
    {
        if (!grid.IsTerrain || _rule.Viscosities.Length == 0) return;
        FlowChunk work = GetWork(grid, chunk);
        work.Disturbed[index >> 6] |= 1UL << (index & 63);
        work.HasDisturbed = true;
        Resume(work);
        if (!work.HoldsLevels && _rule.Flows(_layer.Get(chunk, index))) KeepLevels(work);
    }

    [AllocatingWork("The chunks that hold a fluid of the mode Levels are kept in a set, which grows to their number.")]
    private void KeepLevels(FlowChunk work)
    {
        work.HoldsLevels = true;
        _levels.Add(work.Chunk);
    }

    // A volume that a block pushed out of its cell in the terrain finds room at the next pass; the fluid of the other grids does not move.
    private bool Displace(Grid grid, Chunk chunk, DisplacedFluid volume)
    {
        if (!grid.IsTerrain) return false;
        _displaced.Add(grid, chunk, volume);
        return true;
    }

    [HotPath]
    private static int Count(ulong[] bits)
    {
        int count = 0;
        foreach (ulong word in bits) count += BitOperations.PopCount(word);
        return count;
    }

    private void OnBatch(VoxelBatchNotification notification)
    {
        Grid grid = notification.Grid;
        if (!grid.IsTerrain || _rule.Viscosities.Length == 0 || !grid.Storage.TryGetChunk(notification.Chunk, out Chunk? chunk)) return;
        using LoopAccessScope scope = _eventAccess.Enter();
        if (notification.Cause.Equals(BlockCause.Generation))
        {
            Load(grid, chunk!);
            return;
        }

        if (!HasFluidAround(grid, notification.Chunk)) return;
        IReadOnlyList<VoxelBlockChange> changes = notification.Changes;
        for (int i = 0; i < changes.Count; i++)
        {
            VoxelBlockChange change = changes[i];
            if (_capacities.Differs(change.OldState, change.NewState, change.DataChanged) || (change.OldState != change.NewState && _reactor.Table.ClassOf(change.NewState) != 0)) Disturb(grid, chunk!, change.LocalIndex);
        }
    }

    private void OnResidency(ChunkResidencyChange change)
    {
        if (!change.Grid.IsTerrain || _rule.Viscosities.Length == 0 || !change.Grid.Storage.TryGetChunk(change.Chunk, out Chunk? chunk)) return;
        using LoopAccessScope scope = _eventAccess.Enter();
        if (change.Kind == ChunkResidencyKind.Loaded) Load(change.Grid, chunk!);
        else if (_chunks.TryGetValue(chunk!, out FlowChunk? work))
        {
            // What was written since the last pass still wakes the chunks around.
            if (work.HasDisturbed) Spread(work);
            Drop(work);
        }

        if (change.Kind != ChunkResidencyKind.Unloading) return;
        _levels.Remove(chunk!);
        Add(new FluidBalance(0, _displaced.Forget(chunk!), 0, 0));
    }

    // The chunk is searched for flows in the next pass, and the cells that waited for it wake.
    private void Load(Grid grid, Chunk chunk)
    {
        bool touchesFluid = false;
        _displaced.Resume();
        ChunkCoordinate at = chunk.Coordinate;
        for (int near = 0; near < 27; near++)
        {
            (int dx, int dy, int dz) = Offset(near);
            if (!grid.Storage.TryGetChunk(new ChunkCoordinate(at.X + dx, at.Y + dy, at.Z + dz), out Chunk? other)) continue;
            if (Math.Abs(dx) + Math.Abs(dy) + Math.Abs(dz) <= 1) touchesFluid |= _layer.HasFluid(other!);
            if (_chunks.Count == 0 || !_chunks.TryGetValue(other!, out FlowChunk? work)) continue;
            work.HasStaleDirections = true;
            if (!work.HasBlocked) continue;
            work.Unblock();
            Resume(work);
        }

        if (!touchesFluid) return;
        FlowChunk loaded = GetWork(grid, chunk);
        loaded.NeedsScan = true;
        KeepLevels(loaded);
        Resume(loaded);
    }

    private bool HasFluidAround(Grid grid, ChunkCoordinate at)
    {
        for (int near = 0; near < 27; near++)
        {
            (int dx, int dy, int dz) = Offset(near);
            if (grid.Storage.TryGetChunk(new ChunkCoordinate(at.X + dx, at.Y + dy, at.Z + dz), out Chunk? chunk) && _layer.HasFluid(chunk!)) return true;
        }

        return false;
    }

    private void SubmitBlocks()
    {
        _reactor.Submit(_swept);
        _swept.Submit();
    }

    // One tick: what changed wakes cells, the cells whose step comes are due, and the budget goes to the nearest chunks.
    private void Step()
    {
        _lastOperations = 0;
        _lastDuration = TimeSpan.Zero;
        Add(_reactor.Make());
        if (_running.Count == 0 && _displaced.ActiveCount == 0) return;
        long start = Stopwatch.GetTimestamp();
        if (_displaced.ActiveCount > 0)
        {
            (FluidBalance balance, _lastOperations) = _displaced.Place(Budget);
            Add(balance);
        }

        // Spreading wakes chunks around, at the end of the list, which have nothing to spread.
        for (int i = 0; i < _running.Count; i++)
        {
            if (_running[i].HasDisturbed) Spread(_running[i]);
        }

        Select();
        if (_pass.Count > 0)
        {
            _context.Jobs.ScheduleFor(new ComputeJob(this), _pass.Count, 1, new JobAccess([_worlds.ChunkAccess], [])).Complete();
            Write();
        }

        Rest();
        _lastDuration = Stopwatch.GetElapsedTime(start);
        if (_lastOperations >= _peakOperations) (_peakOperations, _peakDuration) = (_lastOperations, _lastDuration);
    }

    [HotPath]
    private void Add(FluidBalance balance) => _balance = new FluidBalance(
        _balance.Residue + balance.Residue,
        _balance.Lost + balance.Lost,
        _balance.FromReservoirs + balance.FromReservoirs,
        _balance.ToReservoirs + balance.ToReservoirs,
        _balance.FromReactions + balance.FromReactions,
        _balance.ToReactions + balance.ToReactions);

    private void Select()
    {
        _pass.Clear();
        bool hasPoints = false;
        foreach (FlowChunk work in _running)
        {
            DimensionId dimension = work.Grid.Dimension;
            if (work.NeedsScan)
            {
                // A chunk is searched even where nothing flows, since its fluid may enter a chunk that is active.
                work.Quota = 0;
            }
            else if (_time.IsFrozen(dimension) || !IsActive(work))
            {
                continue;
            }
            else
            {
                work.Advance(_time.GetClock(dimension), _rule.Viscosities, _tick);
                if (work.DueCount == 0) continue;
            }

            if (!hasPoints) FindPoints();
            hasPoints = true;
            work.Priority = DistanceToPoints(work);
            _pass.Add(work);
        }

        _pass.Sort(ByPriority);
        long left = Budget - _lastOperations;
        int count = 0;
        for (; count < _pass.Count && left > 0; count++)
        {
            FlowChunk work = _pass[count];
            if (work.NeedsScan)
            {
                // The first of a tick goes on whatever the budget, so that a small one does not stop everything.
                if (left < ScanOperations && count > 0) break;
                left -= ScanOperations;
                continue;
            }

            work.Quota = (int)Math.Min(left, work.DueCount);
            left -= work.Quota;
            if (work.Writes.Length < work.Quota) work.Writes = new DenseChannelWrite[Math.Min(Chunk.Volume, (int)BitOperations.RoundUpToPowerOf2((uint)work.Quota))];
        }

        _pass.RemoveRange(count, _pass.Count - count);
        foreach (FlowChunk work in _pass) FindNear(work);
    }

    private bool IsActive(FlowChunk work) => _loading.GetStatus(work.Grid, work.Chunk.Coordinate) switch
    {
        { IsActive: false } => false,
        { Level: TicketLevel.ReducedActive } => _tick % _reducedInterval == 0,
        _ => true,
    };

    // The writes of the pass, a chunk per job, then the volumes, which see them, then what crosses the faces.
    private void Write()
    {
        int written = 0;
        for (int i = 0; i < _pass.Count; i++)
        {
            FlowChunk work = _pass[i];
            _lastOperations += work.Operations;
            if (work.IsSearched && !work.HoldsLevels) _levels.Remove(work.Chunk);
            work.IsSearched = false;
            work.Changes = work.WriteCount > 0 ? _layer.Track(work.Grid, work.Chunk) : null;
            if (work.WriteCount > 0) written++;
            if (work.WriteCount > 0 && !work.HoldsLevels) KeepLevels(work);
        }

        if (written > 0) _context.Jobs.ScheduleFor(new WriteJob(this), _pass.Count, 1, new JobAccess([], [_worlds.ChunkAccess])).Complete();
        MoveVolumes();
        foreach (FlowChunk work in _pass)
        {
            if (work.Hits.Count > 0) _reactor.Collect(work);
            if (work.Swept.Count > 0) _swept.Collect(work);
            if (work.HasMoved) TellMoved(work);
            for (int i = 0; i < work.OutgoingCount; i++)
            {
                (int near, int index, int wave) = FlowChunk.Unpack(work.Outgoing[i]);
                Chunk chunk = work.Near[near]!;
                if (FlowChunk.IsWritten(wave, out bool turned))
                {
                    _layer.Track(work.Grid, chunk).Cells[index >> 6] |= 1UL << (index & 63);
                    if (!turned || !HasLevelsAround(work.Grid, chunk.Coordinate)) continue;
                    FlowChunk next = GetWork(work.Grid, chunk);
                    next.Disturbed[index >> 6] |= 1UL << (index & 63);
                    next.HasDisturbed = true;
                    Resume(next);
                    continue;
                }

                FlowChunk target = GetWork(work.Grid, chunk);
                target.Wake(index, wave);
                Resume(target);
            }

            work.OutgoingCount = 0;
            work.WriteCount = 0;
            work.Changes = null;
            if (work.DueCount == 0) work.LateSince = 0;
        }
    }

    /// <summary>
    /// Updates the volumes, in place: the layers of chunks from the lowest up,
    /// and in each the chunks of a color together. A job writes its chunk, the
    /// four beside it, and the one below, which no other job of the round uses.
    /// </summary>
    private void MoveVolumes()
    {
        if (!_volume.HasFluids) return;
        _volumes.Clear();
        foreach (FlowChunk work in _pass)
        {
            if (work.VolumeCount > 0) _volumes.Add(work);
        }

        _volumes.Sort(ByRound);
        for (int start = 0; start < _volumes.Count;)
        {
            ChunkCoordinate first = _volumes[start].Chunk.Coordinate;
            int end = start + 1;
            while (end < _volumes.Count && _volumes[end].Chunk.Coordinate is var next && next.Y == first.Y && VolumeRule.ColorOf(next) == VolumeRule.ColorOf(first)) end++;
            if (end - start == 1) _volume.Update(_volumes[start]);
            else _context.Jobs.ScheduleFor(new VolumeJob(this, start), end - start, 1, new JobAccess([], [_worlds.ChunkAccess])).Complete();
            start = end;
        }

        foreach (FlowChunk work in _volumes)
        {
            Add(work.Balance);
            work.Balance = default;
        }
    }

    // Tells the layer which cells of the chunk the volumes changed, and wakes the levels that see them come or go.
    private void TellMoved(FlowChunk work)
    {
        ChunkChanges changes = _layer.Track(work.Grid, work.Chunk);
        for (int i = 0; i < work.Moved.Length; i++) changes.Cells[i] |= work.Moved[i];
        changes.HasEmptied |= work.HasEmptied;
        Array.Clear(work.Moved);
        work.HasMoved = false;
        work.HasEmptied = false;
        if (!work.HasTurned) return;
        if (HasLevelsAround(work.Grid, work.Chunk.Coordinate))
        {
            for (int i = 0; i < work.Turned.Length; i++) work.Disturbed[i] |= work.Turned[i];
            work.HasDisturbed = true;
        }

        Array.Clear(work.Turned);
        work.HasTurned = false;
    }

    private bool HasLevelsAround(Grid grid, ChunkCoordinate at)
    {
        if (_levels.Count == 0) return false;
        for (int near = 0; near < 27; near++)
        {
            (int dx, int dy, int dz) = Offset(near);
            if (grid.Storage.TryGetChunk(new ChunkCoordinate(at.X + dx, at.Y + dy, at.Z + dz), out Chunk? chunk) && _levels.Contains(chunk!)) return true;
        }

        return false;
    }

    // A chunk without work leaves the list, and gives its storage back unless cells wait there for another chunk.
    private void Rest()
    {
        for (int i = _running.Count - 1; i >= 0; i--)
        {
            FlowChunk work = _running[i];
            if (work.HasWork) continue;
            _running[i] = _running[^1];
            _running.RemoveAt(_running.Count - 1);
            work.IsRunning = false;
            if (work.HasBlocked) work.HasBlocked = work.Blocked.AsSpan().IndexOfAnyExcept(0UL) >= 0;
            if (work.HasBlocked) Array.Clear(work.Near);
            else Drop(work);
        }
    }

    [HotPath]
    private void Compute(FlowChunk work)
    {
        work.Operations = 0;
        if (work.HasStaleDirections)
        {
            Array.Clear(work.Directions);
            work.HasStaleDirections = false;
        }

        if (work.NeedsScan)
        {
            FluidCell[] cells = TakeCopy();
            if (!_layer.Copy(work.Chunk, cells)) Array.Clear(cells);
            work.HoldsLevels = _rule.Scan(work, cells);
            work.IsSearched = true;
            if (_volume.HasFluids) _volume.Scan(work, cells);
            if (_reactor.Table.IsAny) _reactor.Scan(work, cells);
            lock (_copies) _copies.Push(cells);
            work.NeedsScan = false;
            work.Operations = ScanOperations;
            return;
        }

        for (int w = 0; w < work.Waves.Length && work.Operations < work.Quota; w++)
        {
            FlowWave wave = work.Waves[w];
            for (int read = 0; read <= wave.Due.Length && wave.DueCount > 0; read++)
            {
                ulong due = wave.Due[wave.Cursor];
                while (due != 0)
                {
                    if (work.Operations == work.Quota) return;
                    int index = (wave.Cursor << 6) + BitOperations.TrailingZeroCount(due);
                    due &= due - 1;
                    wave.Due[wave.Cursor] = due;
                    wave.DueCount--;
                    work.Operations++;
                    Update(work, w, index);
                }

                wave.Cursor = (wave.Cursor + 1) & (wave.Due.Length - 1);
            }
        }
    }

    [HotPath]
    private void Update(FlowChunk work, int wave, int index)
    {
        FluidCell cell = _layer.Get(work.Chunk, index);

        // A reaction comes before the flow, which would put a fluid in the place of the other.
        if (_reactor.Table.IsAny && _reactor.Examine(work, index, cell)) return;
        if (!cell.IsEmpty && _capacities.Get(work.Chunk, index).IsDestroyedByFluids && (_rule.Flows(cell) || _volume.WaveOf(cell) >= 0)) Sweep(work, index);
        if (_volume.WaveOf(cell) is >= 0 and var volume)
        {
            // Its turn comes after the levels are written, with the cells around it.
            if (volume > wave) work.Wake(index, volume);
            else work.AddVolume(index);
            return;
        }

        if (_rule.Evaluate(work, index, cell, out FluidCell next) == FlowResult.Unknown)
        {
            work.Block(index);
            return;
        }

        if (work.HasBlocked) work.Release(index);

        if (next == cell) return;

        // A cell woken by a block does not know which fluid comes: a slower one takes its own time.
        int own = _rule.WaveOf(next.IsEmpty ? cell : next);
        if (own > wave) work.Wake(index, own);
        else if (!next.IsEmpty && _capacities.Get(work.Chunk, index).IsDestroyedByFluids) Sweep(work, index);
        else work.Writes[work.WriteCount++] = new DenseChannelWrite(index, next.Raw);
    }

    [HotPath]
    private static void Sweep(FlowChunk work, int index) => work.Sweep(index & 31, index >> 10, (index >> 5) & 31);

    [HotPath]
    private void Write(FlowChunk work)
    {
        if (work.Changes is not { } changes) return;
        ReadOnlySpan<DenseChannelWrite> writes = work.Writes.AsSpan(0, work.WriteCount);

        // The fluid that leaves a cell gives its rate to the cells that it fed.
        foreach (DenseChannelWrite write in writes)
        {
            FluidCell next = FluidCell.FromRaw(write.Value);
            int wave = _rule.WaveOf(next.IsEmpty ? _layer.Get(work.Chunk, write.LocalIndex) : next);
            (int x, int y, int z) = (write.LocalIndex & 31, write.LocalIndex >> 10, (write.LocalIndex >> 5) & 31);
            work.WakeAt(x, y - 1, z, wave);
            work.WakeAt(x, y, z - 1, wave);
            work.WakeAt(x + 1, y, z, wave);
            work.WakeAt(x, y, z + 1, wave);
            work.WakeAt(x - 1, y, z, wave);
            if (_reactor.Table.IsAny && !next.IsEmpty && _reactor.MayReactAbove(work, write.LocalIndex, next)) work.Wake(write.LocalIndex, wave);
            if (next.IsEmpty)
            {
                changes.HasEmptied = true;
                if (_volume.HasFluids) _volume.WakeAbove(work, x, y + 1, z, wave);
            }

            if (!next.IsSource) continue;

            // A source stays, and stops the other fluids: what sees it wakes.
            work.Disturbed[write.LocalIndex >> 6] |= 1UL << (write.LocalIndex & 63);
            work.HasDisturbed = true;
        }

        _layer.Writer.Write(work.Chunk, writes, changes.Cells);
    }

    /// <summary>
    /// Wakes what depends on the cells that were disturbed: the cell below, and
    /// the cells that a flow whose directions may change reaches, in the layer
    /// of the cell and in the one above, for which it is a floor.
    /// </summary>
    private void Spread(FlowChunk work)
    {
        FindNear(work);
        int margin = _rule.Reach + 1;
        for (int y = 0; y < 32; y++)
        {
            Span<ulong> layer = work.Disturbed.AsSpan(y * 16, 16);
            if (layer.IndexOfAnyExcept(0UL) < 0) continue;

            // Rows along X, with a margin on each side for the chunks around.
            Array.Clear(_rows);
            for (int z = 0; z < 32; z++) _rows[z + margin] = (ulong)(uint)(layer[z >> 1] >> ((z & 1) * 32)) << margin;
            WakeRows(work, y - 1, margin);
            for (int i = 0; i < margin; i++)
            {
                for (int z = 0; z < _rows.Length; z++)
                {
                    ulong row = _rows[z];
                    _next[z] = row | (row << 1) | (row >> 1) | (z > 0 ? _rows[z - 1] : 0) | (z < _rows.Length - 1 ? _rows[z + 1] : 0);
                }

                _next.CopyTo(_rows, 0);
            }

            WakeRows(work, y, margin);
            WakeRows(work, y + 1, margin);
            layer.Clear();
        }

        work.HasDisturbed = false;
    }

    // Wakes the cells of a layer from rows that go beyond the chunk by a margin, and forgets the directions computed there.
    private void WakeRows(FlowChunk work, int y, int margin)
    {
        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                if (work.Near[FlowChunk.NearIndex(dx * 32, y, dz * 32)] is not { } chunk) continue;
                FlowChunk? target = null;
                for (int z = 0; z < 32; z++)
                {
                    int from = z + (dz * 32) + margin;
                    if ((uint)from >= (uint)(32 + (2 * margin))) continue;
                    uint row = (uint)(dx < 0 ? _rows[from] << (32 - margin) : _rows[from] >> (margin + (dx * 32)));
                    if (row == 0) continue;
                    if (target is null)
                    {
                        target = GetWork(work.Grid, chunk);
                        target.HasStaleDirections = true;
                        target.Waves[0].HasWaiting = true;
                        Resume(target);
                    }

                    target.Waves[0].Waiting[((y & 31) * 16) + (z >> 1)] |= (ulong)row << ((z & 1) * 32);
                }
            }
        }
    }

    // The centers of the tickets that make chunks active, such as those of the players.
    private void FindPoints()
    {
        _points.Clear();
        IReadOnlyList<AreaTicketView> areas = _loading.AreaTickets;
        for (int i = 0; i < areas.Count; i++)
        {
            AreaTicketView area = areas[i];
            if (area.Level != TicketLevel.Loaded && area.Grid.IsTerrain) _points.Add((area.Grid, area.Center));
        }
    }

    // The squared distance in chunks to the nearest of these centers.
    private long DistanceToPoints(FlowChunk work)
    {
        long nearest = long.MaxValue;
        ChunkCoordinate at = work.Chunk.Coordinate;
        foreach ((Grid grid, ChunkCoordinate point) in _points)
        {
            if (!ReferenceEquals(grid, work.Grid)) continue;
            (long x, long y, long z) = ((long)at.X - point.X, (long)at.Y - point.Y, (long)at.Z - point.Z);
            nearest = Math.Min(nearest, (x * x) + (y * y) + (z * z));
        }

        return nearest;
    }

    private void FindNear(FlowChunk work)
    {
        ChunkCoordinate at = work.Chunk.Coordinate;
        for (int near = 0; near < 27; near++)
        {
            (int dx, int dy, int dz) = Offset(near);
            bool isThere = work.Grid.Storage.TryGetChunk(new ChunkCoordinate(at.X + dx, at.Y + dy, at.Z + dz), out Chunk? chunk);
            work.Near[near] = chunk;
            work.HasFluid[near] = isThere && _layer.HasFluid(chunk!);
        }
    }

    [HotPath]
    private static (int X, int Y, int Z) Offset(int near) => ((near % 3) - 1, (near / 9) - 1, (near / 3 % 3) - 1);

    [HotPath]
    private FlowChunk GetWork(Grid grid, Chunk chunk) => _chunks.TryGetValue(chunk, out FlowChunk? work) ? work : TakeWork(grid, chunk);

    [AllocatingWork("The active cells of a chunk are kept in a pool, which grows to the number of chunks where fluids run.")]
    private FlowChunk TakeWork(Grid grid, Chunk chunk)
    {
        if (!_pool.TryPop(out FlowChunk? work)) work = new FlowChunk(_rule.Viscosities.Length, _volume.HasFluids);
        work.Grid = grid;
        work.Chunk = chunk;
        work.HoldsLevels = _levels.Contains(chunk);
        _chunks.Add(chunk, work);
        return work;
    }

    [HotPath]
    private void Resume(FlowChunk work)
    {
        if (work.IsRunning) return;
        work.IsRunning = true;
        _running.Add(work);

        // What wakes now waits for the next step, not for the one that passed while the chunk slept.
        ulong clock = _time.GetClock(work.Grid.Dimension);
        for (int w = 0; w < work.Waves.Length; w++) work.Waves[w].Step = clock / (ulong)_rule.Viscosities[w];
    }

    private void Drop(FlowChunk work)
    {
        if (work.IsRunning) _running.Remove(work);
        _chunks.Remove(work.Chunk);
        work.Clear();
        _pool.Push(work);
    }

    private void Clear()
    {
        foreach (FlowChunk work in _chunks.Values)
        {
            work.Clear();
            _pool.Push(work);
        }

        _chunks.Clear();
        _running.Clear();
        _pass.Clear();
        _levels.Clear();
        _displaced.Clear();
        _swept.Clear();
        _reactor.Clear();
        _balance = default;
    }

    [AllocatingWork("The copies of the chunks that load are kept in a pool, which grows to the number of workers.")]
    private FluidCell[] TakeCopy()
    {
        lock (_copies)
        {
            if (_copies.TryPop(out FluidCell[]? cells)) return cells;
        }

        return new FluidCell[Chunk.Volume];
    }

    // Before the batches of the tick: what a pass decided applies at the next tick, on what is still there.
    private sealed class BatchSystem(FluidSimulation owner) : ITickSystem
    {
        // A batch is a new object: this runs through a delegate, as the pass does.
        private readonly Action _submit = owner.SubmitBlocks;

        public void Run(in TickTime time) => _submit();
    }

    private readonly struct ComputeJob(FluidSimulation owner) : IJobFor
    {
        [HotPath]
        public void Execute(int index) => owner.Compute(owner._pass[index]);
    }

    private readonly struct VolumeJob(FluidSimulation owner, int start) : IJobFor
    {
        [HotPath]
        public void Execute(int index) => owner._volume.Update(owner._volumes[start + index]);
    }

    private readonly struct WriteJob(FluidSimulation owner) : IJobFor
    {
        [HotPath]
        public void Execute(int index) => owner.Write(owner._pass[index]);
    }
}
