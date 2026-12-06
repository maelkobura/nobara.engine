// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Net.Sockets;

namespace Nobara.Network;

/// <summary>The opening of an integrated server to the network: the request of its host, and the pause it forbids.</summary>
internal sealed partial class NetworkService
{
    private NetworkOpening? _opening;
    private string? _networkAddress;
    private IDisposable? _pauseBlock;

    /// <summary>Gets the address where the server listens on the network, or <see langword="null"/> while it listens in process only.</summary>
    public string? NetworkAddress => _networkAddress;

    public NetworkOpening OpenToNetwork()
    {
        if (_isServer)
        {
            throw new InvalidOperationException("A server context opens to the network with Listen; OpenToNetwork asks it from the client of its process.");
        }

        NetworkConnection? connection = _connections.Count > 0 ? _connections[0] : null;
        if (connection is not { State: ConnectionState.Connected } || !connection.Binding.Transport.IsInProcess)
        {
            throw new InvalidOperationException(
                "Only a client connected to the integrated server of its own process, through an in-process transport, opens it to the network.");
        }

        // A second call while the first runs, or once it succeeded, returns it.
        if (_opening is { State: NetworkOpeningState.Pending or NetworkOpeningState.Opened } current && ReferenceEquals(current.Connection, connection))
        {
            return current;
        }

        _opening = new NetworkOpening(connection);
        SendRecord(connection, Handshake.Open, []);
        _logger.Info("The integrated server is asked to open to the network.");
        return _opening;
    }

    /// <summary>Handles a record of the protocol after the handshake.</summary>
    private void ReceiveOpening(NetworkConnection connection, NetworkChannel channel, uint id, ReadOnlySpan<byte> payload)
    {
        if (_isServer)
        {
            ReceiveOpenRequest(connection, channel, id, payload);
            return;
        }

        if (id != Handshake.Opened || channel != NetworkChannel.Messages)
        {
            _logger.Warning($"The server sent a record of the protocol that a client does not expect ({id:x8}); it is ignored.");
            return;
        }

        NetworkOpening? opening = _opening;
        if (opening is not { State: NetworkOpeningState.Pending } || !ReferenceEquals(opening.Connection, connection))
        {
            _logger.Debug("The server answered a request to open to the network that is no longer pending.");
            return;
        }

        if (!Handshake.ReadOpened(payload, out bool opened, out string text))
        {
            opening.Fail("The answer of the integrated server could not be read.");
        }
        else if (opened)
        {
            opening.Open(text);
            _logger.Info($"The integrated server is open to the network on {text}.");
        }
        else
        {
            opening.Fail(text);
            _logger.Warning($"The integrated server could not open to the network: {text}");
        }
    }

    private void ReceiveOpenRequest(NetworkConnection connection, NetworkChannel channel, uint id, ReadOnlySpan<byte> payload)
    {
        if (id != Handshake.Open)
        {
            Reject(connection, channel, null, id, Rejection.WrongDirection);
            return;
        }

        if (channel != NetworkChannel.Messages || !Handshake.ReadOpen(payload))
        {
            Reject(connection, channel, null, id, Rejection.Malformed);
            return;
        }

        // Only the host, the client of this process, decides that its game is open to others.
        if (!connection.Binding.Transport.IsInProcess)
        {
            Reject(connection, channel, null, id, Rejection.NotHost);
            return;
        }

        if (_networkAddress is { } address)
        {
            SendRecord(connection, Handshake.Opened, Handshake.WriteOpened(true, address));
            return;
        }

        try
        {
            address = Listen();
        }
        catch (Exception exception) when (exception is SocketException or InvalidOperationException or ArgumentException)
        {
            _logger.Warning($"The server cannot open to the network: {exception.Message}");
            SendRecord(connection, Handshake.Opened, Handshake.WriteOpened(false, exception.Message));
            return;
        }

        SendRecord(connection, Handshake.Opened, Handshake.WriteOpened(true, address));
    }

    /// <summary>A server listens on a transport that reaches other processes: from now on, its game does not pause.</summary>
    private void OpenedToNetwork(string transport, string address)
    {
        _networkAddress ??= address;
        if (_pauseBlock is null && _context.IsModuleActive("nobara.game"))
        {
            _pauseBlock = GamePause.Block(_context, $"the server listens on the network with the transport '{transport}'");
        }
    }

    /// <summary>The transports stopped: the pause is allowed again.</summary>
    private void ClosedToNetwork()
    {
        _networkAddress = null;
        _pauseBlock?.Dispose();
        _pauseBlock = null;
    }

    /// <summary>A request of a client whose connection closes fails.</summary>
    private void FailOpening(NetworkConnection connection)
    {
        if (_opening is { State: NetworkOpeningState.Pending } opening && ReferenceEquals(opening.Connection, connection))
        {
            opening.Fail($"The connection to the integrated server closed: {connection.DisconnectReason}.");
        }
    }
}
