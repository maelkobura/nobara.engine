// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using K4os.Compression.LZ4;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Network.Entities;
using Nobara.Voxel;

namespace Nobara.Network.Voxel;

/// <summary>What a record of a difference announces about the rest of it.</summary>
[Flags]
internal enum DiffFlags : byte
{
    /// <summary>The body is a whole chunk record, not a list of cells.</summary>
    Full = 1,

    /// <summary>The payload is one LZ4 block.</summary>
    Compressed = 2,

    /// <summary>The list carries a table of names, for cells that hold block data or channels.</summary>
    HasMetadata = 8,

    /// <summary>The chunk belongs to a replicated grid, whose network identifier follows the flags; without it, to the terrain.</summary>
    OnGrid = 16,

    /// <summary>The list holds every cell of the chunk that is not air, from nothing: the client sets every other cell to air. Only with <see cref="OnGrid"/>.</summary>
    Fresh = 32,

    /// <summary>The flags a client knows.</summary>
    All = Full | Compressed | HasMetadata | OnGrid | Fresh,
}

/// <summary>The header of a record of a difference, checked against the length of its record.</summary>
[HotPath]
internal readonly struct ChunkDiffHeader
{
    /// <summary>Initializes a header.</summary>
    public ChunkDiffHeader(ChunkCoordinate chunk, uint before, uint after, DiffFlags flags, int rawLength, int payloadOffset, int payloadLength, ulong grid = 0)
    {
        Chunk = chunk;
        Grid = grid;
        Before = before;
        After = after;
        Flags = flags;
        RawLength = rawLength;
        PayloadOffset = payloadOffset;
        PayloadLength = payloadLength;
    }

    /// <summary>Gets the coordinate of the chunk.</summary>
    public ChunkCoordinate Chunk { get; }

    /// <summary>Gets the network identifier of the replicated grid of the chunk, its index shifted by 16 bits then its generation; meaningful with <see cref="DiffFlags.OnGrid"/>.</summary>
    public ulong Grid { get; }

    /// <summary>Gets the version of the chunk the difference continues from.</summary>
    public uint Before { get; }

    /// <summary>Gets the version of the chunk once the difference is applied.</summary>
    public uint After { get; }

    /// <summary>Gets the flags.</summary>
    public DiffFlags Flags { get; }

    /// <summary>Gets the length of the payload, uncompressed.</summary>
    public int RawLength { get; }

    /// <summary>Gets where the payload starts in the record.</summary>
    public int PayloadOffset { get; }

    /// <summary>Gets the length of the payload in the record: compressed or not.</summary>
    public int PayloadLength { get; }

    /// <summary>Gets whether the body is a whole chunk record.</summary>
    public bool IsFull => (Flags & DiffFlags.Full) != 0;

    /// <summary>Gets whether the payload is compressed.</summary>
    public bool IsCompressed => (Flags & DiffFlags.Compressed) != 0;

    /// <summary>Gets whether the list carries a table of names.</summary>
    public bool HasMetadata => (Flags & DiffFlags.HasMetadata) != 0;

    /// <summary>Gets whether the chunk belongs to a replicated grid.</summary>
    public bool IsOnGrid => (Flags & DiffFlags.OnGrid) != 0;

    /// <summary>Gets whether the list holds the whole chunk, from nothing.</summary>
    public bool IsFresh => (Flags & DiffFlags.Fresh) != 0;
}

/// <summary>
/// The format of a difference: what a server sends of the changes of one chunk
/// in one tick.
/// </summary>
/// <remarks>
/// <para>
/// A record holds, in this order: the coordinate of the chunk (zigzag
/// variable-length integers); the version of the chunk before and after, and a
/// byte of <see cref="DiffFlags"/>; the network identifier of the grid when
/// the chunk belongs to a replicated grid; the length of the payload before
/// compression, and its length on the wire when it is compressed (unsigned variable-length integers); then the
/// payload. Records are cut into fragments like those of chunks.
/// </para>
/// <para>
/// The payload holds the display events, then the body. An event is a cause (a
/// length and its UTF-8 bytes), an actor (a kind, then an entity or a name; an
/// entity is followed by the network identifier of the replicated entity, its
/// index plus one, 0 for none, and its generation on 16 bits when there is one),
/// the number of cells changed and up to <see cref="MaxEventCells"/> of them
/// (index, state before, state after) as examples. The body of a list is the
/// table of names of the block data and channels it carries when it has any (a
/// channel whose values hold indices, <see cref="DenseChannelDefinition.Identities"/>,
/// is followed by the names that stand for them, and its values hold their
/// positions, from 1 on), the number of cells, then for each cell 16 bits (the local index on 15 bits,
/// and a bit that tells whether the cell carries metadata), its state, and its
/// metadata. The body of a whole chunk is a chunk record. States are indices
/// of the session table of the block states.
/// </para>
/// </remarks>
internal static class ChunkDiffWire
{
    /// <summary>The most cells an event lists; it still counts all the cells of its cause.</summary>
    public const int MaxEventCells = 32;

    /// <summary>The longest cause or name a client accepts, in bytes.</summary>
    public const int MaxNameBytes = 256;

    /// <summary>The most events one difference carries.</summary>
    public const int MaxEvents = 64;

    /// <summary>The most cells in a list: all the cells of a chunk.</summary>
    public const int MaxCells = Chunk.Volume;

    /// <summary>The most bytes of the header of a record of a difference.</summary>
    public const int MaxHeaderSize = ((3 + 2 + 1 + 1 + 2) * 5) + 10;

    /// <summary>Writes the header of a record.</summary>
    /// <param name="destination">Receives the header; it holds nothing yet.</param>
    /// <param name="header">The header, with the lengths of the payload it precedes.</param>
    [HotPath]
    public static void WriteHeader(DiffBuffer destination, in ChunkDiffHeader header)
    {
        destination.WriteZigzag(header.Chunk.X);
        destination.WriteZigzag(header.Chunk.Y);
        destination.WriteZigzag(header.Chunk.Z);
        destination.WriteVarUInt(header.Before);
        destination.WriteVarUInt(header.After);
        destination.WriteByte((byte)header.Flags);
        if (header.IsOnGrid)
        {
            destination.WriteVarUInt(header.Grid);
        }

        destination.WriteVarUInt((uint)header.RawLength);
        if (header.IsCompressed)
        {
            destination.WriteVarUInt((uint)header.PayloadLength);
        }
    }

    /// <summary>Reads and checks the header of a record received from a server.</summary>
    /// <param name="record">The whole record.</param>
    /// <param name="header">Receives the header.</param>
    /// <param name="reason">Receives why the record is refused, or <see langword="null"/>.</param>
    /// <returns><see langword="false"/> when the header is malformed, or does not agree with the length of the record or with the bounds of a client.</returns>
    [HotPath]
    public static bool TryReadHeader(ReadOnlySpan<byte> record, out ChunkDiffHeader header, out string? reason)
    {
        header = default;
        var reader = new DiffReader(record);
        int x = reader.ReadZigzag();
        int y = reader.ReadZigzag();
        int z = reader.ReadZigzag();
        uint before = (uint)reader.ReadVarUInt();
        uint after = (uint)reader.ReadVarUInt();
        byte flagBits = reader.ReadByte();
        ulong grid = 0;
        var flags = (DiffFlags)flagBits;
        if ((flags & DiffFlags.OnGrid) != 0)
        {
            grid = reader.ReadVarUInt();
            if ((grid >> 16) is 0 or > int.MaxValue && !reader.HasError)
            {
                reason = "the grid of the difference is not a network identifier";
                return false;
            }
        }

        ulong rawLength = reader.ReadVarUInt();
        ulong wireLength = rawLength;
        if ((flags & DiffFlags.Compressed) != 0)
        {
            wireLength = reader.ReadVarUInt();
        }

        if (reader.HasError)
        {
            reason = "the header of the difference is truncated or malformed";
            return false;
        }

        if ((flagBits & ~(byte)DiffFlags.All) != 0
            || ((flags & DiffFlags.Full) != 0 && (flags & DiffFlags.Compressed) != 0)
            || ((flags & DiffFlags.Full) != 0 && (flags & DiffFlags.OnGrid) != 0)
            || ((flags & DiffFlags.Fresh) != 0 && (flags & DiffFlags.OnGrid) == 0))
        {
            reason = "the flags of the difference are unknown or contradict each other";
            return false;
        }

        if (rawLength == 0 || rawLength > ChunkWire.MaxDiffSize || wireLength == 0 || wireLength > (ulong)LZ4Codec.MaximumOutputSize((int)rawLength))
        {
            reason = "the lengths of the difference are out of bounds";
            return false;
        }

        if ((flags & DiffFlags.Compressed) == 0 && wireLength != rawLength)
        {
            reason = "the lengths of the difference do not agree";
            return false;
        }

        int headerLength = reader.Position;
        if ((long)headerLength + (long)wireLength != record.Length)
        {
            reason = "the lengths of the header do not match the length of the record";
            return false;
        }

        header = new ChunkDiffHeader(new ChunkCoordinate(x, y, z), before, after, flags, (int)rawLength, headerLength, (int)wireLength, grid);
        reason = null;
        return true;
    }

    /// <summary>Gets the payload of a record, decompressing it when it is compressed.</summary>
    /// <param name="record">The whole record.</param>
    /// <param name="header">Its header, read by <see cref="TryReadHeader"/> from the same record.</param>
    /// <param name="scratch">Where a compressed payload goes; at least <see cref="ChunkDiffHeader.RawLength"/> bytes.</param>
    /// <param name="payload">Receives the payload: a part of <paramref name="record"/>, or of <paramref name="scratch"/>.</param>
    /// <param name="reason">Receives why the payload cannot be read, or <see langword="null"/>.</param>
    /// <returns><see langword="false"/> when the block is not valid LZ4, or does not give exactly <see cref="ChunkDiffHeader.RawLength"/> bytes.</returns>
    [HotPath]
    public static bool TryGetPayload(ReadOnlySpan<byte> record, in ChunkDiffHeader header, Span<byte> scratch, out ReadOnlySpan<byte> payload, out string? reason)
    {
        ReadOnlySpan<byte> wire = record.Slice(header.PayloadOffset, header.PayloadLength);
        if (!header.IsCompressed)
        {
            payload = wire;
            reason = null;
            return true;
        }

        int decoded = LZ4Codec.Decode(wire, scratch[..header.RawLength]);
        if (decoded != header.RawLength)
        {
            payload = default;
            reason = "the compressed payload is not a valid LZ4 block of its announced length";
            return false;
        }

        payload = scratch[..header.RawLength];
        reason = null;
        return true;
    }

    /// <summary>Reads the display events at the start of a payload, translating the states they carry.</summary>
    /// <param name="reader">The payload, positioned at its start; it is left after the events.</param>
    /// <param name="states">Translates the states of the server to those of the client; <see langword="null"/> keeps them.</param>
    /// <param name="chunk">The chunk the events belong to.</param>
    /// <param name="events">Receives the events.</param>
    /// <param name="reason">Receives why the events are refused, or <see langword="null"/>.</param>
    /// <returns><see langword="false"/> when an event is malformed or a state is unknown to the client.</returns>
    public static bool TryReadEvents(ref DiffReader reader, IChunkStateMap? states, ChunkCoordinate chunk, List<ChunkDisplayEvent> events, out string? reason)
    {
        ulong count = reader.ReadVarUInt();
        if (reader.HasError || count > MaxEvents)
        {
            reason = "the display events are malformed or too many";
            return false;
        }

        for (ulong i = 0; i < count; i++)
        {
            string? cause = reader.ReadString(MaxNameBytes);
            var kind = (BlockActorKind)reader.ReadByte();
            ulong entity = 0;
            NetworkEntityId actorId = default;
            string? name = string.Empty;
            if (kind == BlockActorKind.Entity)
            {
                entity = reader.ReadVarUInt();
                // The index plus one: 0 names no network entity, and 1 the index 0, which no entity has.
                ulong index = reader.ReadVarUInt();
                if (index == 1 || index > (ulong)int.MaxValue + 1)
                {
                    reason = "a display event names a network entity out of bounds";
                    return false;
                }

                if (index != 0)
                {
                    actorId = new NetworkEntityId((int)(index - 1), reader.ReadUInt16());
                }
            }
            else if (kind is BlockActorKind.Command or BlockActorKind.Plugin)
            {
                name = reader.ReadString(MaxNameBytes);
            }
            else if (kind != BlockActorKind.None)
            {
                reason = "a display event names an unknown kind of actor";
                return false;
            }

            ulong total = reader.ReadVarUInt();
            ulong listed = reader.ReadVarUInt();
            if (reader.HasError || cause is null || name is null || listed > MaxEventCells || listed > total || total > MaxCells)
            {
                reason = "a display event is malformed";
                return false;
            }

            var cells = new DisplayCell[(int)listed];
            for (int cell = 0; cell < cells.Length; cell++)
            {
                int index = reader.ReadUInt16();
                uint oldState = (uint)reader.ReadVarUInt();
                uint newState = (uint)reader.ReadVarUInt();
                if (reader.HasError || index >= Chunk.Volume || !TryTranslate(states, oldState, out uint oldLocal) || !TryTranslate(states, newState, out uint newLocal))
                {
                    reason = "a display event names a cell or a state the client does not know";
                    return false;
                }

                cells[cell] = new DisplayCell(index, oldLocal, newLocal);
            }

            events.Add(new ChunkDisplayEvent(chunk, cause, kind, entity, actorId, name, (int)total, cells));
        }

        reason = null;
        return true;
    }

    /// <summary>Writes the actor of a display event: its kind, then its entity and the network identifier of that entity, or its name.</summary>
    /// <param name="destination">Receives the actor.</param>
    /// <param name="actor">The actor.</param>
    /// <param name="actorId">The network identifier of the entity of the actor, or the default value; written only for <see cref="BlockActorKind.Entity"/>.</param>
    [HotPath]
    public static void WriteActor(DiffBuffer destination, in BlockActor actor, NetworkEntityId actorId)
    {
        destination.WriteByte((byte)actor.Kind);
        if (actor.Kind == BlockActorKind.Entity)
        {
            destination.WriteVarUInt(actor.Entity);
            if (actorId.IsValid)
            {
                destination.WriteVarUInt((ulong)actorId.Index + 1);
                destination.WriteUInt16(actorId.Generation);
            }
            else
            {
                destination.WriteVarUInt(0);
            }
        }
        else if (actor.Kind is BlockActorKind.Command or BlockActorKind.Plugin)
        {
            destination.WriteString(actor.Name);
        }
    }

    /// <summary>Translates a state of the server to the client's, or keeps it without a map.</summary>
    [HotPath]
    public static bool TryTranslate(IChunkStateMap? states, uint stored, out uint state)
    {
        if (states is null)
        {
            state = stored;
            return true;
        }

        return states.TryToLocal(stored, out state);
    }

    /// <summary>Gets the room that the compression of a payload may take.</summary>
    [HotPath]
    public static int MaxCompressedLength(int length) => LZ4Codec.MaximumOutputSize(length);
}

/// <summary>A growable buffer of bytes, with the integers of the wire; one writer serves one thread and is reused.</summary>
internal sealed class DiffBuffer
{
    private byte[] _bytes;
    private int _length;

    /// <summary>Initializes a buffer.</summary>
    /// <param name="capacity">The bytes it holds before it grows.</param>
    public DiffBuffer(int capacity = 256) => _bytes = new byte[Math.Max(16, capacity)];

    /// <summary>Gets the number of bytes written.</summary>
    public int Length
    {
        [HotPath]
        get => _length;
    }

    /// <summary>Gets the bytes written.</summary>
    public ReadOnlySpan<byte> Span
    {
        [HotPath]
        get => _bytes.AsSpan(0, _length);
    }

    /// <summary>Forgets what was written, keeping the room.</summary>
    [HotPath]
    public void Clear() => _length = 0;

    /// <summary>Forgets the bytes written after a length.</summary>
    /// <param name="length">The number of bytes to keep.</param>
    [HotPath]
    public void Truncate(int length) => _length = Math.Clamp(length, 0, _length);

    /// <summary>Writes one byte.</summary>
    [HotPath]
    public void WriteByte(byte value)
    {
        Reserve(1);
        _bytes[_length++] = value;
    }

    /// <summary>Writes 16 bits, little-endian.</summary>
    [HotPath]
    public void WriteUInt16(ushort value)
    {
        Reserve(2);
        BinaryPrimitives.WriteUInt16LittleEndian(_bytes.AsSpan(_length), value);
        _length += 2;
    }

    /// <summary>Writes an unsigned variable-length integer.</summary>
    [HotPath]
    public void WriteVarUInt(ulong value)
    {
        Reserve(10);
        while (value >= 0x80)
        {
            _bytes[_length++] = (byte)(value | 0x80);
            value >>= 7;
        }

        _bytes[_length++] = (byte)value;
    }

    /// <summary>Writes a signed variable-length integer, zigzag.</summary>
    [HotPath]
    public void WriteZigzag(int value) => WriteVarUInt((uint)((value << 1) ^ (value >> 31)));

    /// <summary>Writes bytes as they are.</summary>
    [HotPath]
    public void WriteBytes(ReadOnlySpan<byte> value)
    {
        Reserve(value.Length);
        value.CopyTo(_bytes.AsSpan(_length));
        _length += value.Length;
    }

    /// <summary>Writes a string: its length in UTF-8 bytes, then the bytes.</summary>
    /// <param name="value">The string; longer than <see cref="ChunkDiffWire.MaxNameBytes"/> bytes, it is cut at a whole character.</param>
    [HotPath]
    public void WriteString(string value)
    {
        Span<byte> scratch = stackalloc byte[ChunkDiffWire.MaxNameBytes];
        int length = 0;
        foreach (Rune rune in value.EnumerateRunes())
        {
            if (!rune.TryEncodeToUtf8(scratch[length..], out int written))
            {
                break;
            }

            length += written;
        }

        WriteVarUInt((uint)length);
        WriteBytes(scratch[..length]);
    }

    /// <summary>Reserves room for bytes the caller writes through <see cref="GetSpan"/>.</summary>
    [HotPath]
    public Span<byte> GetSpan(int length)
    {
        Reserve(length);
        return _bytes.AsSpan(_length, length);
    }

    /// <summary>Counts bytes written through <see cref="GetSpan"/>.</summary>
    [HotPath]
    public void Advance(int length) => _length += length;

    [HotPath]
    private void Reserve(int more)
    {
        if (_length + more > _bytes.Length)
        {
            Array.Resize(ref _bytes, (int)Math.Min(int.MaxValue, Math.Max((long)_bytes.Length * 2, (long)_length + more)));
        }
    }
}

/// <summary>Reads the integers of the wire from bytes a server sent; a malformed or short input sets <see cref="HasError"/> and reads zeros after.</summary>
[HotPath]
internal ref struct DiffReader
{
    private static readonly UTF8Encoding Strict = new(false, true);

    private readonly ReadOnlySpan<byte> _bytes;
    private int _position;

    /// <summary>Initializes a reader.</summary>
    public DiffReader(ReadOnlySpan<byte> bytes)
    {
        _bytes = bytes;
        _position = 0;
        HasError = false;
    }

    /// <summary>Gets the number of bytes read.</summary>
    public readonly int Position => _position;

    /// <summary>Gets the number of bytes left.</summary>
    public readonly int Remaining => _bytes.Length - _position;

    /// <summary>Gets whether a read went beyond the bytes, or met a malformed integer.</summary>
    public bool HasError { readonly get; private set; }

    /// <summary>Reads one byte.</summary>
    public byte ReadByte()
    {
        if (_position >= _bytes.Length)
        {
            HasError = true;
            return 0;
        }

        return _bytes[_position++];
    }

    /// <summary>Reads 16 bits, little-endian.</summary>
    public ushort ReadUInt16()
    {
        if (_bytes.Length - _position < 2)
        {
            HasError = true;
            _position = _bytes.Length;
            return 0;
        }

        ushort value = BinaryPrimitives.ReadUInt16LittleEndian(_bytes[_position..]);
        _position += 2;
        return value;
    }

    /// <summary>Reads an unsigned variable-length integer of at most 64 bits.</summary>
    public ulong ReadVarUInt()
    {
        ulong value = 0;
        for (int shift = 0; shift < 70; shift += 7)
        {
            if (_position >= _bytes.Length)
            {
                HasError = true;
                return 0;
            }

            byte next = _bytes[_position++];
            if (shift == 63 && next > 1)
            {
                HasError = true;
                return 0;
            }

            value |= (ulong)(next & 0x7F) << shift;
            if ((next & 0x80) == 0)
            {
                return value;
            }
        }

        HasError = true;
        return 0;
    }

    /// <summary>Reads a zigzag integer of 32 bits.</summary>
    public int ReadZigzag()
    {
        ulong value = ReadVarUInt();
        if (value > uint.MaxValue)
        {
            HasError = true;
            return 0;
        }

        return (int)((uint)value >> 1) ^ -(int)((uint)value & 1);
    }

    /// <summary>Reads bytes, as many as asked.</summary>
    public ReadOnlySpan<byte> ReadBytes(ulong length)
    {
        if (length > (ulong)(_bytes.Length - _position))
        {
            HasError = true;
            _position = _bytes.Length;
            return default;
        }

        ReadOnlySpan<byte> bytes = _bytes.Slice(_position, (int)length);
        _position += (int)length;
        return bytes;
    }

    /// <summary>Reads a string written by <see cref="DiffBuffer.WriteString"/>.</summary>
    /// <param name="maxBytes">The longest string accepted, in bytes.</param>
    /// <returns>The string, or <see langword="null"/> when it is too long, not valid UTF-8, or past the end.</returns>
    public string? ReadString(int maxBytes)
    {
        ulong length = ReadVarUInt();
        if (HasError || length > (ulong)maxBytes)
        {
            HasError = true;
            return null;
        }

        ReadOnlySpan<byte> bytes = ReadBytes(length);
        if (HasError)
        {
            return null;
        }

        try
        {
            return Strict.GetString(bytes);
        }
        catch (ArgumentException)
        {
            HasError = true;
            return null;
        }
    }
}
