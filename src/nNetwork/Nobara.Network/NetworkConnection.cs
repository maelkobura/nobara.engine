// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Network;

/// <summary>Where a connection is in its life.</summary>
public enum ConnectionState
{
    /// <summary>A client waits for the server to answer.</summary>
    Connecting,

    /// <summary>Messages flow both ways.</summary>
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
    public TimeSpan RoundTripTime => Statistics.RoundTripTime;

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

    internal TransportBinding Binding { get; }

    internal int Peer { get; }

    /// <summary>Gets the level of the bucket of rejections: a server closes the connection when it runs out.</summary>
    internal double RejectionTokens { get; set; }

    internal double RejectionTime { get; set; }

    /// <summary>Gets whether a server closes the connection after the packets of this frame, for too many rejections.</summary>
    internal bool CutPending { get; set; }

    /// <summary>Gets the counters of nNetwork for one channel of this connection.</summary>
    /// <param name="channel">The channel.</param>
    /// <returns>The counters, since the connection began.</returns>
    [HotPath]
    public ChannelStatistics GetChannelStatistics(NetworkChannel channel) => _channels[(int)channel];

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

    internal void Close(DisconnectReason reason)
    {
        _lastTransportStatistics = Binding.Transport.GetStatistics(Peer);
        State = ConnectionState.Disconnected;
        DisconnectReason = reason;
        foreach (Outbox outbox in _outboxes)
        {
            outbox.Clear();
        }
    }
}

/// <summary>The counters of nNetwork for one channel of a connection.</summary>
/// <remarks>Bytes count the messages with their headers, not the headers of the transport.</remarks>
public struct ChannelStatistics
{
    /// <summary>Gets the messages handed to the transport.</summary>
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

    /// <summary>Gets the messages that could not be sent: too large for one packet of an unreliable channel, or refused by the transport.</summary>
    public long MessagesDropped { get; internal set; }
}

/// <summary>The bucket that limits the rate of one message type on one connection.</summary>
internal struct RateBucket
{
    public double Tokens;
    public double Time;
    public bool Started;
}
