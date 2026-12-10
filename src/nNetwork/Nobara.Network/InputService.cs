// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.InteropServices;
using Nobara.Core;
using Nobara.Core.Configuration;
using Nobara.Core.Logging;

namespace Nobara.Network;

/// <summary>What the inputs need from the ticks of the context, given by the game time module.</summary>
internal interface IInputClockHost
{
    /// <summary>Gets the last tick the context ran.</summary>
    ulong LocalTick
    {
        [HotPath]
        get;
    }

    /// <summary>Gets the number of ticks per second.</summary>
    double TickRate
    {
        [HotPath]
        get;
    }

    /// <summary>Sets the factor on the speed of the ticks, on a client.</summary>
    [HotPath]
    void SetCadence(double cadence);
}

/// <summary>
/// The inputs of one context: <see cref="INetworkInputs"/>. On a client, the
/// inputs submitted and the clock; on a server, a queue for each client and
/// the feedback that tells each client how early its inputs arrive.
/// </summary>
/// <remarks>
/// <para>
/// A packet of inputs is a byte message of the declared name, on the channel
/// <see cref="NetworkChannel.Inputs"/>: the newest tick (variable-length
/// integer), the number of inputs (one byte, at least 1), then the inputs
/// from the oldest tick to the newest, each in full, bit after bit.
/// </para>
/// <para>
/// The feedback (<see cref="InputFeedback"/>) goes to each client in the world
/// once per frame of the server in which a tick ran, on the same channel.
/// </para>
/// </remarks>
internal sealed class InputService : INetworkInputs
{
    /// <summary>The name of the feedback message.</summary>
    public const string FeedbackName = "network.input_feedback";

    /// <summary>The most inputs in one packet.</summary>
    public const int MaxInputsPerPacket = 32;

    /// <summary>The packets of inputs a server accepts from one client for each of its ticks, on average.</summary>
    public const double PacketsPerTick = 2;

    /// <summary>The packets of inputs a server accepts from one client in a burst.</summary>
    public const int PacketBurst = 60;

    private readonly NetworkService _network;
    private readonly bool _isServer;
    private readonly Logger _logger;
    private IInputClockHost? _host;
    private InputCodec? _codec;
    private ByteMessageType? _packetType;
    private MessageType<InputFeedback>? _feedbackType;
    private byte[] _packet = [];
    private byte[] _discard = [];
    private byte[] _wire = [];
    private int _maxPerPacket;
    private int _redundancy = 5;
    private int _queueCapacity = 16;
    private double _targetLead = 2;
    private ulong _lastFeedbackTick;
    private NetworkConnection? _server;
    private ClientInputStream? _stream;
    private ClockController _clock = new(2);

    public InputService(NetworkService network, ModuleContext context)
    {
        _network = network;
        _isServer = context.Side == Side.Server;
        _logger = context.Logger;
    }

    public bool IsAvailable => _host is not null;

    public ulong Tick
    {
        get
        {
            if (_host is null)
            {
                return 0;
            }

            if (_isServer)
            {
                return _host.LocalTick;
            }

            return _clock.IsSynchronized ? _clock.ToNetwork(_host.LocalTick) : 0;
        }
    }

    public bool IsSynchronized => _isServer || _clock.IsSynchronized;

    public ClientClockStatistics Clock => _isServer || _server is null
        ? default
        : new ClientClockStatistics(_server.RoundTripTime, _clock.Lead, _clock.TargetLead, _clock.Cadence, _clock.Jumps);

    /// <summary>Gets the number of inputs a client repeats in each packet.</summary>
    public int Redundancy => _redundancy;

    /// <summary>Reads the configuration, at initialization.</summary>
    public void Configure(ModuleSettings settings)
    {
        if (_isServer)
        {
            _queueCapacity = settings.GetInt(NetworkSettings.InputQueue);
        }
        else
        {
            _redundancy = settings.GetInt(NetworkSettings.InputRedundancy);
            _targetLead = settings.GetInt(NetworkSettings.InputLead);
            _clock = new ClockController(_targetLead);
        }
    }

    /// <summary>Turns the inputs on, once the game time module gives the ticks: declares the feedback.</summary>
    public void Enable(IInputClockHost host, ModuleContext context)
    {
        _host = host;
        _feedbackType = _network.Declare<InputFeedback>(FeedbackName, NetworkChannel.Inputs, MessageDirection.ServerToClient, MessageRate.Unlimited);
        if (!_isServer)
        {
            _network.Subscribe(context, _feedbackType, OnFeedback);
            _network.SubscribeConnections(context, OnConnectionChanged);
        }
    }

    public InputType<TInput> Declare<TInput>(string name)
        where TInput : unmanaged, INetSerializable<TInput>
    {
        if (_host is null)
        {
            throw new InvalidOperationException("The inputs need the game time module (nobara.game), which runs the ticks; it is not active in this context.");
        }

        if (_codec is not null)
        {
            throw new InvalidOperationException($"The input type '{_packetType!.Name}' is declared already; a context has one type of inputs.");
        }

        var codec = new InputCodec<TInput>();
        int headerBytes = 10 + 1;
        int perPacket = Math.Min(MaxInputsPerPacket, (NetworkChannels.MaxUnreliableMessageSize - headerBytes) * 8 / Math.Max(1, codec.MaxBits));
        if (perPacket < 1)
        {
            throw new ArgumentException($"An input of type {typeof(TInput).Name} takes up to {(codec.MaxBits + 7) / 8} bytes, more than a packet of inputs carries.", nameof(TInput));
        }

        int maxSize = headerBytes + (((perPacket * codec.MaxBits) + 7) / 8);
        ByteMessageType packetType = _network.DeclareBytes(name, NetworkChannel.Inputs, MessageDirection.ClientToServer, maxSize, MessageRate.Unlimited);
        _codec = codec;
        _packetType = packetType;
        _maxPerPacket = perPacket;
        _redundancy = Math.Clamp(_redundancy, 1, perPacket);
        _packet = new byte[maxSize];
        _discard = new byte[codec.Size];
        _wire = new byte[(codec.MaxBits + 7) / 8];
        if (_isServer)
        {
            _network.Subscribe(_network.Context, packetType, OnPacket);
        }
        else
        {
            _stream = new ClientInputStream(codec.Size);
        }

        return new InputType<TInput>(name, this);
    }

    public bool Submit<TInput>(InputType<TInput> type, in TInput input)
        where TInput : unmanaged, INetSerializable<TInput>
    {
        Require(type);
        if (_isServer || _server is not { State: ConnectionState.Connected } || !_clock.IsSynchronized || _stream is null)
        {
            return false;
        }

        // Kept as the server reads it, quantized: a prediction replays what the server applies, not what the player gave.
        var writer = new BitWriter(_wire);
        TInput.Write(ref writer, input);
        var reader = new BitReader(_wire.AsSpan(0, writer.BytesWritten));
        if (writer.HasError || !TInput.Read(ref reader, out TInput kept))
        {
            kept = input;
        }

        ulong tick = _clock.ToNetwork(_host!.LocalTick);
        Span<byte> slot = _stream.Write(tick);
        MemoryMarshal.Write(slot, in kept);
        return true;
    }

    public bool TryGetSubmitted<TInput>(InputType<TInput> type, ulong tick, out TInput input)
        where TInput : unmanaged, INetSerializable<TInput>
    {
        Require(type);
        if (_isServer || _stream is null || !_stream.TryReadExact(tick, out ReadOnlySpan<byte> bytes))
        {
            input = default;
            return false;
        }

        input = MemoryMarshal.Read<TInput>(bytes);
        return true;
    }

    public bool TryGet<TInput>(InputType<TInput> type, NetworkConnection connection, out TInput input)
        where TInput : unmanaged, INetSerializable<TInput>
    {
        Require(type);
        ArgumentNullException.ThrowIfNull(connection);
        if (!_isServer || connection.Inputs is not { HasCurrent: true } queue)
        {
            input = default;
            return false;
        }

        input = MemoryMarshal.Read<TInput>(queue.Current);
        return true;
    }

    public InputStatistics GetStatistics(NetworkConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (connection.Inputs is not { } queue)
        {
            return default;
        }

        return new InputStatistics(queue.Received, queue.Repeated, queue.Late, queue.Rejected, queue.Queued, queue.NewestTick);
    }

    /// <summary>On a server, moves the queue of each client to the tick that starts, before the logic reads the inputs.</summary>
    [HotPath]
    public void BeginServerTick(ulong tick)
    {
        IReadOnlyList<NetworkConnection> connections = _network.Connections;
        for (int i = 0; i < connections.Count; i++)
        {
            if (connections[i].Inputs is { } queue)
            {
                queue.Tokens = Math.Min(PacketBurst, queue.Tokens + PacketsPerTick);
                queue.Consume(tick);
            }
        }
    }

    /// <summary>At the end of a frame, before the packets leave: the client sends its inputs, the server its feedback.</summary>
    [HotPath]
    public void Flush()
    {
        if (_host is null)
        {
            return;
        }

        if (_isServer)
        {
            SendFeedback();
        }
        else
        {
            SendInputs();
        }
    }

    [HotPath]
    private void SendFeedback()
    {
        ulong tick = _host!.LocalTick;
        if (tick == _lastFeedbackTick)
        {
            return;
        }

        _lastFeedbackTick = tick;
        IReadOnlyList<NetworkConnection> connections = _network.Connections;
        for (int i = 0; i < connections.Count; i++)
        {
            NetworkConnection connection = connections[i];
            if (connection.State != ConnectionState.Connected)
            {
                continue;
            }

            var feedback = new InputFeedback { Tick = tick };
            if (connection.Inputs is { } queue)
            {
                feedback.Acknowledged = queue.Acknowledged();
                if (queue.Margin != int.MaxValue)
                {
                    feedback.Measured = true;
                    feedback.Margin = (short)Math.Clamp(queue.Margin, short.MinValue, short.MaxValue);
                    queue.Margin = int.MaxValue;
                }
            }

            _network.Send(connection, _feedbackType!, feedback);
        }
    }

    [HotPath]
    private void SendInputs()
    {
        if (_stream is null || _server is not { State: ConnectionState.Connected })
        {
            return;
        }

        SendInputs(_server, _stream);
    }

    /// <summary>
    /// Sends the inputs of a stream that the server has not acknowledged, up to
    /// the redundancy, when the stream has a newer input than it sent: the
    /// client sends its own, and each bot its stream.
    /// </summary>
    /// <param name="server">The connection to the server.</param>
    /// <param name="stream">The inputs submitted on that connection.</param>
    [HotPath]
    internal void SendInputs(NetworkConnection server, ClientInputStream stream)
    {
        if (stream.Newest <= stream.Sent)
        {
            return;
        }

        ulong newest = stream.Newest;
        ulong oldest = newest + 1 - (ulong)Math.Min((long)_redundancy, (long)newest);
        if (stream.Acknowledged >= oldest && stream.Acknowledged < newest)
        {
            oldest = stream.Acknowledged + 1;
        }

        // The oldest tick with an input kept: a client that submitted only from a later tick starts there.
        while (oldest < newest && !stream.TryRead(oldest, out _))
        {
            oldest++;
        }

        int count = (int)(newest - oldest + 1);
        var writer = new BitWriter(_packet);
        writer.WriteVarUInt64(newest);
        writer.WriteByte((byte)count);
        for (ulong tick = oldest; tick <= newest; tick++)
        {
            stream.TryRead(tick, out ReadOnlySpan<byte> input);
            _codec!.Write(ref writer, input);
        }

        stream.Sent = newest;
        if (!writer.HasError)
        {
            _network.Send(server, _packetType!, _packet.AsSpan(0, writer.BytesWritten));
        }
    }

    /// <summary>Gets the size of an input of the declared type, or 0 when no type is declared.</summary>
    internal int InputSize
    {
        [HotPath]
        get => _codec?.Size ?? 0;
    }

    /// <summary>Gets the feedback message, once the inputs are on.</summary>
    internal MessageType<InputFeedback>? FeedbackType
    {
        [HotPath]
        get => _feedbackType;
    }

    /// <summary>Gets what runs the ticks of the context, once the inputs are on.</summary>
    internal IInputClockHost? Host
    {
        [HotPath]
        get => _host;
    }

    /// <summary>Gets how many ticks ahead of the server a client aims to run.</summary>
    internal double TargetLead => _targetLead;

    /// <summary>Checks that an input type is the one of this context.</summary>
    /// <param name="type">The input type.</param>
    [HotPath]
    internal void RequireType<TInput>(InputType<TInput> type)
        where TInput : unmanaged, INetSerializable<TInput> => Require(type);

    private void OnPacket(NetworkConnection sender, ReadOnlySpan<byte> payload)
    {
        ServerInputQueue queue = sender.Inputs ??= new ServerInputQueue(_queueCapacity, _codec!.Size);
        if (queue.Tokens < 0)
        {
            queue.Tokens = PacketBurst;
        }

        if (queue.Tokens < 1)
        {
            _network.RejectPayload(sender, _packetType!, Rejection.TooFrequent);
            return;
        }

        queue.Tokens -= 1;
        var reader = new BitReader(payload);
        ulong newest = reader.ReadVarUInt64();
        int count = reader.ReadByte();
        if (reader.HasError || count < 1 || count > _maxPerPacket || newest < (ulong)count)
        {
            _network.RejectPayload(sender, _packetType!, Rejection.Malformed);
            return;
        }

        ulong next = _host!.LocalTick + 1;
        ulong limit = next + (ulong)queue.Capacity;
        ulong first = newest - (ulong)count + 1;
        Span<byte> discard = _discard;
        for (ulong tick = first; tick <= newest; tick++)
        {
            Span<byte> slot = tick >= next && tick < limit ? queue.Reserve(tick) : default;
            bool keep = !slot.IsEmpty;
            if (!_codec!.Read(ref reader, keep ? slot : discard))
            {
                _network.RejectPayload(sender, _packetType!, Rejection.Malformed);
                return;
            }

            if (keep)
            {
                queue.Commit(tick);
            }
            else if (tick >= limit)
            {
                queue.Rejected++;
            }
        }

        if (reader.RemainingBits >= 8)
        {
            // Bytes after the inputs: not a packet of inputs. What was queued stays; the inputs decoded well.
            _network.RejectPayload(sender, _packetType!, Rejection.Malformed);
            return;
        }

        if (newest < next)
        {
            queue.Late++;
        }

        int margin = (int)Math.Clamp((long)newest - (long)next, int.MinValue + 1, int.MaxValue - 1);
        queue.Margin = Math.Min(queue.Margin, margin);
    }

    private void OnFeedback(NetworkConnection sender, in InputFeedback feedback)
    {
        if (sender != _server || _host is null)
        {
            return;
        }

        double roundTripTicks = sender.RoundTripTime.TotalSeconds * _host.TickRate;
        bool wasSynchronized = _clock.IsSynchronized;
        long jumps = _clock.Jumps;
        _clock.OnFeedback(feedback.Tick, feedback.Margin, feedback.Measured, _host.LocalTick, roundTripTicks);
        if (_clock.Jumps != jumps && wasSynchronized)
        {
            _logger.Debug($"The clock of the inputs jumped to tick {_clock.ToNetwork(_host.LocalTick)}: the inputs reached the server too far from their tick.");
        }

        if (_stream is not null && feedback.Acknowledged > _stream.Acknowledged && feedback.Acknowledged <= _stream.Newest)
        {
            _stream.Acknowledged = feedback.Acknowledged;
        }

        _host.SetCadence(_clock.Cadence);
    }

    private void OnConnectionChanged(NetworkConnection connection)
    {
        if (connection.State == ConnectionState.Connected && _server is null)
        {
            _server = connection;
            _clock = new ClockController(_targetLead);
            _stream?.Clear();
        }
        else if (connection == _server && connection.State == ConnectionState.Disconnected)
        {
            _server = null;
            _clock = new ClockController(_targetLead);
            _stream?.Clear();
            _host?.SetCadence(1);
        }
    }

    [HotPath]
    private void Require<TInput>(InputType<TInput> type)
        where TInput : unmanaged, INetSerializable<TInput>
    {
        ArgumentNullException.ThrowIfNull(type);
        if (type.Owner != this)
        {
            throw new ArgumentException($"The {type} was declared by another context.", nameof(type));
        }
    }
}

/// <summary>
/// What a server tells a client about its inputs, once per frame in which a
/// tick ran: its tick, the inputs it holds, and how early they arrived.
/// </summary>
[NetSerializable]
internal partial struct InputFeedback
{
    /// <summary>The last tick the server ran.</summary>
    [NetVarInt]
    public ulong Tick;

    /// <summary>The newest tick up to which the server holds every input, or the last tick it ran.</summary>
    [NetVarInt]
    public ulong Acknowledged;

    /// <summary>Whether the server received inputs since its previous feedback, so that <see cref="Margin"/> means something.</summary>
    public bool Measured;

    /// <summary>The smallest margin of the packets received since the previous feedback: the newest tick of a packet, less the next tick of the server when it arrived.</summary>
    [NetVarInt]
    public short Margin;
}
