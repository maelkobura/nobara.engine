// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Net;
using System.Net.Sockets;
using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Network.Tests.Support;

namespace Nobara.Network.Tests;

/// <summary>A server and a client in two engines of the same process, on UDP over the loopback interface.</summary>
public sealed class UdpTransportTests
{
    [Fact]
    public void Connects_a_client_and_tells_both_sides()
    {
        var serverEvents = new List<ConnectionState>();
        var clientEvents = new List<ConnectionState>();
        using Pair pair = Pair.Udp(
            server: p => p.Network.SubscribeConnections(p.Context, c => serverEvents.Add(c.State)),
            client: p => p.Network.SubscribeConnections(p.Context, c => clientEvents.Add(c.State)));

        Assert.Equal(NetworkRole.Server, pair.Server.Network.Role);
        Assert.Equal(NetworkRole.Client, pair.Client.Network.Role);
        Assert.Equal([ConnectionState.Connected], serverEvents);
        Assert.Equal([ConnectionState.Connected], clientEvents);
        Assert.Equal("udp", pair.ServerConnection.Transport);
    }

    [Fact]
    public void Delivers_reliable_messages_in_order()
    {
        var received = new List<int>();
        using Pair pair = Pair.Udp(server: p => p.Network.Subscribe(p.Context, p.Protocol.Bulk, (NetworkConnection _, in Chat m) => received.Add(m.Number)));
        INetwork client = pair.Client.Network;
        NetworkConnection server = pair.ClientConnection!;

        // Enough messages for several packets in each frame.
        for (int frame = 0; frame < 10; frame++)
        {
            for (int i = 0; i < 300; i++)
            {
                Assert.True(client.Send(server, pair.Client.Probe.Protocol.Bulk, new Chat { Number = (frame * 300) + i, Mood = i % 1000 }));
            }

            pair.Frame();
        }

        pair.PumpUntil(() => received.Count == 3000);
        Assert.Equal(Enumerable.Range(0, 3000), received);
        ChannelStatistics sent = server.GetChannelStatistics(NetworkChannel.Messages);
        Assert.Equal(3000, sent.MessagesSent);
        Assert.True(sent.PacketsSent > 10, "messages of a frame are grouped into packets of about 1,200 bytes");
        Assert.True(sent.BytesSent / sent.PacketsSent <= NetworkChannels.TargetPacketSize);
        Assert.Equal(3000, pair.ServerConnection.GetChannelStatistics(NetworkChannel.Messages).MessagesReceived);
        Assert.Equal(0, pair.ServerConnection.RejectedMessages);
    }

    [Fact]
    public void Sends_from_the_server_to_every_client()
    {
        var notices = new List<Notice>();
        using Pair pair = Pair.Udp(client: p => p.Network.Subscribe(p.Context, p.Protocol.Notice, (NetworkConnection _, in Notice m) => notices.Add(m)));

        Assert.Equal(1, pair.Server.Network.SendToAll(pair.Server.Probe.Protocol.Notice, new Notice { Value = 42, Final = true }));
        pair.PumpUntil(() => notices.Count == 1);

        Assert.Equal(new Notice { Value = 42, Final = true }, notices[0]);
    }

    [Fact]
    public void Carries_unreliable_messages_both_ways()
    {
        var atServer = new List<uint>();
        var atClient = new List<uint>();
        using Pair pair = Pair.Udp(
            server: p => p.Network.Subscribe(p.Context, p.Protocol.Ping, (NetworkConnection c, in Ping m) =>
            {
                atServer.Add(m.Sequence);
                p.Network.Send(c, p.Protocol.Ping, new Ping { Sequence = m.Sequence + 1000 });
            }),
            client: p => p.Network.Subscribe(p.Context, p.Protocol.Ping, (NetworkConnection _, in Ping m) => atClient.Add(m.Sequence)));

        for (uint i = 0; i < 20; i++)
        {
            pair.Client.Network.Send(pair.ClientConnection!, pair.Client.Probe.Protocol.Ping, new Ping { Sequence = i });
            pair.Frame();
        }

        // Loopback loses nothing in practice, but the test only asks for the messages that arrived to be right.
        pair.PumpUntil(() => atClient.Count > 0);
        Assert.All(atServer, s => Assert.InRange(s, 0u, 19u));
        Assert.All(atClient, s => Assert.InRange(s, 1000u, 1019u));
        Assert.True(pair.ClientConnection!.RoundTripTime >= TimeSpan.Zero);
        Assert.True(pair.ClientConnection.Statistics.PacketsSent > 0);
    }

    [Fact]
    public void Rejects_a_flood_and_closes_the_connection()
    {
        var accepted = 0;
        var clientClosed = new List<DisconnectReason?>();
        using Pair pair = Pair.Udp(
            server: p => p.Network.Subscribe(p.Context, p.Protocol.Chat, (NetworkConnection _, in Chat _) => accepted++),
            client: p => p.Network.SubscribeConnections(p.Context, c =>
            {
                if (c.State == ConnectionState.Disconnected)
                {
                    clientClosed.Add(c.DisconnectReason);
                }
            }));
        NetworkConnection atServer = pair.ServerConnection;

        // The default rate accepts a burst of 60; the rest is rejected, and 20 rejections close the connection.
        for (int i = 0; i < 1000; i++)
        {
            pair.Client.Network.Send(pair.ClientConnection!, pair.Client.Probe.Protocol.Chat, new Chat { Number = i });
        }

        pair.Client.Frame();
        pair.PumpUntil(() => atServer.State == ConnectionState.Disconnected && clientClosed.Count == 1);

        // The buckets refill a little between the frames that receive the packets.
        Assert.InRange(accepted, 60, 64);
        Assert.Equal(DisconnectReason.TooManyRejectedMessages, atServer.DisconnectReason);
        Assert.InRange(atServer.RejectedMessages, 21, 25);
        Assert.Equal(DisconnectReason.ClosedByPeer, clientClosed[0]);
        Assert.Contains(pair.Server.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("TooFrequent", StringComparison.Ordinal));
        Assert.Contains(pair.Server.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("network.rejectionLimit", StringComparison.Ordinal));
    }

    [Fact]
    public void Rejects_malformed_packets_and_counts_them()
    {
        var accepted = new List<int>();
        using Pair pair = Pair.Udp(server: p => p.Network.Subscribe(p.Context, p.Protocol.Bulk, (NetworkConnection _, in Chat m) => accepted.Add(m.Number)), encrypt: false);
        NetworkConnection toServer = pair.ClientConnection!;
        NetworkTransport udp = pair.Client.Service.GetTransport("udp");

        udp.Send(toServer.Peer, NetworkChannel.Messages, [1, 2, 3]);
        udp.Send(toServer.Peer, NetworkChannel.Messages, Record(MessageType.Hash("example.unknown"), [0]));
        udp.Send(toServer.Peer, NetworkChannel.Messages, Record(MessageType.Hash("example.bulk"), [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]));
        pair.Client.Network.Send(toServer, pair.Client.Probe.Protocol.Bulk, new Chat { Number = 7 });
        pair.Frame();
        pair.PumpUntil(() => accepted.Count == 1);

        Assert.Equal([7], accepted);
        Assert.Equal(3, pair.ServerConnection.RejectedMessages);
        Assert.Equal(3, pair.ServerConnection.GetChannelStatistics(NetworkChannel.Messages).MessagesRejected);
        Assert.Equal(ConnectionState.Connected, pair.ServerConnection.State);
    }

    [Fact]
    public void Detects_a_disconnection_on_the_other_side()
    {
        DisconnectReason? atServer = null;
        using Pair pair = Pair.Udp(server: p => p.Network.SubscribeConnections(p.Context, c =>
        {
            if (c.State == ConnectionState.Disconnected)
            {
                atServer = c.DisconnectReason;
            }
        }));
        NetworkConnection client = pair.ClientConnection!;

        pair.Client.Network.Disconnect(client);

        Assert.Equal(ConnectionState.Disconnected, client.State);
        Assert.Equal(DisconnectReason.Closed, client.DisconnectReason);
        Assert.Equal(NetworkRole.None, pair.Client.Network.Role);
        pair.PumpUntil(() => atServer is not null);
        Assert.Equal(DisconnectReason.ClosedByPeer, atServer);
        Assert.Empty(pair.Server.Network.Connections);
    }

    [Fact]
    public void Tells_the_client_when_the_server_stops()
    {
        using Pair pair = Pair.Udp();
        NetworkConnection client = pair.ClientConnection!;

        pair.Server.Network.Stop();

        Assert.Equal(NetworkRole.None, pair.Server.Network.Role);
        pair.PumpUntil(() => client.State == ConnectionState.Disconnected);
        Assert.Equal(DisconnectReason.ClosedByPeer, client.DisconnectReason);
    }

    [Fact]
    public void Reports_a_server_that_does_not_answer()
    {
        using var client = new NetworkHarness(Side.Client).Setting(NetworkSettings.Timeout, "1000").Start();
        int port;
        using (var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
        {
            port = ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
        }

        NetworkConnection connection = client.Network.Connect("127.0.0.1:" + port);
        Assert.Equal(ConnectionState.Connecting, connection.State);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (connection.State != ConnectionState.Disconnected && watch.Elapsed < TimeSpan.FromSeconds(30))
        {
            client.Frame();
            Thread.Sleep(5);
        }

        Assert.Equal(DisconnectReason.ConnectionFailed, connection.DisconnectReason);
    }

    [Fact]
    public void Connects_again_after_a_connection_that_failed()
    {
        using var server = new NetworkHarness(Side.Server).Start();
        using var client = new NetworkHarness(Side.Client).Setting(NetworkSettings.Timeout, "1000").Start();
        var pair = new Pair(server, client);
        NetworkConnection failed = client.Network.Connect("127.0.0.1:" + NetworkHarness.FreeUdpPort());
        pair.PumpUntil(() => failed.State == ConnectionState.Disconnected, 30000);
        Assert.Equal(NetworkRole.None, client.Network.Role);

        string address = server.Network.Listen(INetworkTransports.UdpName, "127.0.0.1:0");
        NetworkConnection connection = client.Network.Connect(address);
        pair.PumpUntil(() => connection.State == ConnectionState.Connected);

        Assert.Single(server.Network.Connections);
    }

    [Fact]
    public void Connects_again_after_leaving_the_server()
    {
        using Pair pair = Pair.Udp();
        pair.Client.Network.Disconnect(pair.ClientConnection!);
        pair.PumpUntil(() => pair.Server.Network.Connections.Count == 0);

        NetworkConnection connection = pair.Client.Network.Connect(pair.Address);
        pair.PumpUntil(() => connection.State == ConnectionState.Connected && pair.Server.Network.Connections.Count == 1);
    }

    [Fact]
    public void Connects_again_in_the_frame_it_leaves()
    {
        using Pair pair = Pair.Udp();
        pair.Client.Network.Disconnect(pair.ClientConnection!);

        NetworkConnection connection = pair.Client.Network.Connect(pair.Address);
        pair.PumpUntil(() => connection.State == ConnectionState.Connected && pair.Server.Network.Connections.Count == 1);
    }

    [Fact]
    public void Connects_again_after_the_server_stopped()
    {
        using Pair pair = Pair.Udp();
        NetworkConnection first = pair.ClientConnection!;
        pair.Server.Network.Stop();
        pair.PumpUntil(() => first.State == ConnectionState.Disconnected);

        string address = pair.Server.Network.Listen(INetworkTransports.UdpName, "127.0.0.1:0");
        NetworkConnection connection = pair.Client.Network.Connect(address);
        pair.PumpUntil(() => connection.State == ConnectionState.Connected);
    }

    [Fact]
    public void Ignores_stray_datagrams_and_keeps_serving()
    {
        var received = new List<int>();
        using Pair pair = Pair.Udp(server: p => p.Network.Subscribe(p.Context, p.Protocol.Bulk, (NetworkConnection _, in Chat m) => received.Add(m.Number)));
        var random = new Random(5);
        int port = int.Parse(pair.Address.Split(':')[1], System.Globalization.CultureInfo.InvariantCulture);
        using (var stray = new UdpClient())
        {
            for (int i = 0; i < 200; i++)
            {
                byte[] garbage = new byte[random.Next(1, 1400)];
                random.NextBytes(garbage);
                stray.Send(garbage, garbage.Length, new IPEndPoint(IPAddress.Loopback, port));
            }
        }

        for (int i = 0; i < 20; i++)
        {
            pair.Frame();
        }

        pair.Client.Network.Send(pair.ClientConnection!, pair.Client.Probe.Protocol.Bulk, new Chat { Number = 3 });
        pair.PumpUntil(() => received.Count == 1);
        Assert.Equal(ConnectionState.Connected, pair.ServerConnection.State);
        Assert.Single(pair.Server.Network.Connections);
    }

    [Fact]
    public void Exchanges_messages_without_allocating_once_steady()
    {
        int received = 0;
        using Pair pair = Pair.Udp(server: p => p.Network.Subscribe(p.Context, p.Protocol.Bulk, (NetworkConnection _, in Chat _) => received++));
        INetwork client = pair.Client.Network;
        NetworkConnection server = pair.ClientConnection!;
        MessageType<Chat> bulk = pair.Client.Probe.Protocol.Bulk;

        void Exchange()
        {
            int target = received + 100;
            for (int i = 0; i < 100; i++)
            {
                client.Send(server, bulk, new Chat { Number = i, Mood = 3 });
            }

            // Waits on the threads of LiteNetLib with a spin, which allocates nothing.
            long deadline = Environment.TickCount64 + 5000;
            while (received < target && Environment.TickCount64 < deadline)
            {
                pair.Frame();
                Thread.SpinWait(1000);
            }
        }

        for (int i = 0; i < 20; i++)
        {
            Exchange();
        }

        // The runtime may allocate now and then on this thread, such as while it compiles methods again: a round without allocation must come.
        long allocated = -1;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            Exchange();
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);
        Assert.True(pair.ServerConnection.IsEncrypted);
        Assert.Equal(0, pair.ServerConnection.RejectedMessages);
    }

    private static byte[] Record(uint type, byte[] payload)
    {
        var record = new byte[4 + 1 + payload.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(record, type);
        record[4] = (byte)payload.Length;
        payload.CopyTo(record, 5);
        return record;
    }
}
