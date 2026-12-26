// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Loop;
using Nobara.Core.Profiling;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Save.Records;
using Nobara.Voxel;

namespace Nobara.Save;

/// <summary>
/// The worlds of one context: the world of each session, and one background
/// operation at a time, a save point or a copy. The loop thread follows it at
/// the start of each frame.
/// </summary>
internal sealed class WorldSaves : IWorldSaves
{
    private readonly ModuleContext _context;
    private readonly StorageBackends _backends;
    private readonly StoredRecords _records;
    private readonly ProfilerMarker _freeze;
    private readonly EntityReferences _references;

    // The identifiers of a session that keeps no world.
    private PersistentIds _unsaved = new();
    private readonly Queue<Duplication> _duplications = [];
    private readonly List<WorldOpenedSubscription> _opened = [];
    private CaptureServices? _services;
    private IGameTime _time = null!;
    private IWorldSessions _sessions = null!;
    private bool _saveOnStop;

    // Whether nSave saved the world for the last time, so that a later request would never be served.
    private bool _isEnding;

    private (string Name, bool Create)? _next;
    private WorldOpening? _opening;
    private volatile OpenWorld? _world;
    private ChunkProviderHandle? _provider;
    private IDisposable? _identity;

    private TaskCompletionSource<SavePointResult>? _requested;
    private TaskCompletionSource<SavePointResult>? _saving;
    private SavePointWork? _point;
    private Duplication? _duplication;

    public WorldSaves(ModuleContext context, StorageBackends backends, StoredRecords records)
    {
        _context = context;
        _backends = backends;
        _records = records;
        _references = new EntityReferences(this);
        _freeze = context.Profiler.CreateMarker("save point freeze");
        context.Loop.SubscribeFrameStart(new FrameStart(this));
    }

    public SavedWorld? Current => _world?.Info;

    public bool IsOpening => _opening is not null;

    public ulong GameTime => _world?.GameTime ?? 0;

    public bool IsSaving => _requested is not null || _point is not null;

    public SavePointResult? LastPoint { get; private set; }

    public long BytesWritten { get; private set; }

    /// <summary>Gets the storage of the open world, for the tests.</summary>
    internal IStorageWorld? Storage => _world?.Storage;

    /// <summary>Gets the open world, while what leaves memory is still saved; <see langword="null"/> once the session ends.</summary>
    internal OpenWorld? World => _isEnding ? null : _world;

    /// <summary>Gets the lazy references of the context.</summary>
    internal IEntityReferences References => _references;

    /// <summary>Gets or sets the services that the next world opened reads; a test replaces the source of players.</summary>
    internal CaptureServices Services
    {
        get => _services!;
        set => _services = value;
    }

    /// <summary>Takes the services that a capture reads, and follows the world sessions.</summary>
    public void Initialize(CaptureServices services, IWorldSessions sessions, bool saveOnStop)
    {
        _services = services;
        _time = services.Time;
        _sessions = sessions;
        _saveOnStop = saveOnStop;
        IChunkLoading loading = _context.Resolve<IChunkLoading>();
        loading.SubscribeResidency(_context, OnResidencyChanged);
        _provider = loading.AddProvider(_context, new SavedChunkProvider(this), SavedChunkProvider.Priority);
        sessions.SubscribeStarting(_context, OnStarting);
        sessions.SubscribeEnding(_context, OnEnding);
        sessions.SubscribeEnded(_context, _ =>
        {
            // The modules that own grids destroyed theirs before.
            _world?.DestroyHeldGrids();
            Close();
            _unsaved = new PersistentIds();
        });
        sessions.RegisterWorldStateCounter(_context, "open worlds", () => _world is null && _opening is null ? 0 : 1);
    }

    /// <summary>Gets the persistent identifiers of the open world, or of a session that keeps none.</summary>
    internal PersistentIds RequireIds()
    {
        if (_opening is not null) throw new InvalidOperationException("The world is still opening: its persistent identifiers are not known. Wait for the session to be active.");
        return _world?.Ids ?? _unsaved;
    }

    /// <summary>Tells whether a save holds an entity, those of players included.</summary>
    internal bool IsPersistent(EntityWorld world, EntityId entity)
    {
        if (_services!.Components.IsPersistent(world, entity)) return true;
        if (_services.Players is not { } source) return false;
        var players = new List<SavedPlayer>();
        source.Get(players);
        return players.Exists(player => player.Entity == entity && player.Dimension == world.Dimension);
    }

    /// <summary>Tells whether a chunk is read from the open world, or will be once it is open.</summary>
    internal ChunkOffer OfferChunk(in ChunkRequest request)
    {
        if (!request.IsTerrain) return ChunkOffer.Declined;
        if (_opening is not null) return ChunkOffer.Later;
        return World?.Offer(request) ?? ChunkOffer.Declined;
    }

    /// <summary>Reads a chunk from the open world, in a job.</summary>
    [AllocatingWork("Runs in a background job, once per chunk loaded.")]
    internal void ReadChunk(in ChunkRequest request, ChunkContent content)
    {
        if (_world is { } world) world.Read(request, content);
        else content.Decline();
    }

    public void OpenInNextSession(string name) => Choose(name, create: false);

    public void CreateInNextSession(string name) => Choose(name, create: true);

    public WorldOpenedSubscription SubscribeOpened(ModuleContext module, Action<SavedWorld> handler)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(handler);
        var subscription = new WorldOpenedSubscription(module, handler);
        _opened.Add(subscription);
        return subscription;
    }

    public bool TryGetGenerator(DimensionId dimension, out SavedGenerator generator)
    {
        generator = default;
        return _world?.TryGetGenerator(dimension, out generator) == true;
    }

    public void SetGenerator(DimensionId dimension, SavedGenerator generator)
    {
        ArgumentException.ThrowIfNullOrEmpty(generator.Id, nameof(generator));
        if (_world is null) throw new InvalidOperationException("No world is open: a generator is recorded in the world that the session opened.");

        // The chunks made from now on depend on the seed: a crash before the first point of the game must not lose it.
        if (_world.SetGenerator(dimension, generator)) _ = RequestPoint();
    }

    public void FindSavedChunks(DimensionId dimension, ReadOnlySpan<ChunkCoordinate> chunks, Span<bool> saved)
    {
        if (chunks.Length != saved.Length) throw new ArgumentException("There must be one answer for each chunk.", nameof(saved));
        saved.Clear();
        _world?.FindSaved(dimension, chunks, saved);
    }

    public Task<SavePointResult> RequestPoint()
    {
        if (_world is null) throw new InvalidOperationException("No world is open: a save point saves the world that the session opened.");
        if (_isEnding) throw new InvalidOperationException($"The world '{_world.Info.Name}' is closing: ask for a last save point in a SessionEnding handler, not in a SessionEnded one.");
        _requested ??= NewCompletion();
        return _requested.Task;
    }

    public Task Duplicate(string source, string target, DuplicateWorldOptions? options = null)
    {
        WorldNames.Check(source);
        WorldNames.Check(target);
        var duplication = new Duplication(source, target, options?.KeepId ?? false);
        _duplications.Enqueue(duplication);
        return duplication.Completion.Task;
    }

    /// <summary>Waits for the background work and closes the world, when the context stops without ending the session.</summary>
    public void Stop()
    {
        CompleteRunning();
        Close();
        _requested?.TrySetCanceled();
        _requested = null;
        while (_duplications.TryDequeue(out Duplication? duplication)) duplication.Completion.TrySetCanceled();
    }

    private static TaskCompletionSource<SavePointResult> NewCompletion() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private void Choose(string name, bool create)
    {
        WorldNames.Check(name);
        if (_sessions.State != SessionState.None) throw new InvalidOperationException($"The world '{name}' cannot be chosen: a world session has started. End it first.");
        _next = (name, create);
    }

    private void OnStarting(WorldSession session)
    {
        if (_next is not { } next) return;
        _next = null;

        // The clocks outlive a session: a world without a saved one starts from 0, not from the clock of the world before.
        // The modules that depend on nSave run after this handler, and may give a new world another clock.
        foreach (DimensionId dimension in _services!.Voxels.Dimensions) _time.SetClock(dimension, 0);
        var opening = new WorldOpening(
            _backends.Active,
            next.Name,
            next.Create,
            _records,
            [.. _services.Voxels.Dimensions],
            [.. _services.Participants.Participants.Where(p => _context.IsModuleActive(p.ModuleId))],
            _services.Modules);

        // A copy that runs may hold the world.
        opening.Handle = _context.Jobs.Schedule(new OpenWorldJob(opening), _duplication?.Handle ?? default, JobPriority.Background);
        _opening = opening;
        session.Loading.AddJob(next.Create ? "create the world" : "open the world", opening.Handle, _ => OnOpened(opening));
    }

    // Runs as the loading task completes: an exception cancels the session, which closes the world.
    private void OnOpened(WorldOpening opening)
    {
        if (opening.Error is { } error)
        {
            throw error is StorageException storage ? new StorageException(storage.Reason, storage.Message, storage) : new InvalidOperationException(error.Message, error);
        }

        if (!opening.IsComplete) throw new InvalidOperationException("The job that opens the world failed.");
        foreach ((DimensionId dimension, DimensionRecord record) in opening.Dimensions) _time.SetClock(dimension, record.Time);
        _services!.Participants.ForgetChanges();
        foreach (LoadedSection section in opening.Sections) section.Apply();
        _world = new OpenWorld(_services, opening);
        _opening = null;
        _world.WakeProvider = _provider!.Wake;
        _provider.Wake();
        if (_context.IsModuleActive(SaveModule.NetworkModuleId)) _identity = NetworkWorldIdentity.Publish(_context, _world.Info.Id);
        _context.Logger.Info($"World '{_world.Info.Name}' ({_world.Info.Id}) is open, at game time {_world.GameTime}.");
        foreach (string problem in opening.Problems) _context.Logger.Error($"In world '{_world.Info.Name}': {problem}");
        foreach (ModuleVersion module in opening.Metadata.Modules)
        {
            if (_services.Modules.Contains(module.Id)) continue;
            _context.Logger.Warning($"World '{_world.Info.Name}' was saved with module '{module.Id}' {module.Version}, which is absent: its data stays in the save, unused, until the module is back.");
        }

        _opened.RemoveAll(static s => !s.IsActive);
        foreach (WorldOpenedSubscription subscription in _opened.ToArray())
        {
            if (!subscription.IsActive || !_context.IsModuleActive(subscription.Module.Module.Id)) continue;
            try
            {
                subscription.Handler(_world.Info);
            }
            catch (Exception exception) when (exception is not (OutOfMemoryException or EngineStopException))
            {
                subscription.Module.ReportFault(exception);
            }
        }

        _world.WarnOfAbsentGenerators();
    }

    // The modules that depend on nSave have ended before it: what they left is what is saved.
    private void OnEnding(WorldSession session)
    {
        CompleteRunning();
        if (_world is null) return;
        _world.IsEnding = true;
        _services!.Participants.Settle();
        _world.Settle();
        if (_requested is null && _saveOnStop && session.EndsForStopRequest)
        {
            _context.Logger.Info($"The server is asked to stop: world '{_world.Info.Name}' is saved a last time.");
            _requested = NewCompletion();
        }

        if (_requested is not null)
        {
            StartPoint();
            CompleteRunning();
        }

        _isEnding = true;
    }

    private void Close()
    {
        if (_opening is { } opening)
        {
            // The opening failed, or the session ended before it did.
            opening.Handle.Complete();
            CloseStorage(opening.Storage);
            _opening = null;
        }

        _isEnding = false;
        _identity?.Dispose();
        _identity = null;
        if (_world is not { } world) return;
        world.StopReading();
        world.Cache.Close();
        CloseStorage(world.Storage);
        world.Unknown.Summarize(_context.Logger, world.Info.Name);
        _world = null;
        _services!.Participants.ForgetChanges();
        _context.Logger.Info($"World '{world.Info.Name}' is closed.");
    }

    private void CloseStorage(IStorageWorld? storage)
    {
        if (storage is not null) _context.Jobs.Schedule(new CloseWorldJob(storage), default(JobHandle), JobPriority.Background).Complete();
    }

    private void OnResidencyChanged(ChunkResidencyChange change)
    {
        if (!change.Grid.IsTerrain) return;
        ChunkTracker chunks = _services!.Chunks;
        if (change.Kind == ChunkResidencyKind.Loaded)
        {
            chunks.OnLoaded(change.Grid, change.Chunk);
            World?.OnTerrainLoaded(change.Grid, change.Chunk);
            return;
        }

        World?.OnTerrainUnloaded(change.Grid, change.Chunk);

        // Once the session ended, what is in memory is dropped, as everything since the last point.
        if (chunks.TryRemove(change.Grid, change.Chunk, out TrackedChunk? tracked, out bool changed)) World?.OnUnloading(change.Grid, change.Chunk, tracked, changed);
    }

    private void StartPoint()
    {
        // Again: the handlers of what just loaded or left memory may have put off other writes.
        _services!.Participants.Settle();
        _saving = _requested;
        _requested = null;
        using (_freeze.Begin()) _point = _world!.Capture();
        if (_point.Error is not null)
        {
            _point.Finish();
            FinishPoint();
            return;
        }

        _point.Handle = _world.Cache.Commit(_point);
    }

    private void FinishPoint()
    {
        SavePointWork point = _point!;
        TaskCompletionSource<SavePointResult> saving = _saving!;
        _point = null;
        _saving = null;
        point.RequireCommitted();
        _world!.Finish(point);
        SavePointResult result = point.ToResult();
        LastPoint = result;
        BytesWritten += result.BytesWritten;
        string name = _world.Info.Name;
        if (result.Succeeded)
        {
            _context.Logger.Info($"World '{name}' is saved at tick {result.Tick}: {result.Chunks} chunks, {result.Grids} grids, {result.Entities} entities, {result.Players} players, {result.Sections} sections, {result.BytesWritten} bytes, in {result.Duration.TotalMilliseconds:F1} ms, of which {result.FreezeDuration.TotalMilliseconds:F1} ms frozen.");
        }
        else
        {
            _context.Logger.Error($"World '{name}' cannot be saved ({(result.Failure == StorageFailure.None ? "error" : result.Failure)}): {result.Message} The last save point is intact, and the next one writes what this one did not.", point.Error);
        }

        saving.TrySetResult(result);
        foreach ((ModuleContext module, Exception exception) in point.Faults) module.ReportFault(exception);
    }

    private void StartDuplication()
    {
        Duplication next = _duplications.Dequeue();
        bool isOpen = _world is not null && string.Equals(_world.Info.Name, next.Source, StringComparison.OrdinalIgnoreCase);
        next.Work = new WorldDuplication(_backends.Active, isOpen ? _world!.Storage : null, next.Source, next.Target, next.KeepId, _records);
        next.Handle = _context.Jobs.Schedule(new DuplicateWorldJob(next.Work), default(JobHandle), JobPriority.Background);
        _duplication = next;
    }

    private void FinishDuplication()
    {
        Duplication done = _duplication!;
        _duplication = null;
        Exception? error = done.Work!.Error;
        if (!done.Work.IsComplete) error ??= new InvalidOperationException("The job that copies the world failed.");
        if (error is not null)
        {
            _context.Logger.Error($"World '{done.Source}' cannot be copied to '{done.Target}': {error.Message}", error);
            done.Completion.TrySetException(error);
            return;
        }

        _context.Logger.Info($"World '{done.Source}' is copied to '{done.Target}'.");
        done.Completion.TrySetResult();
    }

    private void CompleteRunning()
    {
        if (_point is not null)
        {
            _point.Handle.Complete();
            FinishPoint();
        }

        if (_duplication is not null)
        {
            _duplication.Handle.Complete();
            FinishDuplication();
        }
    }

    internal void AtFrameStart()
    {
        if (_point is { Handle.IsCompleted: true }) FinishPoint();
        if (_duplication is { Handle.IsCompleted: true }) FinishDuplication();

        if (_world is not null)
        {
            _services!.Participants.Settle();
            _world.Settle();
        }

        if (_opening is null) _references.Serve(_world?.Ids ?? _unsaved);

        // Between the last tick of the previous frame and the next one: the world is the one that this tick left, paused or not.
        if (_requested is not null && _point is null && _duplication is null && _world is not null) StartPoint();
        if (_duplications.Count > 0 && _requested is null && _point is null && _duplication is null && _opening is null) StartDuplication();
    }

    /// <summary>A copy requested, then running.</summary>
    private sealed class Duplication(string source, string target, bool keepId)
    {
        public string Source { get; } = source;

        public string Target { get; } = target;

        public bool KeepId { get; } = keepId;

        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public WorldDuplication? Work { get; set; }

        public JobHandle Handle { get; set; }
    }

    /// <summary>Follows the background work, and captures the point requested.</summary>
    private sealed class FrameStart(WorldSaves saves) : IPhaseHandler
    {
        public void Run(in PhaseTime time) => saves.AtFrameStart();
    }
}
