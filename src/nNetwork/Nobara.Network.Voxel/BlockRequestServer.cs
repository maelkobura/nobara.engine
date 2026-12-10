// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Numerics;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network.Entities;
using Nobara.Voxel;

namespace Nobara.Network.Voxel;

/// <summary>
/// The block requests of the clients of a server: each is checked (the
/// player has an entity, the client holds the grid and the chunks it names,
/// the cells are within reach, the states exist), then applied by the
/// actions of nVoxel in the name of the entity of the player, whose hooks
/// decide as for any action. Once the batch applied, or at once when the
/// request is refused, the client that made it alone is told, after the
/// changes of the tick.
/// </summary>
internal sealed class BlockRequestServer : IDisposable
{
    private readonly INetwork _network;
    private readonly ChunkWire _wire;
    private readonly ChunkStreamer _streamer;
    private readonly IVoxelBatches _batches;
    private readonly IBlockRegistry _blocks;
    private readonly IMultiBlockRegistry _multiBlocks;
    private readonly HashSet<(Grid Grid, BlockCoordinate Cell)> _claimed = [];
    private readonly List<BlockCoordinate> _cells = [];
    private readonly IPlayerEntities _players;
    private readonly IEntityWorlds _entities;
    private readonly Logger _logger;
    private readonly float _reach;
    private readonly double _rate;
    private readonly Dictionary<NetworkConnection, Bucket> _buckets = [];
    private readonly ParsedRequest _parsed = new();
    private readonly List<PendingRequest> _pending = [];
    private readonly List<IDisposable> _subscriptions = [];
    private long _received;
    private long _accepted;
    private long _refused;
    private long _rejected;

    public BlockRequestServer(ModuleContext context, INetwork network, ChunkWire wire, ChunkStreamer streamer)
    {
        _network = network;
        _wire = wire;
        _streamer = streamer;
        _batches = context.Resolve<IVoxelBatches>();
        _blocks = context.Resolve<IBlockRegistry>();
        _multiBlocks = context.Resolve<IMultiBlockRegistry>();
        _players = context.Resolve<IPlayerEntities>();
        _entities = context.Resolve<IEntityWorlds>();
        _logger = context.Logger;
        _reach = context.Settings.GetInt(NetworkVoxelSettings.Reach);
        _rate = context.Settings.GetInt(NetworkVoxelSettings.RequestRate);
        _subscriptions.Add(network.Subscribe(context, wire.Request, OnRequest));
        _subscriptions.Add(network.SubscribeConnections(context, OnConnectionChanged));
        streamer.Settled = Flush;
    }

    /// <summary>Gets what the server did with the requests of its clients.</summary>
    public BlockRequestStatistics Statistics => new(0, _received, _accepted, _refused, 0, _rejected, _pending.Count);

    /// <summary>Gets or sets the clock of the rate, in seconds; the tests replace it.</summary>
    internal Func<double> Clock { get; set; } = () => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    public void Dispose()
    {
        foreach (IDisposable subscription in _subscriptions)
        {
            subscription.Dispose();
        }

        _subscriptions.Clear();
        _pending.Clear();
        _claimed.Clear();
        _buckets.Clear();
        _streamer.Settled = null;
    }

    private void OnRequest(NetworkConnection connection, ReadOnlySpan<byte> payload)
    {
        _received++;
        if (!BlockRequestWire.TryRead(payload, _parsed, out string? reason))
        {
            _rejected++;
            _logger.Warning($"A block request of connection {connection.Id} is refused: {reason}.");
            Refuse(connection, _parsed.Number, unread: true);
            return;
        }

        uint number = _parsed.Number;
        if (!TryTake(connection))
        {
            _rejected++;
            _logger.Debug($"Block request {number} of connection {connection.Id} is refused: the client sends them faster than {_rate} a second.");
            Refuse(connection, number, unread: true);
            return;
        }

        if (!TryCheck(connection, _parsed, out Grid? grid, out BlockActor actor, out reason))
        {
            _logger.Debug($"Block request {number} of connection {connection.Id} is refused: {reason}.");
            Refuse(connection, number);
            return;
        }

        if (_parsed.Kind == BlockRequestKind.Interact)
        {
            _batches.Interact(grid!, actor, _parsed.Positions[0], _parsed.Face);
            return;
        }

        // The cells a batch of an earlier request will change are its own until it applies: two players on one cell in one tick, the second is refused.
        BlockCoordinate[]? claimed = Claim(grid!, _parsed);
        if (claimed is null)
        {
            _logger.Debug($"Block request {number} of connection {connection.Id} is refused: another request changes its cells in this tick.");
            Refuse(connection, number);
            return;
        }

        try
        {
            VoxelBatchHandle handle = _parsed.Kind == BlockRequestKind.Place
                ? _batches.Place(grid!, actor, BlockCause.Hand, _parsed.Placements)
                : _batches.Break(grid!, actor, BlockCause.Hand, _parsed.Positions);
            _pending.Add(new PendingRequest(connection, number, handle, grid, claimed));
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentOutOfRangeException or OverflowException)
        {
            // The cells are taken, out of the grid, or a block of several cells is incomplete: the world of the server says no.
            _logger.Debug($"Block request {number} of connection {connection.Id} is refused: {exception.Message}");
            Release(grid!, claimed);
            Refuse(connection, number);
        }
    }

    /// <summary>Claims the cells a request changes, the parts of its blocks of several cells included.</summary>
    /// <returns>The cells claimed, or <see langword="null"/> when one is claimed already.</returns>
    private BlockCoordinate[]? Claim(Grid grid, ParsedRequest request)
    {
        _cells.Clear();
        if (request.Kind == BlockRequestKind.Place)
        {
            for (int i = 0; i < request.Placements.Count; i++)
            {
                AddParts(request.Placements[i].Position, request.Placements[i].State, origin: true);
            }
        }
        else
        {
            for (int i = 0; i < request.Positions.Count; i++)
            {
                BlockCoordinate cell = request.Positions[i];
                AddParts(cell, grid.TryGetBlock(cell, out uint state) ? state : 0, origin: false);
            }
        }

        for (int i = 0; i < _cells.Count; i++)
        {
            if (_claimed.Contains((grid, _cells[i])))
            {
                return null;
            }
        }

        BlockCoordinate[] claimed = [.. _cells];
        for (int i = 0; i < claimed.Length; i++)
        {
            _claimed.Add((grid, claimed[i]));
        }

        return claimed;
    }

    private void AddParts(BlockCoordinate cell, uint state, bool origin)
    {
        if (!_multiBlocks.IsMultiBlock(state))
        {
            _cells.Add(cell);
            return;
        }

        BlockCoordinate start = origin ? cell : _multiBlocks.GetOrigin(state, cell);
        IReadOnlyList<BlockCell> footprint = _multiBlocks.GetFootprint(state);
        for (int part = 0; part < footprint.Count; part++)
        {
            BlockCell offset = footprint[part];
            _cells.Add(new BlockCoordinate(start.X + offset.X, start.Y + offset.Y, start.Z + offset.Z));
        }
    }

    private void Release(Grid? grid, BlockCoordinate[]? cells)
    {
        if (grid is null || cells is null)
        {
            return;
        }

        for (int i = 0; i < cells.Length; i++)
        {
            _claimed.Remove((grid, cells[i]));
        }
    }

    /// <summary>Takes one request from the bucket of a client: twice the rate at once, refilled by the rate each second.</summary>
    private bool TryTake(NetworkConnection connection)
    {
        double now = Clock();
        if (!_buckets.TryGetValue(connection, out Bucket bucket))
        {
            bucket = new Bucket(2 * _rate, now);
        }

        double tokens = Math.Min(2 * _rate, bucket.Tokens + ((now - bucket.Time) * _rate));
        bool taken = tokens >= 1;
        _buckets[connection] = new Bucket(taken ? tokens - 1 : tokens, now);
        return taken;
    }

    private void OnConnectionChanged(NetworkConnection connection)
    {
        if (connection.State != ConnectionState.Connected)
        {
            _buckets.Remove(connection);
        }
    }

    /// <summary>Checks what a request names against what the server knows of the client.</summary>
    private bool TryCheck(NetworkConnection connection, ParsedRequest request, out Grid? grid, out BlockActor actor, out string? reason)
    {
        grid = null;
        actor = default;
        if (connection.State != ConnectionState.Connected
            || connection.Player is not { } player
            || !_players.TryGetEntity(player, out DimensionId dimension, out EntityId entity)
            || !_entities.TryGet(dimension, out EntityWorld? world)
            || !world.IsAlive(entity)
            || !world.Has(entity, _entities.WorldTransform.Untyped))
        {
            reason = "the player has no entity in the world";
            return false;
        }

        if (!_streamer.TryGetHeldGrid(connection, request.Grid, out grid) || grid!.Dimension != dimension)
        {
            reason = "the client holds no such grid";
            return false;
        }

        WorldPosition eye = world.Read(entity, _entities.WorldTransform).Position;
        WorldTransform frame = grid.Transform;
        for (int i = 0; i < request.Positions.Count; i++)
        {
            BlockCoordinate cell = request.Positions[i];
            if (!_streamer.HoldsChunk(connection, grid, VoxelCoordinates.ToChunk(cell)))
            {
                reason = $"the client does not hold the chunk of {cell}";
                return false;
            }

            if (Distance(eye, grid, frame, cell) > _reach)
            {
                reason = $"{cell} is out of reach";
                return false;
            }
        }

        for (int i = 0; i < request.Placements.Count; i++)
        {
            uint state = request.Placements[i].State;
            if (state >= (uint)_blocks.StateCount || state == _blocks.Air.DefaultState)
            {
                reason = $"the state {state} is not a block to place";
                return false;
            }
        }

        actor = BlockActor.OfEntity(ActorOf(entity));
        reason = null;
        return true;
    }

    /// <summary>Gets the distance from the position of the player to the center of a cell.</summary>
    private static float Distance(in WorldPosition eye, Grid grid, in WorldTransform frame, BlockCoordinate cell)
    {
        // The terrain does not move: its cells keep the precision of the chunk format, far from the origin.
        WorldPosition center = grid.IsTerrain
            ? WorldPosition.FromBlocks(cell.X + 0.5, cell.Y + 0.5, cell.Z + 0.5)
            : frame.Position.Offset(Vector3.Transform(new Vector3(cell.X + 0.5f, cell.Y + 0.5f, cell.Z + 0.5f) * frame.Scale, frame.Rotation));
        return center.RelativeTo(eye).Length();
    }

    /// <summary>Gets the identifier of the actor of an entity: its index, then its generation in the high bits.</summary>
    private static ulong ActorOf(EntityId entity) => ((ulong)(uint)entity.Generation << 32) | (uint)entity.Index;

    private void Refuse(NetworkConnection connection, uint number, bool unread = false)
    {
        if (number != 0)
        {
            _pending.Add(new PendingRequest(connection, number, null, null, null, unread));
        }
    }

    /// <summary>Tells each client the requests settled: those refused, and those whose batch applied in this tick.</summary>
    private void Flush()
    {
        int kept = 0;
        for (int i = 0; i < _pending.Count; i++)
        {
            PendingRequest pending = _pending[i];
            VoxelBatchHandle? handle = pending.Handle;
            if (handle is not null && !handle.IsCompleted && pending.Connection.State == ConnectionState.Connected)
            {
                _pending[kept++] = pending;
                continue;
            }

            Release(pending.Grid, pending.Cells);

            if (pending.Connection.State != ConnectionState.Connected)
            {
                continue;
            }

            // A batch the hooks only trimmed is accepted: the cells they removed turn back on the client.
            bool accepted = handle is not null && !handle.IsCancelled && handle.Batch.RemainingCount > 0;
            if (accepted)
            {
                _accepted++;
            }
            else if (!pending.Unread)
            {
                _refused++;
            }

            _network.Send(pending.Connection, _wire.Settle, new SettleMessage { Request = pending.Number, Accepted = accepted });
        }

        _pending.RemoveRange(kept, _pending.Count - kept);
    }

    private readonly record struct Bucket(double Tokens, double Time);

    private readonly record struct PendingRequest(NetworkConnection Connection, uint Number, VoxelBatchHandle? Handle, Grid? Grid, BlockCoordinate[]? Cells, bool Unread = false);
}
