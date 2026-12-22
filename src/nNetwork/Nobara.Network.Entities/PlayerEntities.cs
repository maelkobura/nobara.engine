// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;

namespace Nobara.Network.Entities;

/// <summary>
/// The links between players and entities of one context. On a server, its
/// tick system moves the area of interest of each linked player to their entity.
/// </summary>
internal sealed class PlayerEntities : IPlayerEntities, ITickSystem, IDisposable
{
    /// <summary>The qualified name of the tick system that moves the areas of interest with the entities.</summary>
    public const string AreasSystem = "nobara.network.entities.areas";

    private readonly ModuleContext _context;
    private readonly Logger _logger;
    private readonly INetwork _network;
    private readonly IEntityWorlds _worlds;
    private readonly bool _isServer;
    private readonly Dictionary<NetworkPlayer, (DimensionId Dimension, EntityId Entity)> _bound = [];
    private readonly Dictionary<Guid, PlayerEntityLink> _kept = [];
    private readonly List<IDisposable> _subscriptions = [];
    private readonly List<RemovingSubscription> _removing = [];

    /// <summary>The linked players of the running tick, copied so that a handler of the areas may link or release players.</summary>
    private readonly List<NetworkPlayer> _ticking = [];

    public PlayerEntities(ModuleContext context, INetwork network, IEntityWorlds worlds, IWorldSessions sessions, ITickSchedule schedule)
    {
        _context = context;
        _logger = context.Logger;
        _network = network;
        _worlds = worlds;
        _isServer = context.Side == Side.Server;
        Definitions = network.SessionTables.Register(context, IPlayerEntities.DefinitionsTable, ReadDefinitions);
        _subscriptions.Add(Definitions);
        _subscriptions.Add(schedule.AddSystem(context, AreasSystem, TickStages.Late, this, new TickSystemOptions
        {
            // The positions are those of this tick, children of other entities included.
            After = [TransformSystemName],
            Reads = [worlds.Structure, worlds.GetComponent(worlds.WorldTransform).Data],
            Side = Side.Server,
        }));
        if (_isServer)
        {
            _subscriptions.Add(network.SubscribeConnections(context, OnConnectionChanged));
            _subscriptions.Add(sessions.SubscribeEnded(context, _ => Clear()));
            _subscriptions.Add(sessions.RegisterWorldStateCounter(context, "player entities", () => _bound.Count + _kept.Count));
        }
    }

    /// <summary>Gets or sets what hears that a player is linked to an entity: the replication, which gives the entity its owner.</summary>
    public Action<NetworkPlayer, DimensionId, EntityId>? Bound { get; set; }

    /// <summary>Gets or sets what emits <see cref="PlayerEntityReleasing"/>, when the event bus is present.</summary>
    public Func<PlayerEntityReleasing, bool>? Releasing { get; set; }

    public int KeptCount => _kept.Count;

    public SessionTableRegistration Definitions { get; }

    public void Bind(NetworkPlayer player, DimensionId dimension, EntityId entity)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (!_isServer)
        {
            throw new InvalidOperationException("Players are linked to entities on the server only.");
        }

        if (player.Connection.State != ConnectionState.Connected)
        {
            throw new InvalidOperationException($"{player} cannot be linked to an entity: its connection is {player.Connection.State}.");
        }

        _bound[player] = (dimension, entity);
        Bound?.Invoke(player, dimension, entity);
    }

    /// <summary>Gets the connection of the player linked to an entity, if any.</summary>
    public NetworkConnection? FindOwner(DimensionId dimension, EntityId entity)
    {
        foreach (KeyValuePair<NetworkPlayer, (DimensionId Dimension, EntityId Entity)> link in _bound)
        {
            if (link.Value.Dimension == dimension && link.Value.Entity == entity)
            {
                return link.Key.Connection;
            }
        }

        return null;
    }

    /// <summary>Gets the identifiers of the entity definitions, in the order of the session index table.</summary>
    public IReadOnlyList<string> DefinitionIds() => ReadDefinitions();

    [HotPath]
    public bool TryGetEntity(NetworkPlayer player, out DimensionId dimension, out EntityId entity)
    {
        ArgumentNullException.ThrowIfNull(player);
        bool found = _bound.TryGetValue(player, out (DimensionId Dimension, EntityId Entity) link);
        dimension = link.Dimension;
        entity = link.Entity;
        return found;
    }

    public void GetLinks(List<PlayerEntityLink> links)
    {
        ArgumentNullException.ThrowIfNull(links);
        foreach ((NetworkPlayer player, (DimensionId dimension, EntityId entity)) in _bound)
        {
            links.Add(new PlayerEntityLink(player.Identity, dimension, entity, IsKept: false));
        }

        links.AddRange(_kept.Values);
    }

    public IDisposable SubscribeRemoving(ModuleContext module, Action<PlayerEntityLink> handler)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(handler);
        var subscription = new RemovingSubscription(_removing, module, handler);
        _removing.Add(subscription);
        return subscription;
    }

    /// <summary>Moves the area of interest of each linked player to the position of their entity.</summary>
    /// <param name="time">The tick that runs.</param>
    /// <remarks>An entity that is gone, has no world transform, or whose world is gone leaves the area where it is.</remarks>
    public void Run(in TickTime time)
    {
        if (_bound.Count == 0)
        {
            return;
        }

        _ticking.Clear();
        foreach (NetworkPlayer player in _bound.Keys)
        {
            _ticking.Add(player);
        }

        IInterestAreas areas = _network.Areas;
        ComponentType<WorldTransform> transform = _worlds.WorldTransform;
        for (int i = 0; i < _ticking.Count; i++)
        {
            NetworkPlayer player = _ticking[i];

            // A handler of an earlier move may have released or linked the player again.
            if (!_bound.TryGetValue(player, out (DimensionId Dimension, EntityId Entity) link)
                || !areas.TryGet(player.Connection, out InterestArea? area)
                || !_worlds.TryGet(link.Dimension, out EntityWorld? world)
                || !world.IsAlive(link.Entity)
                || !world.Has(link.Entity, transform.Untyped))
            {
                continue;
            }

            area.MoveTo(link.Dimension, world.Read(link.Entity, transform).Position);
        }

        _ticking.Clear();
    }

    public void Dispose()
    {
        foreach (IDisposable subscription in _subscriptions)
        {
            subscription.Dispose();
        }
    }

    private IReadOnlyList<string> ReadDefinitions()
    {
        IReadOnlyList<Core.Resources.ResourceData> definitions = _context.Resources.GetData(EntityResourceType);
        string[] identifiers = new string[definitions.Count];
        for (int i = 0; i < identifiers.Length; i++)
        {
            identifiers[i] = definitions[i].ObjectId;
        }

        return identifiers;
    }

    private void OnConnectionChanged(NetworkConnection connection)
    {
        if (connection.Player is not { } player)
        {
            return;
        }

        if (connection.State == ConnectionState.Connected)
        {
            // The handlers of modules that depend on this extension run after this one: they see the entity taken back.
            if (_kept.Remove(player.Identity.Uuid, out PlayerEntityLink kept))
            {
                _bound[player] = (kept.Dimension, kept.Entity);
                _logger.Info($"{player} takes back {kept.Entity} in {kept.Dimension}.");
            }

            return;
        }

        if (!_bound.Remove(player, out (DimensionId Dimension, EntityId Entity) link))
        {
            return;
        }

        if (connection.DisconnectReason == DisconnectReason.Replaced)
        {
            // The same player is connected again: the new connection takes the entity once it enters the world.
            _kept[player.Identity.Uuid] = new PlayerEntityLink(player.Identity, link.Dimension, link.Entity, IsKept: true);
            return;
        }

        var e = new PlayerEntityReleasing(player.Identity, link.Dimension, link.Entity, connection.DisconnectReason ?? DisconnectReason.Closed);
        bool keep = Releasing?.Invoke(e) ?? false;
        if (keep)
        {
            _kept[player.Identity.Uuid] = new PlayerEntityLink(player.Identity, link.Dimension, link.Entity, IsKept: true);
            _logger.Info($"{player} left; a module keeps {link.Entity} in {link.Dimension} until they come back.");
            return;
        }

        if (_worlds.TryGet(link.Dimension, out EntityWorld? world) && world.IsAlive(link.Entity))
        {
            RaiseRemoving(new PlayerEntityLink(player.Identity, link.Dimension, link.Entity, IsKept: false));
            if (world.IsAlive(link.Entity))
            {
                // The entity goes with its player: nothing killed it.
                world.AnnounceUnloading(link.Entity);
                world.Destroy(link.Entity);
            }
        }
    }

    private void RaiseRemoving(in PlayerEntityLink link)
    {
        foreach (RemovingSubscription subscription in _removing.ToArray())
        {
            if (subscription.IsDisposed || !subscription.Module.IsModuleActive(subscription.Module.Module.Id))
            {
                continue;
            }

            try
            {
                subscription.Handler(link);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                subscription.Module.ReportFault(exception);
            }
        }
    }

    private void Clear()
    {
        _bound.Clear();
        _kept.Clear();
    }

    /// <summary>A handler of the removal of entities.</summary>
    private sealed class RemovingSubscription(List<RemovingSubscription> list, ModuleContext module, Action<PlayerEntityLink> handler) : IDisposable
    {
        public ModuleContext Module { get; } = module;

        public Action<PlayerEntityLink> Handler { get; } = handler;

        public bool IsDisposed { get; private set; }

        public void Dispose()
        {
            IsDisposed = true;
            list.Remove(this);
        }
    }

    /// <summary>The system of nEntity that places the children of entities, which this one runs after.</summary>
    private const string TransformSystemName = "nobara.entity.transforms";

    /// <summary>The type of the resources of entity definitions.</summary>
    private const string EntityResourceType = "entity";
}
