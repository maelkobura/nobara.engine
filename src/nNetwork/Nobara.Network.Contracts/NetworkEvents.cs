// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Network;

// The events nNetwork emits on the event bus, in its contract assembly: a
// module listens to them without depending on nNetwork. They do not depend on
// the bus: a module that listens to them depends on it.

/// <summary>
/// A player who had entered the world left a server: they disconnected, the
/// server closed their connection, or it timed out. Emitted on the server,
/// once the connection is closed.
/// </summary>
/// <param name="Player">Who left.</param>
/// <param name="ConnectionId">The number of the closed connection, <c>NetworkConnection.Id</c>.</param>
/// <param name="Reason">Why the connection closed.</param>
public readonly record struct PlayerDisconnected(PlayerIdentity Player, int ConnectionId, DisconnectReason Reason);
