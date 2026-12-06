// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Core.Loop;

/// <summary>
/// The levers on the fixed tick of a context: pause, time scale, and tick
/// rate. Only the module that reserves a fixed phase gets them, through
/// <see cref="ModuleLoop.GetTickControl"/>.
/// </summary>
/// <remarks>
/// Use the levers from the loop thread of the context. A change takes effect
/// at the next frame. The fixed phases of a context share one tick, so the
/// levers act on all of them.
/// </remarks>
public sealed class TickControl
{
    private readonly ContextLoop _loop;

    internal TickControl(ContextLoop loop)
    {
        _loop = loop;
    }

    /// <summary>
    /// Gets or sets whether the fixed phases are suspended. While they are,
    /// no tick runs and no time accumulates; the other phases still run.
    /// </summary>
    public bool Paused
    {
        get => _loop.Paused;
        set => _loop.Paused = value;
    }

    /// <summary>
    /// Gets or sets how fast time accumulates for the tick: 1 is real time, 2
    /// runs twice as many ticks per second. The duration of a tick does not
    /// change.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not greater than 0 and at most 100.</exception>
    public double TimeScale
    {
        get => _loop.TimeScale;
        set
        {
            if (!(value > 0 && value <= ContextLoop.MaxTimeScale))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, $"The time scale is greater than 0 and at most {ContextLoop.MaxTimeScale}; pause the tick to stop it.");
            }

            _loop.TimeScale = value;
        }
    }

    /// <summary>Gets or sets the number of ticks per real second at a time scale of 1. Changing it changes the duration of a tick.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not greater than 0 and at most 1000.</exception>
    public double TickRate
    {
        get => _loop.TickRate;
        set
        {
            if (!(value > 0 && value <= ContextLoop.MaxTickRate))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, $"The tick rate is greater than 0 and at most {ContextLoop.MaxTickRate} ticks per second.");
            }

            _loop.SetTickRate(value);
        }
    }

    /// <summary>Gets the duration of one tick.</summary>
    public TimeSpan TickDuration => _loop.TickDuration;

    /// <summary>Gets the number of the last tick that ran, or 0.</summary>
    public ulong Tick => _loop.Tick;
}

/// <summary>
/// The lever on contexts: it creates and destroys the server context of an
/// integrated server. Only the module that reserves
/// <see cref="LoopReservations.Contexts"/> gets it, through
/// <see cref="ModuleContext.GetContextControl"/>.
/// </summary>
/// <remarks>
/// <para>
/// Creating and destroying are asynchronous: they return at once, and the
/// server context goes through its steps on its own loop thread. The module
/// learns the outcome through the notices of
/// <see cref="CreateIntegratedServer(Action{IntegratedServerNotice})"/>,
/// delivered on the loop thread of its own context at the synchronization
/// point of a frame, and can read <see cref="IntegratedServerState"/> at any
/// time.
/// </para>
/// <para>
/// Only the main client context creates an integrated server. The module of
/// the server context that reserves the same resource gets a lever too, which
/// reads the state and explains a stop (<see cref="SetStopReason"/>), but
/// cannot create nor destroy.
/// </para>
/// </remarks>
public sealed class ContextControl
{
    private readonly Engine _engine;
    private readonly EngineContext _context;
    private readonly ModuleRuntime _module;

    internal ContextControl(Engine engine, EngineContext context, ModuleRuntime module)
    {
        _engine = engine;
        _context = context;
        _module = module;
    }

    /// <summary>Gets the side of the context created at start-up, which lives as long as the process.</summary>
    public Side MainSide => _engine.MainContext.Side;

    /// <summary>Gets whether the server context of an integrated server exists: starting, running, or stopping.</summary>
    public bool HasIntegratedServer => _engine.IntegratedServerState != IntegratedServerState.None;

    /// <summary>Gets where the server context of the integrated server is in its life.</summary>
    public IntegratedServerState IntegratedServerState => _engine.IntegratedServerState;

    /// <summary>
    /// Gets whether <see cref="CreateIntegratedServer()"/> would succeed now:
    /// the lever belongs to the main client context, the distribution holds
    /// modules of the server side, and no server context exists.
    /// </summary>
    public bool CanCreateIntegratedServer =>
        _engine.CanHostIntegratedServer && _context == _engine.MainContext && _engine.IntegratedServerState == IntegratedServerState.None;

    /// <summary>
    /// Creates the server context of an integrated server, next to the main
    /// client context, and starts it on its own loop thread: its modules of
    /// the server side go through steps 2 to 4, then its loop runs, paced by
    /// its ticks, until it is destroyed or stops on an error.
    /// </summary>
    /// <exception cref="NotSupportedException">The process cannot host an integrated server: it is a dedicated server, or the distribution has no module of the server side.</exception>
    /// <exception cref="InvalidOperationException">The module of the lever is disabled, the lever does not belong to the main context, or a server context exists, stopping ones included.</exception>
    public void CreateIntegratedServer() => CreateIntegratedServer(null);

    /// <summary>
    /// Creates the server context of an integrated server and reports what
    /// happens to it.
    /// </summary>
    /// <param name="onNotice">
    /// Receives the notices of the server context: started, failed to start,
    /// stopped. It runs on the loop thread of the context of this lever, at
    /// the synchronization point of a frame; an exception it throws is charged
    /// to the module of the lever. <see langword="null"/> leaves the notices in
    /// the logs only.
    /// </param>
    /// <exception cref="NotSupportedException">The process cannot host an integrated server: it is a dedicated server, or the distribution has no module of the server side.</exception>
    /// <exception cref="InvalidOperationException">The module of the lever is disabled, the lever does not belong to the main context, or a server context exists, stopping ones included.</exception>
    public void CreateIntegratedServer(Action<IntegratedServerNotice>? onNotice)
    {
        RequireActive();
        if (!_engine.CanHostIntegratedServer)
        {
            throw new NotSupportedException(_engine.MainContext.Side == Side.Server
                ? "A dedicated server cannot host an integrated server."
                : "The distribution has no module of the server side; it cannot host an integrated server.");
        }

        if (_context != _engine.MainContext)
        {
            throw new InvalidOperationException($"Module '{_module.Info.Id}' runs in the {_context.Name} context; only the main context creates an integrated server.");
        }

        _engine.CreateIntegratedServer(_context, _module, onNotice);
    }

    /// <summary>
    /// Stops and destroys the server context of the integrated server. The
    /// server context receives a stop request, like Ctrl+C in a dedicated
    /// server: the module that intercepts its stop requests
    /// (<see cref="ModuleContext.InterceptStopRequests"/>) ends its world and
    /// stops the context; without one, the context stops at the end of its
    /// current frame. Then its jobs are waited for, its modules go through
    /// steps 6 and 7, and its loop thread ends, and the notice
    /// <see cref="IntegratedServerNoticeKind.Stopped"/> reaches the module that
    /// created it.
    /// </summary>
    /// <remarks>
    /// Calling it while the server context is stopping, or once it is gone,
    /// does nothing: a server context that stopped by itself or on an error
    /// leaves on its own, before its notice arrives.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The module of the lever is disabled, or the lever does not belong to the main context.</exception>
    public void DestroyIntegratedServer()
    {
        RequireActive();
        if (_context != _engine.MainContext)
        {
            throw new InvalidOperationException($"Module '{_module.Info.Id}' runs in the {_context.Name} context; only the main context destroys the integrated server.");
        }

        _engine.DestroyIntegratedServer();
    }

    /// <summary>
    /// Explains why the server context of this lever stops by itself, such as
    /// a world that cannot open: the notice
    /// <see cref="IntegratedServerNoticeKind.Stopped"/> that reaches the client
    /// gives the reason. The last reason set counts; a destruction asked by the
    /// client ignores it.
    /// </summary>
    /// <param name="reason">A sentence for the logs and the player.</param>
    /// <exception cref="InvalidOperationException">The module of the lever is disabled, or the lever does not belong to the server context of an integrated server.</exception>
    public void SetStopReason(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        RequireActive();
        if (_context == _engine.MainContext)
        {
            throw new InvalidOperationException($"Module '{_module.Info.Id}' runs in the main context; only the server context of an integrated server explains its stop to the client.");
        }

        _context.StopReason = reason;
    }

    private void RequireActive()
    {
        if (_module.Disabled)
        {
            throw new InvalidOperationException($"Module '{_module.Info.Id}' is disabled; it cannot create or destroy contexts.");
        }
    }
}

/// <summary>
/// The loop of a context, as one module sees it: its phases, the
/// subscriptions of the module, and the levers the module is granted.
/// </summary>
public sealed class ModuleLoop
{
    private readonly ContextLoop _loop;
    private readonly ModuleRuntime _module;
    private readonly EngineContext _context;

    internal ModuleLoop(EngineContext context, ContextLoop loop, ModuleRuntime module)
    {
        _context = context;
        _loop = loop;
        _module = module;
    }

    /// <summary>Gets the phases of this context, in the order they run. Phases of the other side are left out.</summary>
    public IReadOnlyList<LoopPhase> Phases => _loop.Phases;

    /// <summary>Gets the number of the frame that runs, or of the last one, from 1.</summary>
    public ulong Frame => _loop.Frame;

    /// <summary>Gets the number of the last tick that ran, or 0.</summary>
    public ulong Tick => _loop.Tick;

    /// <summary>Gets the duration of one tick.</summary>
    public TimeSpan TickDuration => _loop.TickDuration;

    /// <summary>Finds a phase of this context.</summary>
    /// <param name="name">The name of the phase, such as <c>Render</c>.</param>
    /// <returns>The phase, or <see langword="null"/> when this context has no such phase.</returns>
    public LoopPhase? FindPhase(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _loop.Find(name);
    }

    /// <summary>Gets the module that reserves a phase, or <see langword="null"/> when the phase is open to every module.</summary>
    /// <param name="phase">A phase of this context.</param>
    /// <returns>The identifier of the module.</returns>
    public string? ReservedBy(LoopPhase phase)
    {
        ArgumentNullException.ThrowIfNull(phase);
        return _loop.ReservedBy(phase)?.Info.Id;
    }

    /// <summary>Subscribes a handler to a phase. Handlers of a phase run in the order they subscribed.</summary>
    /// <param name="phase">The name of the phase.</param>
    /// <param name="handler">The code to run.</param>
    /// <returns>The subscription; dispose it to remove the handler.</returns>
    /// <exception cref="InvalidOperationException">
    /// The step is not <see cref="LifecycleStep.Registration"/>, this context
    /// has no such phase, or another module reserves it.
    /// </exception>
    public LoopSubscription Subscribe(string phase, IPhaseHandler handler)
    {
        ArgumentNullException.ThrowIfNull(phase);
        ArgumentNullException.ThrowIfNull(handler);
        RequireRegistration("subscribe to phase '" + phase + "'");
        return _loop.Subscribe(_module, _loop.Find(_module, phase), handler);
    }

    /// <summary>
    /// Subscribes a handler to the start of each frame: after the
    /// synchronization point, before the first phase. It is where the states
    /// of the application change, between two frames.
    /// </summary>
    /// <param name="handler">The code to run. <see cref="PhaseTime.Delta"/> is the time since the previous frame.</param>
    /// <returns>The subscription; dispose it to remove the handler.</returns>
    /// <exception cref="InvalidOperationException">The step is not <see cref="LifecycleStep.Registration"/>.</exception>
    public LoopSubscription SubscribeFrameStart(IPhaseHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        RequireRegistration("subscribe to the start of the frame");
        return _loop.Subscribe(_module, null, handler);
    }

    /// <summary>Gets the levers on the fixed tick.</summary>
    /// <returns>The levers, the same instance at each call.</returns>
    /// <exception cref="InvalidOperationException">The module does not reserve a fixed phase.</exception>
    public TickControl GetTickControl() => _loop.GetControl(_module);

    private void RequireRegistration(string action)
    {
        if (_context.Step != LifecycleStep.Registration)
        {
            throw new InvalidOperationException(
                $"Module '{_module.Info.Id}' cannot {action} during {EngineStopException.Describe(_context.Step)}. Modules subscribe to the loop during registration.");
        }
    }
}

/// <summary>
/// Sends the continuations of a module to the synchronization point of its
/// context, so that they run on the loop thread at the start of a frame.
/// </summary>
internal sealed class ModuleSynchronizationContext : SynchronizationContext
{
    private readonly ContextLoop _loop;
    private readonly ModuleRuntime _module;

    public ModuleSynchronizationContext(ContextLoop loop, ModuleRuntime module)
    {
        _loop = loop;
        _module = module;
    }

    public override void Post(SendOrPostCallback d, object? state)
    {
        ArgumentNullException.ThrowIfNull(d);
        _loop.Post(_module, d, state);
    }

    public override void Send(SendOrPostCallback d, object? state) =>
        throw new NotSupportedException("The synchronization point of a context runs callbacks at the start of a frame; post them instead.");

    public override SynchronizationContext CreateCopy() => this;
}
