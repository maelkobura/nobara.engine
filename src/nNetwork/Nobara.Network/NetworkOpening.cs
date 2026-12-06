// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Network;

/// <summary>Where a request to open an integrated server to the network is.</summary>
public enum NetworkOpeningState
{
    /// <summary>The request is sent; the server has not answered yet.</summary>
    Pending,

    /// <summary>The server listens on the network: other players can join.</summary>
    Opened,

    /// <summary>The server could not listen, or the connection closed before it answered.</summary>
    Failed,
}

/// <summary>
/// A request of a client to open the integrated server of its process to the
/// network, returned by <see cref="INetwork.OpenToNetwork"/>. A state keeps it
/// and reads it in its <c>Update</c>.
/// </summary>
public sealed class NetworkOpening
{
    internal NetworkOpening(NetworkConnection connection)
    {
        Connection = connection;
    }

    /// <summary>Gets where the request is.</summary>
    public NetworkOpeningState State { get; private set; }

    /// <summary>Gets the address where the server listens, such as <c>0.0.0.0:24600</c>, once <see cref="State"/> is <see cref="NetworkOpeningState.Opened"/>; otherwise <see langword="null"/>.</summary>
    public string? Address { get; private set; }

    /// <summary>Gets why the request failed, such as a port taken by another program, once <see cref="State"/> is <see cref="NetworkOpeningState.Failed"/>; otherwise <see langword="null"/>.</summary>
    public string? Failure { get; private set; }

    internal NetworkConnection Connection { get; }

    internal void Open(string address)
    {
        State = NetworkOpeningState.Opened;
        Address = address;
    }

    internal void Fail(string reason)
    {
        State = NetworkOpeningState.Failed;
        Failure = reason;
    }
}
