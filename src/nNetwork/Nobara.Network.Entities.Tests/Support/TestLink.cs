// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Network.Entities.Tests.Support;

/// <summary>The place where test links find each other by address.</summary>
internal sealed class LinkHub
{
    private readonly Dictionary<string, TestLink> _listeners = new(StringComparer.Ordinal);

    public void Add(string address, TestLink transport) => _listeners.Add(address, transport);

    public void Remove(TestLink transport)
    {
        foreach (string address in _listeners.Where(l => l.Value == transport).Select(l => l.Key).ToArray())
        {
            _listeners.Remove(address);
        }
    }

    public TestLink? Find(string address) => _listeners.GetValueOrDefault(address);
}

/// <summary>
/// A transport of the tests, with no LiteNetLib: packets are copied from one
/// engine to the other. A filter may drop the packets of unreliable
/// channels, and another may hold them back for a number of polls of the
/// receiving side, out of order, as a network with jitter would.
/// </summary>
internal sealed class TestLink(LinkHub hub) : NetworkTransport
{
    public const string TransportName = "link";

    private readonly List<(long Due, Action<ITransportEvents> Event)> _events = [];
    private readonly Dictionary<int, (TestLink Remote, int RemotePeer)> _peers = [];
    private int _nextPeer;
    private bool _listening;
    private long _polls;
    private long _lastReliable;

    public override string Name => TransportName;

    public override bool IsListening => _listening;

    /// <summary>Gets or sets which packets of unreliable channels are lost, from the second argument, their number on this transport.</summary>
    public Func<NetworkChannel, int, bool>? Drop { get; set; }

    /// <summary>Gets or sets how many polls of the other side a packet of an unreliable channel waits before it arrives.</summary>
    public Func<NetworkChannel, int, int>? Delay { get; set; }

    /// <summary>Gets or sets how many polls of the other side a packet of a reliable channel waits before it arrives; those that follow wait behind it, as behind a packet that was lost and is sent again.</summary>
    public Func<int, int>? ReliableDelay { get; set; }

    /// <summary>Gets or sets the most events that this transport hands over in one poll; the others wait, in order, as on a slow link. No limit when <see langword="null"/>.</summary>
    public int? MaxPerPoll { get; set; }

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
        TestLink server = hub.Find(address) ?? throw new InvalidOperationException($"Nothing listens on '{address}'.");
        int local = ++_nextPeer;
        int remote = server.Accept(this, local);
        _peers[local] = (server, remote);
        Enqueue(0, e => e.OnConnected(local, address));
        return local;
    }

    public override bool Send(int peer, NetworkChannel channel, ReadOnlySpan<byte> payload)
    {
        if (!_peers.TryGetValue(peer, out (TestLink Remote, int RemotePeer) link))
        {
            return false;
        }

        int number = ++Sent[(int)channel];
        bool unreliable = !NetworkChannels.IsReliable(channel);
        if (unreliable && Drop?.Invoke(channel, number) == true)
        {
            return true;
        }

        byte[] copy = payload.ToArray();
        int delay = unreliable ? Delay?.Invoke(channel, number) ?? 0 : 0;
        if (!unreliable && ReliableDelay is { } reliable)
        {
            _lastReliable = Math.Max(_lastReliable, link.Remote._polls + reliable(number));
            delay = (int)(_lastReliable - link.Remote._polls);
        }

        link.Remote.Enqueue(delay, e => e.OnReceived(link.RemotePeer, channel, copy));
        return true;
    }

    public override int GetMaxPacketSize(int peer, NetworkChannel channel) => _peers.ContainsKey(peer) ? NetworkChannels.TargetPacketSize : 0;

    public override void Disconnect(int peer)
    {
        if (_peers.Remove(peer, out (TestLink Remote, int RemotePeer) link))
        {
            link.Remote.Lose(link.RemotePeer);
        }
    }

    public override void Poll(ITransportEvents events)
    {
        _polls++;
        int handed = 0;
        for (int i = 0; i < _events.Count;)
        {
            if (handed == MaxPerPoll)
            {
                return;
            }

            if (_events[i].Due <= _polls)
            {
                handed++;
                Action<ITransportEvents> next = _events[i].Event;
                _events.RemoveAt(i);
                next(events);
            }
            else
            {
                i++;
            }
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

    private void Enqueue(int delay, Action<ITransportEvents> e) => _events.Add((_polls + 1 + delay, e));

    private int Accept(TestLink client, int clientPeer)
    {
        int local = ++_nextPeer;
        _peers[local] = (client, clientPeer);
        Enqueue(0, e => e.OnConnected(local, "link:" + clientPeer));
        return local;
    }

    private void Lose(int peer)
    {
        if (_peers.Remove(peer))
        {
            Enqueue(0, e => e.OnDisconnected(peer, DisconnectReason.ClosedByPeer));
        }
    }
}
