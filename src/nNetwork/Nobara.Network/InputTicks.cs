// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Game;

namespace Nobara.Network;

/// <summary>
/// Where the inputs and the clock of a client meet the game time of the
/// optional dependency nGame: the stage of the inputs, the tick of the queues
/// on a server, and, on a client, the follower of the game time of the server
/// that applies the cadence of the clock.
/// </summary>
[UsesOptionalDependency("nobara.game")]
internal sealed class InputTicks : IInputClockHost, IDisposable
{
    /// <summary>The qualified name of the stage of the inputs.</summary>
    public const string StageName = "nobara.network.inputs";

    /// <summary>The qualified name of the tick system that moves the queues of inputs on a server.</summary>
    public const string SystemName = "nobara.network.inputs.queues";

    private readonly IGameTime _time;
    private readonly InputService _inputs;
    private readonly List<IDisposable> _subscriptions = [];
    private GameTimeFollower? _follower;
    private NetworkConnection? _server;

    private InputTicks(ModuleContext context, NetworkService network)
    {
        _time = context.Resolve<IGameTime>();
        _inputs = network.InputService;
        var schedule = context.Resolve<ITickSchedule>();
        if (context.Side == Side.Server)
        {
            // Before every system of the tick: the inputs of the tick are in place when the logic reads them.
            schedule.AddStage(context, StageName, before: TickStages.Intents);
            _subscriptions.Add(schedule.AddSystem(context, SystemName, StageName, new QueueSystem(_inputs)));
        }
        else
        {
            // After the controller of the player wrote the input of the tick.
            schedule.AddStage(context, StageName, after: TickStages.Intents);
            _subscriptions.Add(network.SubscribeConnections(context, OnConnectionChanged));
        }

        _inputs.Enable(this, context);
    }

    public ulong LocalTick => _time.Tick;

    public double TickRate => _time.TickRate;

    /// <summary>Hooks the inputs to the ticks of the context. Call it only when the game module is active.</summary>
    public static InputTicks Create(ModuleContext context, NetworkService network) => new(context, network);

    public void SetCadence(double cadence)
    {
        if (_follower is not null)
        {
            _follower.Cadence = cadence;
        }
    }

    public void Dispose()
    {
        foreach (IDisposable subscription in _subscriptions)
        {
            subscription.Dispose();
        }

        _subscriptions.Clear();
        _follower?.Dispose();
        _follower = null;
    }

    private void OnConnectionChanged(NetworkConnection connection)
    {
        if (connection.State == ConnectionState.Connected && _server is null)
        {
            _server = connection;
            _follower = _time.Follow($"this client is connected to the server at {connection.RemoteAddress}");
        }
        else if (connection == _server && connection.State == ConnectionState.Disconnected)
        {
            _server = null;
            _follower?.Dispose();
            _follower = null;
        }
    }

    /// <summary>Moves the queues of inputs of a server to the tick that starts.</summary>
    private sealed class QueueSystem(InputService inputs) : ITickSystem
    {
        public void Run(in TickTime time) => inputs.BeginServerTick(time.Tick);
    }
}
