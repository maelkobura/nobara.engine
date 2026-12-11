// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Logging;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;

namespace Nobara.Network.Entities;

/// <summary>
/// The replication of entities on a server. Each tick, after the areas of
/// interest followed the players, its tick system reads the marked components
/// that changed, finds which clients see each entity, chooses what to send to
/// each client by priority, writes the snapshots of the clients in jobs, and
/// sends them.
/// </summary>
internal sealed unsafe class ReplicationServer : ITickSystem, IDisposable
{
    /// <summary>The qualified name of the tick system that sends the snapshots.</summary>
    public const string SystemName = "nobara.network.entities.snapshots";

    private readonly ModuleContext _context;
    private readonly Logger _logger;
    private readonly INetwork _network;
    private readonly IEntityWorlds _worlds;
    private readonly SnapshotWire _wire;
    private readonly ComponentType<ReplicatedEntity> _replicated;
    private readonly Func<DimensionId, EntityId, NetworkConnection?> _boundOwner;
    private readonly Func<IReadOnlyList<string>> _definitionIds;
    private readonly Dictionary<string, float> _importance = new(StringComparer.Ordinal);
    private readonly Dictionary<NetworkConnection, ClientView> _views = [];
    private readonly List<ClientView> _viewList = [];
    private readonly List<VisibilityFilterHandle> _filters = [];
    private bool _filtersRemoved;
    private readonly List<InterestArea> _areas = [];
    private readonly HashSet<InterestArea> _boxAreas = [];
    private readonly List<EntityHoldingSubscription> _holdingHandlers = [];
    private readonly List<EntityHolding> _holdings = [];
    private bool _holdingHandlersRemoved;
    private readonly Stack<int> _free = new();
    private readonly Dictionary<EntityWorld, WorldReader> _readers = [];
    private readonly List<WorldReader> _readerList = [];
    private readonly List<IDisposable> _subscriptions = [];
    private readonly Func<EntityWorld, WorldReader> _createReader;
    private readonly double _rate;
    private Dictionary<string, int>? _definitionIndices;
    private ServerEntity?[] _entities = new ServerEntity?[64];
    private ushort[] _generations = new ushort[64];
    private int _nextIndex = 1;
    private byte[] _scratch = new byte[256];
    private LoopAccess? _captureAccess;
    private LoopAccess? _lookupAccess;
    private ulong _tick;

    public ReplicationServer(ModuleContext context, INetwork network, IEntityWorlds worlds, ReplicationRegistry registry, SnapshotWire wire, ComponentType<ReplicatedEntity> replicated, Func<DimensionId, EntityId, NetworkConnection?> boundOwner, Func<IReadOnlyList<string>> definitionIds)
    {
        _context = context;
        _logger = context.Logger;
        _network = network;
        _worlds = worlds;
        Registry = registry;
        _wire = wire;
        _replicated = replicated;
        _boundOwner = boundOwner;
        _definitionIds = definitionIds;
        _createReader = CreateReader;
        _rate = context.Settings.GetInt(NetworkEntitiesSettings.Budget) * 1024.0;
        _subscriptions.Add(network.Subscribe(context, wire.Ack, OnAck));
        _subscriptions.Add(network.SubscribeConnections(context, OnConnectionChanged));
        IWorldSessions sessions = context.Resolve<IWorldSessions>();
        _subscriptions.Add(sessions.SubscribeEnded(context, _ => Clear()));
        _subscriptions.Add(context.Resolve<ITickSchedule>().AddSystem(context, SystemName, TickStages.Late, this, new TickSystemOptions
        {
            // The areas are where the players are at the end of this tick, and the positions those of this tick.
            After = [PlayerEntities.AreasSystem, TransformSystemName],
            Reads = [worlds.Structure, worlds.GetComponent(worlds.WorldTransform).Data, worlds.GetComponent(replicated).Data],
            Side = Side.Server,
        }));
    }

    public ReplicationRegistry Registry { get; }

    /// <summary>Gets the entities replicated now, for the tests.</summary>
    public int Count
    {
        get
        {
            int count = 0;
            for (int i = 1; i < _nextIndex; i++)
            {
                count += _entities[i] is { Alive: true } ? 1 : 0;
            }

            return count;
        }
    }

    /// <summary>Gets the indices of entities in the table, alive or waiting for their destructions to be acknowledged, for the tests.</summary>
    public int TableCount
    {
        get
        {
            int count = 0;
            for (int i = 1; i < _nextIndex; i++)
            {
                count += _entities[i] is null ? 0 : 1;
            }

            return count;
        }
    }

    /// <summary>Declares what the capture of the marked components reads, once every module marked its components.</summary>
    public void Start()
    {
        var reads = new List<JobData> { _worlds.Structure, _worlds.GetComponent(_worlds.WorldTransform).Data, _worlds.GetComponent(_replicated).Data };
        foreach (MarkedComponent marked in Registry.Marked)
        {
            JobData data = _worlds.GetComponent(marked.Component).Data;
            if (!reads.Contains(data))
            {
                reads.Add(data);
            }
        }

        _captureAccess = _context.Jobs.DeclareLoopAccess($"tick system '{SystemName}' reading the marked components", [.. reads], []);

        // A lookup by entity, such as the owner of an entity, may run inside the tick system of another
        // module, which does not know the component of the replication: it declares its own read.
        _lookupAccess = _context.Jobs.DeclareLoopAccess("lookup of a replicated entity", [_worlds.Structure, _worlds.GetComponent(_replicated).Data], []);
    }

    public void SetImportance(string definitionId, float importance)
    {
        ArgumentException.ThrowIfNullOrEmpty(definitionId);
        if (!float.IsFinite(importance) || importance <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(importance), importance, "The importance of a definition is a finite number above 0.");
        }

        _importance[definitionId] = importance;
    }

    public NetworkEntityId Replicate(DimensionId dimension, EntityId entity, EntityDefinition definition, NetworkConnection? owner)
    {
        ArgumentNullException.ThrowIfNull(definition);
        EntityWorld world = RequireReplicable(dimension, entity);
        int definitionIndex = DefinitionIndex(definition.ObjectId);
        return Add(new ServerEntity(default, dimension, world, entity, definitionIndex, _importance.GetValueOrDefault(definition.ObjectId, 1f)), owner);
    }

    public NetworkEntityId Replicate(DimensionId dimension, EntityId entity, EntityFactory factory, ReadOnlySpan<byte> data, NetworkConnection? owner)
    {
        ArgumentNullException.ThrowIfNull(factory);
        if (factory.Index >= Registry.Factories.Count || Registry.Factories[factory.Index] != factory)
        {
            throw new ArgumentException($"The {factory} was not added in this context.", nameof(factory));
        }

        if (data.Length > INetworkEntities.MaxFactoryData)
        {
            throw new ArgumentException($"The data of an entity of a factory is at most {INetworkEntities.MaxFactoryData} bytes, not {data.Length}.", nameof(data));
        }

        EntityWorld world = RequireReplicable(dimension, entity);
        return Add(new ServerEntity(default, dimension, world, entity, -1, 1f) { Factory = factory, FactoryData = data.ToArray() }, owner);
    }

    private EntityWorld RequireReplicable(DimensionId dimension, EntityId entity)
    {
        if (!_worlds.TryGet(dimension, out EntityWorld? world))
        {
            throw new ArgumentException($"The {dimension} has no entity world.", nameof(dimension));
        }

        if (world.IsLocked)
        {
            throw new InvalidOperationException($"{entity} cannot be replicated while a system runs on the entity world of {dimension}: replicate it out of the systems.");
        }

        if (!world.IsAlive(entity))
        {
            throw new ArgumentException($"{entity} is not alive in the entity world of {dimension}.", nameof(entity));
        }

        if (!world.Has(entity, _worlds.WorldTransform.Untyped))
        {
            throw new ArgumentException($"{entity} has no world transform: a replicated entity is somewhere, to be in the areas of interest of the clients.", nameof(entity));
        }

        if (world.Has(entity, _replicated.Untyped))
        {
            throw new ArgumentException($"{entity} is replicated already.", nameof(entity));
        }

        return world;
    }

    private NetworkEntityId Add(ServerEntity added, NetworkConnection? owner)
    {
        EntityWorld world = added.World;
        GetReader(world);
        int index = _free.Count > 0 ? _free.Pop() : _nextIndex++;
        if (index >= _entities.Length)
        {
            Array.Resize(ref _entities, _entities.Length * 2);
            Array.Resize(ref _generations, _generations.Length * 2);
            foreach (ClientView view in _viewList)
            {
                view.Grow(_entities.Length);
            }
        }

        var id = new NetworkEntityId(index, _generations[index]);
        var replicated = new ServerEntity(id, added.Dimension, world, added.Entity, added.Definition, added.Importance)
        {
            Factory = added.Factory,
            FactoryData = added.FactoryData,
            Owner = owner ?? _boundOwner(added.Dimension, added.Entity),
            ExplicitOwner = owner is not null,
        };
        _entities[index] = replicated;
        world.Add(added.Entity, _replicated, new ReplicatedEntity { Id = id });
        return id;
    }

    public bool Unreplicate(DimensionId dimension, EntityId entity)
    {
        if (!TryFind(dimension, entity, out ServerEntity? replicated))
        {
            return false;
        }

        if (replicated.World.IsLocked)
        {
            throw new InvalidOperationException($"{entity} cannot stop being replicated while a system runs on the entity world of {dimension}.");
        }

        replicated.Alive = false;
        replicated.World.Remove(entity, _replicated.Untyped);
        return true;
    }

    public void SetOwner(DimensionId dimension, EntityId entity, NetworkConnection? owner)
    {
        if (!TryFind(dimension, entity, out ServerEntity? replicated))
        {
            throw new ArgumentException($"{entity} of {dimension} is not replicated.", nameof(entity));
        }

        replicated.Owner = owner;
        replicated.ExplicitOwner = owner is not null;
    }

    /// <summary>Gives a replicated entity the player it is linked to, unless its owner was given.</summary>
    public void OnBound(NetworkPlayer player, DimensionId dimension, EntityId entity)
    {
        if (TryFind(dimension, entity, out ServerEntity? replicated) && !replicated.ExplicitOwner)
        {
            replicated.Owner = player.Connection;
        }
    }

    public void SetBounds(DimensionId dimension, EntityId entity, in WorldPosition minimum, in WorldPosition maximum)
    {
        Vector3 size = maximum.RelativeTo(minimum);
        if (!(size.X >= 0 && size.Y >= 0 && size.Z >= 0))
        {
            throw new ArgumentException($"The corner {minimum} of a box is not below its corner {maximum} on every axis.", nameof(maximum));
        }

        ServerEntity replicated = Require(dimension, entity);
        replicated.HasBounds = true;
        replicated.BoundsMinimum = minimum;
        replicated.BoundsMaximum = maximum;
    }

    public void ClearBounds(DimensionId dimension, EntityId entity) => Require(dimension, entity).HasBounds = false;

    public bool TryGetNetworkId(DimensionId dimension, EntityId entity, out NetworkEntityId id)
    {
        bool found = TryFind(dimension, entity, out ServerEntity? replicated);
        id = found ? replicated!.Id : default;
        return found;
    }

    [HotPath]
    public bool TryGetOwner(DimensionId dimension, EntityId entity, [NotNullWhen(true)] out NetworkConnection? owner)
    {
        owner = TryFind(dimension, entity, out ServerEntity? replicated) ? replicated.Owner : null;
        return owner is not null;
    }

    [HotPath]
    public bool IsHeldBy(NetworkConnection client, NetworkEntityId id) => _views.TryGetValue(client, out ClientView? view) && view.Holds(id);

    public VisibilityFilterHandle AddVisibilityFilter(ModuleContext module, VisibilityFilter filter, ReadOnlySpan<JobData> reads)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(filter);

        // A filter may look at the structure of the worlds, such as whether an entity has a component, and at what it declares.
        LoopAccess access = module.Jobs.DeclareLoopAccess($"visibility filter of module '{module.Module.Id}'", [_worlds.Structure, .. reads], []);
        var handle = new VisibilityFilterHandle(module, filter, access, _ => _filtersRemoved = true);
        _filters.Add(handle);
        return handle;
    }

    public EntityHoldingSubscription SubscribeHoldings(ModuleContext module, EntityHoldingHandler handler)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(handler);
        var subscription = new EntityHoldingSubscription(module, handler, _ => _holdingHandlersRemoved = true);
        _holdingHandlers.Add(subscription);
        return subscription;
    }

    /// <summary>Keeps a change of what a client holds, heard once the step that found it is done.</summary>
    [HotPath]
    public void QueueHolding(NetworkConnection client, ServerEntity entity, bool held)
    {
        if (_holdingHandlers.Count > 0)
        {
            _holdings.Add(new EntityHolding(client, entity.Id, entity.Dimension, entity.Entity, held));
        }
    }

    public bool TryGetStatistics(NetworkConnection connection, out EntityReplicationStatistics statistics)
    {
        ArgumentNullException.ThrowIfNull(connection);
        bool found = _views.TryGetValue(connection, out ClientView? view);
        statistics = found ? view!.Statistics : default;
        return found;
    }

    /// <summary>Skips sequence numbers of the snapshots of a client, for the tests of a long rest.</summary>
    internal void SkipSequences(NetworkConnection connection, int count) => _views[connection].SkipSequences(count);

    [HotPath]
    public ServerEntity Get(int index) => _entities[index]!;

    [HotPath]
    public bool TryGet(int index, [NotNullWhen(true)] out ServerEntity? entity)
    {
        entity = (uint)index < (uint)_entities.Length ? _entities[index] : null;
        return entity is not null;
    }

    public void Run(in TickTime time)
    {
        _tick = time.Tick;
        Capture();
        Retire();
        if (_viewList.Count > 0)
        {
            See();
            DispatchHoldings();
            double budget = _rate * time.Delta.TotalSeconds;
            for (int i = 0; i < _viewList.Count; i++)
            {
                ClientView view = _viewList[i];
                view.MaxMessageSize = view.Connection.GetMaxMessageSize(NetworkChannel.Snapshots);
                view.Prepare(_tick, budget);
            }

            _context.Jobs.ScheduleFor(new WriteJob(this), _viewList.Count, 1).Complete();
            Send();
        }

        Free();
    }

    /// <summary>Writes the snapshots of one client; runs in the job of the tick.</summary>
    [HotPath]
    public void Write(int viewIndex)
    {
        ClientView view = _viewList[viewIndex];
        if (view.Area is { } area)
        {
            view.Write(_tick, area.Dimension);
        }
        else
        {
            view.Skip();
        }
    }

    public void Dispose()
    {
        foreach (IDisposable subscription in _subscriptions)
        {
            subscription.Dispose();
        }

        _subscriptions.Clear();
        Clear();
    }

    /// <summary>Reads the marked components that changed since the last tick, and where each entity is.</summary>
    [HotPath]
    private void Capture()
    {
        if (_captureAccess is null)
        {
            return;
        }

        using LoopAccessScope scope = _captureAccess.Enter();
        // The worlds that held a replicated entity; a destroyed world took its entities with it.
        for (int w = _readerList.Count - 1; w >= 0; w--)
        {
            WorldReader reader = _readerList[w];
            EntityWorld world = reader.World;
            if (world.IsDestroyed)
            {
                _readerList.RemoveAt(w);
                _readers.Remove(world);
                continue;
            }

            uint since = reader.Version;
            reader.Version = world.AdvanceChangeVersion();
            foreach (ChunkView block in reader.Query)
            {
                CaptureBlock(block, since);
            }
        }
    }

    [HotPath]
    private void CaptureBlock(in ChunkView block, uint since)
    {
        EntityLayout layout = Registry.GetLayout(block.Archetype);
        ReadOnlySpan<ReplicatedEntity> ids = block.Read(_replicated);
        ReadOnlySpan<WorldTransform> transforms = block.Read(_worlds.WorldTransform);
        ReadOnlySpan<EntityId> entities = block.Entities;
        IReadOnlyList<ComponentReplicator> replicators = Registry.Replicators;
        bool blockChanged = false;
        for (int c = 0; c < layout.Components.Length; c++)
        {
            blockChanged |= block.HasChangedSince(replicators[layout.Components[c]].Marked.Component, since);
        }

        if (_scratch.Length < layout.Size)
        {
            Array.Resize(ref _scratch, layout.Size * 2);
        }

        for (int row = 0; row < block.Count; row++)
        {
            int index = ids[row].Id.Index;
            if (!TryGet(index, out ServerEntity? entity) || entity.Entity != entities[row] || !entity.Alive)
            {
                continue;
            }

            entity.Seen = true;
            entity.Position = transforms[row].Position;
            entity.Cell = AreaCell.Of(entity.Position);
            if (entity.Layout != layout)
            {
                entity.Layout = layout;
                if (entity.State.Length < layout.Size)
                {
                    byte[] state = entity.State;
                    Array.Resize(ref state, layout.Size);
                    entity.State = state;
                }

                CaptureRow(block, row, layout, entity.State);
                entity.ChangeTick = _tick;
                continue;
            }

            if (!blockChanged)
            {
                continue;
            }

            bool rowChanged = false;
            for (int c = 0; c < layout.Components.Length; c++)
            {
                rowChanged |= block.HasChangedSince(replicators[layout.Components[c]].Marked.Component, row, since);
            }

            if (!rowChanged)
            {
                continue;
            }

            // A write that leaves the form on the wire as it was, such as a move smaller than the precision, is no change.
            CaptureRow(block, row, layout, _scratch);
            fixed (byte* current = entity.State)
            fixed (byte* fresh = _scratch)
            {
                bool differs = false;
                for (int c = 0; c < layout.Components.Length && !differs; c++)
                {
                    differs = replicators[layout.Components[c]].HasChanges(current + layout.Offsets[c], fresh + layout.Offsets[c]);
                }

                if (differs)
                {
                    _scratch.AsSpan(0, layout.Size).CopyTo(entity.State);
                    entity.ChangeTick = _tick;
                }
            }
        }
    }

    [HotPath]
    private void CaptureRow(in ChunkView block, int row, EntityLayout layout, byte[] state)
    {
        IReadOnlyList<ComponentReplicator> replicators = Registry.Replicators;
        fixed (byte* destination = state)
        {
            for (int c = 0; c < layout.Components.Length; c++)
            {
                replicators[layout.Components[c]].Capture(block, row, destination + layout.Offsets[c]);
            }
        }
    }

    /// <summary>Stops replicating the entities the capture did not find: destroyed, in a world that is gone, or unmarked.</summary>
    [HotPath]
    private void Retire()
    {
        for (int i = 1; i < _nextIndex; i++)
        {
            ServerEntity? entity = _entities[i];
            if (entity is null)
            {
                continue;
            }

            if (!entity.Seen)
            {
                entity.Alive = false;
            }

            entity.Seen = false;
            if (entity.Owner is { State: not ConnectionState.Connected })
            {
                entity.Owner = null;
                entity.ExplicitOwner = false;
            }
        }
    }

    /// <summary>Finds the clients that see each entity: those whose area holds its cell and whom no filter hides it from, and its owner.</summary>
    [HotPath]
    private void See()
    {
        if (_filtersRemoved)
        {
            // Removed here rather than in Dispose: a filter may remove itself, or another, while the filters run.
            _filtersRemoved = false;
            _filters.RemoveAll(static handle => !handle.IsActive);
        }

        for (int i = 0; i < _viewList.Count; i++)
        {
            ClientView view = _viewList[i];
            view.Area = _network.Areas.TryGet(view.Connection, out InterestArea? area) ? area : null;
            view.BeginVisibility();
        }

        IInterestAreas areas = _network.Areas;
        for (int i = 1; i < _nextIndex; i++)
        {
            ServerEntity? entity = _entities[i];
            if (entity is not { Alive: true } || entity.Layout is null)
            {
                continue;
            }

            if (entity.Owner is { } owner && _views.TryGetValue(owner, out ClientView? ownerView) && ownerView.Area?.Dimension == entity.Dimension)
            {
                ownerView.See(entity, _tick);
            }

            _areas.Clear();
            if (entity.HasBounds)
            {
                FindAreas(entity);
            }
            else
            {
                areas.GetAreas(entity.Dimension, entity.Cell, _areas);
            }

            for (int a = 0; a < _areas.Count; a++)
            {
                NetworkConnection client = _areas[a].Connection;
                if (client == entity.Owner || !_views.TryGetValue(client, out ClientView? view) || view.HasSeen(entity, _tick) || !PassesFilters(client, entity))
                {
                    continue;
                }

                view.See(entity, _tick);
            }
        }

        for (int i = 0; i < _viewList.Count; i++)
        {
            _viewList[i].EndVisibility(_tick);
        }
    }

    /// <summary>
    /// Finds the areas that meet the box of an entity, each once: through the
    /// index of the cells while the box has fewer cells than there are areas,
    /// otherwise by asking each area of the dimension whether it holds the
    /// cell of the box closest to its center, which is in the area when any
    /// cell of the box is.
    /// </summary>
    [HotPath]
    private void FindAreas(ServerEntity entity)
    {
        IInterestAreas areas = _network.Areas;
        AreaCell minimum = AreaCell.Of(entity.BoundsMinimum);
        AreaCell maximum = AreaCell.Of(entity.BoundsMaximum);
        long cells = ((long)maximum.X - minimum.X + 1) * ((long)maximum.Y - minimum.Y + 1) * ((long)maximum.Z - minimum.Z + 1);
        IReadOnlyList<InterestArea> all = areas.Areas;
        if (cells > all.Count)
        {
            for (int i = 0; i < all.Count; i++)
            {
                InterestArea area = all[i];
                AreaCell center = area.Center;
                var closest = new AreaCell(Math.Clamp(center.X, minimum.X, maximum.X), Math.Clamp(center.Y, minimum.Y, maximum.Y), Math.Clamp(center.Z, minimum.Z, maximum.Z));
                if (area.Dimension == entity.Dimension && area.Contains(closest))
                {
                    _areas.Add(area);
                }
            }

            return;
        }

        _boxAreas.Clear();
        for (int x = minimum.X; x <= maximum.X; x++)
        {
            for (int y = minimum.Y; y <= maximum.Y; y++)
            {
                for (int z = minimum.Z; z <= maximum.Z; z++)
                {
                    int start = _areas.Count;
                    areas.GetAreas(entity.Dimension, new AreaCell(x, y, z), _areas);

                    // Keeps each area once: an area that holds several cells of the box is found for each.
                    for (int a = _areas.Count - 1; a >= start; a--)
                    {
                        if (!_boxAreas.Add(_areas[a]))
                        {
                            _areas.RemoveAt(a);
                        }
                    }
                }
            }
        }
    }

    [HotPath]
    private bool PassesFilters(NetworkConnection client, ServerEntity entity)
    {
        for (int f = 0; f < _filters.Count; f++)
        {
            VisibilityFilterHandle handle = _filters[f];
            if (!handle.IsActive)
            {
                continue;
            }

            bool visible;
            try
            {
                using LoopAccessScope scope = handle.Access.Enter();
                visible = handle.Filter(client, entity.Dimension, entity.Entity);
            }
            catch (Exception exception)
            {
                // The entity stays hidden from the client: a filter that fails should not leak what it guards.
                // The policy of the module of the filter applies; stop lets EngineStopException through.
                handle.Module.ReportFault(exception);
                visible = false;
            }

            if (!visible)
            {
                return false;
            }
        }

        return true;
    }

    [HotPath]
    private void Send()
    {
        for (int i = 0; i < _viewList.Count; i++)
        {
            ClientView view = _viewList[i];
            ReadOnlySpan<OutgoingSnapshot> outgoing = view.Outgoing;
            for (int m = 0; m < outgoing.Length; m++)
            {
                _network.Send(view.Connection, _wire.Snapshot, outgoing[m].Buffer.AsSpan(0, outgoing[m].Length));
            }

            if (view.TooLarge is { } tooLarge)
            {
                view.TooLarge = null;
                _logger.Warning($"{tooLarge} is never sent to {view.Connection}: the values of its marked components do not fit in one snapshot.");
            }
        }
    }

    /// <summary>Gives back the indices of the entities that are gone and that no client holds any longer.</summary>
    [HotPath]
    private void Free()
    {
        for (int i = 1; i < _nextIndex; i++)
        {
            ServerEntity? entity = _entities[i];
            if (entity is { Alive: false, Holders: <= 0 })
            {
                _entities[i] = null;
                _generations[i]++;
                _free.Push(i);
            }
        }
    }

    /// <summary>Tells the handlers what the clients came to hold or stopped holding; an exception is charged to the module of its handler.</summary>
    [HotPath]
    private void DispatchHoldings()
    {
        if (_holdingHandlersRemoved)
        {
            _holdingHandlersRemoved = false;
            _holdingHandlers.RemoveAll(static subscription => !subscription.IsActive);
        }

        for (int i = 0; i < _holdings.Count; i++)
        {
            EntityHolding holding = _holdings[i];
            for (int h = 0; h < _holdingHandlers.Count; h++)
            {
                EntityHoldingSubscription subscription = _holdingHandlers[h];
                if (!subscription.IsActive)
                {
                    continue;
                }

                try
                {
                    subscription.Handler(holding);
                }
                catch (Exception exception)
                {
                    subscription.Module.ReportFault(exception);
                }
            }
        }

        _holdings.Clear();
    }

    private ServerEntity Require(DimensionId dimension, EntityId entity) =>
        TryFind(dimension, entity, out ServerEntity? replicated) ? replicated : throw new ArgumentException($"{entity} of {dimension} is not replicated.", nameof(entity));

    [HotPath]
    private bool TryFind(DimensionId dimension, EntityId entity, [NotNullWhen(true)] out ServerEntity? replicated)
    {
        using LoopAccessScope scope = _lookupAccess?.Enter() ?? default;
        replicated = null;
        if (!_worlds.TryGet(dimension, out EntityWorld? world) || !world.IsAlive(entity) || !world.Has(entity, _replicated.Untyped))
        {
            return false;
        }

        return TryGet(world.Read(entity, _replicated).Id.Index, out replicated) && replicated.Entity == entity && replicated.Alive;
    }

    [HotPath]
    private WorldReader GetReader(EntityWorld world)
    {
        if (!_readers.TryGetValue(world, out WorldReader? reader))
        {
            reader = _createReader(world);
        }

        return reader;
    }

    // The rare path of a reader: the first tick of a world.
    private WorldReader CreateReader(EntityWorld world)
    {
        var reader = new WorldReader(world, world.Query(new QueryDescription { All = [_replicated, _worlds.WorldTransform] }));
        _readers.Add(world, reader);
        _readerList.Add(reader);
        return reader;
    }

    private int DefinitionIndex(string objectId)
    {
        if (_definitionIndices is null || !_definitionIndices.ContainsKey(objectId))
        {
            IReadOnlyList<string> ids = _definitionIds();
            _definitionIndices = new Dictionary<string, int>(ids.Count, StringComparer.Ordinal);
            for (int i = 0; i < ids.Count; i++)
            {
                _definitionIndices[ids[i]] = i;
            }
        }

        return _definitionIndices.TryGetValue(objectId, out int index)
            ? index
            : throw new ArgumentException($"The definition '{objectId}' is not in the session index table of the definitions.", nameof(objectId));
    }

    private void OnAck(NetworkConnection sender, in SnapshotAck ack)
    {
        if (_views.TryGetValue(sender, out ClientView? view))
        {
            view.Acknowledge(ack);
            DispatchHoldings();
        }
    }

    private void OnConnectionChanged(NetworkConnection connection)
    {
        if (connection.State == ConnectionState.Connected)
        {
            if (!_views.ContainsKey(connection))
            {
                var view = new ClientView(this, connection);
                view.Grow(_entities.Length);
                _views.Add(connection, view);
                _viewList.Add(view);
            }

            return;
        }

        if (_views.Remove(connection, out ClientView? gone))
        {
            _viewList.Remove(gone);
            gone.Release();
        }
    }

    private void Clear()
    {
        foreach (ClientView view in _viewList)
        {
            view.Release();
        }

        _views.Clear();
        _viewList.Clear();
        _readers.Clear();
        _readerList.Clear();
        Registry.ClearLayouts();
        Array.Clear(_entities);
        _free.Clear();
        _nextIndex = 1;
    }

    /// <summary>The system of nEntity that places the children of entities, which this one runs after.</summary>
    private const string TransformSystemName = "nobara.entity.transforms";

    /// <summary>The query of the replicated entities of one world, and the change version it read up to.</summary>
    private sealed class WorldReader(EntityWorld world, EntityQuery query)
    {
        public EntityWorld World { get; } = world;

        public EntityQuery Query { get; } = query;

        public uint Version { get; set; }
    }

    /// <summary>Writes the snapshots of each client of the tick.</summary>
    [HotPath]
    private readonly struct WriteJob(ReplicationServer server) : IJobFor
    {
        public void Execute(int index) => server.Write(index);
    }
}
