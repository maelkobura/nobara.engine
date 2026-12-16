// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;

namespace Nobara.Network.Entities;

/// <summary>The published replication of entities: the marked components on both sides, and the server or the client.</summary>
internal sealed class NetworkEntities : INetworkEntities
{
    private ReplicationRegistry? _registry;
    private ComponentType<ReplicatedEntity> _replicated;

    public ReplicationServer? Server { get; private set; }

    public ReplicationClient? Client { get; private set; }

    public ComponentType<ReplicatedEntity> Replicated => Ready()._replicated;

    public IReadOnlyList<MarkedComponent> MarkedComponents => Registry.Marked;

    public TimeSpan InterpolationDelay
    {
        get => Client?.InterpolationDelay ?? TimeSpan.Zero;
        set
        {
            if (value < TimeSpan.Zero || value > TimeSpan.FromSeconds(1))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "The interpolation delay is from 0 to one second.");
            }

            if (Client is not null)
            {
                Client.InterpolationDelay = value;
            }
        }
    }

    public double InterpolationTick => Client?.InterpolationTick ?? 0;

    private ReplicationRegistry Registry => _registry ?? throw NotReady();

    /// <summary>Gets or sets what links the inputs to a component.</summary>
    public InputLinker? Inputs { get; set; }

    public bool HasInputRules { [HotPath] get => Inputs is { HasRules: true }; }

    public InputLink LinkInputs<TInput>(ModuleContext module, InputType<TInput> type, ComponentType<TInput> component, IInputRules<TInput>? rules = null, ReadOnlySpan<JobData> ruleReads = default, ReadOnlySpan<JobData> ruleWrites = default)
        where TInput : unmanaged, INetSerializable<TInput> =>
        (Inputs ?? throw NotReady()).Link(module, type, component, rules, ruleReads, ruleWrites);

    public bool TryGetOwned(ComponentType component, [NotNullWhen(true)] out EntityWorld? world, out EntityId entity)
    {
        if (Client is { } client)
        {
            return client.TryGetOwned(component, out world, out entity);
        }

        world = null;
        entity = default;
        return false;
    }

    public bool SetPredicted(EntityWorld world, EntityId entity, bool predicted)
    {
        ArgumentNullException.ThrowIfNull(world);
        return Client is { } client && client.SetPredicted(world, entity, predicted);
    }

    public bool ReplayInput(EntityWorld world, EntityId entity, ulong tick, in TickTime time)
    {
        ArgumentNullException.ThrowIfNull(world);
        return Client is not null && Inputs is { } inputs && inputs.ReplayInput(world, entity, tick, time);
    }

    public void Attach(ReplicationRegistry registry, ComponentType<ReplicatedEntity> replicated, ReplicationServer? server, ReplicationClient? client)
    {
        _registry = registry;
        _replicated = replicated;
        Server = server;
        Client = client;
    }

    public MarkedComponent Mark<T>(ModuleContext module, ComponentType<T> component, ComponentReplication? replication = null)
        where T : unmanaged, INetSerializable<T> =>
        Registry.Mark(module, component, replication);

    public MarkedComponent Mark<T, TWire>(ModuleContext module, ComponentType<T> component, ComponentReplication? replication = null)
        where T : unmanaged
        where TWire : unmanaged, IWireForm<T, TWire>, INetSerializable<TWire> =>
        Registry.Mark<T, TWire>(module, component, replication);

    public void MarkPreciseTransform(ModuleContext module, ComponentType marker) => Registry.MarkPreciseTransform(module, marker);

    public void SetImportance(string definitionId, float importance) => RequireServer().SetImportance(definitionId, importance);

    public NetworkEntityId Replicate(DimensionId dimension, EntityId entity, EntityDefinition definition, NetworkConnection? owner = null) =>
        RequireServer().Replicate(dimension, entity, definition, owner);

    public EntityFactory AddFactory(ModuleContext module, string name, IReplicatedEntityFactory factory) => Registry.AddFactory(module, name, factory);

    public NetworkEntityId Replicate(DimensionId dimension, EntityId entity, EntityFactory factory, ReadOnlySpan<byte> data, NetworkConnection? owner = null) =>
        RequireServer().Replicate(dimension, entity, factory, data, owner);

    public bool Unreplicate(DimensionId dimension, EntityId entity) => RequireServer().Unreplicate(dimension, entity);

    public void SetOwner(DimensionId dimension, EntityId entity, NetworkConnection? owner) => RequireServer().SetOwner(dimension, entity, owner);

    public void SetBounds(DimensionId dimension, EntityId entity, in WorldPosition minimum, in WorldPosition maximum) =>
        RequireServer().SetBounds(dimension, entity, minimum, maximum);

    public void ClearBounds(DimensionId dimension, EntityId entity) => RequireServer().ClearBounds(dimension, entity);

    public bool TryGetNetworkId(DimensionId dimension, EntityId entity, out NetworkEntityId id)
    {
        if (Server is not null)
        {
            return Server.TryGetNetworkId(dimension, entity, out id);
        }

        if (Client is not null)
        {
            return Client.TryGetNetworkId(dimension, entity, out id);
        }

        id = default;
        return false;
    }

    public bool TryGetEntity(NetworkEntityId id, out EntityId entity)
    {
        if (Client is not null)
        {
            return Client.TryGetEntity(id, out entity);
        }

        entity = default;
        return false;
    }

    public bool TryGetEntity(NetworkEntityId id, [NotNullWhen(true)] out EntityWorld? world, out EntityId entity)
    {
        if (Client is not null)
        {
            return Client.TryGetEntity(id, out world, out entity);
        }

        world = null;
        entity = default;
        return false;
    }

    public bool TryGetOwner(DimensionId dimension, EntityId entity, [NotNullWhen(true)] out NetworkConnection? owner)
    {
        if (Server is not null)
        {
            return Server.TryGetOwner(dimension, entity, out owner);
        }

        owner = null;
        return false;
    }

    public bool IsHeldBy(NetworkConnection client, NetworkEntityId id) => Server is not null && Server.IsHeldBy(client, id);

    public VisibilityFilterHandle AddVisibilityFilter(ModuleContext module, VisibilityFilter filter, ReadOnlySpan<JobData> reads = default) =>
        RequireServer().AddVisibilityFilter(module, filter, reads);

    public EntityHoldingSubscription SubscribeHoldings(ModuleContext module, EntityHoldingHandler handler) => RequireServer().SubscribeHoldings(module, handler);

    public bool TryGetStatistics(NetworkConnection connection, out EntityReplicationStatistics statistics)
    {
        if (Server is not null)
        {
            return Server.TryGetStatistics(connection, out statistics);
        }

        statistics = default;
        return false;
    }

    public bool TryGetReceiveStatistics(out EntityReceiveStatistics statistics)
    {
        statistics = Client?.Statistics ?? default;
        return Client is not null;
    }

    private static InvalidOperationException NotReady() => new("The replication of entities has not initialized yet.");

    private NetworkEntities Ready() => _registry is null ? throw NotReady() : this;

    private ReplicationServer RequireServer() =>
        Server ?? (_registry is null ? throw NotReady() : throw new InvalidOperationException("Entities are replicated by a server: this context is a client."));
}

/// <summary>The configuration keys of nNetwork.Entities.</summary>
public static class NetworkEntitiesSettings
{
    /// <summary>
    /// The budget of the snapshots of entities a server sends to each client,
    /// in KiB per second, 64 by default, from 1 to 65,536. Scope
    /// <c>distribution</c>, server only.
    /// </summary>
    public const string Budget = "networkentities.budget";

    /// <summary>
    /// How far in the past a client shows the entities it does not own, in
    /// milliseconds, 100 by default (three ticks at 30 Hz), from 0 to 1,000.
    /// Scope <c>distribution</c>, client only.
    /// </summary>
    public const string InterpolationDelay = "networkentities.interpolationDelay";
}
