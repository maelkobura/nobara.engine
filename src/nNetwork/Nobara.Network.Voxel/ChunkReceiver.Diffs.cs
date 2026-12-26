// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Memory;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network.Entities;
using Nobara.Voxel;

namespace Nobara.Network.Voxel;

/// <summary>
/// The changes of the chunks a client holds: it checks the version of each
/// difference against the chunk it has, applies it as a technical batch, and
/// asks its server for the whole chunk again when anything does not agree.
/// </summary>
/// <remarks>
/// A client holds, for each chunk, the version its server has told it: that of
/// the record, then that of each difference received. A difference whose
/// version before is another is dropped, and the chunk is asked again; the
/// channel is reliable and ordered, so this is a safety net that never
/// triggers, counted and logged when it does. A difference for a chunk whose
/// record is not yet in memory waits for it, and applies right after.
/// </remarks>
internal sealed partial class ChunkReceiver
{
    /// <summary>The cause the technical batches that apply a difference carry.</summary>
    private static readonly BlockCause DiffCause = new("network.diff");

    /// <summary>The most differences one chunk keeps while its record is not in memory; past it, the chunk is asked again.</summary>
    private const int MaxQueuedDiffs = 256;

    private readonly IVoxelBatches _batches;
    private readonly INetworkEntities _networkEntities;
    private readonly Action<ChunkDisplayEvent> _raise;
    private readonly ChunkFragmentAssembler _diffAssembler = new(ChunkWire.MaxDiffSize);
    private readonly Dictionary<ChunkCoordinate, HeldChunk> _held = [];
    private readonly List<ChunkCoordinate> _landed = [];
    private readonly List<ChunkDisplayEvent> _events = [];
    private readonly ObjectPool<ParsedDiff> _parsed = new(() => new ParsedDiff(), diff => diff.Reset(), capacity: 256);
    private byte[] _payload = [];
    private long _diffsReceived;
    private long _diffBytes;
    private long _diffsApplied;
    private long _versionMismatches;
    private long _diffsRejected;
    private long _resends;
    private ulong _lastStamp;

    /// <summary>Gets the number of chunks with a difference waiting for their record to land; internal for the tests.</summary>
    internal int WaitingDiffs
    {
        get
        {
            int count = 0;
            foreach (HeldChunk held in _held.Values)
            {
                count += held.Queue.Count;
            }

            return count;
        }
    }

    /// <summary>Takes a record the server sent for a chunk: its version is the one the next difference continues from, and the differences waiting for an older record are obsolete.</summary>
    /// <returns>What names the record until its chunk lands.</returns>
    private ulong Hold(ChunkCoordinate chunk, uint version)
    {
        if (!_held.TryGetValue(chunk, out HeldChunk? held))
        {
            held = new HeldChunk();
            _held.Add(chunk, held);
        }

        DropQueue(held);
        held.Version = version;
        held.Stamp = ++_lastStamp;
        held.Landed = false;
        held.Broken = false;
        return held.Stamp;
    }

    /// <summary>Forgets what a client holds of a chunk.</summary>
    private void Release(ChunkCoordinate chunk)
    {
        if (_held.Remove(chunk, out HeldChunk? held))
        {
            DropQueue(held);
        }
    }

    /// <summary>Forgets what a client holds of every chunk.</summary>
    private void ReleaseAll()
    {
        foreach (HeldChunk held in _held.Values)
        {
            DropQueue(held);
        }

        _held.Clear();
        _landed.Clear();
        _updated.Clear();
    }

    private void DropQueue(HeldChunk held)
    {
        DropDiffs(held);
        held.Attachments.Clear();
        DropUpdates(held);
    }

    private void DropDiffs(HeldChunk held)
    {
        for (int i = 0; i < held.Queue.Count; i++)
        {
            _parsed.Return(held.Queue[i]);
        }

        held.Queue.Clear();
    }

    /// <summary>Stops applying differences to a chunk whose record did not read, until another record comes.</summary>
    private void Break(ChunkCoordinate chunk)
    {
        if (_held.TryGetValue(chunk, out HeldChunk? held))
        {
            DropQueue(held);
            held.Broken = true;
        }
    }

    /// <summary>Gives back the landing a slot did not hand to nVoxel.</summary>
    private void ReturnLanding(RecordSlot slot)
    {
        if (slot.Landing is { } landing)
        {
            landing.Clear();
            _landings.Return(landing);
        }

        slot.Landing = null;
    }

    /// <summary>
    /// What nVoxel calls on the loop thread once a chunk holds the record kept
    /// for it. It is made with the record, and not shared with its slot, which
    /// goes back to its pool before the chunk lands.
    /// </summary>
    private sealed class Landing
    {
        private readonly ChunkReceiver _receiver;
        private object?[] _contents = [];
        private Grid? _terrain;
        private ChunkCoordinate _chunk;
        private ulong _stamp;

        public Landing(ChunkReceiver receiver)
        {
            _receiver = receiver;
            Callback = Run;
        }

        /// <summary>Gets the callback, made once.</summary>
        public Action Callback { get; }

        public Landing Set(Grid terrain, ChunkCoordinate chunk, ulong stamp)
        {
            _terrain = terrain;
            _chunk = chunk;
            _stamp = stamp;
            return this;
        }

        /// <summary>Gets where the job that reads the record puts the contents of its attachments.</summary>
        [HotPath]
        public object?[] Prepare(int count)
        {
            if (_contents.Length != count) Array.Resize(ref _contents, count);
            return _contents;
        }

        public void Clear()
        {
            Array.Clear(_contents);
            _terrain = null;
        }

        private void Run()
        {
            _receiver.OnLanded(_terrain!, _chunk, _stamp, _contents);
            Clear();
            _receiver._landings.Return(this);
        }
    }

    /// <summary>Called on the loop thread when a chunk took the content of a record: its attachments load, then the differences that waited for it apply.</summary>
    private void OnLanded(Grid terrain, ChunkCoordinate chunk, ulong stamp, object?[] contents)
    {
        for (int i = 0; i < contents.Length; i++) LoadAttachment(_attachments.Attachments[i], terrain, chunk, contents[i]);
        if (_held.TryGetValue(chunk, out HeldChunk? held) && !held.Landed && !held.Broken && held.Stamp == stamp)
        {
            held.Landed = true;
            _landed.Add(chunk);
            foreach ((ChunkAttachment attachment, object? content) in held.Attachments) LoadAttachment(attachment, terrain, chunk, content);
            held.Attachments.Clear();
        }

        TellLanded(terrain, chunk);
    }

    /// <summary>Applies the differences that waited for a record that landed, in the order they came.</summary>
    private void FlushLanded()
    {
        if (_landed.Count == 0)
        {
            return;
        }

        for (int i = 0; i < _landed.Count; i++)
        {
            ChunkCoordinate chunk = _landed[i];
            if (!_held.TryGetValue(chunk, out HeldChunk? held) || !held.Landed)
            {
                continue;
            }

            List<ParsedDiff> queue = held.Queue;
            for (int diff = 0; diff < queue.Count; diff++)
            {
                if (!held.Landed)
                {
                    break;
                }

                if (!Apply(chunk, queue[diff]))
                {
                    Resync(chunk, "a difference that waited for its chunk could not be applied");
                }
            }

            // The updates stay: they apply in the next tick, after these differences.
            DropDiffs(held);
        }

        _landed.Clear();
    }

    private void OnDiff(NetworkConnection sender, ReadOnlySpan<byte> payload)
    {
        _diffBytes += payload.Length;
        FragmentResult result = _diffAssembler.Add(payload, out ReadOnlySpan<byte> record, out string? reason);
        if (result == FragmentResult.Rejected)
        {
            RejectDiff(reason!);
            return;
        }

        if (result == FragmentResult.Incomplete)
        {
            return;
        }

        if (!ChunkDiffWire.TryReadHeader(record, out ChunkDiffHeader header, out reason))
        {
            RejectDiff(reason!);
            return;
        }

        _diffsReceived++;
        if (header.IsOnGrid)
        {
            OnGridDiff(record, header);
            return;
        }

        Grid? terrain = _terrain;
        if (terrain is null || terrain.IsDestroyed || _sessions.State is not (SessionState.Starting or SessionState.Active))
        {
            // Nowhere to apply it: the chunks of the server are dropped as well.
            return;
        }

        ChunkCoordinate chunk = header.Chunk;
        if (!_held.TryGetValue(chunk, out HeldChunk? held))
        {
            Mismatch(chunk, header, "the client holds no such chunk");
            return;
        }

        if (held.Broken)
        {
            return;
        }

        if (header.Before != held.Version)
        {
            Mismatch(chunk, header, $"the chunk is at version {held.Version}");
            return;
        }

        if (_payload.Length < header.RawLength)
        {
            _payload = new byte[Math.Max(header.RawLength, _payload.Length * 2)];
        }

        if (!ChunkDiffWire.TryGetPayload(record, header, _payload, out ReadOnlySpan<byte> body, out reason))
        {
            Corrupt(chunk, reason!);
            return;
        }

        var reader = new DiffReader(body);
        _events.Clear();
        if (!ChunkDiffWire.TryReadEvents(ref reader, _states, chunk, _events, out reason))
        {
            Corrupt(chunk, reason!);
            return;
        }

        if (header.IsFull)
        {
            ReadOnlySpan<byte> inner = body[reader.Position..];
            if (!ChunkWire.TryReadHeader(inner, out ChunkRecordHeader recordHeader, out reason)
                || recordHeader.Chunk != chunk
                || recordHeader.Version != header.After
                || recordHeader.HasHeights)
            {
                Corrupt(chunk, reason ?? "the chunk record of a difference is not the chunk it announces");
                return;
            }

            Raise();
            _diffsApplied++;

            // The chunk replaces the one in memory, and the record that waits for nVoxel carries on from its version.
            Keep(inner, recordHeader);
            return;
        }

        ParsedDiff parsed = _parsed.Rent();
        if (!TryParseList(ref reader, header, parsed, out reason))
        {
            _parsed.Return(parsed);
            Corrupt(chunk, reason!);
            return;
        }

        parsed.After = header.After;
        held.Version = header.After;
        Raise();
        if (held.Landed)
        {
            bool applied = Apply(chunk, parsed);
            _parsed.Return(parsed);
            if (!applied)
            {
                Resync(chunk, "the chunk is not in memory");
            }

            return;
        }

        if (held.Queue.Count >= MaxQueuedDiffs)
        {
            _parsed.Return(parsed);
            Resync(chunk, "too many differences wait for the record of the chunk");
            return;
        }

        held.Queue.Add(parsed);
    }

    /// <summary>Hands the display events of the difference just read to the subscribers.</summary>
    private void Raise()
    {
        for (int i = 0; i < _events.Count; i++)
        {
            ChunkDisplayEvent chunkEvent = _events[i];
            chunkEvent.IsLocalActor = IsOwnedLocally(chunkEvent.ActorNetworkId);
            _raise(chunkEvent);
        }

        _events.Clear();
    }

    /// <summary>Tells whether a replicated entity is one the local player owns; <see langword="false"/> for the default identifier, or an entity the client does not hold.</summary>
    private bool IsOwnedLocally(NetworkEntityId id) =>
        id.IsValid
        && _networkEntities.TryGetEntity(id, out EntityWorld? world, out EntityId entity)
        && world.Read(entity, _networkEntities.Replicated).OwnedLocally;

    /// <summary>Reads the list of cells of a difference, checking each value, and translating the states to the client's.</summary>
    private bool TryParseList(ref DiffReader reader, in ChunkDiffHeader header, ParsedDiff into, out string? reason)
    {
        var types = new List<IBlockDataType>();
        var channels = new List<ReceivedChannel>();
        if (header.HasMetadata)
        {
            ulong typeCount = reader.ReadVarUInt();
            if (reader.HasError || typeCount > ChunkDiffWire.MaxNameBytes)
            {
                reason = "the table of block data names is malformed";
                return false;
            }

            for (ulong i = 0; i < typeCount; i++)
            {
                string? name = reader.ReadString(ChunkDiffWire.MaxNameBytes);
                if (name is null || !_serialization.TryGetBlockDataType(name, out IBlockDataType? type) || !type.IsReplicated)
                {
                    reason = "the difference carries block data this client does not know or does not replicate";
                    return false;
                }

                types.Add(type);
            }

            ulong channelCount = reader.ReadVarUInt();
            if (reader.HasError || channelCount > ChunkDiffWire.MaxNameBytes)
            {
                reason = "the table of channel names is malformed";
                return false;
            }

            for (ulong i = 0; i < channelCount; i++)
            {
                string? name = reader.ReadString(ChunkDiffWire.MaxNameBytes);
                if (name is null || !_serialization.TryGetChannel(name, out DenseChannelDefinition? channel) || !channel.IsReplicated)
                {
                    reason = "the difference carries a channel this client does not know or does not replicate";
                    return false;
                }

                uint[]? identities = null;
                if (channel.Identities is { } names && !TryReadIdentities(ref reader, names, out identities))
                {
                    reason = $"the names of the channel '{name}' are malformed, or one cannot be held";
                    return false;
                }

                channels.Add(new ReceivedChannel(channel, identities));
            }
        }

        ulong count = reader.ReadVarUInt();
        if (reader.HasError || count == 0 || count > ChunkDiffWire.MaxCells)
        {
            reason = "the number of cells of the difference is out of bounds";
            return false;
        }

        int previous = -1;
        for (ulong i = 0; i < count; i++)
        {
            ushort head = reader.ReadUInt16();
            int index = head & 0x7FFF;
            bool metadata = (head & 0x8000) != 0;
            uint stored = (uint)reader.ReadVarUInt();
            if (reader.HasError || index <= previous || index >= Chunk.Volume || (metadata && !header.HasMetadata) || !ChunkDiffWire.TryTranslate(_states, stored, out uint state))
            {
                reason = "a cell of the difference is malformed, out of order, or holds a state the client does not know";
                return false;
            }

            previous = index;
            into.Cells.Add(new ParsedCell(index, state));
            if (metadata && !TryParseMetadata(ref reader, index, types, channels, into, out reason))
            {
                return false;
            }
        }

        if (reader.HasError || reader.Remaining != 0)
        {
            reason = "the difference is truncated or has bytes after its last cell";
            return false;
        }

        reason = null;
        return true;
    }

    /// <summary>Reads the table of names of a channel: the index that each position stands for on this client; the position 0 stands for no name.</summary>
    private static bool TryReadIdentities(ref DiffReader reader, IChannelIdentities names, out uint[]? identities)
    {
        identities = null;
        ulong count = reader.ReadVarUInt();
        if (reader.HasError || count >= 1UL << names.Bits || count > (ulong)reader.Remaining)
        {
            return false;
        }

        var read = new uint[(int)count + 1];
        for (int i = 1; i < read.Length; i++)
        {
            if (reader.ReadString(ChunkDiffWire.MaxNameBytes) is not { Length: > 0 } name || !names.TryGetIdentity(name, out read[i]))
            {
                return false;
            }
        }

        identities = read;
        return true;
    }

    private static bool TryParseMetadata(ref DiffReader reader, int index, List<IBlockDataType> types, List<ReceivedChannel> channels, ParsedDiff into, out string? reason)
    {
        ulong dataCount = reader.ReadVarUInt();
        if (reader.HasError || dataCount > (ulong)types.Count)
        {
            reason = "a cell of the difference lists more block data than it declared";
            return false;
        }

        for (ulong i = 0; i < dataCount; i++)
        {
            ulong nameIndex = reader.ReadVarUInt();
            ulong length = reader.ReadVarUInt();
            ReadOnlySpan<byte> bytes = reader.ReadBytes(length);
            if (reader.HasError || nameIndex >= (ulong)types.Count)
            {
                reason = "block data of the difference is malformed";
                return false;
            }

            IBlockDataType type = types[(int)nameIndex];
            object value;
            try
            {
                value = type.Deserialize(bytes);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                reason = $"the block data '{type.Name}' of the difference does not read: {exception.Message}";
                return false;
            }

            if (value is null || !type.DataType.IsInstanceOfType(value))
            {
                reason = $"the block data '{type.Name}' of the difference is not a {type.DataType.Name}";
                return false;
            }

            into.Data.Add(new ParsedData(index, type, value));
        }

        ulong channelCount = reader.ReadVarUInt();
        if (reader.HasError || channelCount > (ulong)channels.Count)
        {
            reason = "a cell of the difference lists more channels than it declared";
            return false;
        }

        for (ulong i = 0; i < channelCount; i++)
        {
            ulong nameIndex = reader.ReadVarUInt();
            ulong value = reader.ReadVarUInt();
            if (reader.HasError || nameIndex >= (ulong)channels.Count)
            {
                reason = "a channel value of the difference is malformed";
                return false;
            }

            (DenseChannelDefinition channel, uint[]? identities) = channels[(int)nameIndex];
            if (value > uint.MaxValue || (channel.Bits != DenseChannelBits.ThirtyTwo && value >= 1UL << (int)channel.Bits))
            {
                reason = $"the value of the channel '{channel.Name}' does not fit its width";
                return false;
            }

            if (identities is not null)
            {
                uint mask = (1u << channel.Identities!.Bits) - 1;
                uint position = (uint)value & mask;
                if (position >= (uint)identities.Length)
                {
                    reason = $"a value of the channel '{channel.Name}' uses a name beyond its table";
                    return false;
                }

                value = ((uint)value & ~mask) | identities[position];
            }

            into.Channels.Add(new ParsedChannel(index, channel, (uint)value));
        }

        reason = null;
        return true;
    }

    /// <summary>Submits the technical batches that apply a difference to a chunk in memory.</summary>
    /// <returns><see langword="false"/> when the chunk is not in memory.</returns>
    private bool Apply(ChunkCoordinate coordinate, ParsedDiff diff)
    {
        Grid? terrain = _terrain;
        if (terrain is null || terrain.IsDestroyed || !terrain.Storage.TryGetChunk(coordinate, out Chunk? chunk) || chunk is null)
        {
            return false;
        }

        Submit(terrain, coordinate, chunk, diff, fresh: false);
        _diffsApplied++;
        return true;
    }

    /// <summary>
    /// Submits the technical batches that write the cells of a difference to
    /// a chunk of a grid; a fresh list also sets to air every cell of the
    /// chunk in memory that it does not list.
    /// </summary>
    private void Submit(Grid grid, ChunkCoordinate coordinate, Chunk? chunk, ParsedDiff diff, bool fresh)
    {
        var batch = new BlockBatch(diff.Cells.Count) { Cause = DiffCause };
        for (int i = 0; i < diff.Cells.Count; i++)
        {
            ParsedCell cell = diff.Cells[i];
            batch.Add(new BlockChange(PositionOf(grid, coordinate, cell.Index), chunk?.GetState(cell.Index) ?? 0, cell.State));
        }

        if (fresh && chunk is not null)
        {
            Array.Clear(_listed);
            for (int i = 0; i < diff.Cells.Count; i++)
            {
                int index = diff.Cells[i].Index;
                _listed[index >> 6] |= 1UL << (index & 63);
            }

            for (int index = 0; index < Chunk.Volume; index++)
            {
                uint state = chunk.GetState(index);
                if (state != 0 && (_listed[index >> 6] & (1UL << (index & 63))) == 0)
                {
                    batch.Add(new BlockChange(PositionOf(grid, coordinate, index), state, 0));
                }
            }
        }

        if (batch.Changes.Length != 0)
        {
            _batches.SubmitTechnical(batch);
        }

        int metadata = diff.Data.Count + diff.Channels.Count;
        if (metadata != 0)
        {
            var writes = new CellMetadataWrite[metadata];
            int next = 0;
            for (int i = 0; i < diff.Data.Count; i++)
            {
                ParsedData data = diff.Data[i];
                writes[next++] = CellMetadataWrite.SetData(CellOf(coordinate, data.Index), data.Type, data.Value);
            }

            for (int i = 0; i < diff.Channels.Count; i++)
            {
                ParsedChannel channel = diff.Channels[i];
                writes[next++] = CellMetadataWrite.SetChannel(CellOf(coordinate, channel.Index), channel.Channel, channel.Value);
            }

            _batches.WriteMetadata(grid, default, DiffCause, writes);
        }
    }

    private static BlockPosition PositionOf(Grid grid, ChunkCoordinate chunk, int index)
    {
        BlockCoordinate cell = CellOf(chunk, index);
        return new BlockPosition(grid.Identifier, cell.X, cell.Y, cell.Z);
    }

    private static BlockCoordinate CellOf(ChunkCoordinate chunk, int index) =>
        VoxelCoordinates.ToBlock(chunk, new LocalBlockCoordinate(index & 31, index >> 10, (index >> 5) & 31));

    /// <summary>A difference that continues from another version than the chunk has: dropped, and the chunk is asked again.</summary>
    private void Mismatch(ChunkCoordinate chunk, in ChunkDiffHeader header, string detail)
    {
        _versionMismatches++;
        Resync(chunk, $"a difference continues from version {header.Before} but {detail}");
    }

    /// <summary>A difference that does not read: dropped, and the chunk is asked again.</summary>
    private void Corrupt(ChunkCoordinate chunk, string reason)
    {
        _diffsRejected++;
        Resync(chunk, reason);
    }

    private void RejectDiff(string reason)
    {
        _diffsRejected++;
        _logger.Warning($"A chunk difference from the server is refused: {reason}.");
    }

    /// <summary>Drops what the client holds of a chunk's changes and asks the server for the whole chunk, once until it comes.</summary>
    [AllocatingWork("Only what does not agree with the server is asked again, once per chunk.")]
    private void Resync(ChunkCoordinate chunk, string reason)
    {
        if (!_held.TryGetValue(chunk, out HeldChunk? held))
        {
            held = new HeldChunk();
            _held.Add(chunk, held);
        }

        DropQueue(held);
        bool asked = held.Broken;
        held.Broken = true;
        held.Landed = false;
        if (asked || _connection is null)
        {
            return;
        }

        _resends++;
        _logger.Warning($"The chunk ({chunk.X}, {chunk.Y}, {chunk.Z}) is asked of the server again, whole: {reason}.");
        _network.Send(_connection, _wire.Resend, new ChunkResendMessage { X = chunk.X, Y = chunk.Y, Z = chunk.Z });
    }

    /// <summary>What a client holds of one chunk, besides the chunk: the version of its server, and the differences that wait.</summary>
    private sealed class HeldChunk
    {
        /// <summary>The version the next difference continues from.</summary>
        public uint Version;

        /// <summary>What names the last record the client kept for the chunk: two may have the same version.</summary>
        public ulong Stamp;

        /// <summary>Whether the chunk in memory holds that record.</summary>
        public bool Landed;

        /// <summary>Whether the client ignores differences until another record comes: it asked for one, or its record did not read.</summary>
        public bool Broken;

        public readonly List<ParsedDiff> Queue = [];

        /// <summary>The attachments that came alone, waiting for the record to land.</summary>
        public readonly List<(ChunkAttachment Attachment, object? Content)> Attachments = [];

        /// <summary>The updates of the data that modules write in the chunk, waiting for the differences that came before them.</summary>
        public readonly List<ReceivedUpdate> Updates = [];
    }

    private readonly record struct ParsedCell(int Index, uint State);

    private readonly record struct ParsedData(int Index, IBlockDataType Type, object Value);

    private readonly record struct ParsedChannel(int Index, DenseChannelDefinition Channel, uint Value);

    /// <summary>A channel of the table of a list, with what the positions of its names stand for on this client.</summary>
    private readonly record struct ReceivedChannel(DenseChannelDefinition Channel, uint[]? Identities);

    /// <summary>A difference read and checked, in the states of the client.</summary>
    private sealed class ParsedDiff
    {
        public readonly List<ParsedCell> Cells = [];
        public readonly List<ParsedData> Data = [];
        public readonly List<ParsedChannel> Channels = [];
        public uint After;

        public void Reset()
        {
            Cells.Clear();
            Data.Clear();
            Channels.Clear();
            After = 0;
        }
    }
}
