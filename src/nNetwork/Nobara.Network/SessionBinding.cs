// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Context;
using Nobara.Core;

namespace Nobara.Network;

/// <summary>
/// Ties connections to the world session of the context. On a client, a
/// session that starts while a connection runs its handshake waits for it; the
/// loss of the connection ends the session. On a server, the end of the
/// session closes every connection, and players enter the world only while it
/// is active.
/// </summary>
internal sealed class SessionBinding : IDisposable
{
    private readonly NetworkService _service;
    private readonly IWorldSessions _sessions;
    private readonly List<SessionSubscription> _subscriptions = [];
    private NetworkConnection? _connection;
    private LoadingTask? _connected;
    private LoadingTask? _tables;

    public SessionBinding(ModuleContext context, NetworkService service, IWorldSessions sessions)
    {
        _service = service;
        _sessions = sessions;
        ObjectService objects = service.ObjectService;
        _subscriptions.Add(sessions.SubscribeEnded(context, _ => objects.OnSessionEnded()));
        _subscriptions.Add(sessions.RegisterWorldStateCounter(context, "replicated objects", () => objects.Count));
        _subscriptions.Add(sessions.RegisterWorldStateCounter(context, "object subscriptions", () => objects.SubscriptionCount));
        _subscriptions.Add(sessions.RegisterWorldStateCounter(context, "pending intents", () => objects.PendingIntentCount));
        if (context.Side == Side.Server)
        {
            service.IsWorldOpen = () => sessions.State == SessionState.Active;
            _subscriptions.Add(sessions.SubscribeEnding(context, _ => service.CloseAll(DisconnectReason.Closed)));
            return;
        }

        _subscriptions.Add(sessions.SubscribeStarting(context, OnStarting));
        _subscriptions.Add(sessions.SubscribeEnded(context, _ => Forget()));
        service.ClientTablesReceived = connection => Complete(connection, ref _tables);
        service.ClientEntered = connection => Complete(connection, ref _connected);
        service.ClientClosed = OnClosed;
    }

    public void Dispose()
    {
        foreach (SessionSubscription subscription in _subscriptions)
        {
            subscription.Dispose();
        }

        _service.ClientTablesReceived = null;
        _service.ClientEntered = null;
        _service.ClientClosed = null;
    }

    private void OnStarting(WorldSession session)
    {
        NetworkConnection? connection = _service.Connections.Count > 0 ? _service.Connections[0] : null;
        if (connection is null || connection.State is ConnectionState.Connected or ConnectionState.Disconnected)
        {
            // Not connecting: the session loads without the network.
            return;
        }

        _connection = connection;
        _connected = session.Loading.Add("network.connection");
        _tables = connection.Tables.Length > 0 ? null : session.Loading.Add("network.tables");
    }

    private void Complete(NetworkConnection connection, ref LoadingTask? task)
    {
        if (ReferenceEquals(connection, _connection) && task is { State: LoadingTaskState.Running } running)
        {
            running.Complete();
        }

        task = null;
    }

    private void OnClosed(NetworkConnection connection)
    {
        string reason = connection.Refusal is { } refusal
            ? $"The connection to {connection.RemoteAddress} was refused: {refusal}."
            : $"The connection to {connection.RemoteAddress} closed: {connection.DisconnectReason}.";
        bool failed = false;
        if (ReferenceEquals(connection, _connection))
        {
            failed |= Fail(_tables, reason);
            failed |= Fail(_connected, reason);
            Forget();
        }

        // A session that no longer waits for the connection ends with it; the state reads the reason on the connection.
        if (!failed && _sessions.State is SessionState.Starting or SessionState.Active && !_sessions.HasPendingEnd)
        {
            _sessions.End();
        }
    }

    private static bool Fail(LoadingTask? task, string reason)
    {
        if (task is { State: LoadingTaskState.Running } running)
        {
            running.Fail(reason);
            return true;
        }

        return false;
    }

    private void Forget()
    {
        _connection = null;
        _connected = null;
        _tables = null;
    }
}
