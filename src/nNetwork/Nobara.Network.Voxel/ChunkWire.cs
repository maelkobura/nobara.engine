// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;
using System.Buffers.Binary;
using K4os.Compression.LZ4;
using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.Network.Voxel;

/// <summary>
/// The wire of the extension: its message types, and the format of a chunk
/// record, the unit a server sends for one chunk.
/// </summary>
/// <remarks>
/// <para>
/// A record holds, in this order: the coordinate of the chunk along X, Y,
/// and Z, each a zigzag variable-length integer; the version of the chunk
/// (<c>Chunk.Version</c> of the server), which the differences that follow
/// continue from; the length of the
/// serialized chunk before compression; the length of the compressed chunk;
/// the length of the compressed heights, 0 when the record carries none; the
/// number of bytes of the serialized chunk, at its end, that are the attachments
/// that other modules add to it (<see cref="ChunkAttachmentRegistry"/>), each
/// an unsigned variable-length integer; then the LZ4 block of the chunk, and
/// the LZ4 block of the heights: <see cref="HeightCount"/> little-endian
/// 32-bit integers, X first.
/// </para>
/// <para>
/// A record longer than <see cref="FragmentSize"/> is cut into fragments.
/// Each message of <see cref="ChunkName"/> holds one byte, 1 when other
/// fragments of the record follow and 0 for the last, then up to
/// <see cref="FragmentSize"/> bytes of the record. The channel is reliable and
/// ordered, and a server writes the fragments of a record one after the
/// other, so a client appends them until the last.
/// </para>
/// </remarks>
internal sealed class ChunkWire
{
    /// <summary>The byte message type of the fragments of chunk records, from server to client.</summary>
    public const string ChunkName = "networkvoxel.chunk";

    /// <summary>The byte message type of the fragments of chunk differences, from server to client.</summary>
    public const string DiffName = "networkvoxel.diff";

    /// <summary>The byte message type of an attachment of a chunk that changed without its blocks, from server to client.</summary>
    public const string AttachmentName = "networkvoxel.attachment";

    /// <summary>The longest message of an attachment: the coordinate of the chunk and the index of the attachment, four variable-length integers of 32 bits, whether it has a content, one byte, then its bytes.</summary>
    public const int MaxAttachmentMessage = (4 * 5) + 1 + INetworkChunks.MaxAttachmentSize;

    /// <summary>The message type with which a client asks for a chunk again, whole.</summary>
    public const string ResendName = "networkvoxel.resend";

    /// <summary>The message type that tells a client to forget a chunk.</summary>
    public const string UnloadName = "networkvoxel.unload";

    /// <summary>The message type of the area of interest of a client.</summary>
    public const string AreaName = "networkvoxel.area";

    /// <summary>The message type of the view a client asks for.</summary>
    public const string ViewName = "networkvoxel.view";

    /// <summary>The name of the type of the block requests of a client.</summary>
    public const string RequestName = "networkvoxel.request";

    /// <summary>The name of the type that settles a block request of a client.</summary>
    public const string SettleName = "networkvoxel.settle";

    /// <summary>The most bytes of a record in one fragment.</summary>
    public const int FragmentSize = 60 * 1024;

    /// <summary>The longest record a client accepts.</summary>
    public const int MaxRecordSize = 1024 * 1024;

    /// <summary>The longest difference a client accepts: a whole chunk record, with room for the display events that come with it.</summary>
    public const int MaxDiffSize = MaxRecordSize + 64 * 1024;

    /// <summary>
    /// The longest serialized chunk a client accepts: above what a chunk with a
    /// palette of 65,536 states and 16 bits per block takes, with room for its
    /// other sections.
    /// </summary>
    public const int MaxRawLength = 2 * 1024 * 1024;

    /// <summary>The block requests a connection may send each second before the network drops them unread; below it, the server refuses them itself and tells the client.</summary>
    public const int RequestCeiling = 1000;

    /// <summary>The number of heights of a column of chunks.</summary>
    public const int HeightCount = VoxelCoordinates.ChunkSize * VoxelCoordinates.ChunkSize;

    /// <summary>The length of the heights of a column before compression.</summary>
    public const int HeightBytes = HeightCount * sizeof(int);

    /// <summary>The longest header of a record: eight variable-length integers of 32 bits.</summary>
    public const int MaxHeaderSize = 8 * 5;

    /// <summary>Declares the message types of the extension.</summary>
    /// <param name="network">The network of the context.</param>
    public ChunkWire(INetwork network)
    {
        Chunk = network.DeclareBytes(ChunkName, NetworkChannel.Chunks, MessageDirection.ServerToClient, 1 + FragmentSize, MessageRate.Unlimited);
        Diff = network.DeclareBytes(DiffName, NetworkChannel.Chunks, MessageDirection.ServerToClient, 1 + FragmentSize, MessageRate.Unlimited);
        Attachment = network.DeclareBytes(AttachmentName, NetworkChannel.Chunks, MessageDirection.ServerToClient, MaxAttachmentMessage, MessageRate.Unlimited);
        Resend = network.Declare<ChunkResendMessage>(ResendName, NetworkChannel.Messages, MessageDirection.ClientToServer);
        Unload = network.Declare<ChunkUnloadMessage>(UnloadName, NetworkChannel.Chunks, MessageDirection.ServerToClient);
        Area = network.Declare<AreaMessage>(AreaName, NetworkChannel.Chunks, MessageDirection.ServerToClient);
        View = network.Declare<ViewRequestMessage>(ViewName, NetworkChannel.Messages, MessageDirection.ClientToServer);
        Request = network.DeclareBytes(RequestName, NetworkChannel.Messages, MessageDirection.ClientToServer, BlockRequestWire.MaxSize, new MessageRate(RequestCeiling, 2 * RequestCeiling));

        // On the channel of the chunks, after the differences of the tick that applied the request.
        Settle = network.Declare<SettleMessage>(SettleName, NetworkChannel.Chunks, MessageDirection.ServerToClient, MessageRate.Unlimited);
    }

    /// <summary>Gets the type of the block requests of a client.</summary>
    public ByteMessageType Request { [HotPath] get; }

    /// <summary>Gets the type that settles a block request of a client.</summary>
    public MessageType<SettleMessage> Settle { [HotPath] get; }

    /// <summary>Gets the type of the fragments of chunk records.</summary>
    public ByteMessageType Chunk { [HotPath] get; }

    /// <summary>Gets the type of the fragments of chunk differences.</summary>
    public ByteMessageType Diff { [HotPath] get; }

    /// <summary>Gets the type of an attachment of a chunk that changed without its blocks.</summary>
    public ByteMessageType Attachment { [HotPath] get; }

    /// <summary>Gets the type with which a client asks for a chunk again, whole.</summary>
    public MessageType<ChunkResendMessage> Resend { [HotPath] get; }

    /// <summary>Gets the type that tells a client to forget a chunk.</summary>
    public MessageType<ChunkUnloadMessage> Unload { [HotPath] get; }

    /// <summary>Gets the type of the area of interest of a client.</summary>
    public MessageType<AreaMessage> Area { [HotPath] get; }

    /// <summary>Gets the type of the view a client asks for.</summary>
    public MessageType<ViewRequestMessage> View { [HotPath] get; }

    /// <summary>Gets the room that the compression of some bytes may take.</summary>
    /// <param name="length">The length of the bytes to compress.</param>
    /// <returns>The length a destination of <see cref="Compress"/> needs.</returns>
    [HotPath]
    public static int MaxCompressedLength(int length) => LZ4Codec.MaximumOutputSize(length);

    /// <summary>Compresses bytes into one LZ4 block, at the fastest level.</summary>
    /// <param name="source">The bytes, at least one.</param>
    /// <param name="destination">Where the block goes; at least <see cref="MaxCompressedLength"/> of the length of <paramref name="source"/>.</param>
    /// <returns>The length of the block.</returns>
    /// <exception cref="ArgumentException"><paramref name="source"/> is empty, or <paramref name="destination"/> is too short.</exception>
    [HotPath]
    public static int Compress(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        if (source.IsEmpty)
        {
            throw new ArgumentException("There is nothing to compress.", nameof(source));
        }

        if (destination.Length < LZ4Codec.MaximumOutputSize(source.Length))
        {
            throw new ArgumentException("The destination is shorter than the largest block the source may give.", nameof(destination));
        }

        return LZ4Codec.Encode(source, destination, LZ4Level.L00_FAST);
    }

    /// <summary>Decompresses an LZ4 block that comes from the network.</summary>
    /// <param name="block">The block.</param>
    /// <param name="destination">Receives the bytes, as many as were announced.</param>
    /// <returns><see langword="false"/> when the block is not valid, or does not fill <paramref name="destination"/>.</returns>
    [HotPath]
    public static bool TryDecompress(ReadOnlySpan<byte> block, Span<byte> destination) => LZ4Codec.Decode(block, destination) == destination.Length;

    /// <summary>Reads and checks the header of a record received from a server.</summary>
    /// <param name="record">The whole record.</param>
    /// <param name="header">Receives the header.</param>
    /// <param name="reason">Receives why the record is refused, or <see langword="null"/>.</param>
    /// <returns><see langword="false"/> when the header is malformed, or does not agree with the length of the record or with the bounds of a client.</returns>
    [HotPath]
    public static bool TryReadHeader(ReadOnlySpan<byte> record, out ChunkRecordHeader header, out string? reason)
    {
        header = default;
        if (record.Length > MaxRecordSize)
        {
            reason = "the record is longer than a client accepts";
            return false;
        }

        var reader = new BitReader(record);
        int x = reader.ReadVarInt32();
        int y = reader.ReadVarInt32();
        int z = reader.ReadVarInt32();
        uint version = reader.ReadVarUInt32();
        uint rawLength = reader.ReadVarUInt32();
        uint chunkLength = reader.ReadVarUInt32();
        uint heightsLength = reader.ReadVarUInt32();
        uint attachmentsLength = reader.ReadVarUInt32();
        if (reader.HasError)
        {
            reason = "the header of the record is truncated or malformed";
            return false;
        }

        if (rawLength == 0 || rawLength > MaxRawLength)
        {
            reason = "the length of the serialized chunk is out of bounds";
            return false;
        }

        if (attachmentsLength >= rawLength)
        {
            reason = "the length of the attachments leaves no byte to the serialized chunk";
            return false;
        }

        if (chunkLength == 0 || chunkLength > (uint)LZ4Codec.MaximumOutputSize((int)rawLength))
        {
            reason = "the length of the compressed chunk does not fit the length of the serialized chunk";
            return false;
        }

        if (heightsLength > (uint)LZ4Codec.MaximumOutputSize(HeightBytes))
        {
            reason = "the length of the compressed heights is out of bounds";
            return false;
        }

        int headerLength = reader.BitPosition >> 3;
        if ((long)headerLength + chunkLength + heightsLength != record.Length)
        {
            reason = "the lengths of the header do not match the length of the record";
            return false;
        }

        header = new ChunkRecordHeader(new ChunkCoordinate(x, y, z), version, (int)rawLength, headerLength, (int)chunkLength, (int)heightsLength, (int)attachmentsLength);
        reason = null;
        return true;
    }

    /// <summary>Decompresses the serialized chunk of a record.</summary>
    /// <param name="record">The whole record.</param>
    /// <param name="header">Its header, read by <see cref="TryReadHeader"/> from the same record.</param>
    /// <param name="destination">Receives the serialized chunk; at least <see cref="ChunkRecordHeader.RawLength"/> bytes.</param>
    /// <param name="reason">Receives why the chunk cannot be read, or <see langword="null"/>.</param>
    /// <returns><see langword="false"/> when the block is not valid LZ4, or does not give exactly <see cref="ChunkRecordHeader.RawLength"/> bytes.</returns>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is too short, or <paramref name="header"/> does not fit <paramref name="record"/>.</exception>
    [HotPath]
    public static bool TryDecompressChunk(ReadOnlySpan<byte> record, in ChunkRecordHeader header, Span<byte> destination, out string? reason)
    {
        if (destination.Length < header.RawLength)
        {
            throw new ArgumentException("The destination is shorter than the serialized chunk.", nameof(destination));
        }

        if (header.HeightsOffset + header.HeightsLength > record.Length)
        {
            throw new ArgumentException("The header was not read from this record.", nameof(header));
        }

        int decoded = LZ4Codec.Decode(record.Slice(header.ChunkOffset, header.ChunkLength), destination[..header.RawLength]);
        if (decoded != header.RawLength)
        {
            reason = "the compressed chunk is not a valid LZ4 block of its announced length";
            return false;
        }

        reason = null;
        return true;
    }

    /// <summary>Decompresses the heights of a record that carries them.</summary>
    /// <param name="record">The whole record.</param>
    /// <param name="header">Its header, read by <see cref="TryReadHeader"/> from the same record, with <see cref="ChunkRecordHeader.HasHeights"/> set.</param>
    /// <param name="heights">Receives the <see cref="HeightCount"/> heights, X first.</param>
    /// <param name="reason">Receives why the heights cannot be read, or <see langword="null"/>.</param>
    /// <returns><see langword="false"/> when the block is not valid LZ4, or does not give exactly <see cref="HeightBytes"/> bytes.</returns>
    /// <exception cref="ArgumentException"><paramref name="heights"/> does not hold <see cref="HeightCount"/> values, the record carries no heights, or <paramref name="header"/> does not fit <paramref name="record"/>.</exception>
    [HotPath]
    public static bool TryDecompressHeights(ReadOnlySpan<byte> record, in ChunkRecordHeader header, Span<int> heights, out string? reason)
    {
        if (heights.Length != HeightCount)
        {
            throw new ArgumentException($"The heights of a column are {HeightCount} values.", nameof(heights));
        }

        if (!header.HasHeights || header.HeightsOffset + header.HeightsLength > record.Length)
        {
            throw new ArgumentException("The header was not read from this record, or the record carries no heights.", nameof(header));
        }

        Span<byte> bytes = stackalloc byte[HeightBytes];
        int decoded = LZ4Codec.Decode(record.Slice(header.HeightsOffset, header.HeightsLength), bytes);
        if (decoded != HeightBytes)
        {
            reason = "the compressed heights are not a valid LZ4 block of the heights of a column";
            return false;
        }

        for (int i = 0; i < HeightCount; i++)
        {
            heights[i] = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(i * sizeof(int), sizeof(int)));
        }

        reason = null;
        return true;
    }

    /// <summary>Gets the number of fragments of a record.</summary>
    /// <param name="recordLength">The length of the record, at least 1.</param>
    /// <returns>The number of messages that carry it.</returns>
    [HotPath]
    public static int FragmentCount(int recordLength) => (recordLength + FragmentSize - 1) / FragmentSize;
}

/// <summary>The header of a chunk record, checked against the length of its record.</summary>
[HotPath]
internal readonly struct ChunkRecordHeader
{
    /// <summary>Initializes a header.</summary>
    /// <param name="chunk">The coordinate of the chunk in its grid.</param>
    /// <param name="version">The version of the chunk on the server.</param>
    /// <param name="rawLength">The length of the serialized chunk, before compression.</param>
    /// <param name="chunkOffset">Where the compressed chunk starts in the record: the length of the header.</param>
    /// <param name="chunkLength">The length of the compressed chunk.</param>
    /// <param name="heightsLength">The length of the compressed heights; 0 when the record carries none.</param>
    /// <param name="attachmentsLength">The length of the attachments at the end of the serialized chunk, before compression.</param>
    public ChunkRecordHeader(ChunkCoordinate chunk, uint version, int rawLength, int chunkOffset, int chunkLength, int heightsLength, int attachmentsLength)
    {
        Chunk = chunk;
        Version = version;
        RawLength = rawLength;
        ChunkOffset = chunkOffset;
        ChunkLength = chunkLength;
        HeightsLength = heightsLength;
        AttachmentsLength = attachmentsLength;
    }

    /// <summary>Gets the coordinate of the chunk in its grid.</summary>
    public ChunkCoordinate Chunk { get; }

    /// <summary>Gets the version of the chunk on the server, which the differences after the record continue from.</summary>
    public uint Version { get; }

    /// <summary>Gets the length of the serialized chunk and of the attachments after it, before compression.</summary>
    public int RawLength { get; }

    /// <summary>Gets the length of the attachments after the serialized chunk, before compression.</summary>
    public int AttachmentsLength { get; }

    /// <summary>Gets where the compressed chunk starts in the record: the length of the header.</summary>
    public int ChunkOffset { get; }

    /// <summary>Gets the length of the compressed chunk.</summary>
    public int ChunkLength { get; }

    /// <summary>Gets the length of the compressed heights; 0 when the record carries none.</summary>
    public int HeightsLength { get; }

    /// <summary>Gets whether the record carries the heights of the column of the chunk.</summary>
    public bool HasHeights => HeightsLength != 0;

    /// <summary>Gets where the compressed heights start in the record.</summary>
    public int HeightsOffset => ChunkOffset + ChunkLength;
}

/// <summary>
/// Writes the chunk records of a server, then cuts them into the messages
/// that carry them. One writer serves one thread; its buffers grow to the
/// largest record and are reused.
/// </summary>
internal sealed class ChunkRecordWriter : IDisposable
{
    private readonly byte[] _fragment = new byte[1 + ChunkWire.FragmentSize];
    private byte[] _buffer = [];
    private int _start;
    private int _length;

    /// <summary>Gets the last record written, until the next write.</summary>
    public ReadOnlySpan<byte> Record
    {
        [HotPath]
        get => _buffer.AsSpan(_start, _length);
    }

    /// <summary>Gets the number of fragments of the last record written.</summary>
    public int FragmentCount
    {
        [HotPath]
        get => _length == 0 ? 0 : ChunkWire.FragmentCount(_length);
    }

    /// <summary>Writes the record of a chunk, compressing its serialization.</summary>
    /// <param name="chunk">The coordinate of the chunk.</param>
    /// <param name="version">The version of the chunk on the server.</param>
    /// <param name="serialized">The serialized chunk, at least one byte.</param>
    /// <param name="heights">The heights of the column of the chunk, <see cref="ChunkWire.HeightCount"/> values; empty for none.</param>
    /// <param name="reason">Receives why no record was written, or <see langword="null"/>.</param>
    /// <param name="attachmentsLength">The number of bytes at the end of <paramref name="serialized"/> that are the attachments of the chunk.</param>
    /// <returns><see langword="false"/> when the record would exceed what a client accepts; the last record is then forgotten.</returns>
    /// <exception cref="ArgumentException"><paramref name="serialized"/> is empty, or <paramref name="heights"/> is neither empty nor a column.</exception>
    [HotPath]
    public bool TryWrite(ChunkCoordinate chunk, uint version, ReadOnlySpan<byte> serialized, ReadOnlySpan<int> heights, out string? reason, int attachmentsLength = 0)
    {
        if (serialized.IsEmpty)
        {
            throw new ArgumentException("A serialized chunk holds at least one byte.", nameof(serialized));
        }

        if (!Begin(serialized.Length, heights, out reason))
        {
            return false;
        }

        Reserve(ChunkWire.MaxCompressedLength(serialized.Length));
        int compressed = ChunkWire.Compress(serialized, _buffer.AsSpan(ChunkWire.MaxHeaderSize));
        return Finish(chunk, version, serialized.Length, attachmentsLength, compressed, heights, out reason);
    }

    /// <summary>Writes the record of a chunk whose serialization is compressed already, such as by <see cref="ChunkWire.Compress"/> into a cache.</summary>
    /// <param name="chunk">The coordinate of the chunk.</param>
    /// <param name="version">The version of the chunk on the server.</param>
    /// <param name="compressed">The LZ4 block of the serialized chunk.</param>
    /// <param name="rawLength">The length of the serialized chunk before compression.</param>
    /// <param name="heights">The heights of the column of the chunk, <see cref="ChunkWire.HeightCount"/> values; empty for none.</param>
    /// <param name="reason">Receives why no record was written, or <see langword="null"/>.</param>
    /// <param name="attachmentsLength">The number of bytes at the end of the serialized chunk that are its attachments.</param>
    /// <returns><see langword="false"/> when the record would exceed what a client accepts; the last record is then forgotten.</returns>
    /// <exception cref="ArgumentException"><paramref name="compressed"/> is empty, <paramref name="rawLength"/> is not positive, or <paramref name="heights"/> is neither empty nor a column.</exception>
    [HotPath]
    public bool TryWriteCompressed(ChunkCoordinate chunk, uint version, ReadOnlySpan<byte> compressed, int rawLength, ReadOnlySpan<int> heights, out string? reason, int attachmentsLength = 0)
    {
        if (compressed.IsEmpty || rawLength <= 0)
        {
            throw new ArgumentException("A compressed chunk holds at least one byte, and its serialization too.", nameof(compressed));
        }

        if (!Begin(rawLength, heights, out reason))
        {
            return false;
        }

        Reserve(compressed.Length);
        compressed.CopyTo(_buffer.AsSpan(ChunkWire.MaxHeaderSize));
        return Finish(chunk, version, rawLength, attachmentsLength, compressed.Length, heights, out reason);
    }

    /// <summary>Gets one message of the last record written: its flag, then its share of the record.</summary>
    /// <param name="index">The index of the fragment, below <see cref="FragmentCount"/>.</param>
    /// <returns>The message, valid until the next call on the writer.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is out of range.</exception>
    [HotPath]
    public ReadOnlySpan<byte> GetFragment(int index)
    {
        int count = FragmentCount;
        if ((uint)index >= (uint)count)
        {
            throw new ArgumentOutOfRangeException(nameof(index), index, "The record has fewer fragments.");
        }

        int offset = index * ChunkWire.FragmentSize;
        int length = Math.Min(ChunkWire.FragmentSize, _length - offset);
        _fragment[0] = index < count - 1 ? (byte)1 : (byte)0;
        _buffer.AsSpan(_start + offset, length).CopyTo(_fragment.AsSpan(1));
        return _fragment.AsSpan(0, 1 + length);
    }

    /// <summary>Returns the buffer of the writer to the shared pool.</summary>
    public void Dispose()
    {
        if (_buffer.Length != 0)
        {
            ArrayPool<byte>.Shared.Return(_buffer);
        }

        _buffer = [];
        _start = 0;
        _length = 0;
    }

    /// <summary>Checks the lengths of a record to write, forgetting the last record.</summary>
    /// <returns><see langword="false"/> when a client would refuse the serialized chunk.</returns>
    [HotPath]
    private bool Begin(int rawLength, ReadOnlySpan<int> heights, out string? reason)
    {
        if (!heights.IsEmpty && heights.Length != ChunkWire.HeightCount)
        {
            throw new ArgumentException($"The heights of a column are {ChunkWire.HeightCount} values.", nameof(heights));
        }

        _length = 0;
        if (rawLength > ChunkWire.MaxRawLength)
        {
            reason = "the serialized chunk is longer than a client accepts";
            return false;
        }

        reason = null;
        return true;
    }

    /// <summary>Grows the buffer to the largest record with a compressed chunk of that length, keeping nothing.</summary>
    [HotPath]
    private void Reserve(int chunkRoom)
    {
        int needed = ChunkWire.MaxHeaderSize + chunkRoom + ChunkWire.MaxCompressedLength(ChunkWire.HeightBytes);
        if (_buffer.Length < needed)
        {
            if (_buffer.Length != 0)
            {
                ArrayPool<byte>.Shared.Return(_buffer);
            }

            _buffer = ArrayPool<byte>.Shared.Rent(needed);
        }
    }

    /// <summary>Compresses the heights after the chunk, then writes the header right before the chunk.</summary>
    [HotPath]
    private bool Finish(ChunkCoordinate chunk, uint version, int rawLength, int attachmentsLength, int chunkLength, ReadOnlySpan<int> heights, out string? reason)
    {
        int heightsLength = 0;
        if (!heights.IsEmpty)
        {
            Span<byte> bytes = stackalloc byte[ChunkWire.HeightBytes];
            for (int i = 0; i < heights.Length; i++)
            {
                BinaryPrimitives.WriteInt32LittleEndian(bytes.Slice(i * sizeof(int), sizeof(int)), heights[i]);
            }

            heightsLength = ChunkWire.Compress(bytes, _buffer.AsSpan(ChunkWire.MaxHeaderSize + chunkLength));
        }

        Span<byte> header = stackalloc byte[ChunkWire.MaxHeaderSize];
        var writer = new BitWriter(header);
        writer.WriteVarInt32(chunk.X);
        writer.WriteVarInt32(chunk.Y);
        writer.WriteVarInt32(chunk.Z);
        writer.WriteVarUInt32(version);
        writer.WriteVarUInt32((uint)rawLength);
        writer.WriteVarUInt32((uint)chunkLength);
        writer.WriteVarUInt32((uint)heightsLength);
        writer.WriteVarUInt32((uint)attachmentsLength);
        int headerLength = writer.BytesWritten;
        int length = headerLength + chunkLength + heightsLength;
        if (length > ChunkWire.MaxRecordSize)
        {
            reason = "the compressed chunk is longer than a client accepts";
            return false;
        }

        _start = ChunkWire.MaxHeaderSize - headerLength;
        writer.WrittenSpan.CopyTo(_buffer.AsSpan(_start));
        _length = length;
        reason = null;
        return true;
    }
}

/// <summary>What a fragment did to the record it belongs to.</summary>
internal enum FragmentResult
{
    /// <summary>More fragments must come before the record is whole; or the fragment belonged to a refused record and was dropped.</summary>
    Incomplete,

    /// <summary>The fragment completed a record.</summary>
    Complete,

    /// <summary>The fragment is malformed, or makes its record longer than a client accepts: the record is dropped, with the rest of its fragments.</summary>
    Rejected,
}

/// <summary>
/// Puts the fragments of the chunk records of a server back together on a
/// client. Its buffer grows to the largest record received and is reused.
/// </summary>
internal sealed class ChunkFragmentAssembler(int maxRecord = ChunkWire.MaxRecordSize) : IDisposable
{
    private byte[] _buffer = [];
    private int _length;
    private bool _skipping;

    /// <summary>Gets whether fragments of a record are held, waiting for the last.</summary>
    public bool IsPending
    {
        [HotPath]
        get => _length != 0;
    }

    /// <summary>Takes one message of <see cref="ChunkWire.ChunkName"/>.</summary>
    /// <param name="message">The message: its flag, then a share of a record.</param>
    /// <param name="record">Receives the whole record when the result is <see cref="FragmentResult.Complete"/>, valid until the next call and while <paramref name="message"/> is; empty otherwise.</param>
    /// <param name="reason">Receives why the fragment is rejected, or <see langword="null"/>.</param>
    /// <returns>What the fragment did.</returns>
    [HotPath]
    public FragmentResult Add(ReadOnlySpan<byte> message, out ReadOnlySpan<byte> record, out string? reason)
    {
        record = default;
        if (message.IsEmpty || message[0] > 1)
        {
            // The flag is unknown: the stream is out of step, so drop what is held and start again with the next message.
            Reset();
            reason = "the fragment has no valid flag";
            return FragmentResult.Rejected;
        }

        bool more = message[0] == 1;
        ReadOnlySpan<byte> payload = message[1..];
        if (_skipping)
        {
            _skipping = more;
            reason = null;
            return FragmentResult.Incomplete;
        }

        if (payload.IsEmpty)
        {
            Reset();
            _skipping = more;
            reason = "the fragment carries no bytes of its record";
            return FragmentResult.Rejected;
        }

        if (_length + payload.Length > maxRecord)
        {
            Reset();
            _skipping = more;
            reason = "the record is longer than a client accepts";
            return FragmentResult.Rejected;
        }

        if (!more && _length == 0)
        {
            record = payload;
            reason = null;
            return FragmentResult.Complete;
        }

        Grow(_length + payload.Length);
        payload.CopyTo(_buffer.AsSpan(_length));
        _length += payload.Length;
        reason = null;
        if (more)
        {
            return FragmentResult.Incomplete;
        }

        record = _buffer.AsSpan(0, _length);
        _length = 0;
        return FragmentResult.Complete;
    }

    /// <summary>Drops the fragments held, such as when the connection closes.</summary>
    [HotPath]
    public void Reset()
    {
        _length = 0;
        _skipping = false;
    }

    /// <summary>Returns the buffer of the assembler to the shared pool.</summary>
    public void Dispose()
    {
        if (_buffer.Length != 0)
        {
            ArrayPool<byte>.Shared.Return(_buffer);
        }

        _buffer = [];
        Reset();
    }

    /// <summary>Grows the buffer, keeping what it holds.</summary>
    [HotPath]
    private void Grow(int needed)
    {
        if (_buffer.Length >= needed)
        {
            return;
        }

        byte[] grown = ArrayPool<byte>.Shared.Rent(Math.Min(maxRecord, Math.Max(needed, _buffer.Length * 2)));
        _buffer.AsSpan(0, _length).CopyTo(grown);
        if (_buffer.Length != 0)
        {
            ArrayPool<byte>.Shared.Return(_buffer);
        }

        _buffer = grown;
    }
}
