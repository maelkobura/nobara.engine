// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Loop;

[assembly: ModuleEntry(typeof(Nobara.Network.NetworkModule))]

namespace Nobara.Network;

/// <summary>
/// The entry of the network module. It publishes <see cref="INetwork"/> and
/// <see cref="INetworkTransports"/>, registers the UDP transport, receives in
/// the phase <c>Input</c>, and sends in the phase <c>PostSimulation</c>.
/// </summary>
public sealed class NetworkModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.network";

    /// <summary>The phase where nNetwork receives and hands messages to their handlers.</summary>
    public const string ReceivePhase = "Input";

    /// <summary>The phase where nNetwork hands the queued messages to the transports.</summary>
    public const string SendPhase = "PostSimulation";

    // The game time module, an optional dependency: it runs the ticks that number the inputs.
    private const string GameModuleId = "nobara.game";

    private NetworkService? _service;
    private UdpTransport? _udp;
    private LoopSubscription? _receive;
    private LoopSubscription? _send;
    private SessionBinding? _sessions;
    private IDisposable? _ticks;

    /// <inheritdoc/>
    public void Register(ModuleContext context)
    {
        _service = new NetworkService(context);
        context.Publish<INetwork>(_service);
        context.Publish<INetworkTransports>(_service);
        _udp = new UdpTransport();
        _service.Register(context, _udp);

        bool sends = context.Loop.FindPhase(SendPhase) is not null;
        var receiver = new Receiver(_service, flushAfter: !sends);
        _receive = context.Loop.FindPhase(ReceivePhase) is not null
            ? context.Loop.Subscribe(ReceivePhase, receiver)
            : context.Loop.SubscribeFrameStart(receiver);
        if (sends)
        {
            _send = context.Loop.Subscribe(SendPhase, new Sender(_service));
        }
    }

    /// <inheritdoc/>
    public void Initialize(ModuleContext context)
    {
        _service!.Configure();
        _sessions = new SessionBinding(context, _service, context.Resolve<IWorldSessions>());
        if (context.IsModuleActive(GameModuleId))
        {
            _ticks = NetworkGameTime.Create(context, _service);
        }
        if (context.Side == Side.Server && context.IsModuleActive("nobara.event"))
        {
            _service.PlayerLeft = EventNotifications.Create(context);
        }
    }

    /// <inheritdoc/>
    /// <remarks>Closes every connection and stops every transport, without calling the handlers of connections: the modules that depend on nNetwork have stopped already.</remarks>
    public void Stop(ModuleContext context) => _service?.Shutdown(notify: false);

    /// <inheritdoc/>
    public void Release(ModuleContext context)
    {
        _ticks?.Dispose();
        _sessions?.Dispose();
        _send?.Dispose();
        _receive?.Dispose();
        _udp?.Dispose();
        _service?.Release();
    }

    private sealed class Receiver(NetworkService service, bool flushAfter) : IPhaseHandler
    {
        public void Run(in PhaseTime time)
        {
            service.Receive(time.Delta);
            if (flushAfter)
            {
                service.Flush();
            }
        }
    }

    private sealed class Sender(NetworkService service) : IPhaseHandler
    {
        public void Run(in PhaseTime time) => service.Flush();
    }
}
