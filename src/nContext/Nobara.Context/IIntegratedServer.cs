// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Context;

/// <summary>
/// The integrated server of a client: the server context that the process of
/// a client hosts for a solo game, or for a listen server once open to the
/// network. A state resolves it with
/// <c>context.Resolve&lt;IIntegratedServer&gt;()</c>; there is one per context.
/// </summary>
/// <remarks>
/// <para>
/// nContext creates the server context through the lever of the core when a
/// state calls <see cref="Start"/>, and destroys it when a state calls
/// <see cref="Stop"/>. The server context runs on its own loop thread, with its
/// own states and its own world session; the client reaches it through the
/// network only, as it would reach a remote server.
/// </para>
/// <para>
/// Call every member on the loop thread of the context. The state that
/// starts the server reads <see cref="State"/> in its <c>Update</c> to know
/// when to connect.
/// </para>
/// </remarks>
public interface IIntegratedServer
{
    /// <summary>Gets whether this context is the server context of an integrated server, hosted by the process of a client. Always <see langword="false"/> on a client and on a dedicated server.</summary>
    bool IsIntegratedServer { get; }

    /// <summary>
    /// Gets whether <see cref="Start"/> would succeed now: this context is the
    /// main client context, the distribution holds modules of the server side,
    /// and no integrated server exists, stopping ones included.
    /// </summary>
    bool CanStart { get; }

    /// <summary>
    /// Gets where the integrated server is, as this context learns it:
    /// <see cref="IntegratedServerState.Starting"/> from <see cref="Start"/>
    /// until the modules of the server context started,
    /// <see cref="IntegratedServerState.Running"/> then,
    /// <see cref="IntegratedServerState.Stopping"/> from <see cref="Stop"/>
    /// until its loop thread ended, and <see cref="IntegratedServerState.None"/>
    /// otherwise.
    /// </summary>
    IntegratedServerState State { get; }

    /// <summary>
    /// Gets why the last integrated server ended without a call to
    /// <see cref="Stop"/>: it failed to start, it stopped on an error, or it
    /// stopped by itself, such as when its world could not open.
    /// <see langword="null"/> when it did not, and from the next
    /// <see cref="Start"/>.
    /// </summary>
    /// <remarks>
    /// <see cref="IntegratedServerNotice.Reason"/> is a sentence for the
    /// player; <see cref="IntegratedServerNotice.ModuleId"/>,
    /// <see cref="IntegratedServerNotice.Step"/>, and
    /// <see cref="IntegratedServerNotice.CrashReport"/> say more when a module
    /// failed.
    /// </remarks>
    IntegratedServerNotice? UnexpectedStop { get; }

    /// <summary>
    /// Creates the server context of the integrated server. It returns at
    /// once: the modules of the server side start on their own loop thread,
    /// and <see cref="State"/> becomes <see cref="IntegratedServerState.Running"/>
    /// once they have.
    /// </summary>
    /// <remarks>
    /// The server context enters its own initial state, which opens its world.
    /// Its listening for the client of the process is up as soon as
    /// <see cref="State"/> is <see cref="IntegratedServerState.Running"/>; its
    /// world may still be loading, and the handshake waits for it.
    /// </remarks>
    /// <exception cref="NotSupportedException">The process cannot host an integrated server: it is a dedicated server, or the distribution has no module of the server side.</exception>
    /// <exception cref="InvalidOperationException">This context is not the main client context, or an integrated server exists: wait until <see cref="State"/> is <see cref="IntegratedServerState.None"/>.</exception>
    void Start();

    /// <summary>
    /// Destroys the integrated server. It returns at once: the server context
    /// receives a stop request, which ends its world session, the save point of
    /// the server, then its states and its modules stop. <see cref="State"/> is
    /// <see cref="IntegratedServerState.Stopping"/> until its loop thread ended.
    /// Does nothing when no integrated server exists or when it stops already.
    /// </summary>
    /// <exception cref="InvalidOperationException">This context is not the main client context.</exception>
    void Stop();
}

/// <summary>
/// The integrated server ended without a call to
/// <see cref="IIntegratedServer.Stop"/>: it failed to start, it stopped on an
/// error, or it stopped by itself. The process goes on, and the client can
/// start another one.
/// </summary>
/// <remarks>
/// The active state receives it first, and usually leads the application to a
/// disconnected screen that shows <see cref="Reason"/>. Its default action
/// ends the world session of the client, if any, since the server it was
/// connected to is gone.
/// </remarks>
public sealed class IntegratedServerLost : GlobalEvent
{
    private readonly IWorldSessions _sessions;

    internal IntegratedServerLost(IntegratedServerNotice notice, IWorldSessions sessions)
    {
        Notice = notice;
        _sessions = sessions;
    }

    /// <summary>Gets the notice of the core about the end of the server context.</summary>
    public IntegratedServerNotice Notice { get; }

    /// <summary>Gets a sentence that says why the integrated server ended, for the player.</summary>
    public string Reason => Notice.Reason;

    /// <inheritdoc/>
    protected override void ApplyDefault(IStateStack states)
    {
        if (_sessions.Current is not null && !_sessions.HasPendingEnd && _sessions.State is SessionState.Starting or SessionState.Active)
        {
            _sessions.End();
        }
    }
}
