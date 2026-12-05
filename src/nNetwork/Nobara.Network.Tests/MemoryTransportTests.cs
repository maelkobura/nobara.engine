// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Network.MemoryTransport;

namespace Nobara.Network.Tests;

/// <summary>The memory transport on its own: two instances that meet on one bridge, polled by the test.</summary>
public sealed class MemoryTransportTests
{
    private static readonly TransportOptions Options = new(4, TimeSpan.FromSeconds(10));

    [Fact]
    public void A_client_connects_to_the_listener_of_its_bridge()
    {
        var bridge = new MemoryBridge();
        using var server = new MemoryNetworkTransport(bridge);
        using var client = new MemoryNetworkTransport(bridge);

        Assert.True(server.IsSecure);
        Assert.Equal("memory", server.Name);
        Assert.Equal("local", server.Listen("local", Options));
        Assert.True(server.IsListening);
        int toServer = client.Connect("local", Options);

        var clientEvents = new Recorder();
        var serverEvents = new Recorder();
        client.Poll(clientEvents);
        server.Poll(serverEvents);

        Assert.Equal([$"connected {toServer} local"], clientEvents.Lines);
        Assert.Single(serverEvents.Lines);
        Assert.StartsWith("connected 1 memory:", serverEvents.Lines[0], StringComparison.Ordinal);
        Assert.Equal(1, bridge.AcceptedCount);
        Assert.Equal(0, bridge.PendingCount);
    }

    [Fact]
    public void Packets_of_every_channel_arrive_in_order_both_ways()
    {
        var bridge = new MemoryBridge();
        using var server = new MemoryNetworkTransport(bridge);
        using var client = new MemoryNetworkTransport(bridge);
        (int toServer, int toClient) = Open(server, client);

        var received = new Recorder();
        for (int i = 0; i < NetworkChannels.Count; i++)
        {
            Assert.True(client.Send(toServer, (NetworkChannel)i, [(byte)i, 1]));
            Assert.True(server.Send(toClient, (NetworkChannel)i, [(byte)i, 2]));
        }

        // A reliable packet goes in one piece, however large.
        byte[] large = new byte[NetworkChannels.MaxReliableMessageSize];
        large[^1] = 7;
        Assert.True(client.Send(toServer, NetworkChannel.Messages, large));

        server.Poll(received);
        client.Poll(received);

        string[] expected =
        [
            .. Enumerable.Range(0, NetworkChannels.Count).Select(i => $"received {toClient} {(NetworkChannel)i} {i},1"),
            $"received {toClient} Messages {large.Length} bytes ending 7",
            .. Enumerable.Range(0, NetworkChannels.Count).Select(i => $"received {toServer} {(NetworkChannel)i} {i},2"),
        ];
        Assert.Equal(expected, received.Lines);

        TransportStatistics statistics = client.GetStatistics(toServer);
        Assert.Equal(NetworkChannels.Count + 1, statistics.PacketsSent);
        Assert.Equal(NetworkChannels.Count, statistics.PacketsReceived);
        Assert.Equal((NetworkChannels.Count * 2) + large.Length, statistics.BytesSent);
    }

    [Fact]
    public void An_unreliable_packet_larger_than_a_datagram_is_refused()
    {
        var bridge = new MemoryBridge();
        using var server = new MemoryNetworkTransport(bridge);
        using var client = new MemoryNetworkTransport(bridge);
        (int toServer, _) = Open(server, client);

        Assert.Equal(NetworkChannels.TargetPacketSize, client.GetMaxPacketSize(toServer, NetworkChannel.UnreliableMessages));
        Assert.Equal(0, client.GetMaxPacketSize(toServer + 1, NetworkChannel.UnreliableMessages));
        Assert.False(client.Send(toServer, NetworkChannel.UnreliableMessages, new byte[NetworkChannels.TargetPacketSize + 1]));
        Assert.True(client.Send(toServer, NetworkChannel.UnreliableMessages, new byte[NetworkChannels.TargetPacketSize]));
        Assert.False(client.Send(toServer + 1, NetworkChannel.Messages, [1]));
    }

    [Fact]
    public void Nothing_is_sent_before_the_connection_is_announced()
    {
        var bridge = new MemoryBridge();
        using var server = new MemoryNetworkTransport(bridge);
        using var client = new MemoryNetworkTransport(bridge);
        server.Listen("local", Options);
        int toServer = client.Connect("local", Options);

        Assert.False(client.Send(toServer, NetworkChannel.Messages, [1]));
    }

    [Fact]
    public void A_connection_to_an_address_where_nothing_listens_fails_at_the_next_poll()
    {
        var bridge = new MemoryBridge();
        using var server = new MemoryNetworkTransport(bridge);
        using var client = new MemoryNetworkTransport(bridge);
        server.Listen("local", Options);

        int toServer = client.Connect("elsewhere", Options);
        var events = new Recorder();
        client.Poll(events);

        Assert.Equal([$"disconnected {toServer} ConnectionFailed"], events.Lines);

        // The transport may connect again.
        int again = client.Connect("local", Options);
        client.Poll(events);
        Assert.Equal($"connected {again} local", events.Lines[^1]);
    }

    [Fact]
    public void A_full_listener_rejects_the_next_client()
    {
        var bridge = new MemoryBridge();
        using var server = new MemoryNetworkTransport(bridge);
        server.Listen("local", new TransportOptions(1, TimeSpan.FromSeconds(10)));
        using var first = new MemoryNetworkTransport(bridge);
        using var second = new MemoryNetworkTransport(bridge);
        first.Connect("local", Options);
        int peer = second.Connect("local", Options);

        var events = new Recorder();
        second.Poll(events);
        Assert.Equal([$"disconnected {peer} Rejected"], events.Lines);

        // Once the first client leaves, a place is free again.
        first.Stop();
        server.Poll(new Recorder());
        server.Poll(new Recorder());
        using var third = new MemoryNetworkTransport(bridge);
        int accepted = third.Connect("local", Options);
        third.Poll(events);
        Assert.Equal($"connected {accepted} local", events.Lines[^1]);
    }

    [Fact]
    public void A_process_has_one_listener_at_a_time()
    {
        var bridge = new MemoryBridge();
        using var server = new MemoryNetworkTransport(bridge);
        using var other = new MemoryNetworkTransport(bridge);
        server.Listen("local", Options);

        Assert.Throws<InvalidOperationException>(() => other.Listen("other", Options));
        Assert.Throws<InvalidOperationException>(() => server.Connect("local", Options));
        Assert.Throws<ArgumentException>(() => other.Connect(string.Empty, Options));

        server.Stop();
        Assert.False(bridge.HasListener);
        Assert.Equal("other", other.Listen("other", Options));
    }

    [Fact]
    public void Closing_reaches_the_other_side_after_the_packets_sent_before()
    {
        var bridge = new MemoryBridge();
        using var server = new MemoryNetworkTransport(bridge);
        using var client = new MemoryNetworkTransport(bridge);
        (int toServer, int toClient) = Open(server, client);

        client.Send(toServer, NetworkChannel.Messages, [1]);
        client.Send(toServer, NetworkChannel.Messages, [2]);
        client.Disconnect(toServer);

        Assert.False(client.Send(toServer, NetworkChannel.Messages, [3]));
        var events = new Recorder();
        server.Poll(events);
        Assert.Equal([$"received {toClient} Messages 1", $"received {toClient} Messages 2", $"disconnected {toClient} ClosedByPeer"], events.Lines);

        // The side that closed hears nothing of it.
        var own = new Recorder();
        client.Poll(own);
        Assert.Empty(own.Lines);
        Assert.Equal(0, bridge.AcceptedCount);
    }

    [Fact]
    public void Stopping_the_server_disconnects_its_clients_even_those_it_had_not_taken()
    {
        var bridge = new MemoryBridge();
        using var server = new MemoryNetworkTransport(bridge);
        using var taken = new MemoryNetworkTransport(bridge);
        using var waiting = new MemoryNetworkTransport(bridge);
        (int takenPeer, _) = Open(server, taken);
        int waitingPeer = waiting.Connect("local", Options);

        server.Send(1, NetworkChannel.Messages, [9]);
        server.Stop();

        var events = new Recorder();
        taken.Poll(events);
        waiting.Poll(events);
        Assert.Equal(
            [$"received {takenPeer} Messages 9", $"disconnected {takenPeer} ClosedByPeer", $"connected {waitingPeer} local", $"disconnected {waitingPeer} ClosedByPeer"],
            events.Lines);
        Assert.False(taken.Send(takenPeer, NetworkChannel.Messages, [1]));
        Assert.False(bridge.HasListener);
        Assert.Equal(0, bridge.PendingCount);
    }

    [Fact]
    public void Latency_holds_each_packet_back_and_keeps_the_order()
    {
        var bridge = new MemoryBridge();
        using var server = new MemoryNetworkTransport(bridge);
        using var client = new MemoryNetworkTransport(bridge);
        (int toServer, _) = Open(server, client);
        client.Conditions = new MemoryConditions(TimeSpan.FromMilliseconds(150), 0);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        client.Send(toServer, NetworkChannel.Snapshots, [1]);
        client.Send(toServer, NetworkChannel.Messages, [2]);
        var events = new Recorder();
        server.Poll(events);
        long checkedAt = watch.ElapsedMilliseconds;
        Assert.True(checkedAt >= 150 || events.Lines.Count == 0, "A packet arrived before its latency.");

        while (events.Lines.Count < 2)
        {
            Assert.True(watch.ElapsedMilliseconds < 5000, "The packets never arrived.");
            Thread.Sleep(5);
            server.Poll(events);
        }

        Assert.True(watch.ElapsedMilliseconds >= 150);
        Assert.Equal(["received 1 Snapshots 1", "received 1 Messages 2"], events.Lines);
        Assert.Equal(TimeSpan.FromMilliseconds(300), client.GetStatistics(toServer).RoundTripTime);
    }

    [Fact]
    public void Loss_drops_unreliable_packets_only()
    {
        var bridge = new MemoryBridge();
        using var server = new MemoryNetworkTransport(bridge);
        using var client = new MemoryNetworkTransport(bridge);
        (int toServer, _) = Open(server, client);

        client.Conditions = new MemoryConditions(TimeSpan.Zero, 1);
        for (int i = 0; i < 100; i++)
        {
            Assert.True(client.Send(toServer, NetworkChannel.UnreliableMessages, [1]));
            Assert.True(client.Send(toServer, NetworkChannel.Snapshots, [1]));
            Assert.True(client.Send(toServer, NetworkChannel.Chunks, [2]));
        }

        var events = new Recorder();
        server.Poll(events);
        Assert.Equal(100, events.Lines.Count);
        Assert.All(events.Lines, line => Assert.Equal("received 1 Chunks 2", line));
        Assert.Equal(200, client.GetStatistics(toServer).PacketsLost);

        client.Conditions = new MemoryConditions(TimeSpan.Zero, 0.5);
        for (int i = 0; i < 1000; i++)
        {
            client.Send(toServer, NetworkChannel.UnreliableMessages, [1]);
        }

        events.Lines.Clear();
        server.Poll(events);
        Assert.InRange(events.Lines.Count, 400, 600);

        Assert.Throws<ArgumentOutOfRangeException>(() => client.Conditions = new MemoryConditions(TimeSpan.Zero, 1.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => client.Conditions = new MemoryConditions(TimeSpan.FromMilliseconds(-1), 0));
    }

    [Fact]
    public void Fifty_cycles_of_connection_and_stop_leave_nothing_behind()
    {
        var bridge = new MemoryBridge();
        using var server = new MemoryNetworkTransport(bridge);
        using var client = new MemoryNetworkTransport(bridge);
        var events = new Recorder();
        var weak = new List<WeakReference>();

        for (int cycle = 0; cycle < 50; cycle++)
        {
            server.Listen("local", Options);
            int toServer = client.Connect("local", Options);
            client.Poll(events);
            server.Poll(events);
            client.Send(toServer, NetworkChannel.Messages, [1, 2, 3]);
            client.Send(toServer, NetworkChannel.UnreliableMessages, [4]);
            server.Send(1, NetworkChannel.Chunks, new byte[4000]);
            weak.Add(Track(server));

            // The server stops in the middle of the exchange, as when its context is destroyed.
            server.Stop();
            client.Poll(events);

            Assert.Equal("disconnected " + toServer + " ClosedByPeer", events.Lines[^1]);
            Assert.Equal(0, server.EndpointCount);
            Assert.Equal(0, client.EndpointCount);
            Assert.False(bridge.HasListener);
            Assert.Equal(0, bridge.AcceptedCount);
            Assert.Equal(0, bridge.PendingCount);
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.All(weak, w => Assert.False(w.IsAlive, "A link of a stopped server is still referenced."));
    }

    [Fact]
    public void Sending_and_receiving_allocate_nothing_once_the_queues_have_grown()
    {
        var bridge = new MemoryBridge();
        using var server = new MemoryNetworkTransport(bridge);
        using var client = new MemoryNetworkTransport(bridge);
        (int toServer, int toClient) = Open(server, client);
        var sink = new CountingEvents();
        byte[] payload = new byte[600];
        Exchange(server, client, toServer, toClient, payload, sink);

        long allocated = 0;
        for (int round = 0; round < 10; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            Exchange(server, client, toServer, toClient, payload, sink);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            if (allocated == 0)
            {
                break;
            }
        }

        Assert.Equal(0, allocated);
        Assert.True(sink.Received > 0);
    }

    private static void Exchange(MemoryNetworkTransport server, MemoryNetworkTransport client, int toServer, int toClient, byte[] payload, CountingEvents sink)
    {
        for (int i = 0; i < 64; i++)
        {
            client.Send(toServer, NetworkChannel.Inputs, payload);
            client.Send(toServer, NetworkChannel.Messages, payload);
            server.Send(toClient, NetworkChannel.Snapshots, payload);
            server.Send(toClient, NetworkChannel.Chunks, payload);
        }

        server.Poll(sink);
        client.Poll(sink);
        _ = client.GetStatistics(toServer);
    }

    private static WeakReference Track(MemoryNetworkTransport server)
    {
        // The link of the only connection of the server, reached through the counters it keeps alive.
        var link = new WeakReference(GetLink(server));
        return link;
    }

    private static MemoryLink GetLink(MemoryNetworkTransport server)
    {
        var field = typeof(MemoryNetworkTransport).GetField("_endpoints", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var endpoints = (List<MemoryEndpoint>)field.GetValue(server)!;
        return endpoints[0].Link!;
    }

    private static (int ToServer, int ToClient) Open(MemoryNetworkTransport server, MemoryNetworkTransport client)
    {
        server.Listen("local", Options);
        int toServer = client.Connect("local", Options);
        var events = new Recorder();
        client.Poll(events);
        server.Poll(events);
        int toClient = int.Parse(events.Lines[1].Split(' ')[1], System.Globalization.CultureInfo.InvariantCulture);
        return (toServer, toClient);
    }

    /// <summary>Writes each event as a line.</summary>
    private sealed class Recorder : ITransportEvents
    {
        public List<string> Lines { get; } = [];

        public void OnConnected(int peer, string remoteAddress) => Lines.Add($"connected {peer} {remoteAddress}");

        public void OnDisconnected(int peer, DisconnectReason reason) => Lines.Add($"disconnected {peer} {reason}");

        public void OnReceived(int peer, NetworkChannel channel, ReadOnlySpan<byte> payload) =>
            Lines.Add(payload.Length > 16
                ? $"received {peer} {channel} {payload.Length} bytes ending {payload[^1]}"
                : $"received {peer} {channel} {string.Join(',', payload.ToArray())}");
    }

    /// <summary>Counts the packets, and allocates nothing.</summary>
    private sealed class CountingEvents : ITransportEvents
    {
        public long Received { get; private set; }

        public void OnConnected(int peer, string remoteAddress)
        {
        }

        public void OnDisconnected(int peer, DisconnectReason reason)
        {
        }

        public void OnReceived(int peer, NetworkChannel channel, ReadOnlySpan<byte> payload) => Received += payload.Length;
    }
}
