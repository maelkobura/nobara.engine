// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Network;

/// <summary>
/// Where transports register. A transport extension resolves it with
/// <c>context.Resolve&lt;INetworkTransports&gt;()</c> during its
/// initialization and registers its transport there. nNetwork registers its
/// UDP transport itself, under <see cref="UdpName"/>.
/// </summary>
public interface INetworkTransports
{
    /// <summary>The name of the UDP transport of nNetwork: <c>udp</c>.</summary>
    const string UdpName = "udp";

    /// <summary>Gets the names of the registered transports, in the order they registered.</summary>
    IReadOnlyList<string> Names { get; }

    /// <summary>Registers a transport of this context.</summary>
    /// <param name="module">The module of the transport.</param>
    /// <param name="transport">The transport. Its module keeps it and disposes it when it is released; nNetwork stops it when nNetwork stops.</param>
    /// <remarks>There is no handle: the transport stays registered for the life of the context, as a published service does.</remarks>
    /// <exception cref="InvalidOperationException">A transport of the same name is registered.</exception>
    void Register(ModuleContext module, NetworkTransport transport);
}

/// <summary>
/// A way to carry packets between a client and a server: UDP in nNetwork,
/// memory or a relay in an extension. nNetwork builds connections, messages,
/// and everything above them on this class, which knows nothing of messages.
/// </summary>
/// <remarks>
/// <para>
/// A transport carries whole packets on the channels of
/// <see cref="NetworkChannel"/>, and gives each channel at least its guarantee
/// (<see cref="NetworkChannels.GetDelivery"/>): reliability, order,
/// sequencing, and the splitting of a large packet on a reliable channel are
/// its own business. The UDP transport leaves them to LiteNetLib; a memory
/// transport has them for free.
/// </para>
/// <para>
/// Every member is called on the loop thread of the context that holds the
/// transport. A transport that has threads of its own keeps their events in a
/// queue and hands them over in <see cref="Poll"/>; no exception of those
/// threads may escape. One instance either listens or connects, never both.
/// </para>
/// </remarks>
public abstract class NetworkTransport : IDisposable
{
    /// <summary>Gets the name of the transport, such as <c>udp</c> or <c>memory</c>.</summary>
    public abstract string Name { get; }

    /// <summary>Gets whether the transport listens.</summary>
    public abstract bool IsListening { get; }

    /// <summary>Starts accepting connections.</summary>
    /// <param name="address">Where to listen, in the syntax of the transport, such as <c>0.0.0.0:24600</c> for UDP; port 0 takes any free port.</param>
    /// <param name="options">The limits of the connections.</param>
    /// <returns>The address where the transport listens, with the port it took.</returns>
    /// <exception cref="InvalidOperationException">The transport listens or connects already.</exception>
    /// <exception cref="ArgumentException"><paramref name="address"/> is malformed.</exception>
    /// <exception cref="System.Net.Sockets.SocketException">The address cannot be used, for example a port taken by another program.</exception>
    public abstract string Listen(string address, in TransportOptions options);

    /// <summary>
    /// Starts connecting to a listening transport. The result arrives later
    /// through <see cref="Poll"/>: <see cref="ITransportEvents.OnConnected"/>,
    /// or <see cref="ITransportEvents.OnDisconnected"/> with
    /// <see cref="DisconnectReason.ConnectionFailed"/>.
    /// </summary>
    /// <param name="address">The address of the server, in the syntax of the transport, such as <c>127.0.0.1:24600</c>.</param>
    /// <param name="options">The limits of the connection.</param>
    /// <returns>The peer that stands for the server, a number of the transport.</returns>
    /// <exception cref="InvalidOperationException">The transport listens, or connects already.</exception>
    /// <exception cref="ArgumentException"><paramref name="address"/> is malformed.</exception>
    public abstract int Connect(string address, in TransportOptions options);

    /// <summary>Sends a packet to a connected peer.</summary>
    /// <param name="peer">The peer.</param>
    /// <param name="channel">The channel.</param>
    /// <param name="payload">The packet, copied before the method returns. On an unreliable channel, at most <see cref="GetMaxPacketSize"/> bytes.</param>
    /// <returns><see langword="false"/> when the peer is unknown or gone, or the packet too large; nothing is sent then.</returns>
    [HotPath]
    public abstract bool Send(int peer, NetworkChannel channel, ReadOnlySpan<byte> payload);

    /// <summary>
    /// Gets the largest packet sent without being split on a channel. On an
    /// unreliable channel, it is the largest packet <see cref="Send"/>
    /// accepts. It may grow while the transport learns the path.
    /// </summary>
    /// <param name="peer">The peer.</param>
    /// <param name="channel">The channel.</param>
    /// <returns>The size in bytes; 0 when the peer is unknown.</returns>
    [HotPath]
    public abstract int GetMaxPacketSize(int peer, NetworkChannel channel);

    /// <summary>
    /// Closes the connection to a peer, after the packets already sent on
    /// reliable channels when the transport can. No event follows for this
    /// peer.
    /// </summary>
    /// <param name="peer">The peer; an unknown one is ignored.</param>
    public abstract void Disconnect(int peer);

    /// <summary>Hands over, in order, the events that arrived since the last call.</summary>
    /// <param name="events">Who receives them.</param>
    [HotPath]
    public abstract void Poll(ITransportEvents events);

    /// <summary>Sends now what <see cref="Send"/> queued, for a transport that sends at its own pace.</summary>
    [HotPath]
    public virtual void Flush()
    {
    }

    /// <summary>Gets the counters of the connection to a peer.</summary>
    /// <param name="peer">The peer.</param>
    /// <returns>The counters; all 0 when the peer is unknown or the transport does not count.</returns>
    [HotPath]
    public abstract TransportStatistics GetStatistics(int peer);

    /// <summary>Closes every connection and stops listening. No event follows. The transport can listen or connect again afterwards.</summary>
    public abstract void Stop();

    /// <summary>Stops the transport and releases what it holds.</summary>
    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Stops the transport and releases what it holds.</summary>
    /// <param name="disposing"><see langword="true"/> when called by <see cref="Dispose()"/>.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            Stop();
        }
    }
}

/// <summary>What a transport tells nNetwork, during <see cref="NetworkTransport.Poll"/>.</summary>
public interface ITransportEvents
{
    /// <summary>A peer is connected: a client accepted by a listening transport, or the server reached by a connecting one.</summary>
    /// <param name="peer">The peer.</param>
    /// <param name="remoteAddress">The address of the peer, for logs.</param>
    void OnConnected(int peer, string remoteAddress);

    /// <summary>The connection to a peer is closed, or could not be made.</summary>
    /// <param name="peer">The peer; the transport may give its number to a new peer afterwards.</param>
    /// <param name="reason">Why.</param>
    void OnDisconnected(int peer, DisconnectReason reason);

    /// <summary>A packet arrived from a connected peer.</summary>
    /// <param name="peer">The peer.</param>
    /// <param name="channel">The channel it came on.</param>
    /// <param name="payload">The packet, valid until the method returns.</param>
    [HotPath]
    void OnReceived(int peer, NetworkChannel channel, ReadOnlySpan<byte> payload);
}

/// <summary>The limits a transport applies to its connections.</summary>
/// <param name="MaxConnections">The most connections a listening transport accepts at once.</param>
/// <param name="Timeout">The time after which a connection that receives nothing is closed.</param>
public readonly record struct TransportOptions(int MaxConnections, TimeSpan Timeout);

/// <summary>The counters of a connection, as its transport sees it, since the connection began.</summary>
/// <param name="PacketsSent">The packets sent, headers and resends included.</param>
/// <param name="PacketsReceived">The packets received.</param>
/// <param name="BytesSent">The bytes sent, headers and resends included.</param>
/// <param name="BytesReceived">The bytes received.</param>
/// <param name="PacketsLost">The packets the transport knows were lost.</param>
/// <param name="RoundTripTime">The time a packet takes to go to the peer and back.</param>
[HotPath]
public readonly record struct TransportStatistics(
    long PacketsSent,
    long PacketsReceived,
    long BytesSent,
    long BytesReceived,
    long PacketsLost,
    TimeSpan RoundTripTime);

/// <summary>Why a connection closed.</summary>
public enum DisconnectReason
{
    /// <summary>This side closed it: <see cref="INetwork.Disconnect"/>, or <see cref="INetwork.Stop"/>.</summary>
    Closed,

    /// <summary>The other side closed it.</summary>
    ClosedByPeer,

    /// <summary>Nothing arrived from the peer for longer than <c>network.timeout</c>.</summary>
    Timeout,

    /// <summary>The connection could not be made: no server answered.</summary>
    ConnectionFailed,

    /// <summary>The server refused the connection, for example because it is full.</summary>
    Rejected,

    /// <summary>The server closed it because the client sent too many rejected messages.</summary>
    TooManyRejectedMessages,

    /// <summary>The transport failed, for example a network that became unreachable.</summary>
    TransportError,
}
