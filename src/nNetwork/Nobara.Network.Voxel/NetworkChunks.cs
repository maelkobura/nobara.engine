// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Network.Voxel;

/// <summary>
/// The measurements of the streaming of chunks, for a debug window or a
/// benchmark. Resolve it with <c>context.Resolve&lt;INetworkChunks&gt;()</c>,
/// after declaring a dependency on <c>nobara.network.voxel</c>. Call every
/// member on the loop thread of the context.
/// </summary>
public interface INetworkChunks
{
    /// <summary>Gets, on a server, what it sent to one client so far.</summary>
    /// <param name="connection">The connection of the client.</param>
    /// <param name="statistics">Receives the measurements, or the default when the method returns <see langword="false"/>.</param>
    /// <returns><see langword="false"/> on a client, and for a connection that has no area of interest: a client that has not entered the world, or that left.</returns>
    bool TryGetStatistics(NetworkConnection connection, out ChunkStreamStatistics statistics);

    /// <summary>Gets, on a client, what it received from its server on its last connection.</summary>
    /// <param name="statistics">Receives the measurements, or the default when the method returns <see langword="false"/>.</param>
    /// <returns><see langword="false"/> on a server, and on a client before its first connection entered the world.</returns>
    bool TryGetReceiveStatistics(out ChunkReceiveStatistics statistics);
}

/// <summary>What a server sent to one client, since the client entered the world.</summary>
/// <param name="ChunksSent">The number of chunk records sent.</param>
/// <param name="BytesSent">The bytes of the messages that carried them, compressed, with the flag of each fragment.</param>
/// <param name="RawBytes">The bytes of the same chunks and heights before compression.</param>
/// <param name="PendingChunks">The chunks of the area of the client that wait to be sent.</param>
/// <param name="SimulationAreaTime">The simulated time from the creation of the area, or from its last move to another dimension, until every chunk of the simulation extent was sent; <see langword="null"/> until then.</param>
/// <param name="ViewLimit">The cap on the view radius of the area (<see cref="InterestArea.ViewLimit"/>), or <see langword="null"/> without one.</param>
public readonly record struct ChunkStreamStatistics(long ChunksSent, long BytesSent, long RawBytes, int PendingChunks, TimeSpan? SimulationAreaTime, int? ViewLimit);

/// <summary>What a client received from its server, since its connection entered the world.</summary>
/// <param name="ChunksReceived">The number of chunk records received whole, with a valid header.</param>
/// <param name="BytesReceived">The bytes of the messages that carried chunk records, with the flag of each fragment, refused ones included.</param>
/// <param name="RejectedRecords">The records refused: a malformed fragment or header, or a chunk that does not read, which is then left empty.</param>
/// <param name="SimulationAreaLoadTime">The time from the receipt of the area, or from its last move to another dimension, until the server had sent the simulation extent and every chunk of it was loaded, and meshed with nVoxel.Renderer; <see langword="null"/> until then.</param>
public readonly record struct ChunkReceiveStatistics(long ChunksReceived, long BytesReceived, long RejectedRecords, TimeSpan? SimulationAreaLoadTime);

/// <summary>The published measurements: those of the streamer on a server, those of the receiver on a client.</summary>
internal sealed class NetworkChunks : INetworkChunks
{
    /// <summary>Gets or sets the streamer of a server, once the extension initialized.</summary>
    public ChunkStreamer? Streamer { get; set; }

    /// <summary>Gets or sets the receiver of a client, once the extension initialized.</summary>
    public ChunkReceiver? Receiver { get; set; }

    /// <inheritdoc/>
    public bool TryGetStatistics(NetworkConnection connection, out ChunkStreamStatistics statistics)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (Streamer is null)
        {
            statistics = default;
            return false;
        }

        return Streamer.TryGetStatistics(connection, out statistics);
    }

    /// <inheritdoc/>
    public bool TryGetReceiveStatistics(out ChunkReceiveStatistics statistics)
    {
        if (Receiver is null)
        {
            statistics = default;
            return false;
        }

        return Receiver.TryGetStatistics(out statistics);
    }
}
