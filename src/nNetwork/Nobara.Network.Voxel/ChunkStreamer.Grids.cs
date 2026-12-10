// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.Network.Voxel;

/// <summary>
/// The chunks of the replicated grids. A client that holds the entity of a
/// grid is sent each chunk of the grid once, as a fresh list of its cells
/// that are not air, then the differences of the chunks it holds, as for the
/// terrain; a chunk the grid gains later is sent fresh too.
/// </summary>
/// <remarks>
/// The chunks of a grid wait in the order the grid gave them, after the
/// chunks of the terrain, within the tokens of the client; they do not depend
/// on its area, since the grid is in it already. A client that no longer
/// holds the grid is sent nothing more of it.
/// </remarks>
internal sealed partial class ChunkStreamer
{
    private readonly Dictionary<Grid, List<ClientStream>> _gridHolders = [];
    private readonly List<Chunk> _gridChunks = [];
    private readonly ChunkDirty _fresh;

    /// <summary>Gets the number of grids at least one client holds; internal for the tests.</summary>
    internal int HeldGrids => _gridHolders.Count;

    /// <summary>Starts sending a grid to a client that holds its entity: each of its chunks waits, fresh.</summary>
    /// <param name="connection">The connection of the client.</param>
    /// <param name="grid">The grid.</param>
    /// <param name="key">The key of the network identifier of the grid.</param>
    internal void HoldGrid(NetworkConnection connection, Grid grid, ulong key)
    {
        if (!_streams.TryGetValue(connection, out ClientStream? stream) || stream.Grids.ContainsKey(grid))
        {
            return;
        }

        var held = new HeldGrid(grid, key);
        stream.Grids.Add(grid, held);
        if (!_gridHolders.TryGetValue(grid, out List<ClientStream>? holders))
        {
            holders = [];
            _gridHolders.Add(grid, holders);
        }

        holders.Add(stream);
        _gridChunks.Clear();
        grid.Storage.GetResidentChunks(_gridChunks);
        for (int i = 0; i < _gridChunks.Count; i++)
        {
            QueueFresh(stream, held, _gridChunks[i].Coordinate);
        }

        _gridChunks.Clear();
    }

    /// <summary>Finds the grid a client names in a request: its terrain, or a grid it holds.</summary>
    /// <param name="connection">The connection of the client.</param>
    /// <param name="key">The key of the network identifier of the grid, or 0 for the terrain.</param>
    /// <param name="grid">Receives the grid.</param>
    /// <returns><see langword="false"/> when the client holds no such grid.</returns>
    internal bool TryGetHeldGrid(NetworkConnection connection, ulong key, out Grid? grid)
    {
        grid = null;
        if (!_streams.TryGetValue(connection, out ClientStream? stream))
        {
            return false;
        }

        if (key == 0)
        {
            grid = stream.Terrain;
            return grid is not null && !grid.IsDestroyed;
        }

        foreach (HeldGrid held in stream.Grids.Values)
        {
            if (held.Key == key && !held.Grid.IsDestroyed)
            {
                grid = held.Grid;
                return true;
            }
        }

        return false;
    }

    /// <summary>Tells whether a client holds a chunk of its terrain, as the server sent it; every chunk of a grid it holds counts.</summary>
    /// <param name="connection">The connection of the client.</param>
    /// <param name="grid">The grid, its terrain or a grid it holds.</param>
    /// <param name="chunk">The chunk.</param>
    /// <returns><see langword="true"/> when the client acts on blocks it sees.</returns>
    internal bool HoldsChunk(NetworkConnection connection, Grid grid, ChunkCoordinate chunk) =>
        _streams.TryGetValue(connection, out ClientStream? stream)
        && (!grid.IsTerrain || stream.Sent.ContainsKey(new AreaCell(chunk.X, chunk.Y, chunk.Z)));

    /// <summary>Stops sending a grid to a client that no longer holds its entity.</summary>
    /// <param name="connection">The connection of the client.</param>
    /// <param name="grid">The grid.</param>
    internal void ReleaseGrid(NetworkConnection connection, Grid grid)
    {
        if (_streams.TryGetValue(connection, out ClientStream? stream))
        {
            Release(stream, grid);
        }
    }

    /// <summary>Stops sending a grid that was destroyed to every client.</summary>
    /// <param name="grid">The grid.</param>
    [HotPath]
    internal void ForgetGrid(Grid grid)
    {
        if (!_gridHolders.Remove(grid, out List<ClientStream>? holders))
        {
            return;
        }

        for (int i = 0; i < holders.Count; i++)
        {
            if (holders[i].Grids.Remove(grid, out HeldGrid? held))
            {
                held.Released = true;
            }
        }
    }

    /// <summary>Makes a chunk of a grid wait for a client, fresh, unless it waits already.</summary>
    [HotPath]
    private static void QueueFresh(ClientStream stream, HeldGrid held, ChunkCoordinate chunk)
    {
        held.Sent.Remove(chunk);
        if (held.Queued.Add(chunk))
        {
            stream.GridPending.Enqueue(new GridChunk(held, chunk));
        }
    }

    private void Release(ClientStream stream, Grid grid)
    {
        if (!stream.Grids.Remove(grid, out HeldGrid? held))
        {
            return;
        }

        held.Released = true;
        if (_gridHolders.TryGetValue(grid, out List<ClientStream>? holders))
        {
            holders.Remove(stream);
            if (holders.Count == 0)
            {
                _gridHolders.Remove(grid);
            }
        }
    }

    /// <summary>Forgets the grids of a client whose area was removed.</summary>
    private void ReleaseGrids(ClientStream stream)
    {
        while (stream.Grids.Count != 0)
        {
            Grid grid = default!;
            foreach (Grid key in stream.Grids.Keys)
            {
                grid = key;
                break;
            }

            Release(stream, grid);
        }

        stream.GridPending.Clear();
    }

    /// <summary>Plans the difference of a chunk of a grid for the clients that hold it, and queues it fresh for those that hold the grid and not the chunk.</summary>
    [HotPath]
    private void PlanGridChunk(Grid grid, Chunk chunk, ChunkDirty dirty)
    {
        if (!_gridHolders.TryGetValue(grid, out List<ClientStream>? holders))
        {
            return;
        }

        ChunkCoordinate coordinate = chunk.Coordinate;
        DiffPlan? plan = null;
        for (int i = 0; i < holders.Count; i++)
        {
            ClientStream stream = holders[i];
            if (!stream.Grids.TryGetValue(grid, out HeldGrid? held))
            {
                continue;
            }

            if (!held.Sent.TryGetValue(coordinate, out uint before))
            {
                // A chunk the grid gained, or one that waits: it goes fresh, at its latest state.
                QueueFresh(stream, held, coordinate);
                continue;
            }

            if (plan is null)
            {
                plan = BuildPlan(grid, chunk, new AreaCell(coordinate.X, coordinate.Y, coordinate.Z), dirty, allowFull: false);
                plan.Grid = grid;
                plan.GridKey = held.Key;
            }

            plan.Recipients.Add(new Recipient(stream, before));
            held.Sent[coordinate] = plan.After;
        }
    }

    /// <summary>Makes a client wait again for a chunk of a grid it could not be sent a difference of, or asked again.</summary>
    [HotPath]
    private static void RequeueGrid(ClientStream stream, Grid grid, ChunkCoordinate chunk)
    {
        if (stream.Grids.TryGetValue(grid, out HeldGrid? held) && !stream.IsRemoved)
        {
            QueueFresh(stream, held, chunk);
        }
    }

    /// <summary>Handles a request for a chunk of a grid again.</summary>
    private void ResendGrid(ClientStream stream, in ChunkResendMessage message)
    {
        foreach (HeldGrid held in stream.Grids.Values)
        {
            if (held.Key != message.Grid)
            {
                continue;
            }

            var chunk = new ChunkCoordinate(message.X, message.Y, message.Z);
            _logger.Warning($"A client asks for the chunk ({chunk.X}, {chunk.Y}, {chunk.Z}) of the grid {held.Grid.Identifier} again: it could not apply a difference.");
            stream.DiffStatistics = stream.DiffStatistics with { Resends = stream.DiffStatistics.Resends + 1 };
            QueueFresh(stream, held, chunk);
            return;
        }
    }

    /// <summary>Sends the chunks of grids that wait, fresh, to each client with tokens left.</summary>
    [HotPath]
    private void SendGrids()
    {
        for (int i = 0; i < _ordered.Count; i++)
        {
            ClientStream stream = _ordered[i];
            int taken = 0;
            Queue<GridChunk> pending = stream.GridPending;
            while (pending.Count != 0 && stream.Tokens > 0 && taken < MaxChunksPerTick)
            {
                GridChunk next = pending.Dequeue();
                HeldGrid held = next.Held;
                if (held.Released)
                {
                    continue;
                }

                held.Queued.Remove(next.Chunk);
                if (held.Grid.IsDestroyed || !held.Grid.Storage.TryGetChunk(next.Chunk, out Chunk? chunk) || chunk is null)
                {
                    continue;
                }

                SendFresh(stream, held, chunk);
                taken++;
            }
        }
    }

    /// <summary>Writes a chunk of a grid as a fresh list of its cells that are not air, and sends it to one client.</summary>
    [HotPath]
    private void SendFresh(ClientStream stream, HeldGrid held, Chunk chunk)
    {
        if (!_replicatedKnown)
        {
            ListReplicated();
        }

        ChunkDirty fresh = _fresh;
        fresh.Reset();
        for (int index = 0; index < Chunk.Volume; index++)
        {
            if (chunk.GetState(index) != 0 || HasMetadata(chunk, index))
            {
                fresh.Mark(index);
            }
        }

        DiffPlan plan = _plans.Rent();
        plan.Chunk = chunk.Coordinate;
        plan.Cell = new AreaCell(chunk.Coordinate.X, chunk.Coordinate.Y, chunk.Coordinate.Z);
        plan.After = chunk.Version;
        plan.Grid = held.Grid;
        plan.GridKey = held.Key;
        plan.IsFresh = true;
        WriteEvents(plan.Payload, fresh);
        plan.EventsLength = plan.Payload.Length;
        WriteList(plan, chunk, fresh);
        if (Finish(plan, out DiffFlags flags, out ReadOnlySpan<byte> wire))
        {
            held.Sent[chunk.Coordinate] = chunk.Version;
            SendDiff(plan, new Recipient(stream, 0), flags, wire);
        }
        else
        {
            _logger.Warning($"The chunk ({chunk.Coordinate.X}, {chunk.Coordinate.Y}, {chunk.Coordinate.Z}) of the grid {held.Grid.Identifier} exceeds what a client accepts: it is not sent.");
        }

        _plans.Return(plan);
    }

    /// <summary>A grid a client holds: the key of its network identifier, the versions of the chunks it was sent, and those that wait.</summary>
    private sealed class HeldGrid(Grid grid, ulong key)
    {
        public Grid Grid { get; } = grid;

        public ulong Key { get; } = key;

        /// <summary>The chunks the client holds, with the version it has.</summary>
        public Dictionary<ChunkCoordinate, uint> Sent { get; } = [];

        /// <summary>The chunks that wait in the queue of the client.</summary>
        public HashSet<ChunkCoordinate> Queued { get; } = [];

        /// <summary>Whether the client no longer holds the grid: what waits of it is dropped.</summary>
        public bool Released { get; set; }
    }

    /// <summary>A chunk of a grid that waits for a client.</summary>
    [HotPath]
    private readonly record struct GridChunk(HeldGrid Held, ChunkCoordinate Chunk);
}
