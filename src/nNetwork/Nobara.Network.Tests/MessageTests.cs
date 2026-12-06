// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using Nobara.Core;
using Nobara.Network.Tests.Support;
using F = Nobara.Formats;

namespace Nobara.Network.Tests;

/// <summary>Typed messages over a transport of the tests that has no LiteNetLib, as an extension would provide.</summary>
public sealed class MessageTests
{
    [Fact]
    public void Runs_over_a_transport_without_LiteNetLib()
    {
        var hub = new LinkHub();
        var received = new List<int>();
        using Pair pair = Link(hub, server: p => p.Network.Subscribe(p.Context, p.Protocol.Bulk, (NetworkConnection _, in Chat m) => received.Add(m.Number)));

        for (int i = 0; i < 5; i++)
        {
            pair.Client.Network.Send(pair.ClientConnection!, pair.Client.Probe.Protocol.Bulk, new Chat { Number = i });
        }

        pair.Frame();
        pair.Frame();

        Assert.Equal([0, 1, 2, 3, 4], received);
        Assert.Equal("link", pair.ServerConnection.Transport);
        Assert.Equal(["udp", "link"], pair.Server.Network.Transports.Names);
    }

    [Fact]
    public void Loses_unreliable_messages_without_consequence()
    {
        var hub = new LinkHub();
        var pings = new List<uint>();
        var chats = new List<int>();
        LinkTransport? clientLink = null;
        using Pair pair = Link(
            hub,
            server: p =>
            {
                p.Network.Subscribe(p.Context, p.Protocol.Ping, (NetworkConnection _, in Ping m) => pings.Add(m.Sequence));
                p.Network.Subscribe(p.Context, p.Protocol.Bulk, (NetworkConnection _, in Chat m) => chats.Add(m.Number));
            },
            onClientLink: link => clientLink = link, encrypt: false);

        // Every other packet of an unreliable channel is lost; reliable channels lose nothing.
        clientLink!.Drop = (_, number) => number % 2 == 0;
        for (uint i = 0; i < 10; i++)
        {
            pair.Client.Network.Send(pair.ClientConnection!, pair.Client.Probe.Protocol.Ping, new Ping { Sequence = i });
            pair.Client.Network.Send(pair.ClientConnection!, pair.Client.Probe.Protocol.Bulk, new Chat { Number = (int)i });
            pair.Frame();
        }

        pair.Frame();

        Assert.Equal([0u, 2u, 4u, 6u, 8u], pings);
        Assert.Equal(Enumerable.Range(0, 10), chats);
        Assert.Equal(0, pair.ServerConnection.RejectedMessages);
        Assert.Equal(ConnectionState.Connected, pair.ServerConnection.State);
    }

    [Fact]
    public void Listens_with_two_transports_at_once()
    {
        var hub = new LinkHub();
        var from = new List<string>();
        using var server = new NetworkHarness(Side.Server)
        {
            Setup = p =>
            {
                p.Context.Resolve<INetworkTransports>().Register(p.Context, new LinkTransport(hub));
                p.Network.Subscribe(p.Context, p.Protocol.Bulk, (NetworkConnection c, in Chat _) => from.Add(c.Transport));
            },
        }.Start();
        using var host = new NetworkHarness(Side.Client) { Setup = p => p.Context.Resolve<INetworkTransports>().Register(p.Context, new LinkTransport(hub)) }.Start();
        using var remote = new NetworkHarness(Side.Client).Setting(NetworkSettings.PlayerName, "Remote").Start();
        server.Network.Listen("link", "host");
        string udp = server.Network.Listen("udp", "127.0.0.1:0");
        host.Network.Connect("host", "link");
        remote.Network.Connect(udp);

        var all = new Pair(server, host);
        all.PumpUntil(() =>
        {
            remote.Frame();
            return server.Network.Connections.Count == 2 && remote.Network.Connections[0].State == ConnectionState.Connected;
        });
        Assert.Equal(2, server.Network.SendToAll(server.Probe.Protocol.Notice, new Notice { Value = 1 }));
        host.Network.Send(host.Network.Connections[0], host.Probe.Protocol.Bulk, new Chat { Number = 1 });
        remote.Network.Send(remote.Network.Connections[0], remote.Probe.Protocol.Bulk, new Chat { Number = 2 });
        all.PumpUntil(() =>
        {
            remote.Frame();
            return from.Count == 2;
        });

        Assert.Equal(["link", "udp"], from.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("wrong channel")]
    [InlineData("wrong direction")]
    [InlineData("too large")]
    [InlineData("trailing bytes")]
    [InlineData("truncated")]
    public void Rejects_what_does_not_follow_the_declarations(string fault)
    {
        var hub = new LinkHub();
        int accepted = 0;
        LinkTransport? clientLink = null;
        using Pair pair = Link(hub, server: p => p.Network.Subscribe(p.Context, p.Protocol.Bulk, (NetworkConnection _, in Chat _) => accepted++), onClientLink: link => clientLink = link, encrypt: false);
        uint bulk = MessageType.Hash("example.bulk");
        (NetworkChannel channel, byte[] packet) = fault switch
        {
            "unknown" => (NetworkChannel.Messages, Record(MessageType.Hash("example.other"), [1])),
            "wrong channel" => (NetworkChannel.UnreliableMessages, Record(bulk, [2, 0, 0])),
            "wrong direction" => (NetworkChannel.Messages, Record(MessageType.Hash("example.notice"), [0, 0, 0, 0, 0])),
            "too large" => (NetworkChannel.Messages, Record(bulk, new byte[64])),
            "trailing bytes" => (NetworkChannel.Messages, Record(bulk, [2, 0, 0, 0])),
            _ => (NetworkChannel.Messages, Record(bulk, [2, 0, 0])[..5]),
        };

        clientLink!.SendRaw(pair.ClientConnection!.Peer, channel, packet);
        pair.Frame();

        Assert.Equal(0, accepted);
        Assert.Equal(1, pair.ServerConnection.RejectedMessages);
        Assert.Equal(1, pair.ServerConnection.GetChannelStatistics(channel).MessagesRejected);
        Assert.Equal(ConnectionState.Connected, pair.ServerConnection.State);
    }

    [Theory]
    [InlineData("from another process")]
    [InlineData("malformed")]
    public void Rejects_a_request_to_open_to_the_network_that_is_not_from_the_host(string fault)
    {
        var hub = new LinkHub();
        LinkTransport? clientLink = null;
        using Pair pair = Link(hub, onClientLink: link => clientLink = link, encrypt: false);

        // The link joins two processes: only the client of the same process may ask.
        byte[] packet = Record(MessageType.Hash("network.open"), fault == "malformed" ? [1] : []);
        clientLink!.SendRaw(pair.ClientConnection!.Peer, NetworkChannel.Messages, packet);
        pair.Frame();

        Assert.Equal(1, pair.ServerConnection.RejectedMessages);
        Assert.False(pair.Server.Service.GetTransport(INetworkTransports.UdpName).IsListening);
        Assert.Equal(ConnectionState.Connected, pair.ServerConnection.State);
        Assert.Throws<InvalidOperationException>(() => pair.Client.Network.OpenToNetwork());
    }

    [Fact]
    public void Keeps_reading_a_packet_after_a_rejected_message()
    {
        var hub = new LinkHub();
        var accepted = new List<int>();
        LinkTransport? clientLink = null;
        using Pair pair = Link(hub, server: p => p.Network.Subscribe(p.Context, p.Protocol.Bulk, (NetworkConnection _, in Chat m) => accepted.Add(m.Number)), onClientLink: link => clientLink = link, encrypt: false);
        uint bulk = MessageType.Hash("example.bulk");

        // Message 1, then an unknown type, then message 2, in one packet.
        byte[] packet = [.. Record(bulk, [2, 0, 0]), .. Record(MessageType.Hash("example.other"), [9]), .. Record(bulk, [4, 0, 0])];
        clientLink!.SendRaw(pair.ClientConnection!.Peer, NetworkChannel.Messages, packet);
        pair.Frame();

        Assert.Equal([1, 2], accepted);
        Assert.Equal(1, pair.ServerConnection.RejectedMessages);
    }

    [Fact]
    public void Charges_a_failing_handler_to_its_module_and_runs_the_others()
    {
        var hub = new LinkHub();
        var seen = new List<string>();
        using Pair pair = Link(
            hub,
            server: p =>
            {
                p.Network.Subscribe(p.Context, p.Protocol.Bulk, (NetworkConnection _, in Chat _) => throw new InvalidOperationException("broken handler"));
                p.Network.Subscribe(p.Context, p.Protocol.Bulk, (NetworkConnection _, in Chat m) => seen.Add("second " + m.Number));
            },
            configure: h => h.GamePolicy = F.Policy.Log);

        pair.Client.Network.Send(pair.ClientConnection!, pair.Client.Probe.Protocol.Bulk, new Chat { Number = 5 });
        pair.Frame();

        Assert.Equal(["second 5"], seen);
        Assert.Contains(pair.Server.Log.Entries, e => e.Exception?.Message == "broken handler" && e.Message.Contains(NetworkHarness.GameId, StringComparison.Ordinal));
    }

    [Fact]
    public void Stops_calling_a_revoked_handler()
    {
        var hub = new LinkHub();
        var seen = new List<int>();
        NetworkSubscription? subscription = null;
        using Pair pair = Link(hub, server: p => subscription = p.Network.Subscribe(p.Context, p.Protocol.Bulk, (NetworkConnection _, in Chat m) => seen.Add(m.Number)));

        pair.Client.Network.Send(pair.ClientConnection!, pair.Client.Probe.Protocol.Bulk, new Chat { Number = 1 });
        pair.Frame();
        subscription!.Dispose();
        pair.Client.Network.Send(pair.ClientConnection!, pair.Client.Probe.Protocol.Bulk, new Chat { Number = 2 });
        pair.Frame();

        Assert.Equal([1], seen);
        Assert.True(subscription.IsRevoked);
    }

    [Fact]
    public void Sends_at_the_next_frame_without_the_phase_PostSimulation()
    {
        var hub = new LinkHub();
        var received = new List<int>();
        using Pair pair = Link(hub, server: p => p.Network.Subscribe(p.Context, p.Protocol.Bulk, (NetworkConnection _, in Chat m) => received.Add(m.Number)), configureClient: h => h.WithSendPhase = false);

        pair.Client.Network.Send(pair.ClientConnection!, pair.Client.Probe.Protocol.Bulk, new Chat { Number = 9 });
        pair.Server.Frame();
        Assert.Empty(received);
        pair.Client.Frame();
        pair.Server.Frame();

        Assert.Equal([9], received);
    }

    [Fact]
    public void Refuses_to_send_what_this_side_does_not_send()
    {
        var hub = new LinkHub();
        using Pair pair = Link(hub);

        Assert.Throws<InvalidOperationException>(() => pair.Client.Network.Send(pair.ClientConnection!, pair.Client.Probe.Protocol.Notice, default));
        Assert.Throws<InvalidOperationException>(() => pair.Server.Network.Send(pair.ServerConnection, pair.Server.Probe.Protocol.Chat, default));
        Assert.Throws<InvalidOperationException>(() => pair.Client.Network.SendToAll(pair.Client.Probe.Protocol.Ping, default));
        Assert.Throws<ArgumentException>(() => pair.Client.Network.Send(pair.ClientConnection!, pair.Server.Probe.Protocol.Bulk, default));
        Assert.Throws<ArgumentException>(() => pair.Client.Network.Send(pair.ClientConnection!, pair.Client.Probe.Protocol.Bulk, new Chat { Mood = 5000 }));
    }

    [Fact]
    public void Refuses_invalid_declarations()
    {
        using var harness = new NetworkHarness(Side.Server).Start();
        INetwork network = harness.Network;

        Assert.Throws<InvalidOperationException>(() => network.Declare<Ping>("example.ping", NetworkChannel.Messages, MessageDirection.Both));
        Assert.Throws<ArgumentException>(() => network.Declare<Ping>(" ", NetworkChannel.Messages, MessageDirection.Both));
        Assert.Throws<ArgumentException>(() => network.Declare<Ping>("example.never", NetworkChannel.Messages, MessageDirection.Both, new MessageRate(0, 1)));
        Assert.Throws<ArgumentException>(() => network.Declare<Huge>("example.huge", NetworkChannel.UnreliableMessages, MessageDirection.Both));
        MessageType<Huge> reliable = network.Declare<Huge>("example.huge", NetworkChannel.Messages, MessageDirection.Both);
        Assert.Equal(Huge.Size, reliable.MaxSize);
        Assert.Equal(MessageType.Hash("example.huge"), reliable.Id);
    }

    [Fact]
    public void Refuses_to_listen_on_a_client_and_to_connect_on_a_server()
    {
        using var server = new NetworkHarness(Side.Server).Start();
        using var client = new NetworkHarness(Side.Client).Start();

        Assert.Throws<InvalidOperationException>(() => client.Network.Listen());
        Assert.Throws<InvalidOperationException>(() => server.Network.Connect("127.0.0.1:1"));
        Assert.Throws<InvalidOperationException>(() => server.Network.Listen("steam", "x"));
    }

    [Fact]
    public void Listens_on_the_configured_port()
    {
        int port;
        using (var probe = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0)))
        {
            port = ((System.Net.IPEndPoint)probe.Client.LocalEndPoint!).Port;
        }

        using var server = new NetworkHarness(Side.Server)
            .Setting(NetworkSettings.Address, "127.0.0.1")
            .Setting(NetworkSettings.Port, port.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Start();

        Assert.Equal("127.0.0.1:" + port, server.Network.Listen());
        Assert.Throws<InvalidOperationException>(() => server.Network.Listen());
        server.Network.Stop();
        Assert.Equal(NetworkRole.None, server.Network.Role);
        Assert.Equal("127.0.0.1:" + port, server.Network.Listen());
    }

    internal static Pair Link(
        LinkHub hub,
        Action<Probe>? server = null,
        Action<Probe>? client = null,
        Action<LinkTransport>? onClientLink = null,
        Action<NetworkHarness>? configure = null,
        Action<NetworkHarness>? configureClient = null,
        bool encrypt = true)
    {
        var pair = new Pair(
            new NetworkHarness(Side.Server)
            {
                Setup = p =>
                {
                    p.Context.Resolve<INetworkTransports>().Register(p.Context, new LinkTransport(hub));
                    server?.Invoke(p);
                },
            },
            new NetworkHarness(Side.Client)
            {
                Setup = p =>
                {
                    var link = new LinkTransport(hub);
                    p.Context.Resolve<INetworkTransports>().Register(p.Context, link);
                    onClientLink?.Invoke(link);
                    client?.Invoke(p);
                },
            });
        if (!encrypt)
        {
            // Raw packets of the tests are not encrypted.
            pair.Server.Setting(NetworkSettings.Encryption, "false");
            pair.Client.Setting(NetworkSettings.Encryption, "false");
        }

        configure?.Invoke(pair.Server);
        configureClient?.Invoke(pair.Client);
        pair.Server.Start();
        pair.Client.Start();
        pair.Server.Network.Listen("link", "server");
        pair.Client.Network.Connect("server", "link");
        // The handshake takes a few frames: keys, credentials and modules, tables, entry into the world.
        for (int i = 0; i < 10 && pair.ClientConnection?.State != ConnectionState.Connected; i++)
        {
            pair.Frame();
        }

        Assert.Equal(ConnectionState.Connected, pair.ClientConnection!.State);
        Assert.Equal(ConnectionState.Connected, pair.ServerConnection.State);
        return pair;
    }

    internal static byte[] Record(uint type, byte[] payload)
    {
        var record = new byte[4 + 1 + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(record, type);
        record[4] = (byte)payload.Length;
        payload.CopyTo(record, 5);
        return record;
    }
}

/// <summary>A message larger than one packet.</summary>
[NetSerializable]
internal partial struct Huge
{
    public const int Size = 2000;

    public Block A;
    public Block B;

    [NetSerializable]
    internal partial struct Block
    {
        public Vector V0;
        public Vector V1;
        public Vector V2;
        public Vector V3;
        public Vector V4;
    }

    [NetSerializable]
    internal partial struct Vector
    {
        public long X0;
        public long X1;
        public long X2;
        public long X3;
        public long X4;
        public long X5;
        public long X6;
        public long X7;
        public long X8;
        public long X9;
        public long Y0;
        public long Y1;
        public long Y2;
        public long Y3;
        public long Y4;
        public long Y5;
        public long Y6;
        public long Y7;
        public long Y8;
        public long Y9;
        public long Z0;
        public long Z1;
        public long Z2;
        public long Z3;
        public long Z4;
    }
}
