// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using LiteNetLib;
using Nobara.Core;
using LiteDisconnectReason = LiteNetLib.DisconnectReason;

namespace Nobara.Network;

/// <summary>
/// The UDP transport, on LiteNetLib: reliability, order, sequencing, the
/// splitting of large packets, and one LiteNetLib channel per
/// <see cref="NetworkChannel"/>.
/// </summary>
/// <remarks>
/// LiteNetLib receives and sends on threads of its own and keeps its events
/// in a queue; <see cref="Poll"/> hands them over on the loop thread
/// (<c>PollEvents</c>), so no code of nNetwork runs on those threads. No type
/// of LiteNetLib leaves this class.
/// <para>
/// In manual mode, for the bots of a context, LiteNetLib starts no thread:
/// <see cref="Poll"/> reads the socket and <see cref="Flush"/> sends and
/// updates the peers, both on the loop thread.
/// </para>
/// </remarks>
/// <param name="manual">Whether LiteNetLib runs on the thread of the caller only, without threads of its own.</param>
internal sealed class UdpTransport(bool manual = false) : NetworkTransport, INetEventListener
{
    /// <summary>The key a client sends with its connection request: a server ignores other UDP traffic.</summary>
    internal const string ConnectionKey = "nobara.network/1";

    private readonly Dictionary<int, NetPeer> _peers = [];
    private NetManager? _manager;
    private ITransportEvents? _events;
    private bool _listening;
    private int _maxConnections;
    private long _updated;

    /// <inheritdoc/>
    public override string Name => INetworkTransports.UdpName;

    /// <inheritdoc/>
    public override bool IsListening => _listening;

    /// <inheritdoc/>
    public override string Listen(string address, in TransportOptions options)
    {
        ArgumentNullException.ThrowIfNull(address);
        RequireIdle();
        (string host, int port) = SplitAddress(address, allowEmptyHost: true);
        IPAddress ipv4 = IPAddress.Any;
        bool ipv6 = true;
        if (host.Length > 0)
        {
            if (!IPAddress.TryParse(host, out IPAddress? parsed) || parsed.AddressFamily != AddressFamily.InterNetwork)
            {
                throw new ArgumentException($"The UDP transport listens on an IPv4 address, or on every interface when the host is empty; '{address}' is neither.", nameof(address));
            }

            ipv4 = parsed;
            ipv6 = false;
        }

        NetManager manager = Create(options, ipv6);
        if (!manager.Start(ipv4, IPAddress.IPv6Any, port))
        {
            throw new SocketException((int)SocketError.AddressAlreadyInUse);
        }

        _manager = manager;
        _maxConnections = options.MaxConnections;
        _listening = true;
        return ipv4.ToString() + ":" + manager.LocalPort.ToString(CultureInfo.InvariantCulture);
    }

    /// <inheritdoc/>
    public override int Connect(string address, in TransportOptions options)
    {
        ArgumentNullException.ThrowIfNull(address);
        RequireIdle();
        (string host, int port) = SplitAddress(address, allowEmptyHost: false);
        NetManager manager = Create(options, ipv6: true);
        if (!(manual ? manager.StartInManualMode(0) : manager.Start()))
        {
            throw new SocketException((int)SocketError.AddressAlreadyInUse);
        }

        NetPeer? peer = manager.Connect(host, port, ConnectionKey);
        if (peer is null)
        {
            manager.Stop();
            throw new InvalidOperationException($"The UDP transport could not start a connection to '{address}'.");
        }

        _manager = manager;
        _updated = Stopwatch.GetTimestamp();
        _peers[peer.Id] = peer;
        return peer.Id;
    }

    /// <inheritdoc/>
    [HotPath]
    public override bool Send(int peer, NetworkChannel channel, ReadOnlySpan<byte> payload)
    {
        if (!_peers.TryGetValue(peer, out NetPeer? target) || (target.ConnectionState & LiteNetLib.ConnectionState.Connected) == 0)
        {
            return false;
        }

        DeliveryMethod method = ToDelivery(channel);
        if (method != DeliveryMethod.ReliableOrdered && payload.Length > target.GetMaxSinglePacketSize(method))
        {
            return false;
        }

        target.Send(payload, (byte)channel, method);
        return true;
    }

    /// <inheritdoc/>
    [HotPath]
    public override int GetMaxPacketSize(int peer, NetworkChannel channel) =>
        _peers.TryGetValue(peer, out NetPeer? target) ? target.GetMaxSinglePacketSize(ToDelivery(channel)) : 0;

    /// <inheritdoc/>
    public override void Disconnect(int peer)
    {
        if (_peers.Remove(peer, out NetPeer? target))
        {
            _manager?.DisconnectPeer(target);
        }
    }

    /// <inheritdoc/>
    [HotPath]
    public override void Poll(ITransportEvents events)
    {
        if (_manager is null)
        {
            return;
        }

        _events = events;
        try
        {
            _manager.PollEvents();
        }
        finally
        {
            _events = null;
        }
    }

    /// <inheritdoc/>
    [HotPath]
    public override void Flush()
    {
        if (_manager is not { } manager)
        {
            return;
        }

        if (!manual)
        {
            manager.TriggerUpdate();
            return;
        }

        long now = Stopwatch.GetTimestamp();
        manager.ManualUpdate((float)Stopwatch.GetElapsedTime(_updated, now).TotalMilliseconds);
        _updated = now;
    }

    /// <inheritdoc/>
    [HotPath]
    public override TransportStatistics GetStatistics(int peer)
    {
        if (!_peers.TryGetValue(peer, out NetPeer? target))
        {
            return default;
        }

        NetStatistics statistics = target.Statistics;
        return new TransportStatistics(
            statistics.PacketsSent,
            statistics.PacketsReceived,
            statistics.BytesSent,
            statistics.BytesReceived,
            statistics.PacketLoss,
            TimeSpan.FromMilliseconds(target.RoundTripTime));
    }

    /// <inheritdoc/>
    public override void Stop()
    {
        NetManager? manager = _manager;
        _manager = null;
        _listening = false;
        _peers.Clear();
        manager?.Stop(sendDisconnectMessages: true);
    }

    /// <summary>Stops at once without telling the peers, as a process that dies would: they time out. For the tests.</summary>
    internal void Abort()
    {
        NetManager? manager = _manager;
        _manager = null;
        _listening = false;
        _peers.Clear();
        manager?.Stop(sendDisconnectMessages: false);
    }

    void INetEventListener.OnPeerConnected(NetPeer peer)
    {
        _peers[peer.Id] = peer;
        _events?.OnConnected(peer.Id, peer.ToString());
    }

    void INetEventListener.OnPeerDisconnected(NetPeer peer, DisconnectInfo disconnectInfo)
    {
        // A peer that this side disconnected is gone from the table already: no event follows for it.
        if (_peers.TryGetValue(peer.Id, out NetPeer? known) && ReferenceEquals(known, peer))
        {
            _peers.Remove(peer.Id);
            _events?.OnDisconnected(peer.Id, ToReason(disconnectInfo.Reason));
        }
    }

    void INetEventListener.OnNetworkError(IPEndPoint endPoint, SocketError socketError)
    {
        // LiteNetLib closes the peers that the error concerns, with their own event.
    }

    void INetEventListener.OnNetworkReceive(NetPeer peer, NetPacketReader reader, byte channelNumber, DeliveryMethod deliveryMethod)
    {
        // LiteNetLib numbers the channels of ordered and sequenced packets only; an unreliable packet comes on channel 0.
        // A packet whose guarantee is not the one of its channel does not follow the protocol, and is dropped.
        var channel = deliveryMethod == DeliveryMethod.Unreliable ? NetworkChannel.UnreliableMessages : (NetworkChannel)channelNumber;
        if (NetworkChannels.IsDefined(channel)
            && ToDelivery(channel) == deliveryMethod
            && _peers.TryGetValue(peer.Id, out NetPeer? known)
            && ReferenceEquals(known, peer))
        {
            _events?.OnReceived(peer.Id, channel, reader.GetRemainingBytesSpan());
        }
    }

    void INetEventListener.OnNetworkReceiveUnconnected(IPEndPoint remoteEndPoint, NetPacketReader reader, UnconnectedMessageType messageType)
    {
    }

    void INetEventListener.OnNetworkLatencyUpdate(NetPeer peer, int latency)
    {
    }

    void INetEventListener.OnConnectionRequest(ConnectionRequest request)
    {
        if (!_listening || _manager is null || _manager.ConnectedPeersCount >= _maxConnections)
        {
            request.Reject();
            return;
        }

        request.AcceptIfKey(ConnectionKey);
    }

    [HotPath]
    private static DeliveryMethod ToDelivery(NetworkChannel channel) => NetworkChannels.GetDelivery(channel) switch
    {
        ChannelDelivery.ReliableOrdered => DeliveryMethod.ReliableOrdered,
        ChannelDelivery.UnreliableSequenced => DeliveryMethod.Sequenced,
        _ => DeliveryMethod.Unreliable,
    };

    private static DisconnectReason ToReason(LiteDisconnectReason reason) => reason switch
    {
        LiteDisconnectReason.ConnectionFailed => DisconnectReason.ConnectionFailed,
        LiteDisconnectReason.Timeout => DisconnectReason.Timeout,
        LiteDisconnectReason.RemoteConnectionClose => DisconnectReason.ClosedByPeer,
        LiteDisconnectReason.DisconnectPeerCalled => DisconnectReason.Closed,
        LiteDisconnectReason.ConnectionRejected => DisconnectReason.Rejected,
        _ => DisconnectReason.TransportError,
    };

    private static (string Host, int Port) SplitAddress(string address, bool allowEmptyHost)
    {
        int colon = address.LastIndexOf(':');
        if (colon < 0
            || !int.TryParse(address.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int port)
            || port > IPEndPoint.MaxPort)
        {
            throw new ArgumentException($"A UDP address is a host and a port, such as '127.0.0.1:24600'; '{address}' is not.", nameof(address));
        }

        string host = address[..colon];
        if (host.StartsWith('[') && host.EndsWith(']'))
        {
            host = host[1..^1];
        }

        if (host.Length == 0 && !allowEmptyHost)
        {
            throw new ArgumentException($"A UDP address to connect to names its host; '{address}' does not.", nameof(address));
        }

        return (host, port);
    }

    private NetManager Create(in TransportOptions options, bool ipv6) => new(this)
    {
        ChannelsCount = NetworkChannels.Count,
        AutoRecycle = true,
        UnsyncedEvents = false,
        EnableStatistics = true,
        MtuDiscovery = true,
        IPv6Enabled = ipv6,
        DisconnectTimeout = (int)Math.Clamp(options.Timeout.TotalMilliseconds, 1, int.MaxValue),
    };

    private void RequireIdle()
    {
        if (_manager is not null)
        {
            throw new InvalidOperationException(_listening
                ? "The UDP transport listens already; stop it before it listens or connects again."
                : "The UDP transport connects already; stop it before it listens or connects again.");
        }
    }
}
