// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Logging;

namespace Nobara.Core;

/// <summary>Where the server context of an integrated server is in its life.</summary>
public enum IntegratedServerState
{
    /// <summary>No server context exists.</summary>
    None,

    /// <summary>The server context is created and its modules go through steps 2 to 4.</summary>
    Starting,

    /// <summary>The server context runs its loop.</summary>
    Running,

    /// <summary>A destruction was asked: the server context stops, its modules go through steps 6 and 7, then its loop thread ends. A context that stops by itself stays <see cref="Running"/> until it is gone.</summary>
    Stopping,
}

/// <summary>What happened to the server context of an integrated server.</summary>
public enum IntegratedServerNoticeKind
{
    /// <summary>Every active module of the server context went through steps 2 to 4; its loop runs.</summary>
    Started,

    /// <summary>The server context could not start: a module threw during steps 2 to 4, or its resources cannot be used together. The context is stopped and its loop thread ended.</summary>
    StartFailed,

    /// <summary>The server context stopped and its loop thread ended: it was destroyed, it stopped itself, or a module stopped it on an error.</summary>
    Stopped,
}

/// <summary>
/// A notice about the server context of an integrated server, delivered to
/// the module that created it on the loop thread of its context.
/// </summary>
public sealed class IntegratedServerNotice
{
    internal IntegratedServerNotice(IntegratedServerNoticeKind kind, bool requested, string reason, Exception? exception)
    {
        Kind = kind;
        Requested = requested;
        Reason = reason;
        Exception = exception;
        if (exception is EngineStopException stop)
        {
            ModuleId = stop.ModuleId;
            Step = stop.Step;
            CrashReport = stop.CrashReport;
        }
    }

    /// <summary>Gets what happened.</summary>
    public IntegratedServerNoticeKind Kind { get; }

    /// <summary>Gets whether the server context stopped because a destruction was asked: through <see cref="Loop.ContextControl.DestroyIntegratedServer"/>, or by the stop of the main context, whose notices are then not delivered.</summary>
    public bool Requested { get; }

    /// <summary>Gets whether the server context stopped or failed to start on an error.</summary>
    public bool IsFailure => Exception is not null;

    /// <summary>Gets a sentence that says what happened, for the logs and the player.</summary>
    public string Reason { get; }

    /// <summary>Gets the module charged with the error, or <see langword="null"/> when no module is.</summary>
    public string? ModuleId { get; }

    /// <summary>Gets the lifecycle step that was running when the error happened, or <see langword="null"/> when no module is charged with it.</summary>
    public LifecycleStep? Step { get; }

    /// <summary>Gets the path of the crash report, or an empty string when none was written.</summary>
    public string CrashReport { get; } = string.Empty;

    /// <summary>
    /// Gets the error: an <see cref="EngineStopException"/> when a module
    /// stopped the context, a <see cref="Resources.ResourceLoadException"/>
    /// when its resources cannot be used together, or another exception when
    /// the core itself failed; <see langword="null"/> when nothing failed.
    /// </summary>
    public Exception? Exception { get; }
}

/// <summary>
/// Hosts the server context of an integrated server on its own loop thread,
/// from its creation to the end of the thread.
/// </summary>
/// <remarks>
/// The client context only asks: the thread of the server context starts it,
/// runs its loop, stops it, and posts each notice to the synchronization point
/// of the context that created it.
/// </remarks>
internal sealed class IntegratedServerHost
{
    private readonly Engine _engine;
    private readonly EngineContext _owner;
    private readonly ModuleRuntime _module;
    private readonly Action<IntegratedServerNotice>? _onNotice;
    private readonly Thread _thread;
    private volatile bool _destroyRequested;
    private volatile IntegratedServerState _state = IntegratedServerState.Starting;

    public IntegratedServerHost(Engine engine, EngineContext owner, ModuleRuntime module, Action<IntegratedServerNotice>? onNotice)
    {
        _engine = engine;
        _owner = owner;
        _module = module;
        _onNotice = onNotice;
        Context = engine.CreateContext(Side.Server, FramePacing.Tick);
        _thread = new Thread(Run) { Name = "Nobara server loop", IsBackground = true };
    }

    public EngineContext Context { get; }

    public IntegratedServerState State => _state;

    public void Start() => _thread.Start();

    // Any thread. A stop request reaches the module that intercepts the stop
    // requests of the server context, which ends its world first; without one,
    // the context stops after its current frame, or as soon as it has started.
    public void RequestDestroy()
    {
        _destroyRequested = true;
        if (_state != IntegratedServerState.None)
        {
            _state = IntegratedServerState.Stopping;
        }

        Context.RequestStop();
    }

    public void Wait() => _thread.Join();

    private void Run()
    {
        Logger logger = Context.Logger;
        IntegratedServerNotice? last = null;
        try
        {
            if (!TryStart(out last))
            {
                return;
            }

            try
            {
                Context.Run();
                bool requested = _destroyRequested;
                string? reason = Context.StopReason;
                last = new IntegratedServerNotice(
                    IntegratedServerNoticeKind.Stopped,
                    requested,
                    requested ? "The integrated server was stopped."
                        : reason is null ? "The integrated server stopped itself."
                        : $"The integrated server stopped itself: {reason}",
                    null);
            }
            catch (EngineStopException exception)
            {
                last = new IntegratedServerNotice(IntegratedServerNoticeKind.Stopped, false, $"The integrated server stopped on an error: {exception.Message}", exception);
            }
        }
        catch (Exception exception)
        {
            // A failure of the core itself must not end the process: the server context stops alone.
            logger.Critical("The loop thread of the integrated server failed; the server context stops.", exception);
            StopQuietly(logger);
            last = new IntegratedServerNotice(
                _state == IntegratedServerState.Starting ? IntegratedServerNoticeKind.StartFailed : IntegratedServerNoticeKind.Stopped,
                false,
                $"The integrated server failed: {exception.Message}",
                exception);
        }
        finally
        {
            _engine.ForgetIntegratedServer(this);
            _state = IntegratedServerState.None;
            if (last is not null)
            {
                Notify(last);
            }
        }
    }

    private bool TryStart(out IntegratedServerNotice? failure)
    {
        failure = null;
        try
        {
            Context.Start();
        }
        catch (EngineStopException exception)
        {
            failure = new IntegratedServerNotice(IntegratedServerNoticeKind.StartFailed, false, $"The integrated server could not start: {exception.Message}", exception);
            return false;
        }
        catch (Resources.ResourceLoadException exception)
        {
            failure = new IntegratedServerNotice(IntegratedServerNoticeKind.StartFailed, false, $"The integrated server could not start: {exception.Message}", exception);
            return false;
        }

        if (!_destroyRequested)
        {
            _state = IntegratedServerState.Running;
        }

        Notify(new IntegratedServerNotice(IntegratedServerNoticeKind.Started, false, "The integrated server started.", null));
        return true;
    }

    private void StopQuietly(Logger logger)
    {
        try
        {
            Context.Stop();
        }
        catch (Exception exception)
        {
            logger.Critical("The server context of the integrated server cannot be stopped cleanly.", exception);
        }
    }

    private void Notify(IntegratedServerNotice notice)
    {
        if (notice.IsFailure)
        {
            _owner.Logger.Error(notice.Reason);
        }
        else
        {
            _owner.Logger.Info(notice.Reason);
        }

        if (_onNotice is not null && _owner.State is ContextState.Running or ContextState.Starting)
        {
            _owner.Loop.Post(_module, static state => ((Delivery)state!).Deliver(), new Delivery(_onNotice, notice));
        }
    }

    private sealed class Delivery(Action<IntegratedServerNotice> handler, IntegratedServerNotice notice)
    {
        public void Deliver() => handler(notice);
    }
}
