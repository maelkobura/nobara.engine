// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Network;

/// <summary>The names of the configuration keys of nNetwork.</summary>
public static class NetworkSettings
{
    /// <summary>
    /// The address the UDP transport of a server listens on; empty for every
    /// interface, IPv4 and IPv6. Scope <c>user</c>, server only; read by
    /// <see cref="INetwork.Listen()"/>.
    /// </summary>
    public const string Address = "network.address";

    /// <summary>The UDP port a server listens on, 24600 by default. Scope <c>user</c>, server only; read by <see cref="INetwork.Listen()"/>.</summary>
    public const string Port = "network.port";

    /// <summary>The most connections a server accepts on each transport, 256 by default. Scope <c>user</c>, server only; read when a transport starts listening.</summary>
    public const string MaxConnections = "network.maxConnections";

    /// <summary>
    /// The time, in milliseconds, after which a connection that receives
    /// nothing is closed, 10 000 by default. Scope <c>distribution</c>; read
    /// when a transport starts.
    /// </summary>
    public const string Timeout = "network.timeout";

    /// <summary>
    /// The number of rejected messages after which a server closes the
    /// connection that sent them, 20 by default, refilled by one each
    /// second; 0 never closes. Scope <c>distribution</c>, server only; read
    /// at initialization.
    /// </summary>
    public const string RejectionLimit = "network.rejectionLimit";
}
