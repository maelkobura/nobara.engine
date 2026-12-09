// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Game;

namespace Nobara.Network;

/// <summary>What nNetwork runs at the end of a frame, before the packets leave.</summary>
internal interface IFlushHook
{
    /// <summary>Writes the messages of the frame.</summary>
    [HotPath]
    void BeforeFlush();
}

/// <summary>
/// Where nNetwork meets the game time of its optional dependency nGame: the
/// stage of the inputs and the tick of their queues on a server; on a client,
/// the follower of the game time of the server, which applies the cadence of
/// the clock; and the game time itself, which a server sends and a client
/// applies.
/// </summary>
/// <remarks>
/// <para>
/// The game time travels in a byte message on the reliable channel
/// <see cref="NetworkChannel.Messages"/>: the last tick of the server
/// (variable-length integer), the pause (one byte, bit 0), the time scale and
/// the tick rate (doubles), the number of dimensions (one byte), then, for
/// each, its identifier and its clock (variable-length integers), whether it
/// is frozen, and whether its clock jumped (one bit each).
/// </para>
/// <para>
/// A server sends it to a client as it enters the world, every second of
/// ticks, and at the end of each frame in which the pause, the scale, the
/// rate, or the freeze of a dimension changed, or a clock jumped. It carries
/// the dimension of the area of interest of the client.
/// </para>
/// <para>
/// The pause byte also tells, in bit 1, whether the server may pause. A
/// client asks its server to pause or to resume with a byte message on
/// <see cref="NetworkChannel.Messages"/>, one byte, 1 to pause and 0 to
/// resume: <see cref="IGameTime.Paused"/> sends it while the client follows.
/// The server grants it to the client of its own process only, when nothing
/// blocks its pause; it answers with its game time.
/// </para>
/// </remarks>
[UsesOptionalDependency("nobara.game")]
internal sealed class NetworkGameTime : IInputClockHost, IFlushHook, IDisposable
{
    /// <summary>The qualified name of the stage of the inputs.</summary>
    public const string StageName = INetworkInputs.Stage;

    /// <summary>The qualified name of the tick system that moves the queues of inputs on a server.</summary>
    public const string SystemName = INetworkInputs.QueueSystem;

    /// <summary>The name of the message of the game time.</summary>
    public const string MessageName = "network.game_time";

    /// <summary>The name of the message by which a client asks its server to pause or to resume.</summary>
    public const string PauseRequestName = "network.pause_request";

    /// <summary>The most dimensions in one message.</summary>
    public const int MaxDimensions = 8;

    /// <summary>The largest message: tick, pause, scale, rate, count, and the dimensions.</summary>
    public const int MaxMessageSize = 10 + 1 + 8 + 8 + 1 + (MaxDimensions * (5 + 10 + 1));

    private readonly IGameTime _time;
    private readonly NetworkService _network;
    private readonly InputService _inputs;
    private readonly Logger _logger;
    private readonly List<IDisposable> _subscriptions = [];
    private readonly List<ClockState> _clocks = [];
    private readonly byte[] _message = new byte[MaxMessageSize];
    private readonly ByteMessageType _messageType;
    private readonly ByteMessageType _pauseRequestType;
    private readonly Action<bool> _requestPause;
    private GameTimeFollower? _follower;
    private NetworkConnection? _server;
    private ulong _lastTick;
    private ulong _lastPeriodic;
    private bool _sentPaused;
    private bool _sentCanPause;
    private double _sentScale;
    private double _sentRate;

    private NetworkGameTime(ModuleContext context, NetworkService network)
    {
        _time = context.Resolve<IGameTime>();
        _network = network;
        _inputs = network.InputService;
        _logger = context.Logger;
        _messageType = network.DeclareBytes(MessageName, NetworkChannel.Messages, MessageDirection.ServerToClient, MaxMessageSize, MessageRate.Unlimited);
        // Generous enough for a host who presses the pause key again and again: a rejection counts toward closing its connection.
        _pauseRequestType = network.DeclareBytes(PauseRequestName, NetworkChannel.Messages, MessageDirection.ClientToServer, 1, new MessageRate(20, 40));
        _requestPause = RequestPause;
        var schedule = context.Resolve<ITickSchedule>();
        if (context.Side == Side.Server)
        {
            // Before every system of the tick: the inputs of the tick are in place when the logic reads them.
            schedule.AddStage(context, StageName, before: TickStages.Intents);
            _subscriptions.Add(schedule.AddSystem(context, SystemName, StageName, new QueueSystem(_inputs)));
            _subscriptions.Add(network.SubscribeConnections(context, OnClientChanged));
            _subscriptions.Add(network.Subscribe(context, _pauseRequestType, OnPauseRequest));
            _sentPaused = _time.Paused;
            _sentCanPause = _time.CanPause;
            _sentScale = _time.TimeScale;
            _sentRate = _time.TickRate;
        }
        else
        {
            // After the controller of the player wrote the input of the tick.
            schedule.AddStage(context, StageName, after: TickStages.Intents);
            _subscriptions.Add(network.SubscribeConnections(context, OnServerChanged));
            _subscriptions.Add(network.Subscribe(context, _messageType, OnGameTime));
        }

        _inputs.Enable(this, context);
        network.GameTimeHook = this;
    }

    public ulong LocalTick => _time.Tick;

    public double TickRate => _time.TickRate;

    /// <summary>Hooks the inputs and the game time to the ticks of the context. Call it only when the game module is active.</summary>
    public static NetworkGameTime Create(ModuleContext context, NetworkService network) => new(context, network);

    public void SetCadence(double cadence)
    {
        if (_follower is not null)
        {
            _follower.Cadence = cadence;
        }
    }

    public void BeforeFlush()
    {
        if (_follower is not null || _network.Role != NetworkRole.Server)
        {
            return;
        }

        ulong tick = _time.Tick;
        ulong elapsed = tick - _lastTick;
        _lastTick = tick;
        bool changed = _time.Paused != _sentPaused || _time.CanPause != _sentCanPause || _time.TimeScale != _sentScale || _time.TickRate != _sentRate;
        changed |= TrackClocks(elapsed);
        bool periodic = tick - _lastPeriodic >= (ulong)Math.Max(1, Math.Round(_time.TickRate));
        if (!changed && !periodic)
        {
            return;
        }

        _lastPeriodic = tick;
        _sentPaused = _time.Paused;
        _sentCanPause = _time.CanPause;
        _sentScale = _time.TimeScale;
        _sentRate = _time.TickRate;
        IReadOnlyList<NetworkConnection> connections = _network.Connections;
        for (int i = 0; i < connections.Count; i++)
        {
            if (connections[i].State == ConnectionState.Connected)
            {
                Send(connections[i]);
            }
        }

        for (int i = 0; i < _clocks.Count; i++)
        {
            ClockState state = _clocks[i];
            state.Jumped = false;
            _clocks[i] = state;
        }
    }

    public void Dispose()
    {
        if (_network.GameTimeHook == this)
        {
            _network.GameTimeHook = null;
        }

        foreach (IDisposable subscription in _subscriptions)
        {
            subscription.Dispose();
        }

        _subscriptions.Clear();
        _follower?.Dispose();
        _follower = null;
    }

    /// <summary>Compares each clock with its value at the previous frame; tells whether one jumped or changed its freeze.</summary>
    [HotPath]
    private bool TrackClocks(ulong elapsed)
    {
        bool changed = false;
        IReadOnlyList<DimensionId> dimensions = _time.Dimensions;
        if (dimensions.Count != _clocks.Count)
        {
            RebuildClocks(dimensions);
            return true;
        }

        for (int i = 0; i < _clocks.Count; i++)
        {
            ClockState state = _clocks[i];
            if (state.Dimension != dimensions[i])
            {
                RebuildClocks(dimensions);
                return true;
            }

            ulong clock = _time.GetClock(state.Dimension);
            bool frozen = _time.IsFrozen(state.Dimension);
            if (clock > state.Clock + elapsed || clock < state.Clock)
            {
                state.Jumped = true;
                changed = true;
            }

            changed |= frozen != state.Frozen;
            state.Clock = clock;
            state.Frozen = frozen;
            _clocks[i] = state;
        }

        return changed;
    }

    [HotPath]
    private void RebuildClocks(IReadOnlyList<DimensionId> dimensions)
    {
        _clocks.Clear();
        for (int i = 0; i < dimensions.Count; i++)
        {
            DimensionId dimension = dimensions[i];
            _clocks.Add(new ClockState { Dimension = dimension, Clock = _time.GetClock(dimension), Frozen = _time.IsFrozen(dimension) });
        }
    }

    [HotPath]
    private void Send(NetworkConnection connection)
    {
        var writer = new BitWriter(_message);
        writer.WriteVarUInt64(_time.Tick);
        writer.WriteByte((byte)((_time.Paused ? 1 : 0) | (_time.CanPause ? 2 : 0)));
        writer.WriteDouble(_time.TimeScale);
        writer.WriteDouble(_time.TickRate);
        if (_network.AreaService.TryGet(connection, out InterestArea? area) && FindClock(area.Dimension) is var index && index >= 0)
        {
            ClockState state = _clocks[index];
            writer.WriteByte(1);
            writer.WriteVarUInt32(state.Dimension.Value);
            writer.WriteVarUInt64(state.Clock);
            writer.WriteBool(state.Frozen);
            writer.WriteBool(state.Jumped);
        }
        else
        {
            writer.WriteByte(0);
        }

        _network.Send(connection, _messageType, _message.AsSpan(0, writer.BytesWritten));
    }

    [HotPath]
    private int FindClock(DimensionId dimension)
    {
        for (int i = 0; i < _clocks.Count; i++)
        {
            if (_clocks[i].Dimension == dimension)
            {
                return i;
            }
        }

        return -1;
    }

    private void OnClientChanged(NetworkConnection connection)
    {
        if (connection.State == ConnectionState.Connected)
        {
            // The client starts from the game time of the server.
            TrackClocks(0);
            Send(connection);
        }
    }

    private void OnServerChanged(NetworkConnection connection)
    {
        if (connection.State == ConnectionState.Connected && _server is null)
        {
            _server = connection;
            _follower = _time.Follow($"this client is connected to the server at {connection.RemoteAddress}");
            _follower.PauseRequests = _requestPause;
        }
        else if (connection == _server && connection.State == ConnectionState.Disconnected)
        {
            _server = null;
            _follower?.Dispose();
            _follower = null;
        }
    }

    /// <summary>On a client: asks the server to pause or to resume, for <see cref="IGameTime.Paused"/>.</summary>
    private void RequestPause(bool paused)
    {
        if (_server is not { State: ConnectionState.Connected } server)
        {
            throw new InvalidOperationException("The client is not connected to its server any longer.");
        }

        _network.Send(server, _pauseRequestType, [paused ? (byte)1 : (byte)0]);
    }

    /// <summary>On a server: pauses or resumes at the request of the client of its own process.</summary>
    private void OnPauseRequest(NetworkConnection sender, ReadOnlySpan<byte> payload)
    {
        if (payload.Length != 1 || payload[0] > 1)
        {
            _network.RejectPayload(sender, _pauseRequestType, Rejection.Malformed);
            return;
        }

        // Only the host, the client of this process, stops the game of everyone.
        if (!sender.Binding.Transport.IsInProcess)
        {
            _network.RejectPayload(sender, _pauseRequestType, Rejection.NotHost);
            return;
        }

        bool paused = payload[0] == 1;
        if (paused == _time.Paused)
        {
            return;
        }

        if (paused && !_time.CanPause)
        {
            // The game time the client holds says so already; it changed after the client asked.
            _logger.Debug("The host asked to pause, but the simulation cannot pause any longer.");
            return;
        }

        _time.Paused = paused;
        _logger.Info(paused ? "The simulation pauses at the request of the host." : "The simulation resumes at the request of the host.");
    }

    private void OnGameTime(NetworkConnection sender, ReadOnlySpan<byte> payload)
    {
        if (sender != _server || _follower is null)
        {
            return;
        }

        var reader = new BitReader(payload);
        ulong serverTick = reader.ReadVarUInt64();
        byte pause = reader.ReadByte();
        bool paused = (pause & 1) != 0;
        double scale = reader.ReadDouble();
        double rate = reader.ReadDouble();
        int count = reader.ReadByte();
        if (reader.HasError || count > MaxDimensions || !(scale > 0 && scale <= 100) || !(rate > 0 && rate <= 1000))
        {
            _logger.Debug("Ignored a malformed game time from the server.");
            return;
        }

        _follower.SetTickRate(rate);
        _follower.SetTimeScale(scale);
        _follower.SetCanPause((pause & 2) != 0);
        _follower.SetPaused(paused);

        // The client lives ahead of the server: its clocks are those the server will have when it runs the tick of the client.
        long ahead = _inputs.IsSynchronized ? Math.Max(0, (long)(_inputs.Tick - serverTick)) : 0;
        for (int i = 0; i < count; i++)
        {
            var dimension = new DimensionId(reader.ReadVarUInt32());
            ulong clock = reader.ReadVarUInt64();
            bool frozen = reader.ReadBool();
            bool jumped = reader.ReadBool();
            if (reader.HasError)
            {
                _logger.Debug("Ignored a malformed clock in the game time from the server.");
                return;
            }

            if (!_time.HasDimension(dimension))
            {
                continue;
            }

            _follower.SetFrozen(dimension, frozen);
            ulong target = frozen ? clock : clock + (ulong)ahead;
            ulong local = _time.GetClock(dimension);
            if (jumped && target > local)
            {
                _follower.Jump(dimension, target - local);
            }
            else if (target > local + 1 || local > target + 1)
            {
                _follower.SetClock(dimension, target);
            }
        }
    }

    /// <summary>A clock of the server as the previous frame left it.</summary>
    private struct ClockState
    {
        public DimensionId Dimension;
        public ulong Clock;
        public bool Frozen;
        public bool Jumped;
    }

    /// <summary>Moves the queues of inputs of a server to the tick that starts.</summary>
    private sealed class QueueSystem(InputService inputs) : ITickSystem
    {
        public void Run(in TickTime time) => inputs.BeginServerTick(time.Tick);
    }
}
