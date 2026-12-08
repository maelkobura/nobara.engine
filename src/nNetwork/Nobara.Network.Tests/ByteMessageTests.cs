// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Network.Tests.Support;
using F = Nobara.Formats;

namespace Nobara.Network.Tests;

/// <summary>Byte messages: opaque payloads of a bounded length, declared, sent, validated, and handed out like typed messages.</summary>
public sealed class ByteMessageTests
{
    [Fact]
    public void Refuses_invalid_byte_declarations()
    {
        using var harness = new NetworkHarness(Side.Server).Start();
        INetwork network = harness.Network;

        Assert.Throws<ArgumentOutOfRangeException>(() => network.DeclareBytes("example.zero", NetworkChannel.Messages, MessageDirection.Both, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => network.DeclareBytes("example.negative", NetworkChannel.Messages, MessageDirection.Both, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => network.DeclareBytes("example.wide", NetworkChannel.UnreliableMessages, MessageDirection.Both, NetworkChannels.MaxUnreliableMessageSize + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => network.DeclareBytes("example.huge", NetworkChannel.Chunks, MessageDirection.Both, NetworkChannels.MaxReliableMessageSize + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => network.DeclareBytes("example.nowhere", (NetworkChannel)99, MessageDirection.Both, 8));
        Assert.Throws<ArgumentOutOfRangeException>(() => network.DeclareBytes("example.sideways", NetworkChannel.Messages, (MessageDirection)7, 8));
        Assert.Throws<ArgumentException>(() => network.DeclareBytes(" ", NetworkChannel.Messages, MessageDirection.Both, 8));
        Assert.Throws<ArgumentException>(() => network.DeclareBytes("example.never", NetworkChannel.Messages, MessageDirection.Both, 8, new MessageRate(0, 1)));

        // Byte types share the names and the hashes of typed ones.
        Assert.Throws<InvalidOperationException>(() => network.DeclareBytes("example.chat", NetworkChannel.Messages, MessageDirection.Both, 8));
        ByteMessageType first = network.DeclareBytes("example.blob78282", NetworkChannel.Messages, MessageDirection.Both, 8);
        Assert.Throws<InvalidOperationException>(() => network.DeclareBytes("example.blob78282", NetworkChannel.Messages, MessageDirection.Both, 8));
        Assert.Equal(first.Id, MessageType.Hash("example.blob568260"));
        Assert.Throws<InvalidOperationException>(() => network.DeclareBytes("example.blob568260", NetworkChannel.Messages, MessageDirection.Both, 8));
        Assert.Throws<InvalidOperationException>(() => network.Declare<Ping>("example.blob568260", NetworkChannel.Messages, MessageDirection.Both));

        ByteMessageType reliable = network.DeclareBytes("example.full", NetworkChannel.Chunks, MessageDirection.Both, NetworkChannels.MaxReliableMessageSize);
        ByteMessageType unreliable = network.DeclareBytes("example.packet", NetworkChannel.UnreliableMessages, MessageDirection.Both, NetworkChannels.MaxUnreliableMessageSize);
        Assert.Equal(NetworkChannels.MaxReliableMessageSize, reliable.MaxSize);
        Assert.Equal(NetworkChannels.MaxUnreliableMessageSize, unreliable.MaxSize);
        Assert.Equal(MessageType.Hash("example.full"), reliable.Id);
        Assert.Equal(typeof(byte[]), reliable.MessageClrType);
        Assert.Contains(reliable, network.MessageTypes);
        Assert.False(reliable.HasHandlers);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(5000)]
    [InlineData(NetworkChannels.MaxReliableMessageSize)]
    public void Carries_a_payload_from_client_to_server(int size)
    {
        var received = new List<byte[]>();
        using Pair pair = Link(out Blobs client, out _, onServer: (p, b) => p.Network.Subscribe(p.Context, b.Upload, (NetworkConnection _, ReadOnlySpan<byte> payload) => received.Add(payload.ToArray())));
        byte[] payload = Pattern(size, seed: 3);

        Assert.True(pair.Client.Network.Send(pair.ClientConnection!, client.Upload, payload));
        Assert.True(pair.Client.Network.Send(pair.ClientConnection!, client.Upload, [42]));
        pair.Frame();
        pair.Frame();

        Assert.Equal(2, received.Count);
        Assert.Equal(payload, received[0]);
        Assert.Equal([42], received[1]);
        Assert.Equal(0, pair.ServerConnection.RejectedMessages);
    }

    [Fact]
    public void Sends_a_payload_of_several_packets_to_every_client()
    {
        var received = new List<byte[]>();
        using Pair pair = Link(out _, out Blobs server, onClient: (p, b) => p.Network.Subscribe(p.Context, b.Map, (NetworkConnection _, ReadOnlySpan<byte> payload) => received.Add(payload.ToArray())));
        byte[] payload = Pattern(40_000, seed: 11);

        Assert.Equal(1, pair.Server.Network.SendToAll(server.Map, payload));
        Assert.Equal(1, pair.Server.Network.SendToAll(server.Map, ReadOnlySpan<byte>.Empty));
        pair.Frame();
        pair.Frame();

        Assert.Equal(2, received.Count);
        Assert.Equal(payload, received[0]);
        Assert.Empty(received[1]);
    }

    [Fact]
    public void Gives_the_largest_message_a_connection_carries_in_one_packet()
    {
        using Pair pair = Link(out _, out _);
        NetworkConnection connection = pair.ServerConnection;

        // An unreliable message fits in one packet, its header and the cipher included.
        int unreliable = connection.GetMaxMessageSize(NetworkChannel.Snapshots);
        Assert.InRange(unreliable, 1, NetworkChannels.TargetPacketSize - NetworkChannels.MessageHeaderMaxSize);
        Assert.True(unreliable <= NetworkChannels.MaxUnreliableMessageSize);
        Assert.Equal(unreliable, connection.GetMaxMessageSize(NetworkChannel.UnreliableMessages));
        Assert.Equal(NetworkChannels.MaxReliableMessageSize, connection.GetMaxMessageSize(NetworkChannel.Chunks));

        pair.Server.Network.Disconnect(connection);
        Assert.Equal(0, connection.GetMaxMessageSize(NetworkChannel.Snapshots));
    }

    [Fact]
    public void Refuses_to_send_what_the_type_does_not_allow()
    {
        using Pair pair = Link(out Blobs client, out Blobs server);

        Assert.Throws<ArgumentException>(() => pair.Client.Network.Send(pair.ClientConnection!, client.Small, new byte[17]));
        Assert.Throws<ArgumentException>(() => pair.Server.Network.SendToAll(server.Small, new byte[17]));
        Assert.Throws<InvalidOperationException>(() => pair.Client.Network.Send(pair.ClientConnection!, client.Map, new byte[1]));
        Assert.Throws<InvalidOperationException>(() => pair.Server.Network.Send(pair.ServerConnection, server.Upload, new byte[1]));
        Assert.Throws<InvalidOperationException>(() => pair.Client.Network.SendToAll(client.Small, new byte[1]));
        Assert.Throws<ArgumentException>(() => pair.Client.Network.Send(pair.ClientConnection!, server.Upload, new byte[1]));
        Assert.Throws<ArgumentException>(() => pair.Client.Network.Subscribe(pair.Client.Probe.Context, server.Upload, (NetworkConnection _, ReadOnlySpan<byte> _) => { }));
        Assert.True(pair.Client.Network.Send(pair.ClientConnection!, client.Small, new byte[16]));

        NetworkConnection connection = pair.ClientConnection!;
        pair.Client.Network.Disconnect(connection);
        Assert.False(pair.Client.Network.Send(connection, client.Upload, new byte[1]));
        pair.Server.Frame();
        Assert.Equal(0,pair.Server.Network.SendToAll(server.Map, new byte[1]));
    }

    [Theory]
    [InlineData("too large")]
    [InlineData("wrong channel")]
    [InlineData("wrong direction")]
    public void Rejects_what_does_not_follow_the_declaration(string fault)
    {
        int accepted = 0;
        LinkTransport? clientLink = null;
        using Pair pair = Link(
            out _,
            out _,
            onServer: (p, b) =>
            {
                p.Network.Subscribe(p.Context, b.Small, (NetworkConnection _, ReadOnlySpan<byte> _) => accepted++);
                p.Network.Subscribe(p.Context, b.Map, (NetworkConnection _, ReadOnlySpan<byte> _) => accepted++);
            },
            onClientLink: link => clientLink = link,
            encrypt: false);
        uint small = MessageType.Hash("example.small");
        (NetworkChannel channel, byte[] packet) = fault switch
        {
            "too large" => (NetworkChannel.UnreliableMessages, MessageTests.Record(small, new byte[17])),
            "wrong channel" => (NetworkChannel.Messages, MessageTests.Record(small, new byte[4])),
            _ => (NetworkChannel.Chunks, MessageTests.Record(MessageType.Hash("example.map"), new byte[4])),
        };

        clientLink!.SendRaw(pair.ClientConnection!.Peer, channel, packet);
        pair.Frame();

        Assert.Equal(0, accepted);
        Assert.Equal(1, pair.ServerConnection.RejectedMessages);
        Assert.Equal(1, pair.ServerConnection.GetChannelStatistics(channel).MessagesRejected);
        Assert.Equal(ConnectionState.Connected, pair.ServerConnection.State);
    }

    [Fact]
    public void Limits_the_rate_a_server_accepts()
    {
        int accepted = 0;
        using Pair pair = Link(out Blobs client, out _, onServer: (p, b) => p.Network.Subscribe(p.Context, b.Limited, (NetworkConnection _, ReadOnlySpan<byte> _) => accepted++));

        for (int i = 0; i < 5; i++)
        {
            pair.Client.Network.Send(pair.ClientConnection!, client.Limited, [(byte)i]);
        }

        pair.Frame();
        pair.Frame();

        // A burst of 2, refilled by 1 per second: one frame of 1/30 s adds no message.
        Assert.Equal(2, accepted);
        Assert.Equal(3, pair.ServerConnection.RejectedMessages);
        Assert.Equal(ConnectionState.Connected, pair.ServerConnection.State);
    }

    [Fact]
    public void Charges_a_failing_handler_to_its_module_and_runs_the_others()
    {
        var seen = new List<int>();
        using Pair pair = Link(
            out Blobs client,
            out _,
            onServer: (p, b) =>
            {
                p.Network.Subscribe(p.Context, b.Upload, (NetworkConnection _, ReadOnlySpan<byte> _) => throw new InvalidOperationException("broken handler"));
                p.Network.Subscribe(p.Context, b.Upload, (NetworkConnection _, ReadOnlySpan<byte> payload) => seen.Add(payload.Length));
            },
            configure: h => h.GamePolicy = F.Policy.Log);

        pair.Client.Network.Send(pair.ClientConnection!, client.Upload, new byte[7]);
        pair.Frame();

        Assert.Equal([7], seen);
        Assert.Contains(pair.Server.Log.Entries, e => e.Exception?.Message == "broken handler" && e.Message.Contains(NetworkHarness.GameId, StringComparison.Ordinal));
    }

    [Fact]
    public void Stops_calling_a_revoked_handler()
    {
        var seen = new List<int>();
        NetworkSubscription? subscription = null;
        using Pair pair = Link(out Blobs client, out Blobs server, onServer: (p, b) => subscription = p.Network.Subscribe(p.Context, b.Upload, (NetworkConnection _, ReadOnlySpan<byte> payload) => seen.Add(payload.Length)));

        Assert.True(server.Upload.HasHandlers);
        pair.Client.Network.Send(pair.ClientConnection!, client.Upload, new byte[1]);
        pair.Frame();
        subscription!.Dispose();
        pair.Client.Network.Send(pair.ClientConnection!, client.Upload, new byte[2]);
        pair.Frame();

        Assert.Equal([1], seen);
        Assert.False(server.Upload.HasHandlers);
    }

    [Fact]
    public void Sending_and_receiving_allocate_nothing_once_the_queues_have_grown()
    {
        long sum = 0;
        using Pair pair = Link(out Blobs client, out Blobs server, onServer: (p, b) => p.Network.Subscribe(p.Context, b.Upload, (NetworkConnection _, ReadOnlySpan<byte> payload) => sum += payload[0]), encrypt: false);
        byte[] payload = Pattern(600, seed: 1);
        var outbox = new Outbox();
        for (int i = 0; i < 8; i++)
        {
            outbox.Append(server.Upload.Id, payload, NetworkChannels.TargetPacketSize);
        }

        // A packet as the server reads it, with several messages.
        byte[] packet = outbox.GetPacket(0).ToArray();
        Exchange(pair, client, payload, packet);
        pair.Frame();

        // The runtime may allocate now and then on this thread, such as while it compiles methods again: a round without allocation must come.
        long allocated = -1;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            Exchange(pair, client, payload, packet);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            // The frame hands the queued packets to the transport of the tests, which copies them.
            pair.Frame();
        }

        Assert.Equal(0, allocated);
        Assert.True(sum > 0);
    }

    private static void Exchange(Pair pair, Blobs client, byte[] payload, byte[] packet)
    {
        for (int i = 0; i < 8; i++)
        {
            pair.Client.Network.Send(pair.ClientConnection!, client.Upload, payload);
        }

        pair.Server.Service.Receive(pair.ServerConnection, NetworkChannel.Messages, packet);
    }

    private static byte[] Pattern(int size, int seed)
    {
        var bytes = new byte[size];
        for (int i = 0; i < size; i++)
        {
            bytes[i] = (byte)((i * 31) + seed);
        }

        return bytes;
    }

    private static Pair Link(
        out Blobs client,
        out Blobs server,
        Action<Probe, Blobs>? onServer = null,
        Action<Probe, Blobs>? onClient = null,
        Action<LinkTransport>? onClientLink = null,
        Action<NetworkHarness>? configure = null,
        bool encrypt = true)
    {
        Blobs? clientBlobs = null;
        Blobs? serverBlobs = null;
        Pair pair = MessageTests.Link(
            new LinkHub(),
            server: p =>
            {
                serverBlobs = new Blobs(p.Network);
                onServer?.Invoke(p, serverBlobs);
            },
            client: p =>
            {
                clientBlobs = new Blobs(p.Network);
                onClient?.Invoke(p, clientBlobs);
            },
            onClientLink: onClientLink,
            configure: configure,
            encrypt: encrypt);
        client = clientBlobs!;
        server = serverBlobs!;
        return pair;
    }

    /// <summary>The byte message types of the tests, declared the same way on both sides.</summary>
    private sealed class Blobs(INetwork network)
    {
        /// <summary>Gets a reliable payload from clients, as large as a channel carries, with no rate limit.</summary>
        public ByteMessageType Upload { get; } = network.DeclareBytes("example.upload", NetworkChannel.Messages, MessageDirection.ClientToServer, NetworkChannels.MaxReliableMessageSize, MessageRate.Unlimited);

        /// <summary>Gets a reliable payload from the server, on the channel of chunks.</summary>
        public ByteMessageType Map { get; } = network.DeclareBytes("example.map", NetworkChannel.Chunks, MessageDirection.ServerToClient, NetworkChannels.MaxReliableMessageSize);

        /// <summary>Gets a small unreliable payload both ways.</summary>
        public ByteMessageType Small { get; } = network.DeclareBytes("example.small", NetworkChannel.UnreliableMessages, MessageDirection.Both, 16, MessageRate.Unlimited);

        /// <summary>Gets a payload from clients at a low rate: bursts of 2, one per second.</summary>
        public ByteMessageType Limited { get; } = network.DeclareBytes("example.limited", NetworkChannel.Messages, MessageDirection.ClientToServer, 16, new MessageRate(1, 2));
    }
}
