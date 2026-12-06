// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using Nobara.Core;

namespace Nobara.Network.MemoryTransport;

/// <summary>
/// Simulated network conditions on the packets a memory transport sends.
/// </summary>
/// <param name="Latency">The time each packet waits before the other side may receive it.</param>
/// <param name="Loss">The share of the packets of unreliable channels that are lost, from 0 to 1.</param>
internal readonly record struct MemoryConditions(TimeSpan Latency, double Loss);

/// <summary>
/// The transport between the two contexts of a process, a client and the
/// integrated server it hosts: packets are copied into pipes in memory, with
/// neither socket nor encryption.
/// </summary>
/// <remarks>
/// <para>
/// A pipe keeps its packets in order and loses none, so every channel gets at
/// least its guarantee; packets of unreliable channels may be lost on purpose
/// when <see cref="Conditions"/> asks for it. The transport never splits a
/// packet: a reliable packet of any size goes in one piece.
/// </para>
/// <para>
/// Each instance belongs to one context and is called on its loop thread
/// only; the pipes and the bridge are what the two loop threads share.
/// </para>
/// </remarks>
internal sealed class MemoryNetworkTransport : NetworkTransport
{
    private readonly MemoryBridge _bridge;
    private readonly Dictionary<int, MemoryEndpoint> _peers = [];
    private readonly List<MemoryEndpoint> _endpoints = [];
    private readonly List<MemoryLink> _taken = [];
    private readonly Random _random = new(1);
    private MemoryConditions _conditions;
    private long _latencyTicks;
    private bool _listening;
    private bool _connecting;
    private int _nextPeer;

    /// <summary>Initializes a transport that meets the other context of its process on a bridge.</summary>
    /// <param name="bridge">The bridge of the process.</param>
    public MemoryNetworkTransport(MemoryBridge bridge)
    {
        _bridge = bridge;
    }

    /// <inheritdoc/>
    public override string Name => MemoryTransportModule.TransportName;

    /// <inheritdoc/>
    public override bool IsListening => _listening;

    /// <summary>Gets <see langword="true"/>: nobody outside the process sees the packets, so nNetwork does not encrypt them.</summary>
    public override bool IsSecure => true;

    /// <summary>Gets <see langword="true"/>: the transport joins the contexts of one process, and a server that listens on it alone is not open to the network.</summary>
    public override bool IsInProcess => true;

    /// <summary>Gets the bridge of the process.</summary>
    internal MemoryBridge Bridge => _bridge;

    /// <summary>Gets the connections of the transport, open or not yet removed.</summary>
    internal int EndpointCount => _endpoints.Count;

    /// <summary>Gets or sets the simulated conditions, applied to the packets sent from then on.</summary>
    public MemoryConditions Conditions
    {
        get => _conditions;
        set
        {
            if (value.Latency < TimeSpan.Zero || !(value.Loss >= 0 && value.Loss <= 1))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "The latency is positive or zero, and the loss is from 0 to 1.");
            }

            _conditions = value;
            _latencyTicks = (long)(value.Latency.TotalSeconds * Stopwatch.Frequency);
        }
    }

    /// <inheritdoc/>
    public override string Listen(string address, in TransportOptions options)
    {
        RequireAddress(address);
        RequireIdle();
        _bridge.Listen(this, address, options.MaxConnections);
        _listening = true;
        return address;
    }

    /// <inheritdoc/>
    public override int Connect(string address, in TransportOptions options)
    {
        RequireAddress(address);
        RequireIdle();
        MemoryLink? link = _bridge.Connect(address, out DisconnectReason failure);
        MemoryEndpoint endpoint = link?.Client ?? new MemoryEndpoint(failure, address);
        Add(endpoint);
        _connecting = true;
        return endpoint.Peer;
    }

    /// <inheritdoc/>
    [HotPath]
    public override bool Send(int peer, NetworkChannel channel, ReadOnlySpan<byte> payload)
    {
        if (!NetworkChannels.IsDefined(channel)
            || !_peers.TryGetValue(peer, out MemoryEndpoint? endpoint)
            || endpoint.Outbound is not { } outbound
            || endpoint.Announce)
        {
            return false;
        }

        bool reliable = NetworkChannels.IsReliable(channel);
        if (!reliable && payload.Length > NetworkChannels.TargetPacketSize)
        {
            return false;
        }

        if (!reliable && _conditions.Loss > 0 && _random.NextDouble() < _conditions.Loss)
        {
            endpoint.PacketsSent++;
            endpoint.BytesSent += payload.Length;
            endpoint.PacketsLost++;
            return true;
        }

        if (!outbound.Write(channel, payload, Stopwatch.GetTimestamp() + _latencyTicks))
        {
            // The other side left: its end of the stream is on the way, and closes the connection.
            return false;
        }

        endpoint.PacketsSent++;
        endpoint.BytesSent += payload.Length;
        return true;
    }

    /// <inheritdoc/>
    [HotPath]
    public override int GetMaxPacketSize(int peer, NetworkChannel channel) =>
        _peers.ContainsKey(peer) ? NetworkChannels.TargetPacketSize : 0;

    /// <inheritdoc/>
    public override void Disconnect(int peer)
    {
        if (_peers.TryGetValue(peer, out MemoryEndpoint? endpoint))
        {
            Close(endpoint);
            Compact();
        }
    }

    /// <inheritdoc/>
    [HotPath]
    public override void Poll(ITransportEvents events)
    {
        if (_listening)
        {
            Accept();
        }

        long now = Stopwatch.GetTimestamp();
        for (int i = 0; i < _endpoints.Count; i++)
        {
            MemoryEndpoint endpoint = _endpoints[i];
            if (!endpoint.Open)
            {
                continue;
            }

            if (endpoint.Inbound is not { } inbound)
            {
                Close(endpoint);
                events.OnDisconnected(endpoint.Peer, endpoint.Failure);
                continue;
            }

            if (endpoint.Announce)
            {
                endpoint.Announce = false;
                events.OnConnected(endpoint.Peer, endpoint.RemoteAddress);
            }

            while (endpoint.Open && inbound.TryRead(now, out MemoryPipe.Packet packet))
            {
                if (packet.Buffer is not { } buffer)
                {
                    Close(endpoint);
                    events.OnDisconnected(endpoint.Peer, DisconnectReason.ClosedByPeer);
                    break;
                }

                endpoint.PacketsReceived++;
                endpoint.BytesReceived += packet.Length;
                try
                {
                    events.OnReceived(endpoint.Peer, packet.Channel, buffer.AsSpan(0, packet.Length));
                }
                finally
                {
                    inbound.Recycle(buffer);
                }
            }
        }

        Compact();
    }

    /// <inheritdoc/>
    [HotPath]
    public override TransportStatistics GetStatistics(int peer)
    {
        if (!_peers.TryGetValue(peer, out MemoryEndpoint? endpoint))
        {
            return default;
        }

        return new TransportStatistics(
            endpoint.PacketsSent,
            endpoint.PacketsReceived,
            endpoint.BytesSent,
            endpoint.BytesReceived,
            endpoint.PacketsLost,
            _conditions.Latency * 2);
    }

    /// <inheritdoc/>
    public override void Stop()
    {
        if (_listening)
        {
            // Links that clients opened and this side never took: their clients learn that the server left.
            _bridge.Unlisten(this, _taken);
            long now = Stopwatch.GetTimestamp();
            foreach (MemoryLink link in _taken)
            {
                link.ToServer.Abandon();
                link.ToClient.Close(now);
            }

            _taken.Clear();
        }

        foreach (MemoryEndpoint endpoint in _endpoints)
        {
            Close(endpoint);
        }

        _endpoints.Clear();
        _peers.Clear();
        _listening = false;
        _connecting = false;
    }

    private static void RequireAddress(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.Length == 0)
        {
            throw new ArgumentException($"A memory address is a name, such as '{MemoryTransportModule.DefaultAddress}'; it cannot be empty.", nameof(address));
        }
    }

    private void RequireIdle()
    {
        if (_listening || _connecting)
        {
            throw new InvalidOperationException(_listening
                ? "The memory transport listens already; stop it before it listens or connects again."
                : "The memory transport connects already; stop it before it listens or connects again.");
        }
    }

    /// <summary>Takes the links that clients opened since the last poll: their endpoints were made when the clients connected.</summary>
    [HotPath]
    private void Accept()
    {
        _bridge.TakePending(this, _taken);
        for (int i = 0; i < _taken.Count; i++)
        {
            Add(_taken[i].Server);
        }

        _taken.Clear();
    }

    [HotPath]
    private void Add(MemoryEndpoint endpoint)
    {
        endpoint.Peer = ++_nextPeer;
        _peers.Add(endpoint.Peer, endpoint);
        _endpoints.Add(endpoint);
    }

    /// <summary>Closes the connection of an endpoint: the other side learns it after the packets already sent.</summary>
    [HotPath]
    private void Close(MemoryEndpoint endpoint)
    {
        if (!endpoint.Open)
        {
            return;
        }

        endpoint.Open = false;
        _peers.Remove(endpoint.Peer);
        endpoint.Outbound?.Close(Stopwatch.GetTimestamp() + _latencyTicks);
        endpoint.Inbound?.Abandon();
        if (_listening)
        {
            _bridge.Forget(this);
        }
        else
        {
            _connecting = false;
        }
    }

    /// <summary>Removes the closed endpoints from the list, in place.</summary>
    [HotPath]
    private void Compact()
    {
        for (int i = _endpoints.Count - 1; i >= 0; i--)
        {
            if (!_endpoints[i].Open)
            {
                _endpoints.RemoveAt(i);
            }
        }
    }
}
