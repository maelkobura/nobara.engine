// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Network.Voxel.Tests.Support;

/// <summary>The place where link transports find each other by address: a server listens on a name, a client connects to it.</summary>
internal sealed class LinkHub
{
    private readonly Dictionary<string, LinkTransport> _listeners = new(StringComparer.Ordinal);

    public void Add(string address, LinkTransport transport) => _listeners.Add(address, transport);

    public void Remove(LinkTransport transport)
    {
        foreach (string address in _listeners.Where(l => l.Value == transport).Select(l => l.Key).ToArray())
        {
            _listeners.Remove(address);
        }
    }

    public LinkTransport? Find(string address) => _listeners.GetValueOrDefault(address);
}

/// <summary>
/// A transport of the tests that carries packets in memory from one engine
/// to another of the same thread: each packet is copied and handed to the
/// other side at its next receipt, whole and in order.
/// </summary>
internal sealed class LinkTransport(LinkHub hub) : NetworkTransport
{
    private readonly Queue<(long Due, Action<ITransportEvents> Event)> _events = new();
    private long _polls;
    private readonly Dictionary<int, (LinkTransport Remote, int RemotePeer)> _peers = [];
    private int _nextPeer;
    private bool _listening;

    public override string Name => "link";

    public override bool IsListening => _listening;

    /// <summary>Gets or sets the receipts of the other side that a message this transport sends waits before it arrives.</summary>
    public int Latency { get; set; }

    /// <summary>Gets or sets which messages this transport loses, by their channel; none when <see langword="null"/>.</summary>
    public Func<NetworkChannel, bool>? Drop { get; set; }

    /// <summary>Gets the peer of the last connection this transport started, on a client.</summary>
    public int LastPeer { get; private set; }

    public override string Listen(string address, in TransportOptions options)
    {
        hub.Add(address, this);
        _listening = true;
        return address;
    }

    public override int Connect(string address, in TransportOptions options)
    {
        LinkTransport server = hub.Find(address) ?? throw new InvalidOperationException($"Nothing listens on '{address}'.");
        int local = ++_nextPeer;
        int remote = server.Accept(this, local);
        _peers[local] = (server, remote);
        Enqueue(e => e.OnConnected(local, address));
        LastPeer = local;
        return local;
    }

    public override bool Send(int peer, NetworkChannel channel, ReadOnlySpan<byte> payload)
    {
        if (!_peers.TryGetValue(peer, out (LinkTransport Remote, int RemotePeer) link))
        {
            return false;
        }

        if (Drop?.Invoke(channel) == true)
        {
            return true;
        }

        byte[] copy = payload.ToArray();
        link.Remote.Enqueue(e => e.OnReceived(link.RemotePeer, channel, copy), Latency);
        return true;
    }

    public override int GetMaxPacketSize(int peer, NetworkChannel channel) => _peers.ContainsKey(peer) ? NetworkChannels.TargetPacketSize : 0;

    public override void Disconnect(int peer)
    {
        if (_peers.Remove(peer, out (LinkTransport Remote, int RemotePeer) link))
        {
            link.Remote.Lose(link.RemotePeer);
        }
    }

    public override void Poll(ITransportEvents events)
    {
        _polls++;

        // In order, as on a reliable channel: a message waits for those before it.
        while (_events.TryPeek(out (long Due, Action<ITransportEvents> Event) next) && next.Due <= _polls)
        {
            _events.Dequeue();
            next.Event(events);
        }
    }

    public override TransportStatistics GetStatistics(int peer) => default;

    public override void Stop()
    {
        foreach (int peer in _peers.Keys.ToArray())
        {
            Disconnect(peer);
        }

        hub.Remove(this);
        _events.Clear();
        _listening = false;
    }

    /// <summary>Sends raw bytes to the other side, as a client that does not follow the protocol would.</summary>
    public void SendRaw(int peer, NetworkChannel channel, byte[] payload) => Send(peer, channel, payload);

    private void Enqueue(Action<ITransportEvents> next, int latency = 0) => _events.Enqueue((_polls + 1 + latency, next));

    private int Accept(LinkTransport client, int clientPeer)
    {
        int local = ++_nextPeer;
        _peers[local] = (client, clientPeer);
        Enqueue(e => e.OnConnected(local, "link:" + clientPeer));
        return local;
    }

    private void Lose(int peer)
    {
        if (_peers.Remove(peer))
        {
            Enqueue(e => e.OnDisconnected(peer, DisconnectReason.ClosedByPeer));
        }
    }
}
