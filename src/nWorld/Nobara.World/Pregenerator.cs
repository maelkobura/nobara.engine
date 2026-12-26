// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>
/// Holds the chunks of the areas to generate one after the other, each with a
/// ticket until it is loaded: nVoxel, the generator, and nSave then do what
/// they do for a player.
/// </summary>
internal sealed class Pregenerator(ModuleContext module, WorldGeneration generation) : IPregeneration
{
    /// <summary>The tickets held at once: enough for every worker, and few for a player who connects to wait for.</summary>
    private const int TicketLimit = 256;

    /// <summary>The chunks looked for in the save at once.</summary>
    private const int BatchSize = 1024;

    /// <summary>The chunks let go that are looked at in one tick, to find those that left memory.</summary>
    private const int SweepSize = 1024;

    private readonly List<Pregeneration> _areas = [];
    private readonly List<ChunkTicket> _tickets = [];
    private readonly Stack<ChunkCoordinate> _again = new();
    private readonly Queue<ChunkCoordinate> _missing = new();
    private readonly Queue<(Grid Terrain, ChunkCoordinate Chunk)> _resident = new();
    private readonly LookupBatch _batch = new(BatchSize);
    private JobHandle _lookup;
    private IChunkLoading _loading = null!;
    private double _credit;
    private int _unsaved;
    private PregenerationMode? _mode;

    /// <summary>Gets or sets the number of chunks let go that nVoxel has not unloaded from which no other is asked for.</summary>
    public int ResidentLimit { get; set; } = 8192;

    /// <summary>Gets or sets what tells whether a player is there, once nNetwork is known to be active.</summary>
    public Func<bool>? HasPlayers { get; set; }

    /// <summary>Gets or sets what finds the chunks of the open world, or <see langword="null"/> without nSave.</summary>
    public IGenerationStore? Store { get; set; }

    public PregenerationMode Mode => _mode is { } mode && ModulesManage
        ? mode
        : WorldSettings.ParsePregeneration(module.Settings.GetEnum(WorldSettings.Pregeneration));

    private bool ModulesManage => module.Settings.GetBool(WorldSettings.ModulesManagePregeneration);

    public IReadOnlyList<Pregeneration> Areas => _areas.FindAll(static a => !a.HasEnded);

    /// <summary>Gets what is kept of the session.</summary>
    public long Held => _areas.Count + _tickets.Count;

    public void Initialize() => _loading = module.Resolve<IChunkLoading>();

    public Pregeneration Start(ModuleContext owner, DimensionId dimension, PregenerationArea area)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(area);
        ArgumentOutOfRangeException.ThrowIfNegative(area.Radius, nameof(area));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(area.Radius, IPregeneration.MaxRadius, nameof(area));
        if (area.ChunksPerSecond is { } rate) ArgumentOutOfRangeException.ThrowIfLessThan(rate, 1, nameof(area));
        if (Store is not { HasWorld: true }) throw new InvalidOperationException("No saved world is open: the chunks generated in advance would be lost.");
        if (generation.Find(dimension) is not { Pipeline: { } pipeline } target) throw new ArgumentException($"The {dimension} has no generator that runs.", nameof(dimension));

        ChunkCoordinate low = VoxelCoordinates.ToChunk(new BlockCoordinate(area.CenterX, area.MinY ?? int.MinValue, area.CenterZ));
        ChunkCoordinate high = VoxelCoordinates.ToChunk(new BlockCoordinate(area.CenterX, area.MaxY ?? int.MaxValue, area.CenterZ));
        (int bottom, int top) = (Math.Max(low.Y, pipeline.MinChunkY), Math.Min(high.Y, pipeline.MaxChunkY));
        if (bottom > top) throw new ArgumentException($"The area holds no chunk of the band of the {dimension}: from {target.Generation.MinY} to {target.Generation.MaxY}.", nameof(area));
        foreach (int middle in new[] { low.X, low.Z })
        {
            if (!ChunkPipeline.HasBlocks((long)middle - area.Radius) || !ChunkPipeline.HasBlocks((long)middle + area.Radius)) throw new ArgumentException("The area goes beyond the coordinates of blocks.", nameof(area));
        }

        var walk = new PregenerationWalk(new ChunkCoordinate(low.X, top, low.Z), area.Radius, top - bottom + 1);
        var started = new Pregeneration(owner, target, walk, area);
        _areas.Add(started);
        module.Logger.Info($"The module '{owner.Module.Id}' asks for {started.Total} chunks of the {dimension} to be generated in advance.");
        return started;
    }

    public bool SetMode(PregenerationMode? mode)
    {
        if (mode is { } chosen && !Enum.IsDefined(chosen)) throw new ArgumentOutOfRangeException(nameof(mode));
        if (!ModulesManage) return false;
        _mode = mode;
        return true;
    }

    /// <summary>Goes on with the first area. Call it at each tick, before nVoxel asks for chunks.</summary>
    [HotPath]
    public void Update(TimeSpan delta)
    {
        if (_areas.Count > 0) Step(delta);
    }

    /// <summary>Gives up the areas of a dimension whose stages changed: they would fill the world with chunks that lack some.</summary>
    public void GiveUp(GeneratedDimension dimension)
    {
        foreach (Pregeneration area in _areas)
        {
            if (!area.HasEnded && ReferenceEquals(area.Target, dimension)) GiveUp(area, "a module of its generator is off");
        }
    }

    /// <summary>Forgets the session.</summary>
    public void End()
    {
        _lookup.Complete();
        foreach (Pregeneration area in _areas) area.Dispose();
        foreach (ChunkTicket ticket in _tickets) ticket.Dispose();
        _areas.Clear();
        _tickets.Clear();
        _resident.Clear();
        Forget();
        _unsaved = 0;
        _mode = null;
    }

    [AllocatingWork("Runs while an area is generated in advance only.")]
    private void Step(TimeSpan delta)
    {
        foreach (Pregeneration asked in _areas)
        {
            if (!asked.HasEnded && !module.IsModuleActive(asked.Owner.Module.Id)) asked.Dispose();
        }

        Pregeneration area = _areas[0];
        if (area.HasEnded)
        {
            Leave(area);
            return;
        }

        Collect(area);
        if (area.HasEnded) return;
        if (Mode is var mode && (mode == PregenerationMode.Off || (mode == PregenerationMode.WithoutPlayers && HasPlayers?.Invoke() == true)))
        {
            Suspend(area);
            return;
        }

        // The chunks that are not saved stay in the cache of nSave: it would grow with the area.
        if (area.RequestsSavePoints && Store!.TakePointFailure() is { } failure)
        {
            GiveUp(area, $"a save point failed: {failure}");
            return;
        }

        area.State = PregenerationState.Running;
        TakeAnswers(area);
        Hold(area, delta);
        if (_unsaved >= IPregeneration.ChunksPerPoint) Save();
        if (area.Done == area.Total)
        {
            area.State = PregenerationState.Completed;
            module.Logger.Info($"The area of the {area.Dimension} is generated: {area.Generated} chunks, {area.Skipped} already saved, {area.Failed} failed.");
        }
    }

    // Counts the chunks that entered memory, and lets them go: they leave it after the delay of nVoxel, once nSave has them.
    private void Collect(Pregeneration area)
    {
        for (int left = Math.Min(_resident.Count, SweepSize); left > 0; left--)
        {
            // A chunk that another ticket holds is in memory for someone else: it may never leave.
            (Grid Terrain, ChunkCoordinate Chunk) oldest = _resident.Dequeue();
            if (_loading.GetStatus(oldest.Terrain, oldest.Chunk) is { State: ChunkLoadState.Loaded, Level: null }) _resident.Enqueue(oldest);
        }

        int kept = 0;
        for (int i = 0; i < _tickets.Count; i++)
        {
            ChunkTicket ticket = _tickets[i];
            ChunkLoadState state = _loading.GetStatus(ticket.Grid, ticket.Chunk).State;
            if (state is not (ChunkLoadState.Loaded or ChunkLoadState.Failed))
            {
                _tickets[kept++] = ticket;
                continue;
            }

            if (state == ChunkLoadState.Loaded)
            {
                area.Generated++;
                if (area.RequestsSavePoints) _unsaved++;
                _resident.Enqueue((ticket.Grid, ticket.Chunk));
            }
            else
            {
                area.Failed++;
            }

            ticket.Dispose();
        }

        _tickets.RemoveRange(kept, _tickets.Count - kept);
        if (area.Failed >= IPregeneration.MaxFailures) GiveUp(area, $"{area.Failed} of its chunks cannot be generated");
    }

    private void Suspend(Pregeneration area)
    {
        area.State = PregenerationState.Suspended;
        foreach (ChunkTicket ticket in _tickets)
        {
            _again.Push(ticket.Chunk);
            ticket.Dispose();
        }

        _tickets.Clear();
        _credit = 0;
    }

    private void TakeAnswers(Pregeneration area)
    {
        if (!_lookup.IsCompleted) return;
        for (int i = 0; i < _batch.Count; i++)
        {
            if (_batch.Saved[i]) area.Skipped++;
            else _missing.Enqueue(_batch.Chunks[i]);
        }

        _batch.Count = 0;
        if (_missing.Count >= TicketLimit) return;
        while (_batch.Count < BatchSize && area.Walk.TryNext(out ChunkCoordinate chunk)) _batch.Chunks[_batch.Count++] = chunk;
        if (_batch.Count > 0) _lookup = module.Jobs.Schedule(new LookupJob(Store!, area.Dimension, _batch), default, JobPriority.Background);
    }

    private void Hold(Pregeneration area, TimeSpan delta)
    {
        // What a second allows at most: a pause gives no credit.
        if (area.ChunksPerSecond is { } rate) _credit = Math.Min(_credit + (rate * delta.TotalSeconds), rate);
        while (_tickets.Count < TicketLimit && _resident.Count + _tickets.Count < ResidentLimit && (area.ChunksPerSecond is null || _credit >= 1))
        {
            if (!_again.TryPop(out ChunkCoordinate chunk) && !_missing.TryDequeue(out chunk)) return;
            _tickets.Add(_loading.AddTicket(module, area.Target.Grid, chunk, TicketLevel.Loaded));
            if (area.ChunksPerSecond is not null) _credit--;
        }
    }

    private void GiveUp(Pregeneration area, string problem)
    {
        area.Problem = problem;
        area.State = PregenerationState.GivenUp;
        module.Logger.Warning($"The area of the {area.Dimension} is given up after {area.Done} of {area.Total} chunks: {problem}.");
    }

    private void Leave(Pregeneration area)
    {
        // The next area writes in the same batch.
        if (!_lookup.IsCompleted) return;
        foreach (ChunkTicket ticket in _tickets) ticket.Dispose();
        _tickets.Clear();
        Forget();
        if (_unsaved > 0) Save();
        _areas.Remove(area);
    }

    private void Forget()
    {
        _again.Clear();
        _missing.Clear();
        _batch.Count = 0;
        _lookup = default;
        _credit = 0;
    }

    private void Save()
    {
        Store!.RequestPoint();
        _unsaved = 0;
    }

    /// <summary>Chunks to look for in the save; the job owns it until its end.</summary>
    private sealed class LookupBatch(int size)
    {
        public ChunkCoordinate[] Chunks { get; } = new ChunkCoordinate[size];

        public bool[] Saved { get; } = new bool[size];

        public int Count;
    }

    private readonly struct LookupJob(IGenerationStore store, DimensionId dimension, LookupBatch batch) : IJob
    {
        [HotPath]
        public void Execute() => Find();

        [AllocatingWork("Reads records of the save, in the background.")]
        private void Find() => store.FindSaved(dimension, batch.Chunks.AsSpan(0, batch.Count), batch.Saved.AsSpan(0, batch.Count));
    }
}
