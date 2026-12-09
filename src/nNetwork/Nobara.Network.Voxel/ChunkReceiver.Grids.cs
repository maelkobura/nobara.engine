// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Context;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.Network.Voxel;

/// <summary>
/// The chunks of the replicated grids, on a client. A fresh list writes the
/// whole chunk, the cells it does not list becoming air; a difference
/// continues from the version the client has, or the client asks for the
/// chunk again, fresh. The records of a grid the client does not hold, or no
/// longer holds, are dropped.
/// </summary>
internal sealed partial class ChunkReceiver
{
    private readonly ulong[] _listed = new ulong[Chunk.Volume / 64];
    private readonly Dictionary<Grid, GridChunks> _gridChunks = [];

    /// <summary>Gets or sets what resolves the network identifiers of the grids.</summary>
    internal GridReplication? Grids { get; set; }

    /// <summary>Gets the number of chunks of replicated grids the client received; internal for the tests.</summary>
    internal int GridChunksHeld
    {
        get
        {
            int count = 0;
            foreach (GridChunks chunks in _gridChunks.Values)
            {
                count += chunks.Versions.Count;
            }

            return count;
        }
    }

    /// <summary>Forgets what the client holds of a grid, as it is destroyed.</summary>
    /// <param name="grid">The grid.</param>
    internal void ForgetGrid(Grid grid) => _gridChunks.Remove(grid);

    /// <summary>Applies a record of a chunk of a replicated grid.</summary>
    private void OnGridDiff(ReadOnlySpan<byte> record, in ChunkDiffHeader header)
    {
        ChunkCoordinate chunk = header.Chunk;
        if (_sessions.State is not (SessionState.Starting or SessionState.Active) || Grids is null || !Grids.TryResolve(header.Grid, out Grid? grid) || grid is null)
        {
            // A grid the client no longer holds: the server stops too.
            return;
        }

        if (!grid.Storage.Overlaps(chunk))
        {
            RejectDiff($"the chunk ({chunk.X}, {chunk.Y}, {chunk.Z}) is beyond the bounds of its grid");
            return;
        }

        if (!_gridChunks.TryGetValue(grid, out GridChunks? chunks))
        {
            chunks = new GridChunks();
            _gridChunks.Add(grid, chunks);
        }

        if (!header.IsFresh)
        {
            if (chunks.Asked.Contains(chunk))
            {
                // A fresh list is on its way.
                return;
            }

            if (!chunks.Versions.TryGetValue(chunk, out uint version) || version != header.Before)
            {
                AskGridChunk(chunks, header.Grid, chunk, "the difference does not continue from the version the client has");
                return;
            }
        }

        if (_payload.Length < header.RawLength)
        {
            _payload = new byte[Math.Max(header.RawLength, _payload.Length * 2)];
        }

        if (!ChunkDiffWire.TryGetPayload(record, header, _payload, out ReadOnlySpan<byte> body, out string? reason))
        {
            AskGridChunk(chunks, header.Grid, chunk, reason!);
            return;
        }

        var reader = new DiffReader(body);
        _events.Clear();
        ParsedDiff parsed = _parsed.Rent();
        if (!ChunkDiffWire.TryReadEvents(ref reader, _states, chunk, _events, out reason) || !TryParseList(ref reader, header, parsed, out reason))
        {
            _events.Clear();
            _parsed.Return(parsed);
            AskGridChunk(chunks, header.Grid, chunk, reason!);
            return;
        }

        for (int i = 0; i < _events.Count; i++)
        {
            _events[i].Grid = grid;
        }

        Raise();
        grid.Storage.TryGetChunk(chunk, out Chunk? current);
        Submit(grid, chunk, current, parsed, header.IsFresh);
        _parsed.Return(parsed);
        chunks.Versions[chunk] = header.After;
        chunks.Asked.Remove(chunk);
        _diffsApplied++;
    }

    /// <summary>Asks the server for a chunk of a grid again, fresh, once until it comes.</summary>
    private void AskGridChunk(GridChunks chunks, ulong key, ChunkCoordinate chunk, string reason)
    {
        chunks.Versions.Remove(chunk);
        if (!chunks.Asked.Add(chunk) || _connection is null)
        {
            return;
        }

        _resends++;
        _logger.Warning($"The chunk ({chunk.X}, {chunk.Y}, {chunk.Z}) of a grid is asked of the server again: {reason}.");
        _network.Send(_connection, _wire.Resend, new ChunkResendMessage { X = chunk.X, Y = chunk.Y, Z = chunk.Z, Grid = key });
    }

    /// <summary>What a client holds of the chunks of one grid: the version of the server of each, and those it asked again.</summary>
    private sealed class GridChunks
    {
        public Dictionary<ChunkCoordinate, uint> Versions { get; } = [];

        public HashSet<ChunkCoordinate> Asked { get; } = [];
    }
}
