// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using Nobara.Core;
using Nobara.Core.Logging;

namespace Nobara.Network;

/// <summary>The bots of a client context: <see cref="INetworkBots"/>.</summary>
/// <remarks>
/// The connections of bots live in <see cref="NetworkService"/> beside the
/// connection of the client, in a list of their own: the modules of the
/// context never see them, and the handshake, the encryption, the outboxes,
/// and the inputs are the code of a client.
/// </remarks>
internal sealed class BotService : INetworkBots
{
    private readonly NetworkService _network;
    private readonly Logger _logger;
    private readonly bool _isServer;
    private readonly List<NetworkBot> _bots = [];
    private readonly Queue<NetworkBot> _waiting = new();
    private HandlerList<BotMessageHandler>?[] _handlers = [];
    private int _startsPerFrame = 10;
    private int _connected;
    private int _refused;
    private ulong _lastTick;
    private bool _allEnteredLogged;

    public BotService(NetworkService network, ModuleContext context)
    {
        _network = network;
        _logger = context.Logger;
        _isServer = context.Side == Side.Server;
    }

    public IReadOnlyList<NetworkBot> Bots => _bots;

    public int ConnectedCount => _connected;

    public IReadOnlyList<NetworkBot> Start<TInput>(InputType<TInput> type, IBotScript<TInput> script, BotOptions options)
        where TInput : unmanaged, INetSerializable<TInput>
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrEmpty(options.Address);
        if (_isServer)
        {
            throw new InvalidOperationException("A server context hosts no bots: bots are clients.");
        }

        _network.InputService.RequireType(type);
        if (options.Count < 0 || options.StartsPerFrame < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "A count of bots is 0 or more, and at least one bot starts per frame.");
        }

        if (options.Names is { } names && names.Count < options.Count)
        {
            throw new ArgumentException($"The options name {names.Count} bots, fewer than the {options.Count} to start.", nameof(options));
        }

        var driver = new BotDriver<TInput>(script);
        var started = new List<NetworkBot>(options.Count);
        for (int i = 0; i < options.Count; i++)
        {
            string name = options.Names?[i] ?? options.NamePrefix + (options.FirstNumber + i).ToString("D4", CultureInfo.InvariantCulture);
            var bot = new NetworkBot(_bots.Count, name)
            {
                Driver = driver,
                Address = options.Address,
                Stream = new ClientInputStream(_network.InputService.InputSize),
                Clock = new ClockController(_network.InputService.TargetLead),
            };
            _bots.Add(bot);
            _waiting.Enqueue(bot);
            started.Add(bot);
        }

        _startsPerFrame = options.StartsPerFrame;
        _allEnteredLogged = false;
        _logger.Info($"Starting {options.Count} bots to {options.Address}, {options.StartsPerFrame} per frame.");
        return started;
    }

    public void Stop(NetworkBot bot)
    {
        ArgumentNullException.ThrowIfNull(bot);
        if (bot.Connection is { } connection && connection.State != ConnectionState.Disconnected)
        {
            _network.Disconnect(connection);
        }
    }

    public void StopAll()
    {
        _waiting.Clear();
        foreach (NetworkBot bot in _bots)
        {
            Stop(bot);
        }
    }

    public NetworkSubscription Handle(ModuleContext module, MessageType type, BotMessageHandler handler)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(handler);
        if (type.Direction == MessageDirection.ClientToServer)
        {
            throw new ArgumentException($"A bot receives no message of type '{type.Name}': the server does not send it.", nameof(type));
        }

        if (_handlers.Length <= type.Index)
        {
            Array.Resize(ref _handlers, type.Index + 1);
        }

        HandlerList<BotMessageHandler> list = _handlers[type.Index] ??= new HandlerList<BotMessageHandler>();
        return list.Add(module, handler);
    }

    public BotMeasurements Measure()
    {
        var each = new List<(string, BotStatistics)>(_bots.Count);
        long snapshots = 0, chunks = 0, messages = 0, inputs = 0, sent = 0, submitted = 0, corrections = 0, handled = 0;
        double roundTrips = 0;
        TimeSpan longest = TimeSpan.Zero;
        int connected = 0;
        foreach (NetworkBot bot in _bots)
        {
            BotStatistics statistics = bot.Statistics;
            each.Add((bot.Name, statistics));
            snapshots += statistics.SnapshotBytes;
            chunks += statistics.ChunkBytes;
            messages += statistics.MessageBytes;
            inputs += statistics.InputBytes;
            sent += statistics.BytesSent;
            submitted += statistics.InputsSent;
            corrections += statistics.ClockCorrections;
            handled += statistics.MessagesHandled;
            if (bot.IsConnected)
            {
                connected++;
                roundTrips += statistics.RoundTrip.TotalMilliseconds;
                longest = statistics.RoundTrip > longest ? statistics.RoundTrip : longest;
            }
        }

        TimeSpan mean = connected == 0 ? TimeSpan.Zero : TimeSpan.FromMilliseconds(roundTrips / connected);
        var totals = new BotStatistics(snapshots, chunks, messages, inputs, sent, mean, submitted, corrections, handled);
        return new BotMeasurements(each, connected, totals, longest);
    }

    /// <summary>Starts the connections of the bots waiting, a few per frame; runs where nNetwork receives.</summary>
    public void StartWaiting()
    {
        for (int i = 0; i < _startsPerFrame && _waiting.Count > 0; i++)
        {
            NetworkBot bot = _waiting.Dequeue();
            try
            {
                bot.Connection = _network.ConnectBot(bot, bot.Address);
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.Net.Sockets.SocketException)
            {
                _logger.Warning($"{bot} could not start its connection to {bot.Address}: {exception.Message}");
            }
        }
    }

    /// <summary>A bot entered the world of its server.</summary>
    public void OnEntered(NetworkBot bot)
    {
        _connected++;
        bot.Stream!.Clear();
        bot.Clock = new ClockController(_network.InputService.TargetLead);
        _logger.Debug($"{bot} entered the world as {bot.Identity}.");
        if (_waiting.Count == 0 && !_allEnteredLogged && _connected == _bots.Count)
        {
            _allEnteredLogged = true;
            _logger.Info($"All {_bots.Count} bots are in the world.");
        }
    }

    /// <summary>A connection of a bot closed.</summary>
    public void OnClosed(NetworkBot bot, bool wasConnected, DisconnectReason reason)
    {
        if (wasConnected)
        {
            _connected--;
        }

        if (bot.Connection?.Refusal is { } refusal)
        {
            // One warning for the first refusal: two hundred bots refused for the same reason make one line.
            if (_refused++ == 0)
            {
                _logger.Warning($"{bot} was refused: {refusal}. Later refusals of bots are logged at the debug level.");
            }
            else
            {
                _logger.Debug($"{bot} was refused: {refusal}.");
            }
        }
        else
        {
            _logger.Debug($"{bot} disconnected: {reason}.");
        }
    }

    /// <summary>
    /// Hands a message a bot received to the handlers of its type, or to the
    /// clock for the feedback of the inputs; other messages are only counted.
    /// </summary>
    /// <returns><see langword="false"/> when the feedback could not be read.</returns>
    [HotPath]
    public bool Receive(NetworkBot bot, MessageType type, ReadOnlySpan<byte> payload)
    {
        InputService inputs = _network.InputService;
        if (type == inputs.FeedbackType)
        {
            var reader = new BitReader(payload);
            if (!NetSerializer.Read(ref reader, out InputFeedback feedback) || reader.HasError)
            {
                return false;
            }

            OnFeedback(bot, feedback);
            return true;
        }

        if ((uint)type.Index >= (uint)_handlers.Length || _handlers[type.Index] is not { } list)
        {
            return true;
        }

        HandlerList<BotMessageHandler>.Entry[] handlers = list.Current;
        for (int i = 0; i < handlers.Length; i++)
        {
            HandlerList<BotMessageHandler>.Entry handler = handlers[i];
            if (!handler.IsCallable)
            {
                continue;
            }

            bot.MessagesHandled++;
            try
            {
                handler.Callback(bot, payload);
            }
            catch (Exception exception)
            {
                handler.Module.ReportFault(exception);
            }
        }

        return true;
    }

    /// <summary>Submits and sends the input of each synchronized bot for the tick that starts; runs where nNetwork sends.</summary>
    [HotPath]
    public void Flush()
    {
        InputService inputs = _network.InputService;
        if (_connected == 0 || inputs.Host is not { } host || inputs.InputSize == 0)
        {
            return;
        }

        // Every tick the frame ran, a few at most: a frame that catches up runs several.
        ulong localTick = host.LocalTick;
        ulong first = localTick > _lastTick ? Math.Max(_lastTick + 1, localTick - (ClientInputStream.Capacity / 2) + 1) : localTick + 1;
        _lastTick = localTick;
        for (int i = 0; i < _bots.Count; i++)
        {
            NetworkBot bot = _bots[i];
            if (bot.Connection is not { State: ConnectionState.Connected } connection || !bot.Clock.IsSynchronized)
            {
                continue;
            }

            ClientInputStream stream = bot.Stream!;
            for (ulong local = first; local <= localTick; local++)
            {
                ulong tick = bot.Clock.ToNetwork(local);
                bot.Driver!.Write(bot, tick, stream.Write(tick));
                bot.InputsSent++;
            }

            inputs.SendInputs(connection, stream);
        }
    }

    [HotPath]
    private void OnFeedback(NetworkBot bot, in InputFeedback feedback)
    {
        if (_network.InputService.Host is not { } host)
        {
            return;
        }

        double roundTripTicks = bot.Connection!.RoundTripTime.TotalSeconds * host.TickRate;
        bot.Clock.OnFeedback(feedback.Tick, feedback.Margin, feedback.Measured, host.LocalTick, roundTripTicks);
        ClientInputStream stream = bot.Stream!;
        if (feedback.Acknowledged > stream.Acknowledged && feedback.Acknowledged <= stream.Newest)
        {
            stream.Acknowledged = feedback.Acknowledged;
        }
    }
}
