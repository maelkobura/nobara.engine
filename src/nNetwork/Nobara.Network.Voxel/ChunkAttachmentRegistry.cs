// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.Network.Voxel;

/// <summary>
/// How a module writes and reads the data it sends with each chunk of the
/// terrains, such as a map of the chunk that nVoxel does not know. A server
/// gives the content of a chunk with <see cref="ChunkAttachment{TContent}.Set"/>;
/// the clients that hold the chunk receive it.
/// </summary>
/// <typeparam name="TContent">The content for one chunk. It never changes once given: jobs read it.</typeparam>
public interface IChunkAttachmentHandler<TContent>
    where TContent : class
{
    /// <summary>
    /// Writes a content, on a server. It runs in jobs, for several chunks at
    /// once: it reads the content and data that never changes, nothing else.
    /// Identifiers go as their index in a session table of the module.
    /// </summary>
    /// <param name="content">The content.</param>
    /// <param name="writer">Where it goes, at most <see cref="INetworkChunks.MaxAttachmentSize"/> bytes. Past it, the chunk goes without the attachment, and an error is logged.</param>
    [HotPath]
    void Write(TContent content, ref BitWriter writer);

    /// <summary>
    /// Reads a content, on a client. It runs in the job that reads the chunk,
    /// for several chunks at once, or on the loop thread. The bytes come from
    /// the network: check them, and allocate nothing in proportion to a number
    /// they announce.
    /// </summary>
    /// <param name="reader">The bytes of the attachment, and no other.</param>
    /// <returns>The content, or <see langword="null"/> when the bytes are malformed: the attachment is then dropped, counted, and logged. A reader in error counts as malformed.</returns>
    TContent? Read(ref BitReader reader);

    /// <summary>
    /// Takes the content of a chunk, on the loop thread of a client: just
    /// before nVoxel announces the chunk, or later when the server changes it.
    /// </summary>
    /// <param name="server">The connection to the server, whose session tables translate the indices of the content.</param>
    /// <param name="terrain">The terrain.</param>
    /// <param name="chunk">The chunk.</param>
    /// <param name="content">What <see cref="Read"/> returned, or <see langword="null"/> when the server has no content for the chunk.</param>
    void Load(NetworkConnection server, Grid terrain, ChunkCoordinate chunk, TContent? content);
}

/// <summary>An attachment of the chunks, registered with <see cref="INetworkChunks.AddAttachment"/>.</summary>
public abstract class ChunkAttachment
{
    private protected ChunkAttachment(ModuleContext module, string name)
    {
        Module = module;
        Name = name;
    }

    /// <summary>Gets the name of the attachment in the distribution: the identifier of its module, a slash, and its name in the module.</summary>
    public string Name { get; }

    internal ModuleContext Module { get; }

    /// <summary>Gets or sets what a server does after the content of a chunk changed.</summary>
    internal Action<ChunkAttachment, Grid, ChunkCoordinate>? Changed { get; set; }

    internal bool IsActive
    {
        [HotPath]
        get => Module.IsModuleActive(Module.Module.Id);
    }

    /// <summary>Writes the content of a chunk; <see langword="false"/> when it has none.</summary>
    [HotPath]
    internal abstract bool TryWrite(Grid terrain, ChunkCoordinate chunk, ref BitWriter writer);

    [AllocatingWork("A content is an object that the module keeps with the chunk.")]
    internal abstract object? Read(ref BitReader reader);

    internal abstract void Load(NetworkConnection server, Grid terrain, ChunkCoordinate chunk, object? content);

    internal abstract void Forget(Grid terrain, ChunkCoordinate chunk);

    internal abstract void Clear();
}

/// <summary>An attachment of the chunks, with the content that a server gives for each.</summary>
/// <typeparam name="TContent">The content for one chunk.</typeparam>
public sealed class ChunkAttachment<TContent> : ChunkAttachment
    where TContent : class
{
    private readonly IChunkAttachmentHandler<TContent> _handler;
    private readonly Dictionary<(Grid Terrain, ChunkCoordinate Chunk), TContent> _contents = [];

    internal ChunkAttachment(ModuleContext module, string name, IChunkAttachmentHandler<TContent> handler)
        : base(module, name) => _handler = handler;

    /// <summary>
    /// Gives the content of a chunk on a server, on the loop thread. The
    /// clients that receive the chunk later receive it too; those that hold
    /// the chunk receive the attachment alone, at the end of the tick. It is
    /// forgotten when the chunk leaves memory. On a client, it does nothing.
    /// </summary>
    /// <param name="terrain">The terrain. A grid that is not one has no attachment.</param>
    /// <param name="chunk">The chunk, in memory or about to be announced (<see cref="ChunkContent.Applied"/>).</param>
    /// <param name="content">The content, which never changes afterwards; <see langword="null"/> for none.</param>
    /// <exception cref="ArgumentException"><paramref name="terrain"/> is not a terrain.</exception>
    public void Set(Grid terrain, ChunkCoordinate chunk, TContent? content)
    {
        ArgumentNullException.ThrowIfNull(terrain);
        if (!terrain.IsTerrain) throw new ArgumentException("Only the chunks of a terrain have attachments.", nameof(terrain));
        if (Changed is null) return;
        if (content is not null)
        {
            _contents[(terrain, chunk)] = content;
        }
        else if (!_contents.Remove((terrain, chunk)))
        {
            return;
        }

        Changed(this, terrain, chunk);
    }

    [HotPath]
    internal override bool TryWrite(Grid terrain, ChunkCoordinate chunk, ref BitWriter writer)
    {
        if (!_contents.TryGetValue((terrain, chunk), out TContent? content)) return false;
        _handler.Write(content, ref writer);
        return true;
    }

    [AllocatingWork("A content is an object that the module keeps with the chunk.")]
    internal override object? Read(ref BitReader reader) => _handler.Read(ref reader);

    internal override void Load(NetworkConnection server, Grid terrain, ChunkCoordinate chunk, object? content) =>
        _handler.Load(server, terrain, chunk, (TContent?)content);

    internal override void Forget(Grid terrain, ChunkCoordinate chunk) => _contents.Remove((terrain, chunk));

    internal override void Clear() => _contents.Clear();
}

/// <summary>
/// The attachments that modules add to the chunks, and their bytes. In a chunk
/// record, the attachments follow the serialized chunk, compressed with it: for
/// each one that has a content, its index in the session table
/// <see cref="TableName"/> and the length of its bytes, two little-endian
/// 16-bit integers, then its bytes.
/// </summary>
internal sealed class ChunkAttachmentRegistry
{
    /// <summary>The session table of the names of the attachments.</summary>
    public const string TableName = "networkvoxel.attachments";

    /// <summary>The bytes before those of an attachment.</summary>
    private const int FrameSize = 2 * sizeof(ushort);

    private readonly List<ChunkAttachment> _attachments = [];
    private SessionTableRegistration? _table;

    /// <summary>Gets the attachments, in the order of their registration.</summary>
    public IReadOnlyList<ChunkAttachment> Attachments
    {
        [HotPath]
        get => _attachments;
    }

    /// <summary>Gets or sets whether registration is over: set when the extension starts.</summary>
    public bool Closed { get; set; }

    /// <summary>Registers the session table of the attachments.</summary>
    public void Attach(ModuleContext context, INetwork network) =>
        _table = network.SessionTables.Register(context, TableName, () => [.. _attachments.Select(attachment => attachment.Name)]);

    /// <summary>Gets the table of a connection.</summary>
    public SessionTable? GetTable(NetworkConnection connection) => _table?.GetTable(connection);

    public ChunkAttachment<TContent> Add<TContent>(ModuleContext module, string name, IChunkAttachmentHandler<TContent> handler)
        where TContent : class
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(handler);
        if (Closed) throw new InvalidOperationException($"Module '{module.Module.Id}' adds the chunk attachment '{name}' after nNetwork.Voxel started: add attachments while the module initializes.");
        string qualified = $"{module.Module.Id}/{name}";
        if (_attachments.Exists(attachment => attachment.Name == qualified)) throw new ArgumentException($"Module '{module.Module.Id}' has a chunk attachment named '{name}' already.", nameof(name));
        var added = new ChunkAttachment<TContent>(module, qualified, handler);
        _attachments.Add(added);
        return added;
    }

    /// <summary>Writes the attachments of a chunk after its serialization; runs in a job of a server.</summary>
    /// <param name="terrain">The terrain.</param>
    /// <param name="chunk">The chunk.</param>
    /// <param name="buffer">Where they go.</param>
    /// <param name="faults">Receives the attachments left out, for the loop thread.</param>
    /// <returns>The number of bytes written.</returns>
    [HotPath]
    public int Write(Grid terrain, ChunkCoordinate chunk, ChunkBuffer buffer, List<(ChunkAttachment Attachment, Exception Exception)> faults)
    {
        int before = buffer.WrittenCount;
        for (int i = 0; i < _attachments.Count; i++)
        {
            ChunkAttachment attachment = _attachments[i];
            if (!attachment.IsActive) continue;
            Span<byte> frame = buffer.GetSpan(FrameSize + INetworkChunks.MaxAttachmentSize);
            if (!TryWrite(attachment, terrain, chunk, frame.Slice(FrameSize, INetworkChunks.MaxAttachmentSize), out int length, out Exception? exception))
            {
                if (exception is not null) faults.Add((attachment, exception));
                continue;
            }

            BinaryPrimitives.WriteUInt16LittleEndian(frame, (ushort)i);
            BinaryPrimitives.WriteUInt16LittleEndian(frame[sizeof(ushort)..], (ushort)length);
            buffer.Advance(FrameSize + length);
        }

        return buffer.WrittenCount - before;
    }

    /// <summary>Writes the bytes of one attachment of a chunk.</summary>
    /// <returns><see langword="false"/> when the chunk has no content, or when it could not be written: <paramref name="exception"/> then says why.</returns>
    [HotPath]
    public static bool TryWrite(ChunkAttachment attachment, Grid terrain, ChunkCoordinate chunk, Span<byte> destination, out int length, out Exception? exception)
    {
        length = 0;
        exception = null;
        var writer = new BitWriter(destination);
        try
        {
            if (!attachment.TryWrite(terrain, chunk, ref writer)) return false;
            if (writer.HasError) exception = TooLong(attachment);
        }
        catch (Exception caught) when (caught is not OutOfMemoryException)
        {
            exception = caught;
        }

        length = writer.BytesWritten;
        return exception is null;
    }

    /// <summary>Reads the attachments of a record; runs in a job of a client.</summary>
    /// <param name="bytes">The bytes after the serialized chunk.</param>
    /// <param name="table">The table of the connection.</param>
    /// <param name="contents">Receives the content of each attachment of this context, by registration; <see langword="null"/> for one that the server does not have.</param>
    /// <param name="malformed">Counts the attachments whose bytes do not read.</param>
    /// <returns><see langword="false"/> when the bytes are not a list of attachments: the record is then refused.</returns>
    [HotPath]
    public bool TryRead(ReadOnlySpan<byte> bytes, SessionTable? table, object?[] contents, ref int malformed)
    {
        while (!bytes.IsEmpty)
        {
            if (bytes.Length < FrameSize) return false;
            int index = BinaryPrimitives.ReadUInt16LittleEndian(bytes);
            int length = BinaryPrimitives.ReadUInt16LittleEndian(bytes[sizeof(ushort)..]);
            bytes = bytes[FrameSize..];
            int local = table?.ToLocal(index) ?? -1;
            if (local < 0 || length > bytes.Length) return false;
            if (!TryRead(_attachments[local], bytes[..length], out contents[local])) malformed++;
            bytes = bytes[length..];
        }

        return true;
    }

    /// <summary>Reads the bytes of one attachment; <see langword="false"/> when they are malformed.</summary>
    [HotPath]
    public static bool TryRead(ChunkAttachment attachment, ReadOnlySpan<byte> bytes, out object? content)
    {
        var reader = new BitReader(bytes);
        try
        {
            content = attachment.Read(ref reader);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The bytes come from the network: whatever they make a module throw, they are what is wrong.
            content = null;
        }

        if (reader.HasError) content = null;
        return content is not null;
    }

    [AllocatingWork("An attachment that is too long is a fault of its module.")]
    private static InvalidOperationException TooLong(ChunkAttachment attachment) =>
        new($"The chunk attachment '{attachment.Name}' is longer than {INetworkChunks.MaxAttachmentSize} bytes.");
}
