// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Logging;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;

namespace Nobara.Network.Entities;

/// <summary>
/// The replication of entities on a client. It reads the snapshots in the
/// phase <c>Input</c>, creates, updates, and destroys the entities of the
/// world of their dimension, keeps the states the server may take as
/// baselines, and acknowledges each snapshot once read. Each tick, its tick
/// system places the entities the client does not own at their interpolated
/// transform, some time in the past.
/// </summary>
internal sealed unsafe class ReplicationClient : ITickSystem, IDisposable
{
    /// <summary>The qualified name of the tick system that interpolates the entities.</summary>
    public const string SystemName = "nobara.network.entities.interpolation";

    private readonly ModuleContext _context;
    private readonly Logger _logger;
    private readonly INetwork _network;
    private readonly IEntityWorlds _worlds;
    private readonly ReplicationRegistry _registry;
    private readonly SnapshotWire _wire;
    private readonly ComponentType<ReplicatedEntity> _replicated;
    private readonly SessionTableRegistration _definitionsTable;
    private readonly SessionTableRegistration _componentsTable;
    private readonly SessionTableRegistration _factoriesTable;
    private readonly byte[] _factoryData = new byte[INetworkEntities.MaxFactoryData];
    private readonly Func<IReadOnlyList<string>> _definitionIds;
    private readonly ReceivedSnapshot[] _slots = new ReceivedSnapshot[SnapshotWire.HistorySize];
    private readonly List<IDisposable> _subscriptions = [];
    private readonly int[] _components = new int[ReplicationRegistry.MaxMarked];
    private EntityDefinition?[] _definitions = [];
    private ClientEntity[] _entities = new ClientEntity[64];
    private byte[] _state = new byte[256];
    private EntityWorld? _world;
    private int _ownedHint;
    private DimensionId _dimension;
    private int _count;
    private bool _hasSequence;
    private ushort _latest;
    private ulong _previous;
    private bool _ackPending;
    private bool _hasEstimate;
    private double _estimate;
    private EntityReceiveStatistics _statistics;
    private bool _warnedNoWorld;
    private bool _warnedFactory;
    private LoopAccess? _lookupAccess;

    public ReplicationClient(ModuleContext context, INetwork network, IEntityWorlds worlds, ReplicationRegistry registry, SnapshotWire wire, ComponentType<ReplicatedEntity> replicated, SessionTableRegistration definitionsTable, SessionTableRegistration componentsTable, SessionTableRegistration factoriesTable, Func<IReadOnlyList<string>> definitionIds)
    {
        _context = context;
        _logger = context.Logger;
        _network = network;
        _worlds = worlds;
        _registry = registry;
        _wire = wire;
        _replicated = replicated;
        _definitionsTable = definitionsTable;
        _componentsTable = componentsTable;
        _factoriesTable = factoriesTable;
        _definitionIds = definitionIds;
        InterpolationDelay = TimeSpan.FromMilliseconds(context.Settings.GetInt(NetworkEntitiesSettings.InterpolationDelay));
        for (int i = 0; i < _slots.Length; i++)
        {
            _slots[i] = new ReceivedSnapshot();
        }

        _subscriptions.Add(network.Subscribe(context, wire.Snapshot, OnSnapshot));
        _subscriptions.Add(network.SubscribeConnections(context, OnConnectionChanged));
        IWorldSessions sessions = context.Resolve<IWorldSessions>();
        _subscriptions.Add(sessions.SubscribeEnded(context, _ => Reset(destroy: false)));
        _subscriptions.Add(context.Resolve<ITickSchedule>().AddSystem(context, SystemName, TickStages.Intents, this, new TickSystemOptions
        {
            // Before the physics, whose kinematic bodies follow the transforms.
            Reads = [worlds.Structure, worlds.GetComponent(replicated).Data],
            Writes = [worlds.GetComponent(worlds.WorldTransform).Data],
            Side = Side.Client,
        }));
    }

    public TimeSpan InterpolationDelay { get; set; }

    /// <summary>Gets the tick of the server at which the last run placed the entities the client does not own; 0 before the first snapshot.</summary>
    public double InterpolationTick { get; private set; }

    public EntityReceiveStatistics Statistics => _statistics with { Entities = _count };

    [HotPath]
    public bool TryGetEntity(NetworkEntityId id, out EntityId entity)
    {
        if ((uint)id.Index < (uint)_entities.Length && _entities[id.Index] is { Exists: true } held && held.Generation == id.Generation && _world is { IsDestroyed: false } world && world.IsAlive(held.Local))
        {
            entity = held.Local;
            return true;
        }

        entity = default;
        return false;
    }

    [HotPath]
    public bool TryGetEntity(NetworkEntityId id, [NotNullWhen(true)] out EntityWorld? world, out EntityId entity)
    {
        if (TryGetEntity(id, out entity))
        {
            world = _world!;
            return true;
        }

        world = null;
        return false;
    }

    /// <summary>Declares the read of the lookups, once every component is registered.</summary>
    public void Start()
    {
        // A lookup by entity may run inside the tick system of another module, which does not know the
        // component of the replication: it declares its own read.
        _lookupAccess = _context.Jobs.DeclareLoopAccess("lookup of a replicated entity", [_worlds.Structure, _worlds.GetComponent(_replicated).Data], []);
    }

    public bool TryGetNetworkId(DimensionId dimension, EntityId entity, out NetworkEntityId id)
    {
        using LoopAccessScope scope = _lookupAccess?.Enter() ?? default;
        if (_worlds.TryGet(dimension, out EntityWorld? world) && world.IsAlive(entity) && world.Has(entity, _replicated.Untyped))
        {
            id = world.Read(entity, _replicated).Id;
            return true;
        }

        id = default;
        return false;
    }

    /// <summary>Sends the acknowledgment of the snapshots of this frame; runs after the receipt of the frame.</summary>
    [HotPath]
    public void Update()
    {
        if (!_ackPending || _network.Connections.Count == 0)
        {
            return;
        }

        _ackPending = false;
        _network.Send(_network.Connections[0], _wire.Ack, new SnapshotAck { Latest = _latest, Previous = _previous });
    }

    /// <summary>Places the entities the client does not own at their interpolated transform.</summary>
    public void Run(in TickTime time)
    {
        if (!_hasEstimate || _world is not { IsDestroyed: false } world)
        {
            return;
        }

        _estimate += 1;
        double tickSeconds = time.Delta.TotalSeconds;
        double renderTick = _estimate - (tickSeconds > 0 ? InterpolationDelay.TotalSeconds / tickSeconds : 0);
        InterpolationTick = Math.Max(renderTick, 0);
        double maxExtrapolation = tickSeconds > 0 ? MaxExtrapolation.TotalSeconds / tickSeconds : 0;
        ComponentType<WorldTransform> transform = _worlds.WorldTransform;
        bool extrapolated = false;
        for (int i = 1; i < _entities.Length; i++)
        {
            ref ClientEntity entity = ref _entities[i];
            if (!entity.Exists || entity.Owned || entity.SampleCount == 0 || !world.IsAlive(entity.Local) || !world.Has(entity.Local, transform.Untyped))
            {
                continue;
            }

            WorldTransform value = Sample(ref entity, renderTick, maxExtrapolation, ref extrapolated);
            ref WorldTransform current = ref world.Write(entity.Local, transform);
            current = value;
        }

        if (extrapolated)
        {
            _statistics = _statistics with { ExtrapolatedTicks = _statistics.ExtrapolatedTicks + 1 };
        }
    }

    /// <summary>Finds the entity the local player owns that holds a component: the first one, from the one found last time.</summary>
    /// <returns><see langword="false"/> when no owned entity holds it.</returns>
    [HotPath]
    public bool TryGetOwned(ComponentType component, [NotNullWhen(true)] out EntityWorld? world, out EntityId entity)
    {
        world = _world;
        if (world is { IsDestroyed: false })
        {
            int count = _entities.Length;
            for (int step = 0; step < count; step++)
            {
                int index = (_ownedHint + step) % count;
                ref ClientEntity held = ref _entities[index];
                if (held.Exists && held.Owned && world.IsAlive(held.Local) && world.Has(held.Local, component))
                {
                    _ownedHint = index;
                    entity = held.Local;
                    return true;
                }
            }
        }

        world = null;
        entity = default;
        return false;
    }

    /// <summary>Sets whether a prediction places an entity the local player owns, so that the snapshots no longer write its transform.</summary>
    /// <returns><see langword="false"/> when the entity is not a replicated entity the local player owns.</returns>
    [HotPath]
    public bool SetPredicted(EntityWorld world, EntityId entity, bool predicted)
    {
        if (world != _world || !world.IsAlive(entity) || !world.Has(entity, _replicated.Untyped))
        {
            return false;
        }

        NetworkEntityId id = world.Read(entity, _replicated).Id;
        if ((uint)id.Index >= (uint)_entities.Length)
        {
            return false;
        }

        ref ClientEntity held = ref _entities[id.Index];
        if (!held.Exists || held.Generation != id.Generation || held.Local != entity || !held.Owned)
        {
            return false;
        }

        held.Predicted = predicted;
        return true;
    }

    public void Dispose()
    {
        foreach (IDisposable subscription in _subscriptions)
        {
            subscription.Dispose();
        }

        _subscriptions.Clear();
    }

    /// <summary>Gets the transform of an entity at a tick, between its two states around it, or a little beyond the newest.</summary>
    [HotPath]
    private WorldTransform Sample(ref ClientEntity entity, double tick, double maxExtrapolation, ref bool extrapolated)
    {
        int count = entity.SampleCount;
        TransformSample[] samples = entity.Samples!;
        ref TransformSample newest = ref samples[(entity.SampleStart + count - 1) % ClientEntity.SampleCapacity];
        if (tick >= newest.Tick)
        {
            // Beyond the newest state: hold it, unless the entity was in the newest snapshot read, so it was
            // moving when the snapshots stopped coming; then it goes on at its last velocity for a short, bounded
            // time. An entity left out of a later snapshot has not changed: it stays where it is.
            if (count < 2 || !_hasSequence || entity.LastSequence != _latest)
            {
                return newest.Transform;
            }

            ref TransformSample before = ref samples[(entity.SampleStart + count - 2) % ClientEntity.SampleCapacity];
            double span = newest.Tick - before.Tick;
            double ahead = Math.Min(tick - newest.Tick, maxExtrapolation);
            if (span <= 0 || ahead <= 0)
            {
                return newest.Transform;
            }

            extrapolated = true;
            System.Numerics.Vector3 step = newest.Transform.Position.RelativeTo(before.Transform.Position) / (float)span;
            return newest.Transform with { Position = newest.Transform.Position.Offset(step * (float)ahead) };
        }

        for (int i = count - 2; i >= 0; i--)
        {
            ref TransformSample from = ref samples[(entity.SampleStart + i) % ClientEntity.SampleCapacity];
            if (tick >= from.Tick)
            {
                ref TransformSample to = ref samples[(entity.SampleStart + i + 1) % ClientEntity.SampleCapacity];
                float amount = (float)((tick - from.Tick) / (to.Tick - from.Tick));
                return WorldTransform.Interpolate(from.Transform, to.Transform, amount);
            }
        }

        // Older than every state: the oldest.
        return samples[entity.SampleStart].Transform;
    }

    private void OnSnapshot(NetworkConnection sender, ReadOnlySpan<byte> payload)
    {
        _statistics = _statistics with { SnapshotBytes = _statistics.SnapshotBytes + payload.Length };
        if (!Read(sender, payload))
        {
            _statistics = _statistics with { Rejected = _statistics.Rejected + 1 };
            return;
        }

        _statistics = _statistics with { Snapshots = _statistics.Snapshots + 1 };
    }

    /// <summary>Reads a snapshot and applies it.</summary>
    /// <returns><see langword="false"/> when the snapshot could not be read, or has no world: it is not acknowledged.</returns>
    /// <remarks>Allocation-free once the entities are created; a creation allocates.</remarks>
    private bool Read(NetworkConnection connection, ReadOnlySpan<byte> payload)
    {
        var reader = new BitReader(payload);
        ushort sequence = reader.ReadUInt16();
        ulong tick = reader.ReadVarUInt64();
        var dimension = new DimensionId(reader.ReadVarUInt32());
        if (reader.HasError)
        {
            return false;
        }

        if (_hasSequence && !SnapshotWire.IsNewer(sequence, _latest))
        {
            // Older than one read already: the channel drops these, a forged one is ignored.
            return false;
        }

        if (!_worlds.TryGet(dimension, out EntityWorld? world))
        {
            WarnNoWorld(dimension);
            return false;
        }

        if (world != _world || dimension != _dimension)
        {
            // Another dimension, or the world of the session was created again: the entities held are gone.
            Reset(destroy: true);
            _world = world;
            _dimension = dimension;
        }

        UpdateEstimate(tick);
        ReceivedSnapshot slot = _slots[sequence % SnapshotWire.HistorySize];
        slot.Reset(sequence);
        int destroys = (int)reader.ReadVarUInt32();
        for (int i = 0; i < destroys && !reader.HasError; i++)
        {
            int index = (int)reader.ReadVarUInt32();
            ushort generation = reader.ReadUInt16();
            if (!reader.HasError && (uint)index < (uint)_entities.Length && _entities[index].Exists && _entities[index].Generation == generation)
            {
                Forget(index, destroy: true);
            }
        }

        int count = (int)reader.ReadVarUInt32();
        for (int i = 0; i < count && !reader.HasError; i++)
        {
            if (!ReadEntity(ref reader, connection, world, slot, sequence, tick))
            {
                return false;
            }
        }

        if (reader.HasError)
        {
            return false;
        }

        slot.Valid = true;
        Acknowledge(sequence);
        return true;
    }

    private bool ReadEntity(ref BitReader reader, NetworkConnection connection, EntityWorld world, ReceivedSnapshot slot, ushort sequence, ulong tick)
    {
        int index = (int)reader.ReadVarUInt32();
        bool creation = reader.ReadBool();
        if (reader.HasError || index <= 0 || index > MaxIndex)
        {
            return false;
        }

        if (index >= _entities.Length)
        {
            if (!creation)
            {
                // An update of an entity the client never held.
                return false;
            }

            Grow(index + 1);
        }

        IReadOnlyList<ComponentReplicator> replicators = _registry.Replicators;
        ref ClientEntity entity = ref _entities[index];
        if (creation)
        {
            ushort generation = reader.ReadUInt16();
            bool fromFactory = reader.ReadBool();
            int definition = -1;
            EntityFactory? factory = null;
            int dataLength = 0;
            if (fromFactory)
            {
                int serverFactory = (int)reader.ReadVarUInt32();
                dataLength = (int)reader.ReadVarUInt32();
                if (reader.HasError || dataLength > _factoryData.Length)
                {
                    return false;
                }

                for (int i = 0; i < dataLength; i++)
                {
                    _factoryData[i] = reader.ReadByte();
                }

                int localFactory = _factoriesTable.GetTable(connection)?.ToLocal(serverFactory) ?? -1;
                if (localFactory < 0 || localFactory >= _registry.Factories.Count)
                {
                    WarnUnknownFactory();
                    return false;
                }

                factory = _registry.Factories[localFactory];
            }
            else
            {
                definition = (int)reader.ReadVarUInt32();
            }

            bool owned = reader.ReadBool();
            int count = (int)reader.ReadVarUInt32();
            if (reader.HasError || count > _components.Length)
            {
                return false;
            }

            SessionTable? table = _componentsTable.GetTable(connection);
            for (int c = 0; c < count; c++)
            {
                int local = table?.ToLocal((int)reader.ReadVarUInt32()) ?? -1;
                if (local < 0 || local >= replicators.Count)
                {
                    return false;
                }

                _components[c] = local;
            }

            if (entity.Exists && entity.Generation != generation)
            {
                Forget(index, destroy: true);
            }

            if (!entity.Exists)
            {
                EntityId created;
                if (factory is not null)
                {
                    if (!TryCreate(factory, world, _factoryData.AsSpan(0, dataLength), out created))
                    {
                        return false;
                    }
                }
                else
                {
                    EntityDefinition? found = FindDefinition(connection, definition);
                    if (found is null)
                    {
                        return false;
                    }

                    created = world.Instantiate(found);
                }

                // The buffers of an earlier entity of the index serve again.
                TransformSample[]? samples = entity.Samples;
                int[]? stateOffsets = entity.StateOffsets;
                ushort[]? stateSequences = entity.StateSequences;
                entity = default;
                entity.Exists = true;
                entity.Generation = generation;
                entity.Local = created;
                entity.Factory = factory;
                entity.Samples = samples ?? new TransformSample[ClientEntity.SampleCapacity];
                entity.StateOffsets = stateOffsets ?? new int[SnapshotWire.HistorySize];
                entity.StateSequences = stateSequences ?? new ushort[SnapshotWire.HistorySize];
                entity.StateOffsets.AsSpan().Fill(-1);
                world.Add(entity.Local, _replicated, new ReplicatedEntity { Id = new NetworkEntityId(index, generation), OwnedLocally = owned });
                _count++;
                _statistics = _statistics with { Created = _statistics.Created + 1 };
            }
            else
            {
                RemoveDropped(world, ref entity, count);
                world.Write(entity.Local, _replicated).OwnedLocally = owned;
            }

            entity.Owned = owned;
            entity.Predicted &= owned;
            SetLayout(ref entity, count);
            if (!ReadValues(ref reader, ref entity, null))
            {
                return false;
            }
        }
        else
        {
            if (!entity.Exists)
            {
                // The server sends an update only once the creation was acknowledged: the snapshot is not for this client.
                return false;
            }

            int distance = (int)reader.ReadVarUInt32();
            byte* baseline = null;
            if (distance != 0)
            {
                ushort baseSequence = (ushort)(sequence - distance);
                int key = baseSequence % SnapshotWire.HistorySize;
                ReceivedSnapshot baseSlot = _slots[key];
                if (distance >= SnapshotWire.HistorySize || !baseSlot.Valid || baseSlot.Sequence != baseSequence || entity.StateSequences![key] != baseSequence || entity.StateOffsets![key] < 0)
                {
                    return false;
                }

                fixed (byte* arena = baseSlot.Arena)
                {
                    // The arena of the baseline does not move while this snapshot is read: only the slot of the snapshot grows.
                    baseline = arena + entity.StateOffsets[key];
                    if (!ReadValues(ref reader, ref entity, baseline))
                    {
                        return false;
                    }
                }
            }
            else if (!ReadValues(ref reader, ref entity, null))
            {
                return false;
            }
        }

        entity.LastSequence = sequence;

        // The state read becomes a baseline the server may take, once this snapshot is acknowledged.
        int offset = slot.Keep(_state.AsSpan(0, entity.Size));
        int slotKey = sequence % SnapshotWire.HistorySize;
        entity.StateOffsets![slotKey] = offset;
        entity.StateSequences![slotKey] = sequence;
        Apply(world, ref entity, tick);
        return true;
    }

    /// <summary>Reads the values of an entity into the scratch state: in full, or each changed one from the baseline.</summary>
    [HotPath]
    private bool ReadValues(ref BitReader reader, ref ClientEntity entity, byte* baseline)
    {
        if (_state.Length < entity.Size)
        {
            Array.Resize(ref _state, entity.Size * 2);
        }

        IReadOnlyList<ComponentReplicator> replicators = _registry.Replicators;
        entity.ChangedMask = 0;
        fixed (byte* state = _state)
        {
            for (int c = 0; c < entity.Layout!.Length; c++)
            {
                ComponentReplicator replicator = replicators[entity.Layout[c]];
                byte* value = state + entity.Offsets![c];
                if (entity.IsCreation)
                {
                    if (!replicator.Read(ref reader, value))
                    {
                        return false;
                    }

                    entity.ChangedMask |= 1UL << c;
                    continue;
                }

                bool changed = reader.ReadBool();
                if (!changed)
                {
                    if (baseline is null)
                    {
                        return false;
                    }

                    Buffer.MemoryCopy(baseline + entity.Offsets[c], value, replicator.WireSize, replicator.WireSize);
                    continue;
                }

                bool read = baseline is not null && replicator.Marked.Mode == ReplicationMode.Delta
                    ? replicator.ReadDelta(ref reader, baseline + entity.Offsets[c], value)
                    : replicator.Read(ref reader, value);
                if (!read)
                {
                    return false;
                }

                entity.ChangedMask |= 1UL << c;
            }
        }

        entity.IsCreation = false;
        return !reader.HasError;
    }

    /// <summary>Applies the values read to the entity; the transform of an entity the client does not own joins its states to interpolate.</summary>
    [HotPath]
    private void Apply(EntityWorld world, ref ClientEntity entity, ulong tick)
    {
        IReadOnlyList<ComponentReplicator> replicators = _registry.Replicators;
        fixed (byte* state = _state)
        {
            for (int c = 0; c < entity.Layout!.Length; c++)
            {
                int component = entity.Layout[c];
                byte* value = state + entity.Offsets![c];
                if (_registry.IsTransform(component) && entity.Predicted)
                {
                    // A prediction places the entity: the transform the server sends is in the past of the client.
                    continue;
                }

                if (_registry.IsTransform(component) && !entity.Owned)
                {
                    // The newest state joins the states to interpolate, changed or not: it says where the entity is at that tick.
                    AddSample(ref entity, tick, _registry.ReadTransform(component, value), world);
                    continue;
                }

                if ((entity.ChangedMask & (1UL << c)) != 0)
                {
                    replicators[component].Apply(world, entity.Local, value);
                }
            }
        }
    }

    [HotPath]
    private void AddSample(ref ClientEntity entity, ulong tick, in WorldTransform transform, EntityWorld world)
    {
        if (entity.SampleCount > 0)
        {
            ref TransformSample last = ref entity.Samples![(entity.SampleStart + entity.SampleCount - 1) % ClientEntity.SampleCapacity];
            if (tick <= last.Tick)
            {
                last.Transform = transform;
                return;
            }
        }
        else
        {
            // The first state places the entity at once, so that it does not show at the origin of its definition.
            // An entity of a factory may come without a transform.
            if (world.Has(entity.Local, _worlds.WorldTransform.Untyped))
            {
                world.Set(entity.Local, _worlds.WorldTransform, transform);
            }
            else
            {
                world.Add(entity.Local, _worlds.WorldTransform, transform);
            }
        }

        if (entity.SampleCount == ClientEntity.SampleCapacity)
        {
            entity.SampleStart = (entity.SampleStart + 1) % ClientEntity.SampleCapacity;
            entity.SampleCount--;
        }

        entity.Samples![(entity.SampleStart + entity.SampleCount) % ClientEntity.SampleCapacity] = new TransformSample(tick, transform);
        entity.SampleCount++;
    }

    /// <summary>Sets the marked components the client holds of an entity, and where their forms sit in its state.</summary>
    [HotPath]
    private void SetLayout(ref ClientEntity entity, int count)
    {
        IReadOnlyList<ComponentReplicator> replicators = _registry.Replicators;
        if (entity.Layout is null || entity.Layout.Length != count)
        {
            int[] layout = entity.Layout ?? [];
            int[] offsets = entity.Offsets ?? [];
            Array.Resize(ref layout, count);
            Array.Resize(ref offsets, count);
            entity.Layout = layout;
            entity.Offsets = offsets;
        }

        int size = 0;
        for (int c = 0; c < count; c++)
        {
            entity.Layout[c] = _components[c];
            entity.Offsets![c] = size;
            size += (replicators[_components[c]].WireSize + 7) & ~7;
        }

        entity.Size = Math.Max(size, 8);
        entity.IsCreation = true;
    }

    /// <summary>Removes from an entity held the marked components the server no longer sends.</summary>
    [HotPath]
    private void RemoveDropped(EntityWorld world, ref ClientEntity entity, int count)
    {
        if (entity.Layout is null)
        {
            return;
        }

        for (int c = 0; c < entity.Layout.Length; c++)
        {
            bool kept = false;
            for (int n = 0; n < count && !kept; n++)
            {
                kept = _components[n] == entity.Layout[c];
            }

            // The transform only changes form: the entity keeps it.
            if (!kept && !_registry.IsTransform(entity.Layout[c]))
            {
                _registry.Replicators[entity.Layout[c]].Remove(world, entity.Local);
            }
        }
    }

    [HotPath]
    private void Acknowledge(ushort sequence)
    {
        if (!_hasSequence)
        {
            _hasSequence = true;
            _latest = sequence;
            _previous = 0;
        }
        else
        {
            int shift = SnapshotWire.Distance(_latest, sequence);
            _previous = shift switch
            {
                > 64 => 0,
                64 => 1UL << 63,
                _ => (_previous << shift) | (1UL << (shift - 1)),
            };

            _latest = sequence;
        }

        _ackPending = true;
    }

    [HotPath]
    private void UpdateEstimate(ulong tick)
    {
        if (!_hasEstimate || Math.Abs(tick - _estimate) > EstimateSnap)
        {
            _hasEstimate = true;
            _estimate = tick;
            return;
        }

        // The tick system moves the estimate by one tick each tick; the snapshots pull it gently toward the server.
        _estimate += (tick - _estimate) * EstimateGain;
    }

    // Not on the hot path: a destruction through a factory runs the code of its module.
    private void Forget(int index, bool destroy)
    {
        ref ClientEntity entity = ref _entities[index];
        if (destroy && _world is { IsDestroyed: false } world)
        {
            if (entity.Factory is { } factory)
            {
                DestroyThrough(factory, world, entity.Local);
            }
            else if (world.IsAlive(entity.Local))
            {
                world.Destroy(entity.Local);
            }
        }

        entity.Factory = null;

        entity.Exists = false;
        entity.SampleCount = 0;
        entity.SampleStart = 0;
        _count--;
        if (destroy)
        {
            _statistics = _statistics with { Destroyed = _statistics.Destroyed + 1 };
        }
    }

    /// <summary>Creates an entity through its factory; an exception is charged to the module of the factory.</summary>
    private bool TryCreate(EntityFactory factory, EntityWorld world, ReadOnlySpan<byte> data, out EntityId entity)
    {
        bool created;
        try
        {
            created = factory.Implementation.TryCreate(_dimension, world, data, out entity);
        }
        catch (Exception exception)
        {
            factory.Module.ReportFault(exception);
            entity = default;
            return false;
        }

        if (created && !world.IsAlive(entity))
        {
            _logger.Warning($"The {factory} of module '{factory.ModuleId}' said it created {entity}, which is not alive: the snapshot is dropped.");
            return false;
        }

        return created;
    }

    private void DestroyThrough(EntityFactory factory, EntityWorld world, EntityId entity)
    {
        try
        {
            factory.Implementation.Destroy(_dimension, world, entity);
        }
        catch (Exception exception)
        {
            factory.Module.ReportFault(exception);
        }

        // Whatever the factory did, the client no longer holds the entity: it goes.
        if (world.IsAlive(entity))
        {
            world.Destroy(entity);
        }
    }

    private void WarnUnknownFactory()
    {
        if (!_warnedFactory)
        {
            _warnedFactory = true;
            _logger.Warning("The server creates entities through a factory this client did not add: their snapshots are dropped.");
        }
    }

    private EntityDefinition? FindDefinition(NetworkConnection connection, int serverIndex)
    {
        int local = _definitionsTable.GetTable(connection)?.ToLocal(serverIndex) ?? -1;
        if (local < 0)
        {
            return null;
        }

        if (local >= _definitions.Length)
        {
            Array.Resize(ref _definitions, _definitionIds().Count);
        }

        if ((uint)local >= (uint)_definitions.Length)
        {
            return null;
        }

        return _definitions[local] ??= _worlds.GetDefinition(_definitionIds()[local]);
    }

    private void Grow(int capacity)
    {
        int size = Math.Max(capacity, _entities.Length * 2);
        Array.Resize(ref _entities, size);
    }

    private void WarnNoWorld(DimensionId dimension)
    {
        if (!_warnedNoWorld)
        {
            _warnedNoWorld = true;
            _logger.Warning($"The server sends the entities of {dimension}, which has no entity world on this client: they are dropped until a world exists.");
        }
    }

    private void OnConnectionChanged(NetworkConnection connection)
    {
        if (connection.State != ConnectionState.Connected)
        {
            Reset(destroy: true);
        }
    }

    /// <summary>Forgets every entity held and every snapshot: a new connection, dimension, or world session.</summary>
    private void Reset(bool destroy)
    {
        for (int i = 1; i < _entities.Length; i++)
        {
            if (_entities[i].Exists)
            {
                Forget(i, destroy);
            }
        }

        foreach (ReceivedSnapshot slot in _slots)
        {
            slot.Valid = false;
        }

        _count = 0;
        _world = null;
        _hasSequence = false;
        _ackPending = false;
        _hasEstimate = false;
        InterpolationTick = 0;
        _definitions = [];
        _warnedNoWorld = false;
    }

    /// <summary>The largest index a client accepts, to bound its tables.</summary>
    private const int MaxIndex = 1 << 20;

    /// <summary>How far ahead of the newest state an entity goes on, when snapshots were lost.</summary>
    private static readonly TimeSpan MaxExtrapolation = TimeSpan.FromMilliseconds(200);

    /// <summary>How much of the distance to the tick of a snapshot the estimate of the tick of the server covers at each snapshot.</summary>
    private const double EstimateGain = 0.1;

    /// <summary>A distance in ticks beyond which the estimate jumps to the tick of the snapshot.</summary>
    private const double EstimateSnap = 8;

    /// <summary>A state of the transform at a tick of the server.</summary>
    [HotPath]
    private record struct TransformSample(ulong Tick, WorldTransform Transform);

    /// <summary>What the client holds of a replicated entity.</summary>
    private struct ClientEntity
    {
        public const int SampleCapacity = 16;

        public bool Exists;
        public bool Owned;
        public bool Predicted;
        public bool IsCreation;
        public ushort Generation;
        public ushort LastSequence;
        public EntityId Local;
        public EntityFactory? Factory;
        public int[]? Layout;
        public int[]? Offsets;
        public int Size;
        public ulong ChangedMask;
        public TransformSample[]? Samples;

        // Where the state of the entity read in each snapshot of the history sits in its arena, and that snapshot.
        public int[]? StateOffsets;
        public ushort[]? StateSequences;
        public int SampleStart;
        public int SampleCount;
    }
}

/// <summary>A snapshot read by a client, and the states of its entities, kept as baselines.</summary>
internal sealed class ReceivedSnapshot
{
    public ushort Sequence { get; private set; }

    public bool Valid { get; set; }

    public byte[] Arena { get; private set; } = new byte[1024];

    public int Length { get; private set; }

    [HotPath]
    public void Reset(ushort sequence)
    {
        Sequence = sequence;
        Valid = false;
        Length = 0;
    }

    [HotPath]
    public int Keep(ReadOnlySpan<byte> state)
    {
        if (Length + state.Length > Arena.Length)
        {
            byte[] arena = Arena;
            Array.Resize(ref arena, Math.Max(Arena.Length * 2, Length + state.Length));
            Arena = arena;
        }

        int offset = Length;
        state.CopyTo(Arena.AsSpan(offset));
        Length += state.Length;
        return offset;
    }
}
