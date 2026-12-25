// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Mathematics;
using Nobara.Game;

namespace Nobara.Voxel;

/// <summary>Told when a chunk becomes resident outside a provider result.</summary>
internal interface IChunkResidencyObserver
{
    void OnResident(Grid grid, Chunk chunk);
}

/// <summary>Told on the loop thread when a batch changed cells of a chunk, before the notifications.</summary>
internal interface IVoxelChangeObserver
{
    void OnApplied(Grid grid, Chunk chunk, List<VoxelBlockChange> changes);
}

/// <summary>What nVoxel knows of one chunk: its tickets, its loading, its block ticks.</summary>
internal sealed class ChunkEntry
{
    public ChunkEntry(Grid grid, ChunkCoordinate coordinate) => (Grid, Coordinate) = (grid, coordinate);

    public Grid Grid { get; }

    public ChunkCoordinate Coordinate { get; }

    public int Loaded;
    public int Reduced;
    public int Active;
    public int Linked;
    public ChunkLoadState State;
    public long ZeroSince = -1;
    public int Priority = int.MaxValue;

    // The order of the request among those of the same level and priority: the oldest is asked first.
    public long RequestSequence;

    // The place of the request in the queue; an older place left behind when the request moved is skipped.
    public RequestKey Queued;
    public int ActiveIndex = -1;
    public bool IsCandidate;
    public bool IsRequested;
    public bool HoldsLinks;

    // A chunk in memory asked of the providers again (IChunkLoading.Reload).
    public bool Reload;

    // The content provider that answered Later, until it wakes.
    public ChunkProviderHandle? WaitingFor;

    // The place in the list of the chunks kept for later, or -1.
    public int WaitingIndex = -1;
    public ProductionSlot? Slot;
    public Chunk? Chunk;
    public List<ChunkCoordinate>? Links;
    public List<ScheduledBlockTick>? Scheduled;

    // The ticks of the blocks whose module is absent, in the same order: they wait for it, and a save keeps them.
    public List<ScheduledBlockTick>? Held;

    // Goes up each time the queue of scheduled ticks changes.
    public uint ScheduledVersion;

    public int Tickets => Loaded + Reduced + Active;

    public int Total => Loaded + Reduced + Active + Linked;

    public TicketLevel? Level
    {
        [HotPath]
        get => Active > 0 ? TicketLevel.Active : Reduced > 0 ? TicketLevel.ReducedActive : Loaded + Linked > 0 ? TicketLevel.Loaded : null;
    }
}

/// <summary>A buffer and a job that produce one chunk.</summary>
internal sealed class ProductionSlot
{
    public ChunkContent Content { get; } = new();

    // What the job worked out from the content, once IsPrepared.
    public PreparedChunk Prepared { get; } = new();

    public bool IsPrepared;

    // Whether the result replaces a chunk in memory.
    public bool IsReload;

    // Whether a provider declined the chunk after it looked for it: the content then starts from the heights it left.
    public bool Continues;

    // The callbacks of the providers that declined, run once the chunk holds its content.
    public Action? DeclinedApplied;

    public ChunkEntry? Entry;
    public ChunkProviderHandle? Provider;
    public ChunkRequest Request;
    public JobHandle Handle;
    public Exception? Error;
}

/// <summary>The tickets, providers, and residency of the chunks of one context.</summary>
internal sealed class ChunkLoader : IChunkLoading, IChunkResidencyObserver, IVoxelChangeObserver, ITickSystem
{
    private readonly ModuleContext _module;
    private readonly VoxelWorlds _worlds;
    private readonly Dictionary<Grid, Dictionary<ChunkCoordinate, ChunkEntry>> _grids = [];
    private readonly List<ChunkEntry> _active = [];
    private readonly Dictionary<DimensionId, int> _activeByDimension = [];
    private readonly HashSet<DimensionId> _frozenByVoxel = [];
    // The requests by level, then distance, then age; a request that moves leaves its old place behind.
    private readonly PriorityQueue<ChunkEntry, RequestKey> _requests = new();
    private readonly List<(ChunkEntry, RequestKey)> _compaction = [];
    private int _requestCount;
    private long _queueStamp;
    private readonly List<ChunkEntry> _waiting = [];
    private readonly List<ProductionSlot> _inFlight = [];
    private readonly Stack<ProductionSlot> _slots = new();

    // The results that wait for their turn to apply, within the chunks that a tick applies.
    private readonly List<ProductionSlot> _ready = [];
    private readonly List<VoxelBlockChange> _changes = [];
    private readonly uint[] _previous = new uint[Chunk.Volume];
    private readonly List<ChunkEntry> _candidates = [];
    private readonly List<ChunkProviderHandle> _providers = [];
    private readonly List<ChunkResidencySubscription> _subscriptions = [];
    // A set: a module may hold thousands of tickets of one chunk, and removes them one by one.
    private readonly HashSet<LoadingRegistration> _tickets = [];
    private readonly List<AreaTicket> _areas = [];
    private AreaTicketList? _areaView;
    private readonly Dictionary<string, long> _ticketsByOwner = new(StringComparer.Ordinal);
    private readonly HashSet<string> _countedOwners = new(StringComparer.Ordinal);
    private long _requestSequence;
    private VoxelBatches _batches = null!;
    private HeightMaps _heightMaps = null!;
    private IMultiBlockRegistry _multiBlocks = null!;
    private IBlockRegistry _blocks = null!;
    private IGameTime _time = null!;
    private IWorldSessions _sessions = null!;
    private BlockTicks? _ticks;
    private LoadingTask? _loadingTask;
    private int _unloadDelay;
    private bool _freezeInactive;
    private int _providerSequence;
    private long _tick;
    private int _chunksPerTick = 1;
    private int _unloadsPerTick = 1;

    // The chunks applied at this tick, which count toward the budget.
    private int _applied;
    private readonly Action _loadCallback;

    public ChunkLoader(ModuleContext module, VoxelWorlds worlds)
    {
        _module = module;
        _worlds = worlds;
        _loadCallback = Load;
    }

    public ChunkArea ViewArea => new(_module.Settings.GetInt(VoxelSettings.ViewRadius), _module.Settings.GetInt(VoxelSettings.ViewHeight));

    public ChunkArea SimulationArea => new(_module.Settings.GetInt(VoxelSettings.SimulationRadius), _module.Settings.GetInt(VoxelSettings.SimulationHeight));

    public int LoadedChunks
    {
        get
        {
            int count = 0;
            IReadOnlyList<Grid> grids = _worlds.Grids;
            for (int i = 0; i < grids.Count; i++) count += grids[i].Storage.ChunkCount;
            return count;
        }
    }

    public int PendingChunks => _requestCount + _inFlight.Count + _ready.Count + _waiting.Count;

    public int ChunkLimit => _module.Settings.GetInt(VoxelSettings.ChunkLimit);

    public IReadOnlyList<AreaTicketView> AreaTickets => _areaView ??= new AreaTicketList(_areas);

    /// <summary>Gets or sets the most productions under way at once, in place of two per worker, for tests; 0 for two per worker.</summary>
    internal int ProductionLimit { get; set; }

    /// <summary>Gets the results that wait for a tick to apply them, for tests.</summary>
    internal int ReadyChunks => _ready.Count + _inFlight.Count(static slot => slot.Handle.IsCompleted);

    /// <summary>Gets the resident chunks whose tickets make them tick, in a stable order.</summary>
    internal List<ChunkEntry> ActiveChunks
    {
        [HotPath]
        get => _active;
    }

    internal int RandomTicksPerChunk { get; private set; }

    internal int ReducedTickInterval { get; private set; } = 4;

    public void Initialize(VoxelBatches batches, HeightMaps heightMaps, IMultiBlockRegistry multiBlocks, IBlockRegistry blocks, IGameTime time, IWorldSessions sessions, ITickSchedule schedule)
    {
        _batches = batches;
        _heightMaps = heightMaps;
        _multiBlocks = multiBlocks;
        _blocks = blocks;
        _time = time;
        _sessions = sessions;
        schedule.AddSystem(_module, "nobara.voxel.loading", TickStages.World, this, new TickSystemOptions
        {
            Before = ["nobara.voxel.batches"],
            Writes = [_worlds.ChunkAccess],
        });
        sessions.SubscribeStarting(_module, OnSessionStarting);
        sessions.SubscribeEnded(_module, OnSessionEnded);
    }

    public ChunkTicket AddTicket(ModuleContext owner, Grid grid, ChunkCoordinate chunk, TicketLevel level)
    {
        ArgumentNullException.ThrowIfNull(owner);
        Dictionary<ChunkCoordinate, ChunkEntry> entries = Require(grid);
        RequireLevel(level);
        var ticket = new ChunkTicket(this, owner.Module.Id, grid, chunk, level);
        Track(owner, ticket);
        Add(grid, entries, chunk, level, 1, 0);
        return ticket;
    }

    public AreaTicket AddAreaTicket(ModuleContext owner, Grid grid, in WorldPosition center, ChunkArea area, TicketLevel level)
    {
        ArgumentNullException.ThrowIfNull(owner);
        Dictionary<ChunkCoordinate, ChunkEntry> entries = Require(grid);
        RequireLevel(level);
        if (area.Radius < 0 || area.Height < 0) throw new ArgumentOutOfRangeException(nameof(area), "The radius and the height of an area are 0 or more.");
        var ticket = new AreaTicket(this, owner.Module.Id, grid, area, level) { Center = new GridFrame(grid.Transform).ChunkOf(center) };
        Track(owner, ticket);
        ApplyArea(grid, entries, ticket.Center, area, level, 1);
        return ticket;
    }

    public ViewerTicket AddViewer(ModuleContext owner, Grid grid, in WorldPosition center)
    {
        AreaTicket view = AddAreaTicket(owner, grid, center, ViewArea, TicketLevel.Loaded);
        AreaTicket simulation = AddAreaTicket(owner, grid, center, SimulationArea, TicketLevel.Active);
        return new ViewerTicket(view, simulation);
    }

    public ChunkProviderHandle AddProvider(ModuleContext owner, IChunkProvider provider, int priority = 0)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(provider);
        return AddProvider(new ChunkProviderHandle(this, owner, provider, null, priority, _providerSequence++));
    }

    public ChunkProviderHandle AddProvider(ModuleContext owner, IChunkContentProvider provider, int priority = 0)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(provider);
        return AddProvider(new ChunkProviderHandle(this, owner, null, provider, priority, _providerSequence++));
    }

    public bool Reload(Grid grid, ChunkCoordinate chunk)
    {
        ArgumentNullException.ThrowIfNull(grid);
        if (grid.Residency != GridResidency.Tickets || !TryGetEntry(grid, chunk, out ChunkEntry? entry) || entry!.State != ChunkLoadState.Loaded) return false;
        entry.Reload = true;

        // A production under way, or a provider that keeps the chunk for later, asks again once it is done.
        if (!entry.IsRequested && entry.Slot is null && entry.WaitingFor is null)
        {
            Request(entry);
        }

        return true;
    }

    internal void AttachTicks(BlockTicks ticks) => _ticks = ticks;

    internal void Wake(ChunkProviderHandle provider)
    {
        // Waking a chunk moves the last one to its place, which this loop has already seen.
        for (int i = _waiting.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(_waiting[i].WaitingFor, provider)) Wake(_waiting[i]);
        }
    }

    internal bool Wake(ChunkProviderHandle provider, Grid grid, ChunkCoordinate chunk)
    {
        if (!TryGetEntry(grid, chunk, out ChunkEntry? entry) || !ReferenceEquals(entry!.WaitingFor, provider)) return false;
        Wake(entry);
        return true;
    }

    [HotPath]
    internal bool IsWaiting(ChunkProviderHandle provider, Grid grid, ChunkCoordinate chunk, out ChunkUrgency urgency)
    {
        if (!TryGetEntry(grid, chunk, out ChunkEntry? entry) || !ReferenceEquals(entry!.WaitingFor, provider))
        {
            urgency = default;
            return false;
        }

        urgency = new ChunkUrgency(entry.Level, entry.Priority);
        return true;
    }

    private void Wake(ChunkEntry entry)
    {
        StopWaiting(entry);
        if (entry.IsRequested || entry.Grid.IsDestroyed) return;
        if ((entry.State == ChunkLoadState.Loading && entry.Total > 0) || (entry.Reload && entry.State == ChunkLoadState.Loaded))
        {
            Request(entry);
        }
        else
        {
            Forget(entry);
        }
    }

    private void KeepForLater(ChunkEntry entry, ChunkProviderHandle provider)
    {
        entry.WaitingFor = provider;
        entry.WaitingIndex = _waiting.Count;
        _waiting.Add(entry);
    }

    private ChunkProviderHandle AddProvider(ChunkProviderHandle handle)
    {
        _providers.Add(handle);
        _providers.Sort(Compare);
        return handle;
    }

    // The order in which providers are asked.
    private static int Compare(ChunkProviderHandle a, ChunkProviderHandle b)
    {
        int order = b.Priority.CompareTo(a.Priority);
        if (order == 0) order = a.Owner.LoadOrder.CompareTo(b.Owner.LoadOrder);
        return order != 0 ? order : a.Sequence.CompareTo(b.Sequence);
    }

    public ChunkResidencySubscription SubscribeResidency(ModuleContext owner, Action<ChunkResidencyChange> handler)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(handler);
        var subscription = new ChunkResidencySubscription(this, owner, handler);
        _subscriptions.Add(subscription);
        return subscription;
    }

    public ChunkStatus GetStatus(Grid grid, ChunkCoordinate chunk)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ChunkEntry? entry = _grids.TryGetValue(grid, out Dictionary<ChunkCoordinate, ChunkEntry>? entries) && entries.TryGetValue(chunk, out ChunkEntry? found) ? found : null;
        if (grid.Residency == GridResidency.Kept) return new ChunkStatus(grid.IsDestroyed ? ChunkLoadState.NotLoaded : ChunkLoadState.Loaded, entry?.Level);
        return entry is null ? new ChunkStatus(ChunkLoadState.NotLoaded, null) : new ChunkStatus(entry.State, entry.Level);
    }

    /// <summary>Tells whether a chunk can be read: resident, or absent from a grid whose absent chunks are air.</summary>
    [HotPath]
    internal bool IsReadable(Grid grid, ChunkCoordinate chunk, out Chunk? resident)
    {
        if (grid.Storage.TryGetChunk(chunk, out resident)) return true;
        return grid.Residency == GridResidency.Kept;
    }

    [HotPath]
    internal bool TryGetEntry(Grid grid, ChunkCoordinate chunk, out ChunkEntry? entry)
    {
        entry = null;
        return _grids.TryGetValue(grid, out Dictionary<ChunkCoordinate, ChunkEntry>? entries) && entries.TryGetValue(chunk, out entry);
    }

    internal void OnGridCreated(Grid grid)
    {
        _grids.Add(grid, []);
        grid.Storage.Observer = this;
    }

    internal void OnGridDestroying(Grid grid)
    {
        if (!_grids.Remove(grid, out Dictionary<ChunkCoordinate, ChunkEntry>? entries)) return;
        grid.Storage.Observer = null;
        foreach (ChunkEntry entry in entries.Values)
        {
            if (entry.State == ChunkLoadState.Loaded && entry.Chunk is not null) Raise(new ChunkResidencyChange(ChunkResidencyKind.Unloading, grid, entry.Coordinate));
            SetActive(entry, false);
            StopWaiting(entry);
            entry.Scheduled = null;
            entry.Held = null;
            entry.Chunk = null;
            entry.State = ChunkLoadState.NotLoaded;
        }

        foreach (LoadingRegistration ticket in _tickets)
        {
            if (ticket is ChunkTicket chunkTicket && ReferenceEquals(chunkTicket.Grid, grid)) ticket.IsDetached = true;
            if (ticket is AreaTicket areaTicket && ReferenceEquals(areaTicket.Grid, grid))
            {
                ticket.IsDetached = true;
                _areas.Remove(areaTicket);
            }
        }

        _heightMaps.OnGridDestroying(grid);
    }

    public void OnResident(Grid grid, Chunk chunk)
    {
        if (!_grids.TryGetValue(grid, out Dictionary<ChunkCoordinate, ChunkEntry>? entries)) return;
        ChunkEntry entry = GetOrCreate(grid, entries, chunk.Coordinate);
        entry.State = ChunkLoadState.Loaded;
        entry.Chunk = chunk;
        _heightMaps.OnLoaded(grid, chunk);
        Refresh(entry);
        Raise(new ChunkResidencyChange(ChunkResidencyKind.Loaded, grid, chunk.Coordinate));
    }

    /// <summary>Follows the chunks that a grid was created with, all in its storage already.</summary>
    internal void OnGridFilled(Grid grid, GridContent content, Action<Grid, Chunk> notify)
    {
        Dictionary<ChunkCoordinate, ChunkEntry> entries = _grids[grid];
        foreach (GridContent.Entry filled in content.Entries)
        {
            ChunkEntry entry = GetOrCreate(grid, entries, filled.Chunk.Coordinate);
            if (filled.Ticks.Count > 0) _ticks?.Restore(entry, filled.Chunk, filled.Ticks);
            _heightMaps.OnLoaded(grid, filled.Chunk);
            Refresh(entry);
        }

        foreach (GridContent.Entry filled in content.Entries)
        {
            if (grid.IsDestroyed) return;
            notify(grid, filled.Chunk);
            if (grid.IsDestroyed) return;
            Raise(new ChunkResidencyChange(ChunkResidencyKind.Loaded, grid, filled.Chunk.Coordinate));
        }
    }

    /// <summary>Gets or sets the provisional changes of a client, which a chunk that loads or reloads keeps or forgets.</summary>
    internal ProvisionalLayer? Provisional { get; set; }

    /// <summary>Applies the result of a provider, called by the batches at its turn in the order of batches.</summary>
    internal void ApplyFill(ProductionSlot slot, Action<Grid, Chunk, LoadedChanges> notify)
    {
        ChunkEntry entry = slot.Entry!;
        Grid grid = entry.Grid;
        entry.Slot = null;
        try
        {
            // Every provider passed the chunk on: it is empty.
            if (!slot.IsPrepared) slot.Prepared.Prepare(slot.Content.States, _heightMaps.Opacity);
            if (slot.IsReload)
            {
                ApplyReload(slot, notify);
                return;
            }

            if (grid.IsDestroyed || !_grids.ContainsKey(grid) || grid.Storage.TryGetChunk(entry.Coordinate, out _))
            {
                if (entry.State == ChunkLoadState.Loading) entry.State = entry.Chunk is null ? ChunkLoadState.NotLoaded : ChunkLoadState.Loaded;
                Forget(entry);
                return;
            }

            // A chunk that loads again holds the blocks of the server: what the client showed ahead of it is gone.
            Provisional?.ForgetChunk(grid, entry.Coordinate);
            Chunk chunk = grid.Storage.AddChunkSilently(entry.Coordinate);
            ChunkContent content = slot.Content;
            chunk.Take(slot.Prepared);
            if (HasMetadata(content)) chunk.ReplaceMetadata(content);
            ApplyExtras(slot, chunk);
            entry.Chunk = chunk;
            entry.State = ChunkLoadState.Loaded;
            _heightMaps.OnLoaded(grid, chunk, slot.Prepared);
            notify(grid, chunk, new LoadedChanges(slot.Prepared, content.StateArray));
            Refresh(entry);
            if (entry.Total == 0) MarkCandidate(entry);
            Raise(new ChunkResidencyChange(ChunkResidencyKind.Loaded, grid, entry.Coordinate));
        }
        finally
        {
            Recycle(slot);
        }
    }

    // A new content for a chunk in memory: every cell, and the metadata, replaced at once.
    private void ApplyReload(ProductionSlot slot, Action<Grid, Chunk, LoadedChanges> notify)
    {
        ChunkEntry entry = slot.Entry!;
        Grid grid = entry.Grid;
        if (grid.IsDestroyed || !_grids.ContainsKey(grid) || entry.State != ChunkLoadState.Loaded || !grid.Storage.TryGetChunk(entry.Coordinate, out Chunk? chunk))
        {
            AskAgain(entry);
            return;
        }

        ChunkContent content = slot.Content;
        List<VoxelBlockChange> changes = _changes;
        changes.Clear();
        if (entry.HoldsLinks) SetLinks(entry, false);
        chunk!.Replace(slot.Prepared, content.States, _previous, changes);
        chunk.ReplaceMetadata(content);
        Provisional?.Reapply(grid, chunk, changes);
        ApplyExtras(slot, chunk);
        _heightMaps.OnApplied(grid, chunk, changes);
        notify(grid, chunk, new LoadedChanges(changes));
        Refresh(entry);
        if (entry.Reload && !entry.IsRequested && entry.WaitingFor is null)
        {
            // Asked again while it was produced: the newer content follows.
            Request(entry);
        }
    }

    private static bool HasMetadata(ChunkContent content) =>
        content.Natural is not null || content.ChannelList.Count > 0 || content.BlockDataList.Count > 0 || content.HasOriginalStates;

    // What a content carries beside cells and metadata: the version, the scheduled ticks, the heights of the column.
    private void ApplyExtras(ProductionSlot slot, Chunk chunk)
    {
        ChunkEntry entry = slot.Entry!;
        ChunkContent content = slot.Content;
        if (content.Version is { } version) chunk.SetVersion(version);
        if (content.TickList.Count > 0 || entry.Scheduled is { Count: > 0 } || entry.Held is not null) _ticks?.Restore(entry, chunk, content.TickList);
        if (content.HasColumnHeights) _heightMaps.SetKnown(entry.Grid, chunk.Coordinate, content.ColumnHeights, content.HeightsUse);
        _heightMaps.SetGenerated(entry.Grid, chunk.Coordinate, content.RestoredColumnHeights, content.GeneratedColumnHeights);
        slot.DeclinedApplied?.Invoke();
        content.Applied?.Invoke();
    }

    public void OnApplied(Grid grid, Chunk chunk, List<VoxelBlockChange> changes)
    {
        if (!TryGetEntry(grid, chunk.Coordinate, out ChunkEntry? entry) || !entry!.HoldsLinks) return;
        BlockCoordinate corner = VoxelCoordinates.ToBlock(chunk.Coordinate, new LocalBlockCoordinate(0, 0, 0));
        foreach (VoxelBlockChange change in changes)
        {
            BlockCoordinate cell = Cell(corner, change.LocalIndex);
            if (IsOriginOfMultiBlock(change.OldState)) Link(entry, cell, change.OldState, -1);
            if (IsOriginOfMultiBlock(change.NewState)) Link(entry, cell, change.NewState, 1);
        }
    }

    [HotPath]
    public void Run(in TickTime time)
    {
        _tick = (long)time.Tick;
        if (_sessions.State is not (SessionState.Starting or SessionState.Active)) return;

        // Loading allocates (chunks, entries, notifications); a world that loads nothing does not reach it.
        if (_inFlight.Count > 0 || _ready.Count > 0 || _candidates.Count > 0 || _requestCount > 0 || _loadingTask is not null) _loadCallback();
        ApplyFreezePolicy();
    }

    private void Load()
    {
        CollectProductions();
        SubmitReady();
        Unload();
        Dispatch();
        TrackLoadingTask();
    }

    internal void Release(ChunkTicket ticket)
    {
        Untrack(ticket);
        if (ticket.IsDetached || !_grids.TryGetValue(ticket.Grid, out Dictionary<ChunkCoordinate, ChunkEntry>? entries)) return;
        Add(ticket.Grid, entries, ticket.Chunk, ticket.Level, -1, 0);
    }

    internal void Release(AreaTicket ticket)
    {
        Untrack(ticket);
        if (ticket.IsDetached || !_grids.TryGetValue(ticket.Grid, out Dictionary<ChunkCoordinate, ChunkEntry>? entries)) return;
        ApplyArea(ticket.Grid, entries, ticket.Center, ticket.Area, ticket.Level, -1);
    }

    internal void Release(ChunkProviderHandle handle)
    {
        _providers.Remove(handle);

        // The chunks it kept for later are asked of the other providers.
        Wake(handle);
    }

    internal void Release(ChunkResidencySubscription subscription) => _subscriptions.Remove(subscription);

    internal void Move(AreaTicket ticket, in WorldPosition position)
    {
        if (ticket.IsDetached || !_grids.TryGetValue(ticket.Grid, out Dictionary<ChunkCoordinate, ChunkEntry>? entries)) return;
        ChunkCoordinate center = new GridFrame(ticket.Grid.Transform).ChunkOf(position);
        if (center == ticket.Center) return;

        // The priorities follow the new center: those of the old area are dropped, and the new area gives its own; a chunk held by another ticket only is then served after the others.
        ApplyArea(ticket.Grid, entries, ticket.Center, ticket.Area, ticket.Level, 0);
        ApplyArea(ticket.Grid, entries, center, ticket.Area, ticket.Level, 1);
        ApplyArea(ticket.Grid, entries, ticket.Center, ticket.Area, ticket.Level, -1);
        ticket.Center = center;
    }

    private void OnSessionStarting(WorldSession session)
    {
        foreach (LoadingRegistration ticket in _tickets)
        {
            _module.Logger.Warning($"Module '{ticket.OwnerId}' did not dispose a chunk ticket by the end of the previous world session; it is dropped now.");
        }

        _tickets.Clear();
        _areas.Clear();
        foreach (string owner in _ticketsByOwner.Keys.ToArray()) _ticketsByOwner[owner] = 0;
        _unloadDelay = _module.Settings.GetInt(VoxelSettings.UnloadDelay);
        _freezeInactive = _module.Settings.GetBool(VoxelSettings.FreezeInactiveDimensions);
        RandomTicksPerChunk = _module.Settings.GetInt(VoxelSettings.RandomTicksPerChunk);
        ReducedTickInterval = _module.Settings.GetInt(VoxelSettings.ReducedTickInterval);
        _chunksPerTick = _module.Settings.GetInt(VoxelSettings.ChunksPerTick);
        _unloadsPerTick = _module.Settings.GetInt(VoxelSettings.UnloadsPerTick);
        _loadingTask = session.Loading.Add("chunks of the simulation area", 1);
    }

    private void OnSessionEnded(WorldSession session)
    {
        foreach (ProductionSlot slot in _inFlight)
        {
            slot.Handle.Complete();
            if (slot.Entry is not null) slot.Entry.Slot = null;
            Recycle(slot);
        }

        _inFlight.Clear();
        foreach (ProductionSlot slot in _ready)
        {
            slot.Entry!.Slot = null;
            Recycle(slot);
        }

        _ready.Clear();
        foreach ((ChunkEntry entry, RequestKey _) in _requests.UnorderedItems) entry.IsRequested = false;
        foreach (ChunkEntry entry in _candidates) entry.IsCandidate = false;
        foreach (ChunkEntry entry in _active) entry.ActiveIndex = -1;
        _requests.Clear();
        _requestCount = 0;
        _candidates.Clear();
        _active.Clear();
        _activeByDimension.Clear();
        foreach (LoadingRegistration ticket in _tickets) ticket.IsDetached = true;
        _areas.Clear();
        foreach (DimensionId dimension in _frozenByVoxel)
        {
            if (_time.HasAuthority && _time.HasDimension(dimension)) _time.SetFrozen(dimension, false);
        }

        _frozenByVoxel.Clear();
        _loadingTask = null;
    }

    private Dictionary<ChunkCoordinate, ChunkEntry> Require(Grid grid)
    {
        ArgumentNullException.ThrowIfNull(grid);
        if (_sessions.State is not (SessionState.Starting or SessionState.Active)) throw new InvalidOperationException("A chunk ticket belongs to a world session.");
        if (grid.IsDestroyed || !_grids.TryGetValue(grid, out Dictionary<ChunkCoordinate, ChunkEntry>? entries)) throw new ArgumentException("The grid is destroyed or belongs to another context.", nameof(grid));
        return entries;
    }

    private static void RequireLevel(TicketLevel level)
    {
        if (level is not (TicketLevel.Loaded or TicketLevel.ReducedActive or TicketLevel.Active)) throw new ArgumentOutOfRangeException(nameof(level));
    }

    private void Track(ModuleContext owner, LoadingRegistration ticket)
    {
        _tickets.Add(ticket);
        if (ticket is AreaTicket area) _areas.Add(area);
        _ticketsByOwner[owner.Module.Id] = _ticketsByOwner.GetValueOrDefault(owner.Module.Id) + 1;
        if (_countedOwners.Add(owner.Module.Id))
        {
            string id = owner.Module.Id;
            _sessions.RegisterWorldStateCounter(owner, "chunk tickets", () => _ticketsByOwner.GetValueOrDefault(id));
        }
    }

    private void Untrack(LoadingRegistration ticket)
    {
        if (!_tickets.Remove(ticket)) return;
        if (ticket is AreaTicket area) _areas.Remove(area);
        _ticketsByOwner[ticket.OwnerId] = _ticketsByOwner.GetValueOrDefault(ticket.OwnerId) - 1;
    }

    private void ApplyArea(Grid grid, Dictionary<ChunkCoordinate, ChunkEntry> entries, ChunkCoordinate center, ChunkArea area, TicketLevel level, int delta)
    {
        for (int y = -area.Height; y <= area.Height; y++)
        {
            for (int z = -area.Radius; z <= area.Radius; z++)
            {
                for (int x = -area.Radius; x <= area.Radius; x++)
                {
                    if (!area.Contains(x, y, z)) continue;
                    long cx = (long)center.X + x, cy = (long)center.Y + y, cz = (long)center.Z + z;
                    if (cx is < int.MinValue or > int.MaxValue || cy is < int.MinValue or > int.MaxValue || cz is < int.MinValue or > int.MaxValue) continue;
                    Add(grid, entries, new ChunkCoordinate((int)cx, (int)cy, (int)cz), level, delta, (x * x) + (y * y) + (z * z));
                }
            }
        }
    }

    private void Add(Grid grid, Dictionary<ChunkCoordinate, ChunkEntry> entries, ChunkCoordinate chunk, TicketLevel level, int delta, int priority)
    {
        if (!grid.Storage.Overlaps(chunk)) return;
        ChunkEntry? entry;
        if (delta > 0) entry = GetOrCreate(grid, entries, chunk);
        else if (!entries.TryGetValue(chunk, out entry)) return;
        if (delta == 0)
        {
            entry!.Priority = int.MaxValue;
            return;
        }

        switch (level)
        {
            case TicketLevel.Active:
                entry!.Active += delta;
                break;
            case TicketLevel.ReducedActive:
                entry!.Reduced += delta;
                break;
            default:
                entry!.Loaded += delta;
                break;
        }

        if (delta > 0 && priority < entry.Priority) entry.Priority = priority;
        Refresh(entry);
    }

    private ChunkEntry GetOrCreate(Grid grid, Dictionary<ChunkCoordinate, ChunkEntry> entries, ChunkCoordinate chunk)
    {
        if (!entries.TryGetValue(chunk, out ChunkEntry? entry))
        {
            entry = new ChunkEntry(grid, chunk);
            if (grid.Storage.TryGetChunk(chunk, out Chunk? resident))
            {
                entry.State = ChunkLoadState.Loaded;
                entry.Chunk = resident;
            }

            entries.Add(chunk, entry);
        }

        return entry;
    }

    // Brings the loading, the activity, and the linked tickets of a chunk in line with its tickets.
    private void Refresh(ChunkEntry entry)
    {
        bool usesTickets = entry.Grid.Residency == GridResidency.Tickets;
        if (entry.Total > 0)
        {
            entry.ZeroSince = -1;
            if (usesTickets && entry.State == ChunkLoadState.NotLoaded)
            {
                entry.State = ChunkLoadState.Loading;
                if (!entry.IsRequested && entry.WaitingFor is null)
                {
                    Request(entry);
                }
            }
        }
        else
        {
            entry.Priority = int.MaxValue;
            if (entry.State == ChunkLoadState.Loaded && usesTickets) MarkCandidate(entry);
            if (entry.State == ChunkLoadState.Loading && entry.Slot is null)
            {
                // No longer held: a provider that kept it for later no longer waits for it, and the request leaves the count; its place in the queue is skipped.
                entry.State = ChunkLoadState.NotLoaded;
                StopWaiting(entry);
                if (entry.IsRequested)
                {
                    entry.IsRequested = false;
                    _requestCount--;
                }
            }

            if (entry.State == ChunkLoadState.Failed) entry.State = ChunkLoadState.NotLoaded;
        }

        bool resident = entry.State == ChunkLoadState.Loaded;
        SetActive(entry, resident && (entry.Active > 0 || entry.Reduced > 0));
        bool hold = resident && usesTickets && entry.Tickets > 0;
        if (hold != entry.HoldsLinks) SetLinks(entry, hold);
        if (entry.IsRequested && !RequestKey.Of(entry).SamePlace(entry.Queued)) Enqueue(entry);
        if (!resident && entry.Total == 0 && entry.Slot is null) Forget(entry);
    }

    // Queues a chunk for the providers, behind the requests of a higher level or a shorter distance.
    private void Request(ChunkEntry entry)
    {
        entry.IsRequested = true;
        entry.RequestSequence = ++_requestSequence;
        _requestCount++;
        Enqueue(entry);
    }

    // Gives the request its place for its level and distance; the place it had, if any, is skipped from now on.
    private void Enqueue(ChunkEntry entry)
    {
        entry.Queued = RequestKey.Of(entry) with { Stamp = ++_queueStamp };
        _requests.Enqueue(entry, entry.Queued);

        // Requests that move leave places behind: past twice the requests that wait, the queue keeps only the current places.
        if (_requests.Count > 64 && _requests.Count > 2 * _requestCount) Compact();
    }

    private void Compact()
    {
        foreach ((ChunkEntry entry, RequestKey key) in _requests.UnorderedItems)
        {
            if (IsCurrent(entry, key)) _compaction.Add((entry, key));
        }

        _requests.Clear();
        _requests.EnqueueRange(_compaction);
        _compaction.Clear();
    }

    private static bool IsCurrent(ChunkEntry entry, RequestKey key) => entry.IsRequested && entry.Queued.Stamp == key.Stamp;

    private void MarkCandidate(ChunkEntry entry)
    {
        if (entry.ZeroSince < 0) entry.ZeroSince = _tick;
        if (!entry.IsCandidate)
        {
            entry.IsCandidate = true;
            _candidates.Add(entry);
        }
    }

    private void Forget(ChunkEntry entry)
    {
        if (entry.State is ChunkLoadState.Loaded or ChunkLoadState.Loading || entry.Total > 0 || entry.Slot is not null || entry.IsRequested) return;
        if (_grids.TryGetValue(entry.Grid, out Dictionary<ChunkCoordinate, ChunkEntry>? entries) && entries.TryGetValue(entry.Coordinate, out ChunkEntry? current) && ReferenceEquals(current, entry))
        {
            entries.Remove(entry.Coordinate);
        }
    }

    private void SetActive(ChunkEntry entry, bool active)
    {
        if (active == entry.ActiveIndex >= 0) return;
        DimensionId dimension = entry.Grid.Dimension;
        if (active)
        {
            entry.ActiveIndex = _active.Count;
            _active.Add(entry);
            _activeByDimension[dimension] = _activeByDimension.GetValueOrDefault(dimension) + 1;
            return;
        }

        int index = entry.ActiveIndex;
        int last = _active.Count - 1;
        if (index > last || !ReferenceEquals(_active[index], entry))
        {
            entry.ActiveIndex = -1;
            return;
        }

        if (index != last)
        {
            ChunkEntry moved = _active[last];
            _active[index] = moved;
            moved.ActiveIndex = index;
        }

        _active.RemoveAt(last);
        entry.ActiveIndex = -1;
        _activeByDimension[dimension] = _activeByDimension.GetValueOrDefault(dimension) - 1;
    }

    // Linked tickets: a multi-block whose origin is in a chunk held by a ticket holds the other chunks of its footprint, loaded only.
    private void SetLinks(ChunkEntry entry, bool hold)
    {
        entry.HoldsLinks = hold;
        if (!hold)
        {
            if (entry.Links is not null && _grids.TryGetValue(entry.Grid, out Dictionary<ChunkCoordinate, ChunkEntry>? entries))
            {
                List<ChunkCoordinate> links = entry.Links;
                entry.Links = null;
                foreach (ChunkCoordinate target in links) AddLink(entry.Grid, entries, target, -1);
            }

            return;
        }

        Chunk? chunk = entry.Chunk;
        if (chunk is null || !HasMultiBlockOrigin(chunk.Palette)) return;
        BlockCoordinate corner = VoxelCoordinates.ToBlock(chunk.Coordinate, new LocalBlockCoordinate(0, 0, 0));
        for (int index = 0; index < Chunk.Volume; index++)
        {
            uint state = chunk.GetState(index);
            if (IsOriginOfMultiBlock(state)) Link(entry, Cell(corner, index), state, 1);
        }
    }

    private void Link(ChunkEntry entry, BlockCoordinate origin, uint state, int delta)
    {
        if (!_grids.TryGetValue(entry.Grid, out Dictionary<ChunkCoordinate, ChunkEntry>? entries)) return;
        foreach (BlockCell offset in _multiBlocks.GetFootprint(state))
        {
            long x = (long)origin.X + offset.X, y = (long)origin.Y + offset.Y, z = (long)origin.Z + offset.Z;
            if (x is < int.MinValue or > int.MaxValue || y is < int.MinValue or > int.MaxValue || z is < int.MinValue or > int.MaxValue) continue;
            ChunkCoordinate target = VoxelCoordinates.ToChunk(new BlockCoordinate((int)x, (int)y, (int)z));
            if (target == entry.Coordinate) continue;
            if (delta > 0)
            {
                (entry.Links ??= []).Add(target);
                AddLink(entry.Grid, entries, target, 1);
            }
            else if (entry.Links is not null && entry.Links.Remove(target))
            {
                AddLink(entry.Grid, entries, target, -1);
            }
        }
    }

    private void AddLink(Grid grid, Dictionary<ChunkCoordinate, ChunkEntry> entries, ChunkCoordinate target, int delta)
    {
        if (!grid.Storage.Overlaps(target)) return;
        ChunkEntry? entry;
        if (delta > 0) entry = GetOrCreate(grid, entries, target);
        else if (!entries.TryGetValue(target, out entry)) return;
        entry!.Linked += delta;
        Refresh(entry);
    }

    private bool HasMultiBlockOrigin(Palette palette)
    {
        for (int i = 0; i < palette.Count; i++)
        {
            if (IsOriginOfMultiBlock(palette.GetEntry(i))) return true;
        }

        return false;
    }

    private bool IsOriginOfMultiBlock(uint state) => state != 0 && _multiBlocks.IsMultiBlock(state) && _multiBlocks.IsOrigin(state);

    [HotPath]
    private static BlockCoordinate Cell(BlockCoordinate corner, int index) =>
        new(corner.X + (index & 31), corner.Y + (index >> 10), corner.Z + ((index >> 5) & 31));

    private void CollectProductions()
    {
        for (int i = _inFlight.Count - 1; i >= 0; i--)
        {
            ProductionSlot slot = _inFlight[i];
            if (!slot.Handle.IsCompleted) continue;
            slot.Handle.Complete();
            _inFlight.RemoveAt(i);
            ChunkEntry entry = slot.Entry!;
            entry.Slot = null;
            if (slot.Error is not null)
            {
                Failed(slot);
                continue;
            }

            if (DropsStale(slot)) continue;
            if (slot.Content.Refusal is { } refusal)
            {
                _module.Logger.Error($"Chunk {entry.Coordinate} of grid {entry.Grid.Identifier} cannot be loaded: {refusal}");
                GiveUp(slot, refusal, null);
                continue;
            }

            if (slot.Content.IsDeclined && PassOn(slot)) continue;
            entry.Slot = slot;
            _ready.Add(slot);
        }
    }

    // Gives up a result that nobody waits for any longer: no ticket holds the chunk, its grid is destroyed, or its provider is gone.
    private bool DropsStale(ProductionSlot slot)
    {
        ChunkEntry entry = slot.Entry!;
        bool gone = entry.Grid.IsDestroyed || slot.Provider!.IsDisposed;
        bool wanted = slot.IsReload ? entry.State == ChunkLoadState.Loaded : entry.Total > 0 && entry.State == ChunkLoadState.Loading;
        if (!gone && wanted) return false;
        entry.Slot = null;
        AskAgain(entry);
        Recycle(slot);
        return true;
    }

    // A production of the chunk ended without a content for it: what still waits for one, a ticket or a later reload, asks again.
    private void AskAgain(ChunkEntry entry)
    {
        if (entry.State == ChunkLoadState.Loaded)
        {
            if (entry.Reload && !entry.Grid.IsDestroyed && !entry.IsRequested && entry.WaitingFor is null) Request(entry);
            return;
        }

        if (entry.State == ChunkLoadState.Loading) entry.State = ChunkLoadState.NotLoaded;
        if (entry.Total > 0 && !entry.Grid.IsDestroyed && entry.State == ChunkLoadState.NotLoaded) Refresh(entry);
        Forget(entry);
    }

    // Hands the results to the batches, those of the highest level and the shortest distance first, up to the chunks that a tick applies.
    private void SubmitReady()
    {
        _applied = 0;
        if (_ready.Count == 0) return;
        int kept = 0;
        for (int i = 0; i < _ready.Count; i++)
        {
            // It may have waited since an earlier tick.
            if (!DropsStale(_ready[i])) _ready[kept++] = _ready[i];
        }

        _ready.RemoveRange(kept, _ready.Count - kept);

        // By the tickets of now: a player may have moved while the results waited.
        _ready.Sort(static (a, b) => RequestKey.Of(a.Entry!).CompareTo(RequestKey.Of(b.Entry!)));
        _applied = Math.Min(_ready.Count, _chunksPerTick);
        for (int i = 0; i < _applied; i++) _batches.SubmitFill(_ready[i]);
        _ready.RemoveRange(0, _applied);
    }

    // Asks the providers behind the one that declined a chunk after it looked for it; false when none is left, and the content, empty, is the chunk.
    private bool PassOn(ProductionSlot slot)
    {
        ChunkEntry entry = slot.Entry!;
        slot.DeclinedApplied += slot.Content.Applied;
        slot.Content.Continue();
        ChunkProviderHandle? provider = Choose(slot.Request, slot.Provider, out ChunkOffer offer);
        if (provider is null)
        {
            if (!slot.IsReload) return false;

            // As when no provider accepts: a chunk asked again keeps its content.
            Recycle(slot);
            return true;
        }

        if (offer == ChunkOffer.Later)
        {
            // Asked from the first provider again once this one wakes.
            entry.Reload = slot.IsReload;
            KeepForLater(entry, provider);
            Recycle(slot);
            return true;
        }

        slot.Provider = provider;
        slot.Continues = true;
        Produce(slot);
        return true;
    }

    private void Produce(ProductionSlot slot)
    {
        slot.Entry!.Slot = slot;
        slot.IsPrepared = false;
        slot.Handle = _module.Jobs.Schedule(new ProduceJob(slot, _heightMaps), default, JobPriority.Background);
        _inFlight.Add(slot);
    }

    private void Failed(ProductionSlot slot)
    {
        Exception error = slot.Error!;
        slot.Provider!.Owner.ReportFault(error);
        GiveUp(slot, error.Message, error);
    }

    // The chunk has no content: it stays as it was when it is in memory, and is failed otherwise.
    private void GiveUp(ProductionSlot slot, string reason, Exception? error)
    {
        ChunkEntry entry = slot.Entry!;
        if (slot.IsReload)
        {
            // The chunk keeps the content it had, if it is still in memory.
            AskAgain(entry);
            Recycle(slot);
            return;
        }

        entry.State = entry.Total > 0 ? ChunkLoadState.Failed : ChunkLoadState.NotLoaded;
        if (entry.Active > 0) _loadingTask?.Fail($"The chunk provider of module '{slot.Provider!.OwnerId}' failed for chunk {entry.Coordinate}: {reason}", error);
        Forget(entry);
        Recycle(slot);
    }

    private void Unload()
    {
        // Players who leave together release many chunks at once: over the limit, the others wait for a later tick, unless a ticket takes them back.
        int left = _unloadsPerTick;
        for (int i = _candidates.Count - 1; i >= 0 && left > 0; i--)
        {
            ChunkEntry entry = _candidates[i];
            if (entry.Total > 0 || entry.State != ChunkLoadState.Loaded)
            {
                entry.IsCandidate = false;
                RemoveCandidate(i);
                continue;
            }

            if (_tick - entry.ZeroSince < _unloadDelay) continue;
            entry.IsCandidate = false;
            RemoveCandidate(i);
            UnloadEntry(entry);
            left--;
        }
    }

    private void RemoveCandidate(int index)
    {
        int last = _candidates.Count - 1;
        _candidates[index] = _candidates[last];
        _candidates.RemoveAt(last);
    }

    private void UnloadEntry(ChunkEntry entry)
    {
        Grid grid = entry.Grid;
        Raise(new ChunkResidencyChange(ChunkResidencyKind.Unloading, grid, entry.Coordinate));
        if (entry.HoldsLinks) SetLinks(entry, false);
        SetActive(entry, false);
        if (entry.Chunk is { } chunk) _heightMaps.OnUnloading(grid, chunk);
        entry.Scheduled = null;
        entry.Held = null;
        entry.Chunk = null;
        entry.State = ChunkLoadState.NotLoaded;
        entry.Reload = false;
        StopWaiting(entry);
        grid.Storage.RemoveChunk(entry.Coordinate);
        Forget(entry);
    }

    // A chunk that left memory, or that no ticket holds any longer, is no longer kept for later.
    private void StopWaiting(ChunkEntry entry)
    {
        if (entry.WaitingFor is null) return;
        entry.WaitingFor = null;
        ChunkEntry last = _waiting[^1];
        _waiting[entry.WaitingIndex] = last;
        last.WaitingIndex = entry.WaitingIndex;
        _waiting.RemoveAt(_waiting.Count - 1);
        entry.WaitingIndex = -1;
    }

    private void Dispatch()
    {
        if (_requestCount == 0)
        {
            // Only places of requests no ticket holds any longer are left.
            _requests.Clear();
            return;
        }

        // Two productions per worker under way; the results that apply at this tick hold no worker, those that wait for a later one do.
        int limit = ProductionLimit > 0 ? ProductionLimit : Math.Max(2, _module.Jobs.WorkerCount * 2);
        int capacity = limit - _inFlight.Count - _ready.Count;
        if (capacity <= 0) return;

        // Only the requests dispatched leave the queue: the others keep their place, with no sort of the whole queue.
        while (capacity > 0 && _requests.TryDequeue(out ChunkEntry? entry, out RequestKey key))
        {
            if (!IsCurrent(entry, key)) continue;
            entry.IsRequested = false;
            _requestCount--;
            bool reload = entry.Reload && entry.State == ChunkLoadState.Loaded;
            if ((!reload && entry.State != ChunkLoadState.Loading) || entry.Slot is not null || entry.WaitingFor is not null || entry.Grid.IsDestroyed)
            {
                Forget(entry);
                continue;
            }

            var request = new ChunkRequest(entry.Grid.Dimension, entry.Grid.Identifier, entry.Grid.IsTerrain, entry.Grid.Bounds, entry.Coordinate);
            ChunkProviderHandle? provider = Choose(request, null, out ChunkOffer offer);
            if (provider is null)
            {
                // No provider produces the chunk: it is air; a chunk asked again keeps its content.
                if (reload)
                {
                    entry.Reload = false;
                    continue;
                }

                if (_applied >= _chunksPerTick)
                {
                    // Its turn comes at the next tick, at the same place in the queue.
                    entry.IsRequested = true;
                    _requestCount++;
                    Enqueue(entry);
                    break;
                }

                _applied++;
                entry.Grid.Storage.GetOrCreateChunk(entry.Coordinate);
                continue;
            }

            if (offer == ChunkOffer.Later)
            {
                KeepForLater(entry, provider);
                continue;
            }

            ProductionSlot slot = _slots.Count > 0 ? _slots.Pop() : new ProductionSlot();
            slot.Entry = entry;
            slot.Provider = provider;
            slot.Request = request;
            slot.Error = null;
            slot.IsReload = reload;
            entry.Reload = false;
            Produce(slot);
            capacity--;
        }

        // What is left are places that requests left behind.
        if (_requestCount == 0) _requests.Clear();
    }

    // The first provider that takes a chunk, among those behind another one when it is given.
    private ChunkProviderHandle? Choose(in ChunkRequest request, ChunkProviderHandle? after, out ChunkOffer offer)
    {
        foreach (ChunkProviderHandle provider in _providers)
        {
            if (after is not null && Compare(provider, after) <= 0) continue;
            try
            {
                offer = provider.ContentProvider is { } content
                    ? content.Offer(request)
                    : provider.Provider!.Accepts(request) ? ChunkOffer.Accepted : ChunkOffer.Declined;
                if (offer is ChunkOffer.Accepted or ChunkOffer.Later) return provider;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                provider.Owner.ReportFault(exception);
            }
        }

        offer = ChunkOffer.Declined;
        return null;
    }

    private void Recycle(ProductionSlot slot)
    {
        slot.Entry = null;
        slot.Provider = null;
        slot.Error = null;
        slot.IsReload = false;
        slot.Continues = false;
        slot.IsPrepared = false;
        slot.DeclinedApplied = null;
        slot.Handle = default;
        _slots.Push(slot);
    }

    [HotPath]
    private void ApplyFreezePolicy()
    {
        // A client that follows the game time of its server receives the freezes from it.
        if (!_freezeInactive || !_time.HasAuthority) return;
        foreach (DimensionId dimension in _worlds.DimensionKeys)
        {
            if (!_time.HasDimension(dimension)) continue;
            bool inactive = _activeByDimension.GetValueOrDefault(dimension) == 0;
            if (inactive && !_time.IsFrozen(dimension))
            {
                _time.SetFrozen(dimension, true);
                _frozenByVoxel.Add(dimension);
            }
            else if (!inactive && _frozenByVoxel.Remove(dimension))
            {
                _time.SetFrozen(dimension, false);
            }
        }
    }

    private void TrackLoadingTask()
    {
        if (_loadingTask is null) return;
        if (_loadingTask.State != LoadingTaskState.Running)
        {
            _loadingTask = null;
            return;
        }

        int total = 0;
        int loaded = 0;
        foreach (Dictionary<ChunkCoordinate, ChunkEntry> entries in _grids.Values)
        {
            foreach (ChunkEntry entry in entries.Values)
            {
                if (entry.Active == 0 || entry.Grid.Residency != GridResidency.Tickets) continue;
                total++;
                if (entry.State == ChunkLoadState.Loaded) loaded++;
            }
        }

        if (loaded == total)
        {
            _loadingTask.Complete();
            _loadingTask = null;
        }
        else
        {
            _loadingTask.Report((double)loaded / total);
        }
    }

    private void Raise(in ChunkResidencyChange change)
    {
        for (int i = 0; i < _subscriptions.Count; i++)
        {
            ChunkResidencySubscription subscription = _subscriptions[i];
            if (subscription.IsDisposed) continue;
            try
            {
                subscription.Handler(change);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                subscription.Owner.ReportFault(exception);
            }
        }
    }

    private readonly struct ProduceJob : IJob
    {
        private readonly ProductionSlot _slot;
        private readonly HeightMaps _heightMaps;

        [HotPath]
        public ProduceJob(ProductionSlot slot, HeightMaps heightMaps) => (_slot, _heightMaps) = (slot, heightMaps);

        [HotPath]
        public void Execute()
        {
            try
            {
                ChunkContent content = _slot.Content;
                if (!_slot.Continues) content.Clear();
                ChunkProviderHandle provider = _slot.Provider!;
                if (provider.ContentProvider is { } contentProvider) contentProvider.Produce(_slot.Request, content);
                else provider.Provider!.Produce(_slot.Request, content.States);
                if (content.IsDeclined || content.Refusal is not null) return;
                content.IsProduced = true;

                // Nothing here reads the world: the loop thread is left with copying the result.
                _slot.Prepared.Prepare(content.States, _heightMaps.Opacity);
                _slot.IsPrepared = true;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                _slot.Error = exception;
            }
        }
    }
}

/// <summary>The area tickets in effect, seen without their handles.</summary>
internal sealed class AreaTicketList(List<AreaTicket> tickets) : IReadOnlyList<AreaTicketView>
{
    public int Count => tickets.Count;

    public AreaTicketView this[int index]
    {
        get
        {
            AreaTicket ticket = tickets[index];
            return new AreaTicketView(ticket.OwnerId, ticket.Grid, ticket.Center, ticket.Area, ticket.Level);
        }
    }

    public IEnumerator<AreaTicketView> GetEnumerator()
    {
        for (int i = 0; i < tickets.Count; i++) yield return this[i];
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>The place of a chunk request in the queue of the loader: the higher level first, then the shorter distance, then the older request.</summary>
internal readonly record struct RequestKey(int Level, int Priority, long Sequence, long Stamp) : IComparable<RequestKey>
{
    public static RequestKey Of(ChunkEntry entry) => new(entry.Active > 0 ? 2 : entry.Reduced > 0 ? 1 : 0, entry.Priority, entry.RequestSequence, 0);

    public bool SamePlace(RequestKey other) => Level == other.Level && Priority == other.Priority && Sequence == other.Sequence;

    public int CompareTo(RequestKey other)
    {
        if (Level != other.Level) return other.Level.CompareTo(Level);
        int priority = Priority.CompareTo(other.Priority);
        return priority != 0 ? priority : Sequence.CompareTo(other.Sequence);
    }
}
