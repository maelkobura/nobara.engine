// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Network;

/// <summary>Where a connection is in its life.</summary>
public enum ConnectionState
{
    /// <summary>A client waits for the transport of the server to answer.</summary>
    Connecting,

    /// <summary>The two sides run the handshake: keys, authentication, compatibility, tables, and the entry into the world. Messages of modules do not flow yet.</summary>
    Handshaking,

    /// <summary>The player entered the world: messages flow both ways.</summary>
    Connected,

    /// <summary>The connection is closed for good; <see cref="NetworkConnection.DisconnectReason"/> says why.</summary>
    Disconnected,
}

/// <summary>
/// A connection between this context and another: on a server, one per
/// client; on a client, the one to the server. nNetwork creates it, and it
/// stays valid after it closes, with its last counters.
/// </summary>
/// <remarks>Read it on the loop thread of the context.</remarks>
public sealed class NetworkConnection
{
    private readonly ChannelStatistics[] _channels = new ChannelStatistics[NetworkChannels.Count];
    private readonly Outbox[] _outboxes = new Outbox[NetworkChannels.Count];
    private RateBucket[] _rates = [];
    private byte[] _sendBuffer = new byte[NetworkChannels.TargetPacketSize + PacketCipher.Overhead];
    private byte[] _receiveBuffer = new byte[NetworkChannels.TargetPacketSize + PacketCipher.Overhead];
    private TransportStatistics _lastTransportStatistics;

    internal NetworkConnection(int id, TransportBinding transport, int peer, string remoteAddress, ConnectionState state)
    {
        Id = id;
        Binding = transport;
        Peer = peer;
        RemoteAddress = remoteAddress;
        State = state;
        for (int i = 0; i < _outboxes.Length; i++)
        {
            _outboxes[i] = new Outbox();
        }
    }

    /// <summary>Gets the number of the connection, unique in its context for the life of the process.</summary>
    public int Id { get; }

    /// <summary>Gets the name of the transport that carries the connection, such as <c>udp</c>.</summary>
    public string Transport => Binding.Transport.Name;

    /// <summary>Gets the address of the other side, for logs.</summary>
    public string RemoteAddress { get; internal set; }

    /// <summary>Gets where the connection is in its life.</summary>
    public ConnectionState State { get; internal set; }

    /// <summary>Gets why the connection closed, once <see cref="State"/> is <see cref="ConnectionState.Disconnected"/>.</summary>
    public DisconnectReason? DisconnectReason { get; internal set; }

    /// <summary>Gets the messages a server rejected from this connection, malformed, unknown, too large, or too frequent.</summary>
    public long RejectedMessages { get; internal set; }

    /// <summary>Gets the time a packet takes to go to the other side and back, as the transport last measured it.</summary>
    public TimeSpan RoundTripTime
    {
        [HotPath]
        get => Statistics.RoundTripTime;
    }

    /// <summary>
    /// Gets the counters of the transport for this connection, headers and
    /// resends included. Once the connection closes, the last counters read.
    /// </summary>
    public TransportStatistics Statistics
    {
        [HotPath]
        get
        {
            if (State != ConnectionState.Disconnected)
            {
                _lastTransportStatistics = Binding.Transport.GetStatistics(Peer);
            }

            return _lastTransportStatistics;
        }
    }

    /// <summary>Gets the player of the connection, once it is <see cref="ConnectionState.Connected"/>: the client on a server, the local player on a client.</summary>
    public NetworkPlayer? Player { get; internal set; }

    /// <summary>Gets why the handshake was refused, when <see cref="DisconnectReason"/> is <see cref="Network.DisconnectReason.Refused"/>.</summary>
    public ConnectionRefusal? Refusal { get; internal set; }

    /// <summary>Gets whether the packets of the connection are encrypted.</summary>
    public bool IsEncrypted => Cipher is not null;

    /// <summary>Gets the identity key the server proved it holds, on a client, once the keys are exchanged; <see langword="null"/> without encryption.</summary>
    public ServerIdentity? ServerIdentity { get; internal set; }

    /// <summary>
    /// Gets the identity of the world of the server, once the connection is
    /// <see cref="ConnectionState.Connected"/>: on a client, the one the server
    /// sent as the player entered the world; on a server, the one sent to this
    /// client. <see cref="Guid.Empty"/> when the server has none (see
    /// <see cref="INetworkPlayers.SetWorldId"/>).
    /// </summary>
    public Guid WorldId { get; internal set; }

    internal TransportBinding Binding { get; }

    internal int Peer { get; }

    /// <summary>Gets the handshake in progress, or <see langword="null"/> before and after it.</summary>
    internal HandshakeState? Handshake { get; set; }

    /// <summary>Gets the encryption of the packets, once the keys are exchanged.</summary>
    internal PacketCipher? Cipher { get; set; }

    /// <summary>Gets the session index tables, by registration, once received.</summary>
    internal SessionTable?[] Tables { get; set; } = [];

    /// <summary>Gets whether the connection waits for the other side to read a refusal before it closes.</summary>
    internal bool Closing { get; set; }

    /// <summary>Gets when a closing connection closes, in seconds of the clock of the network.</summary>
    internal double CloseTime { get; set; }

    /// <summary>Gets the level of the bucket of rejections: a server closes the connection when it runs out.</summary>
    internal double RejectionTokens { get; set; }

    internal double RejectionTime { get; set; }

    /// <summary>Gets whether a server closes the connection after the packets of this frame, for too many rejections.</summary>
    internal bool CutPending { get; set; }

    /// <summary>Gets or sets the inputs a server keeps for this client, from its first packet of inputs.</summary>
    internal ServerInputQueue? Inputs { get; set; }

    /// <summary>Gets the bot of the connection, for a connection that a bot of a client context opened.</summary>
    internal NetworkBot? Bot { get; init; }

    /// <summary>Gets the counters of nNetwork for one channel of this connection.</summary>
    /// <param name="channel">The channel.</param>
    /// <returns>The counters, since the connection began.</returns>
    [HotPath]
    public ChannelStatistics GetChannelStatistics(NetworkChannel channel) => _channels[(int)channel];

    /// <summary>
    /// Gets the largest message that a channel of this connection carries now:
    /// on a reliable channel, <see cref="NetworkChannels.MaxReliableMessageSize"/>;
    /// on an unreliable one, what fits in one packet of the path, which grows
    /// while the transport discovers it, up to <see cref="NetworkChannels.MaxUnreliableMessageSize"/>.
    /// A longer unreliable message is dropped and counted.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <returns>The size in bytes; for an unreliable channel, 0 once the connection is closed.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="channel"/> is not a channel.</exception>
    [HotPath]
    public int GetMaxMessageSize(NetworkChannel channel)
    {
        if (NetworkChannels.IsReliable(channel))
        {
            return NetworkChannels.MaxReliableMessageSize;
        }

        if (State == ConnectionState.Disconnected)
        {
            return 0;
        }

        int overhead = Cipher is null ? 0 : PacketCipher.Overhead;
        int packet = Math.Min(NetworkChannels.TargetPacketSize, Binding.Transport.GetMaxPacketSize(Peer, channel) - overhead);
        return Math.Clamp(packet - NetworkChannels.MessageHeaderMaxSize, 0, NetworkChannels.MaxUnreliableMessageSize);
    }

    /// <inheritdoc/>
    public override string ToString() => $"connection {Id} ({Transport} {RemoteAddress})";

    [HotPath]
    internal ref ChannelStatistics Channel(NetworkChannel channel) => ref _channels[(int)channel];

    [HotPath]
    internal Outbox GetOutbox(NetworkChannel channel) => _outboxes[(int)channel];

    /// <summary>Gets the rate bucket of a message type, growing the table when types were declared after the connection began.</summary>
    [HotPath]
    internal ref RateBucket Rate(int typeIndex)
    {
        if (typeIndex >= _rates.Length)
        {
            Array.Resize(ref _rates, Math.Max(typeIndex + 1, _rates.Length * 2));
        }

        return ref _rates[typeIndex];
    }

    /// <summary>Gets the table of a registration, or <see langword="null"/>.</summary>
    [HotPath]
    internal SessionTable? GetTable(int index) => (uint)index < (uint)Tables.Length ? Tables[index] : null;

    /// <summary>Gets a buffer of at least a length, kept for the packets of the connection: one to encrypt, another to decrypt.</summary>
    [HotPath]
    internal Span<byte> Buffer(bool sending, int length)
    {
        ref byte[] buffer = ref sending ? ref _sendBuffer : ref _receiveBuffer;
        if (buffer.Length < length)
        {
            buffer = GC.AllocateUninitializedArray<byte>(Math.Max(length, buffer.Length * 2));
        }

        return buffer;
    }

    internal void Close(DisconnectReason reason)
    {
        _lastTransportStatistics = Binding.Transport.GetStatistics(Peer);
        State = ConnectionState.Disconnected;
        DisconnectReason = reason;
        foreach (Outbox outbox in _outboxes)
        {
            outbox.Clear();
        }

        Handshake?.Dispose();
        Handshake = null;
        Cipher?.Dispose();
        Cipher = null;
        Closing = false;
    }
}

/// <summary>The counters of nNetwork for one channel of a connection.</summary>
/// <remarks>Bytes count the messages with their headers, not the headers of the transport.</remarks>
public struct ChannelStatistics
{
    /// <summary>Gets the messages queued for the transport.</summary>
    public long MessagesSent { get; internal set; }

    /// <summary>Gets the messages received and accepted.</summary>
    public long MessagesReceived { get; internal set; }

    /// <summary>Gets the packets handed to the transport.</summary>
    public long PacketsSent { get; internal set; }

    /// <summary>Gets the packets received.</summary>
    public long PacketsReceived { get; internal set; }

    /// <summary>Gets the bytes of the packets handed to the transport.</summary>
    public long BytesSent { get; internal set; }

    /// <summary>Gets the bytes of the packets received.</summary>
    public long BytesReceived { get; internal set; }

    /// <summary>Gets the messages rejected on receipt.</summary>
    public long MessagesRejected { get; internal set; }

    /// <summary>Gets the messages that could not be queued: too large for one packet of an unreliable channel.</summary>
    public long MessagesDropped { get; internal set; }

    /// <summary>Gets the encrypted packets received a second time, or too late for the window against replays, and dropped.</summary>
    public long PacketsReplayed { get; internal set; }

    /// <summary>Gets the encrypted packets that did not decrypt, altered or forged, and dropped as rejections.</summary>
    public long PacketsForged { get; internal set; }
}

/// <summary>The bucket that limits the rate of one message type on one connection.</summary>
internal struct RateBucket
{
    public double Tokens;
    public double Time;
    public bool Started;
}
