// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.Network.Voxel;

/// <summary>
/// The block requests of a client: while it is connected, the actions of
/// nVoxel on its terrain and on the grids its server replicates become
/// requests to the server, shown ahead as provisional changes. Each request
/// waits for the answer of the server, which settles it after the changes
/// it caused; one the server does not answer in time is settled all the
/// same, which shows the blocks as the server last sent them.
/// </summary>
internal sealed class BlockRequestRouter : IBlockRequestRouter, IDisposable
{
    /// <summary>The most requests that wait for an answer; past it, an action on a routed grid throws, and a use of an item passes.</summary>
    public const int MaxPending = 64;

    /// <summary>How long a request waits for its answer before it is settled all the same.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private readonly ModuleContext _context;
    private readonly INetwork _network;
    private readonly ChunkWire _wire;
    private readonly ChunkReceiver _receiver;
    private readonly GridReplication _grids;
    private readonly IProvisionalBlocks _provisional;
    private readonly Logger _logger;
    private readonly DiffBuffer _buffer = new(BlockRequestWire.MaxSize);
    private readonly List<Waiting> _waiting = [];
    private readonly List<IDisposable> _subscriptions = [];
    private NetworkConnection? _connection;
    private IDisposable? _route;
    private bool _measured;
    private double _now;
    private long _sent;
    private long _accepted;
    private long _refused;
    private long _expired;

    public BlockRequestRouter(ModuleContext context, INetwork network, ChunkWire wire, ChunkReceiver receiver, GridReplication grids)
    {
        _context = context;
        _network = network;
        _wire = wire;
        _receiver = receiver;
        _grids = grids;
        _provisional = context.Resolve<IProvisionalBlocks>();
        _logger = context.Logger;
        _subscriptions.Add(network.SubscribeConnections(context, OnConnection));
        _subscriptions.Add(network.Subscribe(context, wire.Settle, OnSettle));
        _subscriptions.Add(context.Resolve<IWorldSessions>().SubscribeEnding(context, _ => Forget()));
    }

    /// <inheritdoc/>
    public bool CanSend
    {
        [HotPath]
        get => _connection is { State: ConnectionState.Connected } && _waiting.Count < MaxPending;
    }

    /// <summary>Gets the number of requests that wait for an answer; internal for the tests.</summary>
    internal int WaitingCount => _waiting.Count;

    /// <inheritdoc/>
    [HotPath]
    public bool Routes(Grid grid) =>
        _connection is not null && !grid.IsDestroyed && (ReferenceEquals(grid, _receiver.Terrain) || _grids.TryGetKey(grid, out _));

    /// <inheritdoc/>
    public void Send(in BlockRequest request)
    {
        NetworkConnection? connection = _connection;
        ulong key = 0;
        bool known = request.Grid.IsTerrain ? ReferenceEquals(request.Grid, _receiver.Terrain) : _grids.TryGetKey(request.Grid, out key);
        if (connection is null || !known || !BlockRequestWire.TryWrite(_buffer, request, key, _receiver.States))
        {
            // The server cannot read it: the request stays provisional until it expires, which shows the blocks of the server.
            _logger.Warning($"Block request {request.Number} cannot be sent: its grid is not replicated, it is above {BlockRequestWire.MaxCells} cells, or it names a state the server does not know.");
        }
        else
        {
            _network.Send(connection, _wire.Request, _buffer.Span);
        }

        _sent++;
        if (request.Number != 0)
        {
            _waiting.Add(new Waiting(request.Number, _now + Timeout.TotalSeconds));
        }
    }

    /// <summary>Settles the requests that waited too long; runs once a frame.</summary>
    /// <param name="delta">The time since the last frame.</param>
    public void Update(TimeSpan delta)
    {
        _now += delta.TotalSeconds;

        // The requests wait in the order they were sent, so the oldest come first.
        int expired = 0;
        while (expired < _waiting.Count && _waiting[expired].Deadline <= _now)
        {
            _provisional.Settle(_waiting[expired].Number);
            _logger.Debug($"Block request {_waiting[expired].Number} was not answered in {Timeout.TotalSeconds} seconds: the blocks of the server are shown.");
            expired++;
        }

        if (expired != 0)
        {
            _waiting.RemoveRange(0, expired);
            _expired += expired;
        }
    }

    /// <summary>Gets what became of the requests of the last connection.</summary>
    /// <param name="statistics">Receives the measurements.</param>
    /// <returns><see langword="false"/> before the first connection.</returns>
    public bool TryGetStatistics(out BlockRequestStatistics statistics)
    {
        statistics = _measured ? new BlockRequestStatistics(_sent, 0, _accepted, _refused, _expired, 0, _waiting.Count) : default;
        return _measured;
    }

    public void Dispose()
    {
        foreach (IDisposable subscription in _subscriptions)
        {
            subscription.Dispose();
        }

        _subscriptions.Clear();
        Forget();
        _route?.Dispose();
        _route = null;
        _connection = null;
    }

    private void OnConnection(NetworkConnection connection)
    {
        if (connection.State == ConnectionState.Connected)
        {
            Forget();
            _connection = connection;
            _measured = true;
            _sent = 0;
            _accepted = 0;
            _refused = 0;
            _expired = 0;
            _route ??= _provisional.Route(_context, this);
            return;
        }

        if (ReferenceEquals(connection, _connection))
        {
            // Without a server, no answer comes: the blocks shown are those it last sent.
            Forget();
            _route?.Dispose();
            _route = null;
            _connection = null;
        }
    }

    private void OnSettle(NetworkConnection sender, in SettleMessage message)
    {
        int index = IndexOf(message.Request);
        if (index < 0)
        {
            // Already settled, as it expired.
            return;
        }

        _waiting.RemoveAt(index);
        if (message.Accepted)
        {
            _accepted++;
        }
        else
        {
            _refused++;
        }

        _provisional.Settle(message.Request);
    }

    [HotPath]
    private int IndexOf(uint number)
    {
        for (int i = 0; i < _waiting.Count; i++)
        {
            if (_waiting[i].Number == number)
            {
                return i;
            }
        }

        return -1;
    }

    private void Forget()
    {
        _waiting.Clear();
        _provisional.SettleAll();
    }

    private readonly record struct Waiting(uint Number, double Deadline);
}
