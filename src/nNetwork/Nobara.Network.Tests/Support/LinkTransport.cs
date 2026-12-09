// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Network.Tests.Support;

/// <summary>
/// The place where link transports find each other by address: a server
/// listens on a name, a client connects to it.
/// </summary>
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

    /// <summary>Gets or sets the time of the link, in seconds, which only the test moves: a packet with latency arrives once it passes.</summary>
    public double Now { get; set; }
}

/// <summary>
/// A transport of the tests, with no LiteNetLib: packets are copied from one
/// engine to the other, and a filter may drop those of unreliable channels.
/// It shows what an extension provides.
/// </summary>
internal sealed class LinkTransport(LinkHub hub, string name = "link") : NetworkTransport
{
    private readonly Queue<(double Due, Action<ITransportEvents> Event)> _events = new();
    private readonly Dictionary<int, (LinkTransport Remote, int RemotePeer)> _peers = [];
    private int _nextPeer;
    private bool _listening;

    public override string Name { get; } = name;

    public override bool IsListening => _listening;

    /// <summary>Gets or sets whether the transport counts as one between the contexts of a process, so that a server that listens on it may still pause.</summary>
    public bool InProcess { get; set; }

    public override bool IsInProcess => InProcess;

    /// <summary>Gets or sets which packets of unreliable channels are lost, from the second argument, their number on this transport.</summary>
    public Func<NetworkChannel, int, bool>? Drop { get; set; }

    /// <summary>Gets or sets how long a packet this transport sends takes to arrive, against <see cref="LinkHub.Now"/>.</summary>
    public TimeSpan Latency { get; set; }

    /// <summary>Gets or sets the share of the packets of unreliable channels this transport sends that are lost, from 0 to 1.</summary>
    public double Loss { get; set; }

    /// <summary>Gets or sets the source of the losses of <see cref="Loss"/>, seeded for tests that repeat.</summary>
    public Random LossSource { get; set; } = new(1);

    /// <summary>Gets or sets whether the transport keeps a copy of each packet it sends, in <see cref="Captured"/>.</summary>
    public bool Capture { get; set; }

    /// <summary>Gets the packets sent while <see cref="Capture"/> was set, as they left: encrypted once the keys are exchanged.</summary>
    public List<(NetworkChannel Channel, byte[] Packet)> Captured { get; } = [];

    /// <summary>Gets the packets this transport sent, by channel.</summary>
    public int[] Sent { get; } = new int[NetworkChannels.Count];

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
        _events.Enqueue((0, e => e.OnConnected(local, address)));
        return local;
    }

    public override bool Send(int peer, NetworkChannel channel, ReadOnlySpan<byte> payload)
    {
        if (!_peers.TryGetValue(peer, out (LinkTransport Remote, int RemotePeer) link))
        {
            return false;
        }

        int number = ++Sent[(int)channel];
        if (!NetworkChannels.IsReliable(channel) && (Drop?.Invoke(channel, number) == true || (Loss > 0 && LossSource.NextDouble() < Loss)))
        {
            return true;
        }

        byte[] copy = payload.ToArray();
        if (Capture)
        {
            Captured.Add((channel, copy));
        }

        link.Remote._events.Enqueue((hub.Now + Latency.TotalSeconds, e => e.OnReceived(link.RemotePeer, channel, copy)));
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
        // In the order they were sent: a packet that would arrive sooner after a drop of the latency waits for those before it.
        while (_events.TryPeek(out (double Due, Action<ITransportEvents> Event) next) && next.Due <= hub.Now + 1e-9)
        {
            _events.Dequeue();
            next.Event(events);
        }
    }

    public override TransportStatistics GetStatistics(int peer) =>
        _peers.TryGetValue(peer, out (LinkTransport Remote, int RemotePeer) link) ? new TransportStatistics(0, 0, 0, 0, 0, Latency + link.Remote.Latency) : default;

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

    private int Accept(LinkTransport client, int clientPeer)
    {
        int local = ++_nextPeer;
        _peers[local] = (client, clientPeer);
        _events.Enqueue((0, e => e.OnConnected(local, "link:" + clientPeer)));
        return local;
    }

    private void Lose(int peer)
    {
        if (_peers.Remove(peer))
        {
            _events.Enqueue((0, e => e.OnDisconnected(peer, DisconnectReason.ClosedByPeer)));
        }
    }
}
