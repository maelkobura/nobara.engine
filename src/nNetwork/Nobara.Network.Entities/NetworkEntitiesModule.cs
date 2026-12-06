// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Context;
using Nobara.Core;
using Nobara.Entity;
using Nobara.Event;

[assembly: ModuleEntry(typeof(Nobara.Network.Entities.NetworkEntitiesModule))]

namespace Nobara.Network.Entities;

/// <summary>
/// The entry of the extension that links players to entities. It publishes
/// <see cref="IPlayerEntities"/> and registers the session index table of the
/// entity definitions.
/// </summary>
public sealed class NetworkEntitiesModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.network.entities";

    private readonly Holder _holder = new();

    /// <inheritdoc/>
    public void Register(ModuleContext context) => context.Publish<IPlayerEntities>(_holder);

    /// <inheritdoc/>
    public void Initialize(ModuleContext context)
    {
        var entities = new PlayerEntities(context, context.Resolve<INetwork>(), context.Resolve<IEntityWorlds>(), context.Resolve<IWorldSessions>(), context.Resolve<Game.ITickSchedule>());
        if (context.Side == Side.Server && context.IsModuleActive("nobara.event"))
        {
            entities.Releasing = EventNotifications.Create(context);
        }

        _holder.Inner = entities;
    }

    /// <inheritdoc/>
    public void Release(ModuleContext context) => _holder.Inner?.Dispose();

    /// <summary>The published service, filled once the extension initializes; internal for the tests, which run its tick system.</summary>
    internal sealed class Holder : IPlayerEntities
    {
        public PlayerEntities? Inner { get; set; }

        public int KeptCount => Get().KeptCount;

        public SessionTableRegistration Definitions => Get().Definitions;

        public void Bind(NetworkPlayer player, Game.DimensionId dimension, EntityId entity) => Get().Bind(player, dimension, entity);

        public bool TryGetEntity(NetworkPlayer player, out Game.DimensionId dimension, out EntityId entity) => Get().TryGetEntity(player, out dimension, out entity);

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
