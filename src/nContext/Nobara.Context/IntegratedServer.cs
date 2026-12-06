// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Loop;

namespace Nobara.Context;

/// <summary>
/// The integrated server of one context, over the lever of the core on
/// contexts. On the main client context, it creates and destroys the server
/// context and follows its notices; on the server context of an integrated
/// server, it tells the client why its world could not open.
/// </summary>
internal sealed class IntegratedServer : IIntegratedServer
{
    private readonly ModuleContext _context;
    private readonly ContextControl _control;
    private readonly StateStack _states;
    private readonly WorldSessions _sessions;
    private readonly Action<IntegratedServerNotice> _onNotice;
    private bool _stopAsked;

    public IntegratedServer(ModuleContext context, StateStack states, WorldSessions sessions)
    {
        _context = context;
        _control = context.GetContextControl();
        _states = states;
        _sessions = sessions;
        _onNotice = OnNotice;
    }

    public bool IsIntegratedServer => _context.Side == Side.Server && _control.MainSide == Side.Client;

    public bool CanStart => State == IntegratedServerState.None && _control.CanCreateIntegratedServer;

    public IntegratedServerState State { get; private set; }

    public IntegratedServerNotice? UnexpectedStop { get; private set; }

    public void Start()
    {
        if (State != IntegratedServerState.None)
        {
            throw new InvalidOperationException($"An integrated server is {Describe(State)}; start the next one once State is None.");
        }

        _control.CreateIntegratedServer(_onNotice);
        State = IntegratedServerState.Starting;
        UnexpectedStop = null;
        _stopAsked = false;
    }

    public void Stop()
    {
        if (_context.Side == Side.Server)
        {
            throw new InvalidOperationException("Only the main client context stops its integrated server; a server context stops through its states.");
        }

        if (State is IntegratedServerState.None or IntegratedServerState.Stopping)
        {
            return;
        }

        _stopAsked = true;
        State = IntegratedServerState.Stopping;
        _control.DestroyIntegratedServer();
    }

    /// <summary>On the server context of an integrated server: gives the client the reason of a world session that failed, should the server stop for it.</summary>
    public void SessionEnded(WorldSession session)
    {
        if (session.Failure is { } failure && IsIntegratedServer)
        {
            _control.SetStopReason($"The world could not open: loading task '{failure.Task}' of module '{failure.Module}' failed: {failure.Reason}");
        }
    }

    // On the loop thread of this context, at the synchronization point.
    private void OnNotice(IntegratedServerNotice notice)
    {
        switch (notice.Kind)
        {
            case IntegratedServerNoticeKind.Started:
                if (State == IntegratedServerState.Starting)
                {
                    State = IntegratedServerState.Running;
                }

                return;

            case IntegratedServerNoticeKind.StartFailed:
            case IntegratedServerNoticeKind.Stopped:
                State = IntegratedServerState.None;
                if (_stopAsked && !notice.IsFailure)
                {
                    return;
                }

                UnexpectedStop = notice;
                if (!_stopAsked)
                {
                    // The client was not leaving: the active state decides where it goes.
                    _states.Raise(new IntegratedServerLost(notice, _sessions));
                }

                return;
        }
    }

    private static string Describe(IntegratedServerState state) => state switch
    {
        IntegratedServerState.Starting => "starting",
        IntegratedServerState.Running => "running",
        _ => "stopping",
    };
}
