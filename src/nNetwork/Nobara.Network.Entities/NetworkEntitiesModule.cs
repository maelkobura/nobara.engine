// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Loop;
using Nobara.Entity;
using Nobara.Event;

[assembly: ModuleEntry(typeof(Nobara.Network.Entities.NetworkEntitiesModule))]

namespace Nobara.Network.Entities;

/// <summary>
/// The entry of the extension that links players to entities and replicates
/// entities. It publishes <see cref="IPlayerEntities"/> and
/// <see cref="INetworkEntities"/>, registers the session index tables of the
/// entity definitions and of the marked components, and marks the world
/// transform of nEntity.
/// </summary>
public sealed class NetworkEntitiesModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.network.entities";

    private readonly Holder _holder = new();
    private readonly NetworkEntities _replication = new();
    private readonly List<IDisposable> _subscriptions = [];
    private ReplicationRegistry? _registry;
    private LoopSubscription? _update;

    /// <summary>Gets the replication, for the tests.</summary>
    internal NetworkEntities Replication => _replication;

    /// <inheritdoc/>
    public void Register(ModuleContext context)
    {
        context.Publish<IPlayerEntities>(_holder);
        context.Publish<INetworkEntities>(_replication);
        if (context.Side == Side.Client)
        {
            // After the receipt of the snapshots of the frame, which nNetwork subscribed before.
            var update = new AckUpdate(_replication);
            _update = context.Loop.FindPhase(NetworkModule.ReceivePhase) is not null
                ? context.Loop.Subscribe(NetworkModule.ReceivePhase, update)
                : context.Loop.SubscribeFrameStart(update);
        }
    }

    /// <inheritdoc/>
    public void Initialize(ModuleContext context)
    {
        INetwork network = context.Resolve<INetwork>();
        IEntityWorlds worlds = context.Resolve<IEntityWorlds>();
        var entities = new PlayerEntities(context, network, worlds, context.Resolve<IWorldSessions>(), context.Resolve<Game.ITickSchedule>());
        if (context.Side == Side.Server && context.IsModuleActive("nobara.event"))
        {
            entities.Releasing = EventNotifications.Create(context);
        }

        _holder.Inner = entities;

        var registry = new ReplicationRegistry(worlds);
        _registry = registry;
        ComponentType<ReplicatedEntity> replicated = worlds.RegisterComponent<ReplicatedEntity>(context, INetworkEntities.ReplicatedName);
        registry.MarkTransform(context);
        SessionTableRegistration components = network.SessionTables.Register(context, INetworkEntities.ComponentsTable, registry.ComponentNames);
        _subscriptions.Add(components);
        SessionTableRegistration factories = network.SessionTables.Register(context, INetworkEntities.FactoriesTable, registry.FactoryNames);
        _subscriptions.Add(factories);
        var wire = new SnapshotWire(network);
        ReplicationServer? server = null;
        ReplicationClient? client = null;
        if (context.Side == Side.Server)
        {
            server = new ReplicationServer(context, network, worlds, registry, wire, replicated, entities.FindOwner, entities.DefinitionIds);
            entities.Bound = server.OnBound;
        }
        else
        {
            client = new ReplicationClient(context, network, worlds, registry, wire, replicated, entities.Definitions, components, factories, entities.DefinitionIds);
            _subscriptions.Add(BotSnapshots.Register(context, network, wire));
        }

        _replication.Attach(registry, replicated, server, client);
        _replication.Inputs = new InputLinker(network, worlds, entities, () => _replication.Client, replicated);
    }

    /// <inheritdoc/>
    public void Start(ModuleContext context)
    {
        // Every module that marks components initialized: the marked components are known for the life of the context.
        _registry!.Closed = true;
        _replication.Server?.Start();
        _replication.Client?.Start();
    }

    /// <inheritdoc/>
    public void Release(ModuleContext context)
    {
        _update?.Dispose();
        _update = null;
        _replication.Server?.Dispose();
        _replication.Client?.Dispose();
        foreach (IDisposable subscription in _subscriptions)
        {
            subscription.Dispose();
        }

        _subscriptions.Clear();
        _holder.Inner?.Dispose();
    }

    /// <summary>Sends the acknowledgments of a client once a frame, after the receipt of its snapshots.</summary>
    private sealed class AckUpdate(NetworkEntities replication) : IPhaseHandler
    {
        public void Run(in PhaseTime time) => replication.Client?.Update();
    }

    /// <summary>The published service, filled once the extension initializes; internal for the tests, which run its tick system.</summary>
    internal sealed class Holder : IPlayerEntities
    {
        public PlayerEntities? Inner { get; set; }

        public int KeptCount => Get().KeptCount;

        public SessionTableRegistration Definitions => Get().Definitions;

        public void Bind(NetworkPlayer player, Game.DimensionId dimension, EntityId entity) => Get().Bind(player, dimension, entity);

        [HotPath]
        public bool TryGetEntity(NetworkPlayer player, out Game.DimensionId dimension, out EntityId entity) => Get().TryGetEntity(player, out dimension, out entity);

        public void GetLinks(List<PlayerEntityLink> links) => Get().GetLinks(links);

        public IDisposable SubscribeRemoving(ModuleContext module, Action<PlayerEntityLink> handler) => Get().SubscribeRemoving(module, handler);

        [HotPath]
        private PlayerEntities Get() => Inner ?? throw new InvalidOperationException("The extension that links players to entities has not initialized yet.");
    }
}

/// <summary>The only place where the extension uses the event bus, its optional dependency.</summary>
[UsesOptionalDependency("nobara.event")]
internal sealed class EventNotifications
{
    private readonly IEventBus _bus;

    private EventNotifications(IEventBus bus)
    {
        _bus = bus;
    }

    /// <summary>Connects to the bus of the context. Call it only when the event module is active.</summary>
    /// <returns>What emits the event and tells whether a handler keeps the entity, or <see langword="null"/>.</returns>
    public static Func<PlayerEntityReleasing, bool>? Create(ModuleContext context) =>
        context.TryResolve(out IEventBus? bus) ? new EventNotifications(bus).Emit : null;

    private bool Emit(PlayerEntityReleasing e)
    {
        if (!_bus.HasSubscribers<PlayerEntityReleasing>())
        {
            return false;
        }

        _bus.Emit(ref e);
        return e.KeepEntity;
    }
}
