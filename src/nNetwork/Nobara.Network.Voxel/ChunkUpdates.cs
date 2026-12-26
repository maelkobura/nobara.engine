// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.Network.Voxel;

/// <summary>
/// How a module sends the changes of the data that it writes in the chunks
/// without a batch of blocks, such as a channel written in place, and how a
/// client takes them.
/// </summary>
public interface IChunkUpdateHandler
{
    /// <summary>
    /// Sends the updates of a tick, on a server, on the loop thread: after the
    /// chunks and the differences of the tick, and before the answers to the
    /// block requests. The chunks may be read. It runs without a client too, so
    /// that the module forgets what it kept for those that left.
    /// </summary>
    /// <param name="time">The time of the tick.</param>
    [HotPath]
    void Send(in TickTime time);

    /// <summary>
    /// Applies an update, on the loop thread of a client, in a tick, with the
    /// write access to the chunks: once the chunk holds everything that the
    /// server sent before the update.
    /// </summary>
    /// <param name="terrain">The terrain.</param>
    /// <param name="chunk">The chunk.</param>
    /// <param name="content">The bytes, which come from the network: check them all before changing anything.</param>
    /// <returns><see langword="false"/> when the bytes are malformed, and nothing changed: the client asks the server for the whole chunk again.</returns>
    [HotPath]
    bool Apply(Grid terrain, Chunk chunk, ReadOnlySpan<byte> content);

    /// <summary>Hears, on the loop thread of a client, that a chunk took a whole record of the server.</summary>
    /// <param name="terrain">The terrain.</param>
    /// <param name="chunk">The chunk, with its cells and its channels.</param>
    /// <param name="isReload">Whether the chunk was in memory already: nVoxel then announces no chunk that loads.</param>
    void Land(Grid terrain, Chunk chunk, bool isReload);
}

/// <summary>What went through a kind of chunk updates: on a server, to one client; on a client, from its server.</summary>
/// <param name="Messages">The updates sent, or received.</param>
/// <param name="Bytes">The bytes of their messages.</param>
/// <param name="RawBytes">The bytes of their contents before compression.</param>
/// <param name="Applied">On a client, the updates applied to a chunk; 0 on a server.</param>
/// <param name="Rejected">On a client, the updates that did not read; 0 on a server.</param>
[method: HotPath]
public readonly record struct ChunkUpdateStatistics(long Messages, long Bytes, long RawBytes, long Applied = 0, long Rejected = 0);

/// <summary>An update made ready for the network once, whatever the number of clients that receive it. Keep it and use it again: its buffer grows to the largest update.</summary>
public sealed class ChunkUpdateMessage
{
    internal byte[] Bytes = [];

    /// <summary>Gets the length of the message, compressed when that is shorter.</summary>
    public int Length { [HotPath] get; internal set; }

    /// <summary>Gets the length of the content.</summary>
    internal int RawLength { [HotPath] get; set; }
}

/// <summary>
/// A kind of update of the chunks of the terrains, registered with
/// <see cref="INetworkChunks.AddUpdates"/>. An update goes to the clients that
/// hold the chunk, on the channel of the chunks, and a client applies it in the
/// order of the server among the records and the differences of the chunk.
/// </summary>
/// <remarks>
/// A client that receives a whole chunk receives its channels with it, and no
/// update that came before. The updates carry values and not variations: one
/// that repeats what a record holds then changes nothing.
/// </remarks>
public sealed class ChunkUpdates
{
    /// <summary>The largest content of an update, in bytes.</summary>
    public const int MaxContentSize = 80 * 1024;

    /// <summary>The largest message: what the channel carries for a fragment of a record.</summary>
    internal const int MaxMessageSize = 1 + ChunkWire.FragmentSize;

    /// <summary>The longest header: a coordinate and a length, four variable-length integers of 32 bits.</summary>
    private const int MaxHeaderSize = 4 * 5;

    private byte[] _compressed = [];

    internal ChunkUpdates(ModuleContext module, string name, IChunkUpdateHandler handler, ByteMessageType type, int index)
    {
        Module = module;
        Name = name;
        Handler = handler;
        Type = type;
        Index = index;
    }

    /// <summary>Gets the name of the message type of the updates.</summary>
    public string Name { get; }

    internal ModuleContext Module { get; }

    internal IChunkUpdateHandler Handler { [HotPath] get; }

    internal ByteMessageType Type { [HotPath] get; }

    /// <summary>Gets the place among the kinds of updates of the context.</summary>
    internal int Index { [HotPath] get; }

    /// <summary>Gets or sets the streamer of a server; <see langword="null"/> on a client.</summary>
    internal ChunkStreamer? Streamer { [HotPath] get; set; }

    internal bool IsActive
    {
        [HotPath]
        get => Module.IsModuleActive(Module.Module.Id);
    }

    /// <summary>Tells whether a client holds a chunk, on a server.</summary>
    /// <param name="terrain">The terrain.</param>
    /// <param name="chunk">The chunk.</param>
    /// <returns><see langword="false"/> when no client was sent the chunk: those that come receive it whole. Always <see langword="false"/> on a client.</returns>
    [HotPath]
    public bool IsHeld(Grid terrain, ChunkCoordinate chunk) => Streamer is { } streamer && streamer.IsHeld(terrain, chunk);

    /// <summary>Lists the clients that hold a chunk, on a server.</summary>
    /// <param name="terrain">The terrain.</param>
    /// <param name="chunk">The chunk.</param>
    /// <param name="clients">Receives their connections, after what it holds.</param>
    [HotPath]
    public void GetHolders(Grid terrain, ChunkCoordinate chunk, List<NetworkConnection> clients)
    {
        ArgumentNullException.ThrowIfNull(clients);
        Streamer?.GetHolders(terrain, chunk, clients);
    }

    /// <summary>Makes an update ready: writes its header, and compresses the content above <see cref="NetworkVoxelSettings.DiffCompressionThreshold"/>.</summary>
    /// <param name="chunk">The chunk.</param>
    /// <param name="content">The content, from 1 to <see cref="MaxContentSize"/> bytes.</param>
    /// <param name="message">Receives the message.</param>
    /// <returns><see langword="false"/> when a message cannot carry the content, even compressed: cut it. Contents of 60,000 bytes and less always go.</returns>
    /// <exception cref="ArgumentException">The content is empty or too long.</exception>
    /// <exception cref="InvalidOperationException">The context is a client.</exception>
    [HotPath]
    public bool TryEncode(ChunkCoordinate chunk, ReadOnlySpan<byte> content, ChunkUpdateMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (content.IsEmpty || content.Length > MaxContentSize) throw new ArgumentException("The content of an update has from 1 byte to the most bytes of an update.", nameof(content));
        if (Streamer is not { } streamer) throw new InvalidOperationException("Only a server sends the updates of the chunks.");
        ReadOnlySpan<byte> sent = content;
        if (content.Length > streamer.CompressionThreshold)
        {
            int room = ChunkWire.MaxCompressedLength(content.Length);
            if (_compressed.Length < room) Array.Resize(ref _compressed, ChunkWire.MaxCompressedLength(MaxContentSize));
            int length = ChunkWire.Compress(content, _compressed);
            if (length < content.Length) sent = _compressed.AsSpan(0, length);
        }

        if (MaxHeaderSize + sent.Length > MaxMessageSize) return false;
        if (message.Bytes.Length < MaxHeaderSize + sent.Length) Array.Resize(ref message.Bytes, Math.Min(ChunkStreamer.RoundUp(MaxHeaderSize + sent.Length), MaxMessageSize));
        var writer = new BitWriter(message.Bytes);
        writer.WriteVarInt32(chunk.X);
        writer.WriteVarInt32(chunk.Y);
        writer.WriteVarInt32(chunk.Z);

        // The length before compression, or 0 for a content that goes as it is.
        writer.WriteVarUInt32(sent.Length < content.Length ? (uint)content.Length : 0);
        writer.WriteBytes(sent);
        message.Length = writer.BytesWritten;
        message.RawLength = content.Length;
        return true;
    }

    /// <summary>Sends an update to a client that holds its chunk, on the loop thread of a server. Its bytes count in the rate of the chunks of the client.</summary>
    /// <param name="client">The connection of the client.</param>
    /// <param name="message">The message that <see cref="TryEncode"/> made.</param>
    /// <returns><see langword="false"/> when the client left.</returns>
    [HotPath]
    public bool Send(NetworkConnection client, ChunkUpdateMessage message)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(message);
        return Streamer is { } streamer && streamer.SendUpdate(this, client, message);
    }

    /// <summary>Reads the header of a message.</summary>
    /// <returns><see langword="false"/> when it is malformed.</returns>
    [HotPath]
    internal static bool TryReadHeader(ReadOnlySpan<byte> message, out ChunkCoordinate chunk, out int rawLength, out ReadOnlySpan<byte> body)
    {
        var reader = new BitReader(message);
        chunk = new ChunkCoordinate(reader.ReadVarInt32(), reader.ReadVarInt32(), reader.ReadVarInt32());
        uint length = reader.ReadVarUInt32();
        body = reader.HasError ? default : message[(reader.BitPosition >> 3)..];
        rawLength = length == 0 ? body.Length : (int)Math.Min(length, int.MaxValue);

        // Compression is for what it makes shorter.
        return !body.IsEmpty && rawLength <= MaxContentSize && (length == 0 || body.Length < rawLength);
    }
}
