// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Network;

/// <summary>Why a connection closed.</summary>
/// <remarks>Declared in the contract assembly of nNetwork, so that its events carry it.</remarks>
public enum DisconnectReason
{
    /// <summary>This side closed it: <c>INetwork.Disconnect</c>, <c>INetwork.Stop</c>, or the end of the world session of a server.</summary>
    Closed,

    /// <summary>The other side closed it.</summary>
    ClosedByPeer,

    /// <summary>Nothing arrived from the peer for longer than <c>network.timeout</c>.</summary>
    Timeout,

    /// <summary>The connection could not be made: no server answered.</summary>
    ConnectionFailed,

    /// <summary>The transport of the server refused the connection, for example because it is full.</summary>
    Rejected,

    /// <summary>The server closed it because the client sent too many rejected messages.</summary>
    TooManyRejectedMessages,

    /// <summary>The transport failed, for example a network that became unreachable.</summary>
    TransportError,

    /// <summary>One side refused the connection during the handshake; <c>NetworkConnection.Refusal</c> says why.</summary>
    Refused,

    /// <summary>The server closed it because the same player connected again, from another connection.</summary>
    Replaced,
}
