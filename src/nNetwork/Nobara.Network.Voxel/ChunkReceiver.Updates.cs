// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Memory;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.Network.Voxel;

/// <summary>
/// The updates of the data that modules write in the chunks without a batch of
/// blocks, on a client. nVoxel applies the differences in the next tick: an
/// update written as it arrives would be undone by an older difference, so the
/// updates wait too, and apply in a tick system that follows the batches.
/// </summary>
internal sealed partial class ChunkReceiver : ITickSystem
{
    /// <summary>The qualified name of the tick system that applies the updates.</summary>
    public const string UpdatesSystemName = NetworkVoxelModule.ModuleId + ".updates";

    /// <summary>The most updates that one chunk keeps; past it, the chunk is asked again.</summary>
    private const int MaxQueuedUpdates = 256;

    private readonly List<ChunkUpdates> _updates;
    private readonly List<ChunkUpdateStatistics> _updateStatistics = [];
    private readonly ObjectPool<ReceivedUpdate> _receivedUpdates = new(() => new ReceivedUpdate(), capacity: 256);

    /// <summary>The chunks with updates to apply. A chunk may be there twice, or have none left.</summary>
    private readonly List<ChunkCoordinate> _updated = [];

    /// <summary>Gets the number of updates that wait; internal for the tests.</summary>
    internal int WaitingUpdates => _held.Values.Sum(held => held.Updates.Count);

    /// <summary>Applies the updates received, once the differences that came before them are.</summary>
    [HotPath]
    public void Run(in TickTime time)
    {
        if (_updated.Count == 0) return;
        int kept = 0;
        int count = _updated.Count;
        for (int i = 0; i < count; i++)
        {
            ChunkCoordinate chunk = _updated[i];
            if (!_held.TryGetValue(chunk, out HeldChunk? held) || held.Updates.Count == 0) continue;

            // The record is not in memory yet, or the differences that waited for it are not submitted.
            if (!held.Landed || held.Queue.Count != 0) _updated[kept++] = chunk;
            else ApplyUpdates(chunk, held);
        }

        _updated.RemoveRange(kept, _updated.Count - kept);
    }

    /// <summary>Starts listening to a kind of updates.</summary>
    internal void Attach(ChunkUpdates updates)
    {
        _updateStatistics.Add(default);
        _subscriptions.Add(_network.Subscribe(_context, updates.Type, (_, payload) => OnUpdate(updates, payload)));
    }

    /// <summary>Gets what the client received of a kind of updates.</summary>
    internal ChunkUpdateStatistics GetUpdateStatistics(ChunkUpdates updates) => _updateStatistics[updates.Index];

    [HotPath]
    private void OnUpdate(ChunkUpdates updates, ReadOnlySpan<byte> payload)
    {
        if (!ChunkUpdates.TryReadHeader(payload, out ChunkCoordinate chunk, out int rawLength, out ReadOnlySpan<byte> body))
        {
            RefuseHeader(updates);
            return;
        }

        ChunkUpdateStatistics statistics = _updateStatistics[updates.Index];
        _updateStatistics[updates.Index] = statistics with { Messages = statistics.Messages + 1, Bytes = statistics.Bytes + payload.Length, RawBytes = statistics.RawBytes + rawLength };
        if (_terrain is not { IsDestroyed: false } || !_held.TryGetValue(chunk, out HeldChunk? held) || held.Broken)
        {
            // Nowhere to apply it, or the chunk was asked again: its record holds what the update tells.
            return;
        }

        if (held.Updates.Count >= MaxQueuedUpdates)
        {
            Resync(chunk, "too many updates wait for the chunk");
            return;
        }

        ReceivedUpdate received = _receivedUpdates.Rent();
        if (received.Bytes.Length < rawLength) Array.Resize(ref received.Bytes, ChunkStreamer.RoundUp(rawLength));
        received.Updates = updates;
        received.Length = rawLength;
        if (body.Length == rawLength)
        {
            body.CopyTo(received.Bytes);
        }
        else if (!ChunkWire.TryDecompress(body, received.Bytes.AsSpan(0, rawLength)))
        {
            _receivedUpdates.Return(received);
            RefuseContent(updates, chunk);
            return;
        }

        held.Updates.Add(received);
        if (held.Updates.Count == 1) _updated.Add(chunk);
    }

    [HotPath]
    private void ApplyUpdates(ChunkCoordinate coordinate, HeldChunk held)
    {
        if (_terrain is not { IsDestroyed: false } terrain || !terrain.Storage.TryGetChunk(coordinate, out Chunk? chunk))
        {
            Resync(coordinate, "the chunk of an update is not in memory");
            return;
        }

        for (int i = 0; i < held.Updates.Count; i++)
        {
            ReceivedUpdate received = held.Updates[i];
            ChunkUpdates updates = received.Updates!;
            if (!updates.IsActive) continue;
            bool isValid = true;
            try
            {
                isValid = updates.Handler.Apply(terrain, chunk!, received.Bytes.AsSpan(0, received.Length));
            }
            catch (Exception exception) when (exception is not (OutOfMemoryException or EngineStopException))
            {
                updates.Module.ReportFault(exception);
            }

            if (!isValid)
            {
                // It drops the updates that follow.
                RefuseContent(updates, coordinate);
                return;
            }

            ChunkUpdateStatistics statistics = _updateStatistics[updates.Index];
            _updateStatistics[updates.Index] = statistics with { Applied = statistics.Applied + 1 };
        }

        DropUpdates(held);
    }

    [HotPath]
    private void DropUpdates(HeldChunk held)
    {
        for (int i = 0; i < held.Updates.Count; i++) _receivedUpdates.Return(held.Updates[i]);
        held.Updates.Clear();
    }

    /// <summary>Tells the kinds of updates that a chunk holds a whole record.</summary>
    private void TellLanded(Grid terrain, ChunkCoordinate coordinate)
    {
        if (_updates.Count == 0 || !terrain.Storage.TryGetChunk(coordinate, out Chunk? chunk)) return;

        // nVoxel takes a chunk that loads as loaded once it has called this.
        bool isReload = _loading.GetStatus(terrain, coordinate).IsLoaded;
        foreach (ChunkUpdates updates in _updates)
        {
            if (!updates.IsActive) continue;
            try
            {
                updates.Handler.Land(terrain, chunk!, isReload);
            }
            catch (Exception exception) when (exception is not (OutOfMemoryException or EngineStopException))
            {
                updates.Module.ReportFault(exception);
            }
        }
    }

    private void ClearUpdateStatistics()
    {
        for (int i = 0; i < _updateStatistics.Count; i++) _updateStatistics[i] = default;
    }

    [AllocatingWork("Only a malformed update is reported.")]
    private void RefuseHeader(ChunkUpdates updates)
    {
        CountRejected(updates);
        _logger.Warning($"A chunk update '{updates.Name}' from the server is refused: its header is malformed.");
    }

    [AllocatingWork("Only a malformed update is reported.")]
    private void RefuseContent(ChunkUpdates updates, ChunkCoordinate chunk)
    {
        CountRejected(updates);
        Resync(chunk, $"an update '{updates.Name}' does not read");
    }

    private void CountRejected(ChunkUpdates updates)
    {
        ChunkUpdateStatistics statistics = _updateStatistics[updates.Index];
        _updateStatistics[updates.Index] = statistics with { Rejected = statistics.Rejected + 1 };
    }

    /// <summary>An update that waits for its chunk.</summary>
    private sealed class ReceivedUpdate
    {
        public ChunkUpdates? Updates;
        public byte[] Bytes = [];
        public int Length;
    }
}
