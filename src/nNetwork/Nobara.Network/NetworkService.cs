// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Core.Loop;

namespace Nobara.Network;

/// <summary>Why a server, or a client, rejected a received message.</summary>
internal enum Rejection
{
    /// <summary>The bytes are not a message: a truncated header, or bytes its type cannot decode.</summary>
    Malformed,

    /// <summary>No type of the context has that identifier.</summary>
    UnknownType,

    /// <summary>The type travels on another channel.</summary>
    WrongChannel,

    /// <summary>This side does not receive the type.</summary>
    WrongDirection,

    /// <summary>Longer than the largest message of its type.</summary>
    TooLarge,

    /// <summary>More frequent than the rate of its type.</summary>
    TooFrequent,

    /// <summary>A message of a module before the handshake ended, or a record of the handshake after it.</summary>
    OutOfHandshake,

    /// <summary>An encrypted packet that did not decrypt.</summary>
    Forged,

    /// <summary>A request that only the client of the same process, the host, may make.</summary>
    NotHost,
}

/// <summary>The network of one context: <see cref="INetwork"/> and <see cref="INetworkTransports"/>.</summary>
internal sealed partial class NetworkService : INetwork, INetworkTransports
{
    private readonly ModuleContext _context;
    private readonly Logger _logger;
    private readonly bool _isServer;
    private readonly List<TransportBinding> _bindings = [];
    private readonly List<string> _transportNames = [];
    private readonly List<NetworkConnection> _connections = [];
    private readonly List<NetworkConnection> _pendingCuts = [];
    private readonly List<NetworkConnection> _botConnections = [];
    private readonly List<TransportBinding> _botBindings = [];
    private readonly List<TransportBinding> _retiredBindings = [];
    private readonly List<TransportBinding> _idleClientBindings = [];
    private readonly List<MessageType> _types = [];
    private readonly Dictionary<uint, MessageType> _typesById = [];
    private readonly Dictionary<string, MessageType> _typesByName = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private readonly InterestAreaService _areas = new();
    private ConnectionSubscription[] _connectionHandlers = [];
    private byte[] _scratch = new byte[NetworkChannels.TargetPacketSize];
    private double _now;
    private int _nextConnectionId;
    private int _rejectionLimit;
    private TimeSpan _timeout = TimeSpan.FromSeconds(10);

    public NetworkService(ModuleContext context)
    {
        _context = context;
        _logger = context.Logger;
        _isServer = context.Side == Side.Server;
        _handshakeReceiver = ReceiveDuringHandshake;
        InputService = new InputService(this, context);
        ObjectService = new ObjectService(this, _isServer);
        BotService = new BotService(this, context);
    }

    /// <summary>Gets the bots of the context.</summary>
    internal BotService BotService { get; }

    public INetworkBots Bots => BotService;

    /// <summary>Gets the context of the network.</summary>
    internal ModuleContext Context => _context;

    /// <summary>Gets the inputs of the players and the clock of the client.</summary>
    internal InputService InputService { get; }

    public INetworkInputs Inputs => InputService;

    /// <summary>Gets the replicated objects.</summary>
    internal ObjectService ObjectService { get; }

    public INetworkObjects Objects => ObjectService;

    /// <summary>Gets or sets what sends the game time at the end of a frame, when the game time module is active.</summary>
    internal IFlushHook? GameTimeHook { get; set; }

    public NetworkRole Role { get; private set; }

    public INetworkTransports Transports => this;

    public NetworkBufferPool Buffers { get; } = new();

    public IInterestAreas Areas => _areas;

    /// <summary>Gets the areas of interest, for the code of nNetwork on the hot path.</summary>
    internal InterestAreaService AreaService
    {
        [HotPath]
        get => _areas;
    }

    public IReadOnlyList<NetworkConnection> Connections
    {
        [HotPath]
        get => _connections;
    }

    public IReadOnlyList<MessageType> MessageTypes
    {
        [HotPath]
        get => _types;
    }

    IReadOnlyList<string> INetworkTransports.Names => _transportNames;

    /// <summary>Reads the configuration, at initialization.</summary>
    public void Configure()
    {
        _timeout = TimeSpan.FromMilliseconds(_context.Settings.GetInt(NetworkSettings.Timeout));
        _rejectionLimit = _isServer ? _context.Settings.GetInt(NetworkSettings.RejectionLimit) : 0;
        _areas.Margin = _isServer ? _context.Settings.GetInt(NetworkSettings.AreaMargin) : InterestAreaService.DefaultMargin;
        InputService.Configure(_context.Settings);
        ObjectService.Configure();
        ConfigureHandshake();
    }

    public void Register(ModuleContext module, NetworkTransport transport)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(transport);
        string name = transport.Name;
        if (_transportNames.Contains(name))
        {
            throw new InvalidOperationException($"Module '{module.Module.Id}' cannot register the transport '{name}': a transport of that name is registered already.");
        }

        _bindings.Add(new TransportBinding(this, transport));
        _transportNames.Add(name);
        _logger.Debug($"Transport '{name}' registered by module '{module.Module.Id}'.");
    }

    public string Listen()
    {
        string address = _isServer ? _context.Settings.GetString(NetworkSettings.Address) : string.Empty;
        int port = _isServer ? _context.Settings.GetInt(NetworkSettings.Port) : 0;
        return Listen(INetworkTransports.UdpName, address + ":" + port.ToString(CultureInfo.InvariantCulture));
    }

    public string Listen(string transport, string address)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(address);
        if (!_isServer)
        {
            throw new InvalidOperationException("A client context does not listen; it connects to a server.");
        }

        TransportBinding binding = FindTransport(transport);
        if (binding.Transport.IsListening)
        {
            throw new InvalidOperationException($"The transport '{transport}' listens already.");
        }

        if (_encryption && !binding.Transport.IsSecure)
        {
            LoadIdentityKey();
        }

        var options = new TransportOptions(_context.Settings.GetInt(NetworkSettings.MaxConnections), _timeout);
        string bound = binding.Transport.Listen(address, options);
        Role = NetworkRole.Server;
        _logger.Info($"Listening with transport '{transport}' on {bound}.");
        if (!binding.Transport.IsInProcess)
        {
            OpenedToNetwork(transport, bound);
        }

        return bound;
    }

    public NetworkConnection Connect(string address, string transport = INetworkTransports.UdpName)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(transport);
        if (_isServer)
        {
            throw new InvalidOperationException("A server context does not connect; it listens.");
        }

        if (_connections.Count > 0)
        {
            throw new InvalidOperationException($"The client is connected to a server already ({_connections[0]}); disconnect first.");
        }

        TransportBinding binding = FindTransport(transport);
        StopIdleClientTransports();
        int peer = binding.Transport.Connect(address, new TransportOptions(1, _timeout));
        _opening = null;
        var connection = new NetworkConnection(++_nextConnectionId, binding, peer, address, ConnectionState.Connecting);
        binding.Peers[peer] = connection;
        _connections.Add(connection);
        Role = NetworkRole.Client;
        _logger.Info($"Connecting to {address} with transport '{transport}'.");
        return connection;
    }

    public void Disconnect(NetworkConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        Disconnect(connection, DisconnectReason.Closed);
    }

    public void Stop() => Shutdown(notify: true);

    /// <summary>Closes every connection and stops every transport.</summary>
    /// <param name="notify">Whether the handlers of connections hear the closings; not while modules stop.</param>
    public void Shutdown(bool notify)
    {
        BotService.StopAll();
        foreach (NetworkConnection connection in _connections.Concat(_botConnections).ToArray())
        {
            connection.Binding.Peers.Remove(connection.Peer);
            Close(connection, DisconnectReason.Closed, notify);
        }

        RetireBindings();

        foreach (TransportBinding binding in _bindings)
        {
            binding.Peers.Clear();
            binding.Transport.Stop();
        }

        _pendingCuts.Clear();
        _idleClientBindings.Clear();
        ClosedToNetwork();
        Role = NetworkRole.None;
    }

    public MessageType<TMessage> Declare<TMessage>(string name, NetworkChannel channel, MessageDirection direction, MessageRate? rate = null)
        where TMessage : unmanaged, INetSerializable<TMessage>
    {
        MessageRate limit = CheckDeclaration(name, channel, direction, rate);
        var type = new MessageType<TMessage>(name, channel, direction, limit, _types.Count);
        int largest = LargestMessage(channel);
        if (type.MaxSize > largest)
        {
            throw new ArgumentException($"The message '{name}' takes up to {type.MaxSize} bytes, more than the {largest} bytes that the channel {channel} carries.", nameof(TMessage));
        }

        AddType(type);
        if (type.MaxSize > _scratch.Length)
        {
            _scratch = new byte[type.MaxSize];
        }

        return type;
    }

    public ByteMessageType DeclareBytes(string name, NetworkChannel channel, MessageDirection direction, int maxSize, MessageRate? rate = null)
    {
        MessageRate limit = CheckDeclaration(name, channel, direction, rate);
        int largest = LargestMessage(channel);
        if (maxSize < 1 || maxSize > largest)
        {
            throw new ArgumentOutOfRangeException(nameof(maxSize), maxSize, $"The largest message of '{name}' goes from 1 to the {largest} bytes that the channel {channel} carries.");
        }

        // Byte messages are copied straight into the queues: the scratch buffer of typed messages does not grow for them.
        var type = new ByteMessageType(name, channel, direction, limit, maxSize, _types.Count);
        AddType(type);
        return type;
    }

    public NetworkSubscription Subscribe<TMessage>(ModuleContext module, MessageType<TMessage> type, MessageHandler<TMessage> handler)
        where TMessage : unmanaged, INetSerializable<TMessage>
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(handler);
        RequireOwn(type);
        return type.Add(module, handler);
    }

    public NetworkSubscription Subscribe(ModuleContext module, ByteMessageType type, ByteMessageHandler handler)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(handler);
        RequireOwn(type);
        return type.Add(module, handler);
    }

    public NetworkSubscription SubscribeConnections(ModuleContext module, ConnectionHandler handler)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(handler);
        var subscription = new ConnectionSubscription(this, module, handler);
        lock (_gate)
        {
            _connectionHandlers = [.. _connectionHandlers, subscription];
        }

        return subscription;
    }

    [HotPath]
    public bool Send<TMessage>(NetworkConnection connection, MessageType<TMessage> type, in TMessage message)
        where TMessage : unmanaged, INetSerializable<TMessage>
    {
        RequireOwn(type);
        RequireSender(type);
        if (connection.State != ConnectionState.Connected)
        {
            return false;
        }

        int length = type.Write(_scratch, in message);
        Enqueue(connection, type, _scratch.AsSpan(0, length));
        return true;
    }

    [HotPath]
    public int SendToAll<TMessage>(MessageType<TMessage> type, in TMessage message)
        where TMessage : unmanaged, INetSerializable<TMessage>
    {
        RequireOwn(type);
        if (!_isServer)
        {
            throw new InvalidOperationException("Only a server sends to all its clients; a client sends to its server.");
        }

        RequireSender(type);
        int length = type.Write(_scratch, in message);
        ReadOnlySpan<byte> payload = _scratch.AsSpan(0, length);
        int count = 0;
        for (int i = 0; i < _connections.Count; i++)
        {
            NetworkConnection connection = _connections[i];
            if (connection.State == ConnectionState.Connected)
            {
                Enqueue(connection, type, payload);
                count++;
            }
        }

        return count;
    }

    [HotPath]
    public bool Send(NetworkConnection connection, ByteMessageType type, ReadOnlySpan<byte> payload)
    {
        RequireOwn(type);
        RequireSender(type);
        RequireFits(type, payload.Length);
        if (connection.State != ConnectionState.Connected)
        {
            return false;
        }

        Enqueue(connection, type, payload);
        return true;
    }

    [HotPath]
    public int SendToAll(ByteMessageType type, ReadOnlySpan<byte> payload)
    {
        RequireOwn(type);
        if (!_isServer)
        {
            throw new InvalidOperationException("Only a server sends to all its clients; a client sends to its server.");
        }

        RequireSender(type);
        RequireFits(type, payload.Length);
        int count = 0;
        for (int i = 0; i < _connections.Count; i++)
        {
            NetworkConnection connection = _connections[i];
            if (connection.State == ConnectionState.Connected)
            {
                Enqueue(connection, type, payload);
                count++;
            }
        }

        return count;
    }

    /// <summary>Receives what every transport has, and hands the messages to their handlers.</summary>
    /// <param name="elapsed">The real time since the previous frame.</param>
    public void Receive(TimeSpan elapsed)
    {
        _now += elapsed.TotalSeconds;
        BotService.StartWaiting();
        Poll();
        AdvanceHandshakes();
        ProcessCuts();
        RetireBindings();
        StopIdleClientTransports();
    }

    /// <summary>
    /// Starts the connection of a bot: a UDP transport of its own, which
    /// LiteNetLib runs on the loop thread, and a connection that the modules
    /// of the context do not see.
    /// </summary>
    /// <param name="bot">The bot.</param>
    /// <param name="address">The address of the server.</param>
    /// <returns>The connection, connecting.</returns>
    internal NetworkConnection ConnectBot(NetworkBot bot, string address)
    {
        var transport = new UdpTransport(manual: true);
        int peer;
        try
        {
            peer = transport.Connect(address, new TransportOptions(1, _timeout));
        }
        catch
        {
            transport.Dispose();
            throw;
        }

        var binding = new TransportBinding(this, transport);
        var connection = new NetworkConnection(++_nextConnectionId, binding, peer, address, ConnectionState.Connecting) { Bot = bot };
        binding.Peers[peer] = connection;
        _botBindings.Add(binding);
        _botConnections.Add(connection);
        _logger.Debug($"{bot} connecting to {address}.");
        return connection;
    }

    /// <summary>Stops the transports of the bots that closed, outside of their own events.</summary>
    private void RetireBindings()
    {
        foreach (TransportBinding binding in _retiredBindings)
        {
            // A last update sends what the bot queued, its notice of disconnection first.
            binding.Peers.Clear();
            binding.Transport.Flush();
            binding.Transport.Dispose();
        }

        _retiredBindings.Clear();
    }

    /// <summary>
    /// Stops the transports of a client whose last connection closed, outside of
    /// their own events, so that the client can connect again: a transport
    /// connects once until it stops.
    /// </summary>
    private void StopIdleClientTransports()
    {
        if (_idleClientBindings.Count == 0)
        {
            return;
        }

        foreach (TransportBinding binding in _idleClientBindings)
        {
            if (binding.Peers.Count == 0)
            {
                binding.Transport.Stop();
            }
        }

        _idleClientBindings.Clear();
    }

    /// <summary>Logs a step of a connection: at the information level for the connection of the client, at the debug level for a bot.</summary>
    private void Note(NetworkConnection connection, string message)
    {
        if (connection.Bot is null)
        {
            _logger.Info(message);
        }
        else
        {
            _logger.Debug(message);
        }
    }

    /// <summary>Hands the queued packets to the transports.</summary>
    [HotPath]
    public void Flush()
    {
        InputService.Flush();
        BotService.Flush();
        ObjectService.Flush();
        GameTimeHook?.BeforeFlush();
        FlushConnections(_connections);
        FlushConnections(_botConnections);
        FlushTransports();
    }

    /// <summary>Hands the queued packets of connections to their transports.</summary>
    [HotPath]
    private static void FlushConnections(List<NetworkConnection> connections)
    {
        for (int i = 0; i < connections.Count; i++)
        {
            NetworkConnection connection = connections[i];
            if (connection.State != ConnectionState.Connected)
            {
                continue;
            }

            for (int c = 0; c < NetworkChannels.Count; c++)
            {
                var channel = (NetworkChannel)c;
                Outbox outbox = connection.GetOutbox(channel);
                if (outbox.IsEmpty)
                {
                    continue;
                }

                ref ChannelStatistics statistics = ref connection.Channel(channel);
                int packets = outbox.PacketCount;
                for (int p = 0; p < packets; p++)
                {
                    ReadOnlySpan<byte> packet = outbox.GetPacket(p);
                    if (SendPacket(connection, channel, packet))
                    {
                        statistics.PacketsSent++;
                        statistics.BytesSent += packet.Length;
                    }
                }

                outbox.Clear();
            }
        }
    }

    /// <summary>Asks every transport to send what it queued.</summary>
    [HotPath]
    private void FlushTransports()
    {
        for (int i = 0; i < _bindings.Count; i++)
        {
            _bindings[i].Transport.Flush();
        }

        for (int i = 0; i < _botBindings.Count; i++)
        {
            _botBindings[i].Transport.Flush();
        }
    }

    /// <summary>Hands a packet to the transport of a connection, encrypted once the keys are exchanged.</summary>
    [HotPath]
    private static bool SendPacket(NetworkConnection connection, NetworkChannel channel, ReadOnlySpan<byte> packet)
    {
        NetworkTransport transport = connection.Binding.Transport;
        if (connection.Cipher is not { } cipher)
        {
            return transport.Send(connection.Peer, channel, packet);
        }

        Span<byte> sealedPacket = connection.Buffer(sending: true, packet.Length + PacketCipher.Overhead);
        int length = cipher.Seal((byte)channel, packet, sealedPacket);
        return transport.Send(connection.Peer, channel, sealedPacket[..length]);
    }

    /// <summary>A transport connected a peer: a new client, or the server a client waited for.</summary>
    internal void OnConnected(TransportBinding binding, int peer, string remoteAddress)
    {
        if (binding.Peers.TryGetValue(peer, out NetworkConnection? waiting))
        {
            if (waiting.State == ConnectionState.Connecting)
            {
                waiting.State = ConnectionState.Handshaking;
                Note(waiting, $"Reached the server at {remoteAddress} ({waiting}); the handshake starts.");
                StartClientHandshake(waiting);
            }

            return;
        }

        if (!_isServer)
        {
            // A client keeps no connection it did not ask for.
            binding.Transport.Disconnect(peer);
            return;
        }

        var connection = new NetworkConnection(++_nextConnectionId, binding, peer, remoteAddress, ConnectionState.Handshaking)
        {
            RejectionTokens = _rejectionLimit,
            RejectionTime = _now,
        };
        binding.Peers[peer] = connection;
        _connections.Add(connection);
        _logger.Info($"Client reached the server: {connection}; the handshake starts.");
        StartServerHandshake(connection);
    }

    /// <summary>A transport lost a peer.</summary>
    internal void OnDisconnected(TransportBinding binding, int peer, DisconnectReason reason)
    {
        if (binding.Peers.Remove(peer, out NetworkConnection? connection))
        {
            // A side that refused closes after a grace period; the other side may close first.
            Close(connection, connection.Refusal is null ? reason : DisconnectReason.Refused, notify: true);
        }
    }

    /// <summary>The largest packet nNetwork reads: one message of the largest size, its header, and the encryption.</summary>
    internal const int MaxReceivedPacketSize = NetworkChannels.MaxReliableMessageSize + NetworkChannels.MessageHeaderMaxSize + PacketCipher.Overhead;

    /// <summary>Counts a received packet larger than any packet of the protocol, as a rejection.</summary>
    [HotPath]
    internal void RejectOversized(NetworkConnection connection, NetworkChannel channel)
    {
        if (IsReceiving(connection))
        {
            Reject(connection, channel, null, 0, Rejection.TooLarge);
        }
    }

    /// <summary>Opens a received packet of an encrypted connection, then reads it.</summary>
    [HotPath]
    internal void ReceiveSealed(NetworkConnection connection, NetworkChannel channel, ReadOnlySpan<byte> packet)
    {
        PacketCipher cipher = connection.Cipher!;
        Span<byte> plain = connection.Buffer(sending: false, packet.Length);
        switch (cipher.Open((byte)channel, packet, plain, out int length))
        {
            case OpenResult.Opened:
                Receive(connection, channel, plain[..length]);
                break;
            case OpenResult.Replayed:
                connection.Channel(channel).PacketsReplayed++;
                break;
            default:
                connection.Channel(channel).PacketsForged++;
                if (connection.State != ConnectionState.Disconnected && !connection.Closing)
                {
                    Reject(connection, channel, null, 0, Rejection.Forged);
                }

                break;
        }
    }

    /// <summary>Reads the messages of a packet, validates them, and hands them to their handlers.</summary>
    [HotPath]
    internal void Receive(NetworkConnection connection, NetworkChannel channel, ReadOnlySpan<byte> packet)
    {
        if (!IsReceiving(connection))
        {
            return;
        }

        ref ChannelStatistics statistics = ref connection.Channel(channel);
        statistics.PacketsReceived++;
        statistics.BytesReceived += packet.Length;
        var reader = new PacketReader(packet);
        while (!reader.AtEnd && IsReceiving(connection))
        {
            if (!reader.TryRead(out uint id, out ReadOnlySpan<byte> payload))
            {
                // The rest of the packet cannot be read.
                if (connection.State == ConnectionState.Handshaking)
                {
                    _handshakeReceiver(connection, channel, id, default, malformed: true);
                }
                else
                {
                    Reject(connection, channel, null, id, Rejection.Malformed);
                }

                return;
            }

            if (Handshake.IsReserved(id) || connection.State != ConnectionState.Connected)
            {
                // The handshake runs once per connection: its code is not on the hot path, and is called through a delegate.
                _handshakeReceiver(connection, channel, id, payload, malformed: false);
                continue;
            }

            if (!_typesById.TryGetValue(id, out MessageType? type))
            {
                Reject(connection, channel, null, id, Rejection.UnknownType);
                continue;
            }

            Rejection? rejection = Validate(connection, channel, type, payload.Length);
            if (rejection is { } reason)
            {
                Reject(connection, channel, type, id, reason);
                type.Rejected?.Invoke(connection, payload);
                continue;
            }

            if (connection.Bot is { } bot)
            {
                // A bot applies nothing: the handlers of the modules never see its messages.
                if (!BotService.Receive(bot, type, payload))
                {
                    Reject(connection, channel, type, id, Rejection.Malformed);
                    continue;
                }

                statistics.MessagesReceived++;
                continue;
            }

            if (!type.Dispatch(connection, payload))
            {
                Reject(connection, channel, type, id, Rejection.Malformed);
                continue;
            }

            statistics.MessagesReceived++;
        }
    }

    [HotPath]
    private Rejection? Validate(NetworkConnection connection, NetworkChannel channel, MessageType type, int length)
    {
        if (type.Channel != channel)
        {
            return Rejection.WrongChannel;
        }

        if (type.Direction == (_isServer ? MessageDirection.ServerToClient : MessageDirection.ClientToServer))
        {
            return Rejection.WrongDirection;
        }

        if (length > type.MaxSize)
        {
            return Rejection.TooLarge;
        }

        if (_isServer && !type.Rate.IsUnlimited && !TakeToken(ref connection.Rate(type.Index), type.Rate))
        {
            return Rejection.TooFrequent;
        }

        return null;
    }

    [HotPath]
    private bool TakeToken(ref RateBucket bucket, MessageRate rate)
    {
        if (!bucket.Started)
        {
            bucket.Started = true;
            bucket.Tokens = rate.Burst;
            bucket.Time = _now;
        }
        else
        {
            bucket.Tokens = Math.Min(rate.Burst, bucket.Tokens + ((_now - bucket.Time) * rate.PerSecond));
            bucket.Time = _now;
        }

        if (bucket.Tokens < 1)
        {
            return false;
        }

        bucket.Tokens -= 1;
        return true;
    }

    /// <summary>Rejects a message whose payload a handler of nNetwork found wrong, as <see cref="Receive(NetworkConnection, NetworkChannel, ReadOnlySpan{byte})"/> rejects one it cannot read.</summary>
    [HotPath]
    internal void RejectPayload(NetworkConnection connection, MessageType type, Rejection reason) =>
        Reject(connection, type.Channel, type, type.Id, reason);

    /// <summary>Counts and logs a rejected message, and closes the connection that sends too many on a server.</summary>
    [HotPath]
    private void Reject(NetworkConnection connection, NetworkChannel channel, MessageType? type, uint id, Rejection reason)
    {
        connection.RejectedMessages++;
        connection.Channel(channel).MessagesRejected++;
        string name = type?.Name ?? "?";
        if (connection.RejectedMessages == 1)
        {
            _logger.Warning($"Rejected a message from {connection} on channel {channel}: {reason}, type '{name}' ({id:x8}). Later rejections of this connection are logged at the debug level.");
        }
        else
        {
            _logger.Debug($"Rejected a message from {connection} on channel {channel}: {reason}, type '{name}' ({id:x8}).");
        }

        if (!_isServer || _rejectionLimit <= 0)
        {
            return;
        }

        // A bucket of rejections, refilled by one each second: a burst of mistakes is forgiven, a flood is not.
        connection.RejectionTokens = Math.Min(_rejectionLimit, connection.RejectionTokens + (_now - connection.RejectionTime));
        connection.RejectionTime = _now;
        connection.RejectionTokens -= 1;
        if (connection.RejectionTokens < 0 && !connection.CutPending)
        {
            connection.CutPending = true;
            _pendingCuts.Add(connection);
        }
    }

    [HotPath]
    private void Enqueue(NetworkConnection connection, MessageType type, ReadOnlySpan<byte> payload)
    {
        NetworkChannel channel = type.Channel;
        ref ChannelStatistics statistics = ref connection.Channel(channel);
        int limit = NetworkChannels.TargetPacketSize;
        if (!NetworkChannels.IsReliable(channel))
        {
            int overhead = connection.Cipher is null ? 0 : PacketCipher.Overhead;
            limit = Math.Min(limit, connection.Binding.Transport.GetMaxPacketSize(connection.Peer, channel) - overhead);
            if (Outbox.RecordSize(payload.Length) > limit)
            {
                // An unreliable message that does not fit in one packet is lost, as a lost packet would be.
                statistics.MessagesDropped++;
                return;
            }
        }

        connection.GetOutbox(channel).Append(type.Id, payload, limit);
        statistics.MessagesSent++;
    }

    [HotPath]
    private void Poll()
    {
        for (int i = 0; i < _bindings.Count; i++)
        {
            TransportBinding binding = _bindings[i];
            binding.Transport.Poll(binding);
        }

        // Backward: a bot that closes during its poll leaves the list.
        for (int i = _botBindings.Count - 1; i >= 0; i--)
        {
            if (i < _botBindings.Count)
            {
                TransportBinding binding = _botBindings[i];
                binding.Transport.Poll(binding);
            }
        }
    }

    private void ProcessCuts()
    {
        if (_pendingCuts.Count == 0)
        {
            return;
        }

        foreach (NetworkConnection connection in _pendingCuts)
        {
            _logger.Warning($"Closing {connection}: it sent {connection.RejectedMessages} rejected messages, more than network.rejectionLimit allows.");
            Disconnect(connection, DisconnectReason.TooManyRejectedMessages);
        }

        _pendingCuts.Clear();
    }

    private void Disconnect(NetworkConnection connection, DisconnectReason reason)
    {
        if (connection.State == ConnectionState.Disconnected)
        {
            return;
        }

        connection.Binding.Peers.Remove(connection.Peer);
        connection.Binding.Transport.Disconnect(connection.Peer);
        Close(connection, reason, notify: true);
    }

    private void Close(NetworkConnection connection, DisconnectReason reason, bool notify)
    {
        bool wasConnected = connection.State == ConnectionState.Connected;
        connection.Close(reason);
        if (connection.Bot is { } bot)
        {
            _botConnections.Remove(connection);
            if (_botBindings.Remove(connection.Binding))
            {
                _retiredBindings.Add(connection.Binding);
            }

            Note(connection, connection.Refusal is { } refused
                ? $"Connection closed: {connection}, {reason}: {refused}."
                : $"Connection closed: {connection}, {reason}.");
            ObjectService.OnClosed(connection);
            BotService.OnClosed(bot, wasConnected, reason);
            return;
        }

        _connections.Remove(connection);
        FailOpening(connection);
        if (_connections.Count == 0 && !_isServer)
        {
            Role = NetworkRole.None;
            if (!_idleClientBindings.Contains(connection.Binding))
            {
                _idleClientBindings.Add(connection.Binding);
            }
        }

        NetworkPlayer? player = connection.Player;
        if (player is not null)
        {
            _players.Remove(player);
        }

        // Before the handlers of connections: they hear a closed connection without an area, nor objects.
        _areas.Remove(connection, notify);
        ObjectService.OnClosed(connection);

        _logger.Info(connection.Refusal is { } refusal
            ? $"Connection closed: {connection}, {reason}: {refusal}."
            : $"Connection closed: {connection}, {reason}.");
        if (!notify)
        {
            return;
        }

        if (wasConnected)
        {
            RaiseConnectionChanged(connection);
        }

        if (!_isServer)
        {
            ClientClosed?.Invoke(connection);
        }
        else if (player is not null)
        {
            PlayerLeft?.Invoke(player, reason);
        }
    }

    private void RaiseConnectionChanged(NetworkConnection connection)
    {
        ConnectionSubscription[] handlers = Volatile.Read(ref _connectionHandlers);
        foreach (ConnectionSubscription handler in handlers)
        {
            if (handler.IsRevoked || !handler.Module.IsModuleActive(handler.Module.Module.Id))
            {
                continue;
            }

            try
            {
                handler.Handler(connection);
            }
            catch (Exception exception)
            {
                handler.Module.ReportFault(exception);
            }
        }
    }

    /// <summary>Gets a registered transport, for the tests that send raw packets.</summary>
    internal NetworkTransport GetTransport(string name) => FindTransport(name).Transport;

    private TransportBinding FindTransport(string transport)
    {
        foreach (TransportBinding binding in _bindings)
        {
            if (binding.Transport.Name == transport)
            {
                return binding;
            }
        }

        throw new InvalidOperationException($"No transport is named '{transport}'. Registered transports: {string.Join(", ", _transportNames)}.");
    }

    [HotPath]
    private void RequireOwn(MessageType type)
    {
        if (type.Index >= _types.Count || !ReferenceEquals(_types[type.Index], type))
        {
            throw new ArgumentException($"The message type '{type.Name}' was declared in another context.", nameof(type));
        }
    }

    [HotPath]
    private void RequireSender(MessageType type)
    {
        if (type.Direction == (_isServer ? MessageDirection.ClientToServer : MessageDirection.ServerToClient))
        {
            throw new InvalidOperationException(_isServer
                ? $"The message '{type.Name}' goes from clients to the server; the server does not send it."
                : $"The message '{type.Name}' goes from the server to clients; a client does not send it.");
        }
    }

    [HotPath]
    private static void RequireFits(MessageType type, int length)
    {
        if (length > type.MaxSize)
        {
            throw new ArgumentException($"The message '{type.Name}' holds {length} bytes, more than the {type.MaxSize} bytes declared for its type.", "payload");
        }
    }

    /// <summary>Checks what every declaration of a message type gives, and returns its rate.</summary>
    private static MessageRate CheckDeclaration(string name, NetworkChannel channel, MessageDirection direction, MessageRate? rate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!NetworkChannels.IsDefined(channel))
        {
            throw new ArgumentOutOfRangeException(nameof(channel), channel, "Unknown channel.");
        }

        if (direction is not (MessageDirection.ClientToServer or MessageDirection.ServerToClient or MessageDirection.Both))
        {
            throw new ArgumentOutOfRangeException(nameof(direction), direction, "Unknown direction.");
        }

        MessageRate limit = rate ?? MessageRate.Default;
        if (!(limit.PerSecond > 0) || limit.Burst < 1)
        {
            throw new ArgumentException($"The rate of the message '{name}' accepts at least one message: a positive number per second and a burst of at least 1.", nameof(rate));
        }

        return limit;
    }

    /// <summary>Gets the largest message a channel carries.</summary>
    private static int LargestMessage(NetworkChannel channel) =>
        NetworkChannels.IsReliable(channel) ? NetworkChannels.MaxReliableMessageSize : NetworkChannels.MaxUnreliableMessageSize;

    /// <summary>Adds a declared type, unless its name or its hash is taken.</summary>
    private void AddType(MessageType type)
    {
        if (_typesByName.ContainsKey(type.Name))
        {
            throw new InvalidOperationException($"The message type '{type.Name}' is declared already.");
        }

        if (_typesById.TryGetValue(type.Id, out MessageType? clash))
        {
            throw new InvalidOperationException($"The message types '{type.Name}' and '{clash.Name}' have the same hash; rename one of them.");
        }

        _types.Add(type);
        _typesById.Add(type.Id, type);
        _typesByName.Add(type.Name, type);
    }

    private void RemoveConnectionHandler(ConnectionSubscription subscription)
    {
        lock (_gate)
        {
            _connectionHandlers = Array.FindAll(_connectionHandlers, s => !ReferenceEquals(s, subscription));
        }
    }

    private sealed class ConnectionSubscription(NetworkService service, ModuleContext module, ConnectionHandler handler) : NetworkSubscription
    {
        public ModuleContext Module { get; } = module;

        public ConnectionHandler Handler { get; } = handler;

        private protected override void OnRevoke() => service.RemoveConnectionHandler(this);
    }
}

/// <summary>A transport as nNetwork holds it: its peers, and the events it hands over.</summary>
internal sealed class TransportBinding(NetworkService service, NetworkTransport transport) : ITransportEvents
{
    public NetworkTransport Transport { get; } = transport;

    /// <summary>Gets the connections by peer of the transport.</summary>
    public Dictionary<int, NetworkConnection> Peers { get; } = [];

    public void OnConnected(int peer, string remoteAddress) => service.OnConnected(this, peer, remoteAddress);

    public void OnDisconnected(int peer, DisconnectReason reason) => service.OnDisconnected(this, peer, reason);

    [HotPath]
    public void OnReceived(int peer, NetworkChannel channel, ReadOnlySpan<byte> payload)
    {
        if (!Peers.TryGetValue(peer, out NetworkConnection? connection))
        {
            return;
        }

        if (payload.Length > NetworkService.MaxReceivedPacketSize)
        {
            // No packet of the protocol is that large: one message at most of the largest size, with its header and encryption.
            service.RejectOversized(connection, channel);
            return;
        }

        if (connection.Cipher is not null)
        {
            service.ReceiveSealed(connection, channel, payload);
        }
        else
        {
            service.Receive(connection, channel, payload);
        }
    }
}
