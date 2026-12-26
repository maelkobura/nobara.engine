// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.Network.Voxel;

/// <summary>
/// The updates that modules send for the data that they write in the chunks
/// without a batch of blocks, on a server: each kind runs at the end of the tick,
/// after the records and the differences.
/// </summary>
internal sealed partial class ChunkStreamer
{
    private readonly List<ChunkUpdates> _updates;

    /// <summary>Gets the size from which a content is compressed.</summary>
    internal int CompressionThreshold
    {
        [HotPath]
        get => _compressionThreshold;
    }

    /// <summary>Lists the clients that were sent a chunk of the terrain and still follow it.</summary>
    [HotPath]
    internal void GetHolders(Grid terrain, ChunkCoordinate chunk, List<NetworkConnection> clients)
    {
        var cell = new AreaCell(chunk.X, chunk.Y, chunk.Z);
        for (int i = 0; i < _ordered.Count; i++)
        {
            ClientStream stream = _ordered[i];
            if (ReferenceEquals(stream.Terrain, terrain) && stream.Sent.ContainsKey(cell)) clients.Add(stream.Area.Connection);
        }
    }

    [HotPath]
    internal bool SendUpdate(ChunkUpdates updates, NetworkConnection client, ChunkUpdateMessage message)
    {
        if (!_streams.TryGetValue(client, out ClientStream? stream) || !_network.Send(client, updates.Type, message.Bytes.AsSpan(0, message.Length))) return false;
        stream.Tokens -= message.Length;
        while (stream.Updates.Count <= updates.Index) stream.Updates.Add(default);
        ChunkUpdateStatistics statistics = stream.Updates[updates.Index];
        stream.Updates[updates.Index] = new ChunkUpdateStatistics(statistics.Messages + 1, statistics.Bytes + message.Length, statistics.RawBytes + message.RawLength);
        return true;
    }

    /// <summary>Gets what a client was sent of a kind of updates.</summary>
    internal bool TryGetUpdateStatistics(ChunkUpdates updates, NetworkConnection client, out ChunkUpdateStatistics statistics)
    {
        statistics = default;
        if (!_streams.TryGetValue(client, out ClientStream? stream)) return false;
        if (updates.Index < stream.Updates.Count) statistics = stream.Updates[updates.Index];
        return true;
    }

    [HotPath]
    private void SendUpdates(in TickTime time)
    {
        for (int i = 0; i < _updates.Count; i++)
        {
            ChunkUpdates updates = _updates[i];
            if (!updates.IsActive) continue;
            try
            {
                updates.Handler.Send(time);
            }
            catch (Exception exception) when (exception is not (OutOfMemoryException or EngineStopException))
            {
                updates.Module.ReportFault(exception);
            }
        }
    }
}
