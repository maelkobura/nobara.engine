// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Event;

namespace Nobara.Network;

/// <summary>
/// The only place where nNetwork uses the event bus, its optional dependency:
/// it emits <see cref="PlayerDisconnected"/> synchronously, when it has handlers.
/// </summary>
[UsesOptionalDependency("nobara.event")]
internal sealed class EventNotifications
{
    private readonly IEventBus _bus;

    private EventNotifications(IEventBus bus)
    {
        _bus = bus;
    }

    /// <summary>Connects to the bus of the context. Call it only when the event module is active.</summary>
    /// <returns>The emitter, or <see langword="null"/> when the bus is absent.</returns>
    public static Action<NetworkPlayer, DisconnectReason>? Create(ModuleContext context) =>
        context.TryResolve(out IEventBus? bus) ? new EventNotifications(bus).PlayerLeft : null;

    private void PlayerLeft(NetworkPlayer player, DisconnectReason reason)
    {
        if (_bus.HasSubscribers<PlayerDisconnected>())
        {
            var e = new PlayerDisconnected(player.Identity, player.Connection.Id, reason);
            _bus.Emit(ref e);
        }
    }
}
