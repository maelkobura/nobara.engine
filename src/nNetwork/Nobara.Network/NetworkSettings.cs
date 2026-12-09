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
    /// at initialization.
    /// </summary>
    public const string Timeout = "network.timeout";

    /// <summary>
    /// The number of rejected messages after which a server closes the
    /// connection that sent them, 20 by default, refilled by one each
    /// second; 0 never closes. Scope <c>distribution</c>, server only; read
    /// at initialization.
    /// </summary>
    public const string RejectionLimit = "network.rejectionLimit";

    /// <summary>
    /// Whether connections are encrypted, <see langword="true"/> by default.
    /// Scope <c>distribution</c>, so a player cannot turn it off; client and
    /// server must agree. Read at initialization.
    /// </summary>
    public const string Encryption = "network.encryption";

    /// <summary>The time, in milliseconds, that each step of the handshake may take, 10 000 by default. Scope <c>distribution</c>; read at initialization.</summary>
    public const string HandshakeTimeout = "network.handshakeTimeout";

    /// <summary>
    /// The file of the identity key of a server, relative to the configuration
    /// folder; empty for <c>network-identity.pem</c> there. Scope
    /// <c>user</c>, server only; read when a transport that encrypts starts
    /// listening.
    /// </summary>
    public const string IdentityKey = "network.identityKey";

    /// <summary>
    /// How many cells beyond the view of an area of interest a cell stays in
    /// it before it leaves, along the radius and the height, 1 by default,
    /// from 0 to 8: a player who walks back and forth over the edge of a cell
    /// does not make cells leave and enter again. Scope <c>distribution</c>,
    /// server only; read at initialization.
    /// </summary>
    public const string AreaMargin = "network.areaMargin";

    /// <summary>The name a client declares to a server without an authentication module, <c>Player</c> by default. Scope <c>user</c>, client only; read at initialization.</summary>
    public const string PlayerName = "network.playerName";

    /// <summary>
    /// How many inputs a client sends in each packet, the newest and those of
    /// the ticks before it that the server has not acknowledged, from 1 to 32;
    /// 5 by default. More survive more loss, for more bytes. Scope
    /// <c>distribution</c>, client only; read at initialization.
    /// </summary>
    public const string InputRedundancy = "network.inputRedundancy";

    /// <summary>
    /// How many ticks ahead of the server the queue of inputs of a client
    /// holds, from 4 to 128; 16 by default. An input further ahead is
    /// dropped. Scope <c>distribution</c>, server only; read at initialization.
    /// </summary>
    public const string InputQueue = "network.inputQueue";

    /// <summary>
    /// How many ticks before their tick the inputs of a client aim to reach
    /// the server, from 1 to 16; 2 by default. The clock of the client keeps
    /// this margin over half the round trip: more absorbs more jitter, for
    /// more latency of the actions of the player. Scope <c>distribution</c>,
    /// client only; read at initialization.
    /// </summary>
    public const string InputLead = "network.inputLead";
}
