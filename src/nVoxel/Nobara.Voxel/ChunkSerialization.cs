// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;
using Nobara.Blocks;
using Nobara.Core;

namespace Nobara.Voxel;

/// <summary>The parts of a chunk that <see cref="IChunkSerialization.Write(Grid, Chunk, ChunkBuffer, in ChunkWriteOptions)"/> writes.</summary>
[Flags]
public enum ChunkSections
{
    /// <summary>The version and the block states: always written.</summary>
    Blocks = 0,

    /// <summary>The natural flags (<see cref="Chunk.NaturalChannel"/>), which never leave a server.</summary>
    Natural = 1,

    /// <summary>The dense channels that hold a value other than their default.</summary>
    Channels = 2,

    /// <summary>The block data.</summary>
    BlockData = 4,

    /// <summary>The ticks scheduled in the chunk (<see cref="IBlockTicks"/>).</summary>
    ScheduledTicks = 8,

    /// <summary>Every part.</summary>
    All = Natural | Channels | BlockData | ScheduledTicks,
}

/// <summary>
/// The identity of a block state where a chunk is kept or sent: the index of
/// the state in a session for the network, or a stable identifier from a
/// table for a save. Without a map, states are written as their index in the
/// block registry of the context.
/// </summary>
public interface IChunkStateMap
{
    /// <summary>Gives the identity of a state of the context, as it is written.</summary>
    /// <param name="state">The index of the state in the block registry.</param>
    /// <returns>The value that is written.</returns>
    /// <remarks>Called once for each entry of the palette of a chunk, from <see cref="IChunkSerialization.Write(Grid, Chunk, ChunkBuffer, in ChunkWriteOptions)"/>: it allocates nothing.</remarks>
    [HotPath]
    uint ToStored(uint state);

    /// <summary>Gives the state of the context that a written value stands for.</summary>
    /// <param name="stored">The written value.</param>
    /// <param name="state">Receives the index of the state in the block registry.</param>
    /// <returns><see langword="false"/> when the value stands for no state of the context: the read fails.</returns>
    bool TryToLocal(uint stored, out uint state);

    /// <summary>Gives the identity to write for a cell that holds another state than the one it was saved with.</summary>
    /// <param name="original">The number of the state it was saved with (<see cref="IOriginalStates"/>).</param>
    /// <param name="state">The state it holds, which the map writes when it keeps no original state, as it does by default.</param>
    /// <returns>The value that is written.</returns>
    /// <remarks>Called once for each pair of a chunk, from <see cref="IChunkSerialization.Write(Grid, Chunk, ChunkBuffer, in ChunkWriteOptions)"/>, as <see cref="ToStored"/>.</remarks>
    [HotPath]
    uint ToStoredOriginal(uint original, uint state) => ToStored(state);

    /// <summary>
    /// Gives the number of the original state that a written value stands
    /// for, when <see cref="TryToLocal"/> gave another state in its place.
    /// Asked only by a read with <see cref="ChunkReadOptions.KeepUnknown"/>.
    /// </summary>
    /// <param name="stored">The written value.</param>
    /// <returns>The number (<see cref="IOriginalStates"/>), or 0 when the context has the state, as by default.</returns>
    uint GetOriginal(uint stored) => 0;
}

/// <summary>What <see cref="IChunkSerialization.Write(Grid, Chunk, ChunkBuffer, in ChunkWriteOptions)"/> writes, and how.</summary>
/// <param name="Sections">The parts of the chunk to write besides its blocks.</param>
/// <param name="ReplicatedOnly">
/// Whether only what travels to the clients of a server is written: the
/// natural flags are left out, and so are the channels and block data types
/// whose <c>IsReplicated</c> is <see langword="false"/>.
/// </param>
/// <param name="States">
/// The identity of states on the medium, or <see langword="null"/> for the
/// indices of the block registry. Without a map, a cell that holds another
/// state than the one it was saved with is written as what it holds.
/// </param>
public readonly record struct ChunkWriteOptions(ChunkSections Sections, bool ReplicatedOnly = false, IChunkStateMap? States = null);

/// <summary>How <see cref="IChunkSerialization.TryRead"/> reads.</summary>
/// <param name="ReplicatedOnly">
/// Whether the input comes from a server: natural flags, and channels or
/// block data that do not travel to clients, are then refused.
/// </param>
/// <param name="States">The identity of states on the medium, as it was written.</param>
/// <param name="KeepUnknown">
/// Whether a dense channel or a block data type that this context does not
/// declare is kept rather than refused, such as one of a module that a saved
/// world had and that is absent now: the chunk holds its name, its width or
/// its bytes, and writes it again as it read it (except with
/// <see cref="ChunkWriteOptions.ReplicatedOnly"/>). So are the states that
/// <paramref name="States"/> gives another state for
/// (<see cref="IChunkStateMap.GetOriginal"/>). A channel declared with
/// another width is still refused. It cannot be combined with
/// <paramref name="ReplicatedOnly"/>: what a server sends is always known.
/// </param>
public readonly record struct ChunkReadOptions(bool ReplicatedOnly = false, IChunkStateMap? States = null, bool KeepUnknown = false);

/// <summary>
/// A growable buffer of bytes that a chunk is written to. It is meant to be
/// reused: <see cref="Clear"/> empties it and keeps its memory, which never
/// shrinks, so writing again allocates nothing once it has grown.
/// </summary>
/// <remarks>It belongs to one thread at a time.</remarks>
public sealed class ChunkBuffer : IBufferWriter<byte>
{
    private const int MinimumGrowth = 256;
    private byte[] _buffer;
    private int _count;

    /// <summary>Creates a buffer.</summary>
    /// <param name="capacity">The number of bytes to reserve at once.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is negative.</exception>
    public ChunkBuffer(int capacity = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        _buffer = capacity == 0 ? [] : new byte[capacity];
    }

    /// <summary>Gets the bytes written since the last <see cref="Clear"/>.</summary>
    public ReadOnlySpan<byte> WrittenSpan
    {
        [HotPath]
        get => _buffer.AsSpan(0, _count);
    }

    /// <summary>Gets the bytes written since the last <see cref="Clear"/>.</summary>
    public ReadOnlyMemory<byte> WrittenMemory
    {
        [HotPath]
        get => _buffer.AsMemory(0, _count);
    }

    /// <summary>Gets the number of bytes written since the last <see cref="Clear"/>.</summary>
    public int WrittenCount
    {
        [HotPath]
        get => _count;
    }

    /// <summary>Gets the number of bytes the buffer holds before it grows.</summary>
    public int Capacity
    {
        [HotPath]
        get => _buffer.Length;
    }

    /// <summary>Forgets the bytes written; the memory is kept.</summary>
    [HotPath]
    public void Clear() => _count = 0;

    /// <inheritdoc/>
    [HotPath]
    public void Advance(int count)
    {
        if ((uint)count > (uint)(_buffer.Length - _count)) throw new ArgumentOutOfRangeException(nameof(count));
        _count += count;
    }

    /// <inheritdoc/>
    [HotPath]
    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        Reserve(sizeHint);
        return _buffer.AsMemory(_count);
    }

    /// <inheritdoc/>
    [HotPath]
    public Span<byte> GetSpan(int sizeHint = 0)
    {
        Reserve(sizeHint);
        return _buffer.AsSpan(_count);
    }

    /// <summary>Writes a 32-bit value over bytes already written, such as a length known after its content.</summary>
    [HotPath]
    internal void WriteUInt32At(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(_buffer.AsSpan(offset, sizeof(uint)), value);

    [HotPath]
    private void Reserve(int sizeHint)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);
        if (sizeHint == 0) sizeHint = 1;
        if (_buffer.Length - _count >= sizeHint) return;
        int needed = checked(_count + sizeHint);
        int grown = (int)Math.Min(Array.MaxLength, Math.Max((long)_buffer.Length * 2, MinimumGrowth));
        Array.Resize(ref _buffer, Math.Max(needed, grown));
    }
}

/// <summary>
/// The one serialization of chunks: their version, block states, natural
/// flags, dense channels, block data, and scheduled ticks, in a compact
/// binary form that a save and the network share, each with its own
/// compression on top. Resolve it with
/// <c>context.Resolve&lt;IChunkSerialization&gt;()</c>.
/// </summary>
/// <remarks>
/// <para>
/// A dense channel or a block data type is written by name: the module that
/// declares it also declares it here, while it registers or initializes,
/// before nVoxel starts. A chunk that holds an undeclared one cannot be
/// written, unless it was kept by a read with
/// <see cref="ChunkReadOptions.KeepUnknown"/>: such a channel keeps the
/// default value it was written with, and such data keeps its bytes.
/// </para>
/// <para>
/// A channel whose values hold indices (<see cref="DenseChannelDefinition.Identities"/>)
/// is written with a table of their names, so that a context where the
/// indices are others reads the same thing.
/// </para>
/// <para>
/// The form is little-endian; counts and indices are unsigned LEB128
/// variable-length integers, and names are UTF-8, after their length.
/// </para>
/// </remarks>
public interface IChunkSerialization
{
    /// <summary>Declares a block data type, so that chunks that hold its values can be written and read.</summary>
    /// <param name="owner">The module that declares the type.</param>
    /// <param name="type">The type.</param>
    /// <exception cref="InvalidOperationException">nVoxel has started.</exception>
    /// <exception cref="ArgumentException">A block data type of the same name is declared.</exception>
    void Declare(ModuleContext owner, IBlockDataType type);

    /// <summary>Declares a dense channel, so that chunks that hold its values can be written and read.</summary>
    /// <param name="owner">The module that declares the channel.</param>
    /// <param name="channel">The channel.</param>
    /// <exception cref="InvalidOperationException">nVoxel has started.</exception>
    /// <exception cref="ArgumentException">A channel of the same name is declared, or the name is the one of <see cref="Chunk.NaturalChannel"/>, which nVoxel writes itself.</exception>
    void Declare(ModuleContext owner, DenseChannelDefinition channel);

    /// <summary>
    /// Gives the writer of a channel to the module that declared it, which
    /// then writes thousands of cells per tick in place, without a batch of
    /// blocks.
    /// </summary>
    /// <param name="owner">The module that declared the channel.</param>
    /// <param name="channel">The channel.</param>
    /// <returns>The writer, the same one at each call.</returns>
    /// <exception cref="InvalidOperationException">The module did not declare the channel.</exception>
    DenseChannelWriter ClaimWriter(ModuleContext owner, DenseChannelDefinition channel);

    /// <summary>Gets the block data types declared, in the order of their declaration.</summary>
    IReadOnlyList<IBlockDataType> BlockDataTypes { get; }

    /// <summary>Gets the dense channels declared, in the order of their declaration; the natural channel, which nVoxel writes itself, is not among them.</summary>
    IReadOnlyList<DenseChannelDefinition> Channels { get; }

    /// <summary>Finds a declared block data type by name.</summary>
    /// <param name="name">The name of the type.</param>
    /// <param name="type">Receives the type.</param>
    /// <returns><see langword="true"/> when a type of that name is declared.</returns>
    bool TryGetBlockDataType(string name, [NotNullWhen(true)] out IBlockDataType? type);

    /// <summary>Finds a declared dense channel by name.</summary>
    /// <param name="name">The name of the channel.</param>
    /// <param name="channel">Receives the channel.</param>
    /// <returns><see langword="true"/> when a channel of that name is declared.</returns>
    bool TryGetChannel(string name, [NotNullWhen(true)] out DenseChannelDefinition? channel);

    /// <summary>
    /// Writes a chunk at the end of a buffer, after what it already holds.
    /// It allocates nothing once the buffer has grown, apart from what the
    /// serializers of block data allocate.
    /// </summary>
    /// <param name="grid">The grid of the chunk, whose loader keeps the scheduled ticks.</param>
    /// <param name="chunk">The chunk.</param>
    /// <param name="destination">The buffer.</param>
    /// <param name="options">The parts to write, and how.</param>
    /// <remarks>
    /// A job that declares <see cref="IVoxelWorlds.ChunkAccess"/> as read may
    /// write a chunk, except for <see cref="ChunkSections.ScheduledTicks"/>,
    /// which belong to the loop thread of the context: they are written on it,
    /// or in a job that it waits for without running anything else.
    /// </remarks>
    /// <exception cref="InvalidOperationException">nVoxel has not started, or the chunk holds a channel or block data type that is not declared.</exception>
    /// <exception cref="ArgumentException"><paramref name="options"/> names an unknown section.</exception>
    [HotPath]
    void Write(Grid grid, Chunk chunk, ChunkBuffer destination, in ChunkWriteOptions options);

    /// <summary>
    /// Writes a content as a chunk that holds it, for blocks that are in no
    /// grid, such as a model that a module keeps in a file.
    /// <see cref="TryRead"/> reads it.
    /// </summary>
    /// <param name="content">The content. Its scheduled ticks belong to a dimension and cannot be written.</param>
    /// <param name="destination">The buffer.</param>
    /// <param name="options">The parts to write, and how.</param>
    /// <remarks>It copies the content into a chunk of its own, which allocates. Any thread may call it.</remarks>
    /// <exception cref="InvalidOperationException">nVoxel has not started, or the content holds a channel or block data type that is not declared.</exception>
    /// <exception cref="ArgumentException"><paramref name="options"/> names an unknown section, or <see cref="ChunkSections.ScheduledTicks"/>.</exception>
    void Write(ChunkContent content, ChunkBuffer destination, in ChunkWriteOptions options);

    /// <summary>
    /// Reads a chunk written by <see cref="Write(Grid, Chunk, ChunkBuffer, in ChunkWriteOptions)"/> into a content, such as
    /// one that a content provider fills (<see cref="IChunkContentProvider"/>).
    /// Every value is checked: a malformed input is refused, never thrown.
    /// </summary>
    /// <param name="source">The bytes of one chunk, and nothing after them.</param>
    /// <param name="destination">The content, emptied by the caller beforehand (<see cref="ChunkContent.Clear"/>); after a failure, its values are partial.</param>
    /// <param name="options">How to read.</param>
    /// <param name="error">Receives why the input is refused, or <see langword="null"/>.</param>
    /// <returns><see langword="false"/> when the input is malformed or names what this context does not know.</returns>
    /// <remarks>Any thread may read once nVoxel has started.</remarks>
    /// <exception cref="InvalidOperationException">nVoxel has not started.</exception>
    bool TryRead(ReadOnlySpan<byte> source, ChunkContent destination, in ChunkReadOptions options, out string? error);
}

/// <summary>The serialization of the chunks of one context.</summary>
internal sealed class ChunkSerialization : IChunkSerialization
{
    private const byte Format = 3;

    // The format before channels had tables of names, which saves still hold.
    private const byte FormatWithoutIdentities = 2;

    // The longest name of an identity, in UTF-8.
    private const int MaxIdentityBytes = 256;
    private const int HeaderSize = 6;
    private const int MaxPaletteEntries = ushort.MaxValue + 1;

    private readonly ChunkLoader _loader;
    private readonly Dictionary<string, BlockDataInfo> _blockDataByName = new(StringComparer.Ordinal);
    private readonly Dictionary<IBlockDataType, BlockDataInfo> _blockData = new(ReferenceEqualityComparer.Instance);
    private readonly List<BlockDataInfo> _blockDataOrder = [];
    private readonly Dictionary<string, ChannelInfo> _channelsByName = new(StringComparer.Ordinal);
    private readonly Dictionary<DenseChannelDefinition, ChannelInfo> _channels = new(ReferenceEqualityComparer.Instance);
    private readonly List<IBlockDataType> _blockDataTypes = [];
    private readonly List<DenseChannelDefinition> _channelDefinitions = [];

    // What reads that keep unknown types met, shared by every chunk of the context. Reads run on any thread.
    private readonly Lock _unknownLock = new();
    private readonly Dictionary<(string Name, DenseChannelBits Bits, uint Default, int IdentityBits), DenseChannelDefinition> _unknownChannels = [];
    private readonly Dictionary<string, UnknownBlockDataType> _unknownBlockDataByName = new(StringComparer.Ordinal);
    private UnknownBlockDataType[] _unknownBlockData = [];

    // Reused by each thread that writes scheduled ticks.
    private readonly ThreadLocal<List<ChunkContent.ScheduledTickValue>> _ticks = new(static () => []);

    // The channels that a module writes in place, in the order they were claimed.
    private readonly List<DenseChannelWriter> _writers = [];

    // Reused by each thread that writes channels with a table of names, one per channel.
    private readonly ThreadLocal<Dictionary<DenseChannelDefinition, ChannelIdentityTable>> _identityTables = new(static () => new(ReferenceEqualityComparer.Instance));

    // Reused by each thread that writes chunks with original states.
    private readonly ThreadLocal<SplitPalette> _split = new(static () => new SplitPalette());
    private IBlockRegistry? _blocks;

    public ChunkSerialization(ChunkLoader loader) => _loader = loader;

    public IReadOnlyList<IBlockDataType> BlockDataTypes => _blockDataTypes;

    public IReadOnlyList<DenseChannelDefinition> Channels => _channelDefinitions;

    /// <summary>Gets the writers claimed, in the order they were.</summary>
    internal List<DenseChannelWriter> Writers => _writers;

    public void Declare(ModuleContext owner, IBlockDataType type)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(type);
        RequireOpen();
        string name = type.Name;
        if (_blockDataByName.ContainsKey(name)) throw new ArgumentException($"The block data type '{name}' is already declared.", nameof(type));
        var info = new BlockDataInfo(type, Encoding.UTF8.GetBytes(name), type.IsReplicated, _blockData.Count);
        _blockDataByName.Add(name, info);
        _blockData.Add(type, info);
        _blockDataOrder.Add(info);
        _blockDataTypes.Add(type);
    }

    public void Declare(ModuleContext owner, DenseChannelDefinition channel)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(channel);
        RequireOpen();
        string name = channel.Name;
        if (name == Chunk.NaturalChannelName) throw new ArgumentException($"The channel name '{name}' is reserved by nVoxel.", nameof(channel));
        if (_channelsByName.ContainsKey(name)) throw new ArgumentException($"The channel '{name}' is already declared.", nameof(channel));
        var info = new ChannelInfo(channel, Encoding.UTF8.GetBytes(name), owner.Module.Id);
        _channelsByName.Add(name, info);
        _channels.Add(channel, info);
        _channelDefinitions.Add(channel);
    }

    public DenseChannelWriter ClaimWriter(ModuleContext owner, DenseChannelDefinition channel)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(channel);
        if (!_channels.TryGetValue(channel, out ChannelInfo? info) || info.OwnerId != owner.Module.Id)
        {
            throw new InvalidOperationException($"Module '{owner.Module.Id}' cannot write the channel '{channel.Name}' in place: only the module that declared it can.");
        }

        if (info.Writer is null)
        {
            info.Writer = new DenseChannelWriter(info.OwnerId, channel);
            _writers.Add(info.Writer);
        }

        return info.Writer;
    }

    public bool TryGetBlockDataType(string name, [NotNullWhen(true)] out IBlockDataType? type)
    {
        ArgumentNullException.ThrowIfNull(name);
        type = _blockDataByName.TryGetValue(name, out BlockDataInfo? info) ? info.Type : null;
        return type is not null;
    }

    public bool TryGetChannel(string name, [NotNullWhen(true)] out DenseChannelDefinition? channel)
    {
        ArgumentNullException.ThrowIfNull(name);
        channel = _channelsByName.TryGetValue(name, out ChannelInfo? info) ? info.Definition : null;
        return channel is not null;
    }

    /// <summary>Freezes the declarations once nVoxel starts.</summary>
    internal void Start(IBlockRegistry blocks) => _blocks = blocks;

    [HotPath]
    public void Write(Grid grid, Chunk chunk, ChunkBuffer destination, in ChunkWriteOptions options)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(chunk);
        ArgumentNullException.ThrowIfNull(destination);
        WriteSections(chunk, destination, options);
        if ((options.Sections & ChunkSections.ScheduledTicks) != 0) WriteTicks(grid, chunk, destination);
    }

    // Every part but the scheduled ticks, which come last.
    [HotPath]
    private void WriteSections(Chunk chunk, ChunkBuffer destination, in ChunkWriteOptions options)
    {
        if (_blocks is null) throw new InvalidOperationException("Chunks are written once nVoxel has started.");
        ChunkSections sections = options.Sections;
        if ((sections & ~ChunkSections.All) != 0) throw new ArgumentException("The options name an unknown chunk section.", nameof(options));
        bool replicatedOnly = options.ReplicatedOnly;
        if (replicatedOnly) sections &= ~ChunkSections.Natural;

        // Read first: it checks that the chunk is alive and may be read here.
        ReadOnlySpan<ulong> natural = chunk.NaturalWords;
        Span<byte> header = destination.GetSpan(HeaderSize);
        header[0] = Format;
        header[1] = (byte)sections;
        BinaryPrimitives.WriteUInt32LittleEndian(header[2..], chunk.Version);
        destination.Advance(HeaderSize);

        if (options.States is { } states && !replicatedOnly && chunk.HasOriginalStates) WriteOriginals(chunk, destination, states, _split.Value!);
        else WritePalette(chunk.Palette, destination, options.States);
        if ((sections & ChunkSections.Natural) != 0)
        {
            bool allNatural = natural.IsEmpty || natural.IndexOfAnyExcept(ulong.MaxValue) < 0;
            WriteByte(destination, allNatural ? (byte)0 : (byte)1);
            if (!allNatural) WriteWords(destination, natural);
        }

        if ((sections & ChunkSections.Channels) != 0) WriteChannels(chunk, destination, replicatedOnly);
        if ((sections & ChunkSections.BlockData) != 0) WriteBlockData(chunk, destination, replicatedOnly);
    }

    public void Write(ChunkContent content, ChunkBuffer destination, in ChunkWriteOptions options)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(destination);
        if ((options.Sections & ChunkSections.ScheduledTicks) != 0) throw new ArgumentException("Scheduled ticks belong to a dimension: a content alone is written without them.", nameof(options));
        using var chunk = new Chunk(default);
        chunk.Fill(content.States, null);
        chunk.ReplaceMetadata(content);
        chunk.SetVersion(content.Version ?? 0);
        WriteSections(chunk, destination, options);
    }

    public bool TryRead(ReadOnlySpan<byte> source, ChunkContent destination, in ChunkReadOptions options, out string? error)
    {
        ArgumentNullException.ThrowIfNull(destination);
        IBlockRegistry blocks = _blocks ?? throw new InvalidOperationException("Chunks are read once nVoxel has started.");
        if (options.KeepUnknown && options.ReplicatedOnly) throw new ArgumentException("A read that keeps unknown types cannot be a replicated read.", nameof(options));
        var reader = new Reader(source);
        if (!reader.TryByte(out byte format)) return Truncated(out error);
        if (format is not (Format or FormatWithoutIdentities)) return Fail(out error, $"The chunk format {format} is unknown.");
        if (!reader.TryByte(out byte sectionByte)) return Truncated(out error);
        var sections = (ChunkSections)sectionByte;
        if ((sections & ~ChunkSections.All) != 0) return Fail(out error, $"The chunk names unknown sections ({sectionByte:x2}).");
        if (options.ReplicatedOnly && (sections & ChunkSections.Natural) != 0) return Fail(out error, "The chunk carries natural flags, which do not travel to clients.");
        if (!reader.TryUInt32(out uint version)) return Truncated(out error);
        destination.Version = version;

        if (!TryReadPalette(ref reader, destination, options, blocks.StateCount, out error)) return false;
        if ((sections & ChunkSections.Natural) != 0 && !TryReadNatural(ref reader, destination, out error)) return false;
        if ((sections & ChunkSections.Channels) != 0 && !TryReadChannels(ref reader, destination, options, hasIdentities: format != FormatWithoutIdentities, out error)) return false;
        if ((sections & ChunkSections.BlockData) != 0 && !TryReadBlockData(ref reader, destination, options, out error)) return false;
        if ((sections & ChunkSections.ScheduledTicks) != 0 && !TryReadTicks(ref reader, destination, out error)) return false;
        if (reader.Remaining != 0) return Fail(out error, $"{reader.Remaining} bytes follow the chunk.");
        error = null;
        return true;
    }

    [HotPath]
    private static void WritePalette(Palette palette, ChunkBuffer destination, IChunkStateMap? states)
    {
        int count = palette.Count;
        WriteVarint(destination, (uint)count);
        for (int i = 0; i < count; i++)
        {
            uint state = palette.GetEntry(i);
            WriteVarint(destination, states is null ? state : states.ToStored(state));
        }

        if (count == 1) return;
        int bits = BitsFor(count);
        ReadOnlySpan<ulong> words = palette.IndexWords;
        if (words.Length != WordsFor(bits)) throw new InvalidOperationException($"The palette holds {words.Length} index words for {count} entries.");
        WriteByte(destination, (byte)bits);
        WriteWords(destination, words);
    }

    // Cells that hold the same state may have been saved with different ones: the palette written tells them apart.
    // Its entries are in the order of the cells, after the air, as in a chunk filled with the original states.
    [HotPath]
    private static void WriteOriginals(Chunk chunk, ChunkBuffer destination, IChunkStateMap states, SplitPalette split)
    {
        split.Clear();
        ulong last = 0;
        ushort index = 0;
        for (int cell = 0; cell < Chunk.Volume; cell++)
        {
            uint state = chunk.GetState(cell);

            // An empty cell has an original state while a split or a merge is about to fill it.
            ulong key = state == 0 ? 0 : ((ulong)chunk.GetOriginalState(cell) << 32) | state;
            if (key != last) index = split.IndexOf(last = key);
            split.Cells[cell] = index;
        }

        List<ulong> keys = split.Keys;
        bool isUniform = split.Cells.AsSpan().IndexOfAnyExcept(split.Cells[0]) < 0;
        int first = isUniform ? split.Cells[0] : 0;
        int count = isUniform ? 1 : keys.Count;
        WriteVarint(destination, (uint)count);
        for (int i = first; i < first + count; i++)
        {
            uint state = (uint)keys[i];
            uint original = (uint)(keys[i] >> 32);
            WriteVarint(destination, original == 0 ? states.ToStored(state) : states.ToStoredOriginal(original, state));
        }

        if (isUniform) return;
        int bits = BitsFor(count);
        WriteByte(destination, (byte)bits);
        int length = WordsFor(bits) * sizeof(ulong);
        Span<byte> bytes = destination.GetSpan(length);
        int perWord = 64 / bits;
        for (int w = 0, cell = 0; cell < Chunk.Volume; w++)
        {
            ulong word = 0;
            for (int i = 0; i < perWord; i++, cell++) word |= (ulong)split.Cells[cell] << (i * bits);
            BinaryPrimitives.WriteUInt64LittleEndian(bytes[(w * sizeof(ulong))..], word);
        }

        destination.Advance(length);
    }

    [HotPath]
    private void WriteChannels(Chunk chunk, ChunkBuffer destination, bool replicatedOnly)
    {
        int count = 0;
        foreach (DenseChannel channel in chunk.Channels)
        {
            if (Writes(channel, replicatedOnly)) count++;
        }

        WriteVarint(destination, (uint)count);
        foreach (DenseChannel channel in chunk.Channels)
        {
            if (!Writes(channel, replicatedOnly)) continue;
            DenseChannelDefinition definition = channel.Definition;
            byte[] name = _channels.TryGetValue(definition, out ChannelInfo? info)
                ? info.Name
                : definition.UnknownName ?? throw new InvalidOperationException($"The channel '{definition.Name}' is not declared to the chunk serialization.");
            WriteName(destination, name);
            WriteByte(destination, (byte)definition.Bits);
            WriteVarint(destination, definition.DefaultValue);
            if (definition.Identities is { } identities)
            {
                WriteIdentities(channel, identities, destination);
                continue;
            }

            WriteByte(destination, 0);
            WriteWords(destination, channel.Words);
        }
    }

    // The table of names that the values use, then the values, with positions of the table in place of the indices.
    [HotPath]
    private void WriteIdentities(DenseChannel channel, IChannelIdentities identities, ChunkBuffer destination)
    {
        ChannelIdentityTable table = GetIdentityTable(channel.Definition, identities);
        table.Clear();
        ReadOnlySpan<ulong> words = channel.Words;
        int bits = (int)channel.Definition.Bits;
        ulong mask = (1UL << bits) - 1;
        ulong last = 0;
        foreach (ulong word in words)
        {
            // Neighbors mostly hold the same thing: a word seen just before brings no name.
            if (word == last) continue;
            last = word;
            for (int shift = 0; shift < 64; shift += bits) table.ToStored((uint)((word >> shift) & mask));
        }

        WriteByte(destination, (byte)identities.Bits);
        WriteVarint(destination, (uint)table.Count);
        for (int i = 0; i < table.Count; i++)
        {
            ReadOnlySpan<byte> name = table.GetName(i);
            WriteVarint(destination, (uint)name.Length);
            name.CopyTo(destination.GetSpan(name.Length));
            destination.Advance(name.Length);
        }

        Span<byte> bytes = destination.GetSpan(words.Length * sizeof(ulong));
        last = 0;
        ulong lastStored = 0;
        for (int w = 0; w < words.Length; w++)
        {
            ulong word = words[w];
            if (word != last)
            {
                last = word;
                lastStored = 0;
                for (int shift = 0; shift < 64; shift += bits) lastStored |= (ulong)table.ToStored((uint)((word >> shift) & mask)) << shift;
            }

            BinaryPrimitives.WriteUInt64LittleEndian(bytes[(w * sizeof(ulong))..], lastStored);
        }

        destination.Advance(words.Length * sizeof(ulong));
    }

    [AllocatingWork("A table per thread and channel, made at the first chunk that needs it.")]
    private ChannelIdentityTable GetIdentityTable(DenseChannelDefinition definition, IChannelIdentities identities)
    {
        Dictionary<DenseChannelDefinition, ChannelIdentityTable> tables = _identityTables.Value!;
        if (!tables.TryGetValue(definition, out ChannelIdentityTable? table))
        {
            table = new ChannelIdentityTable(identities);
            tables.Add(definition, table);
        }

        return table;
    }

    // A channel is written when it holds a value other than its default.
    [HotPath]
    private static bool Writes(DenseChannel channel, bool replicatedOnly)
    {
        DenseChannelDefinition definition = channel.Definition;
        if (replicatedOnly && !definition.IsReplicated) return false;
        ReadOnlySpan<ulong> words = channel.Words;
        return !words.IsEmpty && words.IndexOfAnyExcept(definition.DefaultWord) >= 0;
    }

    [HotPath]
    private void WriteBlockData(Chunk chunk, ChunkBuffer destination, bool replicatedOnly)
    {
        Dictionary<Chunk.BlockDataKey, object> table = chunk.BlockDataTable;
        int declared = _blockData.Count;

        // Unknown types kept by a read come after the declared ones; a chunk only holds types that were met before it is written.
        UnknownBlockDataType[] unknown = Volatile.Read(ref _unknownBlockData);
        int known = declared + unknown.Length;
        int[] names = ArrayPool<int>.Shared.Rent(known);
        try
        {
            // The table of names lists the types the chunk holds, declared ones in the order of their declaration.
            names.AsSpan(0, known).Fill(-1);
            int entries = 0;
            foreach (KeyValuePair<Chunk.BlockDataKey, object> pair in table)
            {
                int index = IndexOf(pair.Key.Type, replicatedOnly, out bool written);
                if (!written) continue;
                names[index] = 0;
                entries++;
            }

            int used = 0;
            for (int i = 0; i < known; i++)
            {
                if (names[i] == 0) names[i] = used++;
            }

            WriteVarint(destination, (uint)used);
            if (used > 0)
            {
                foreach (BlockDataInfo info in _blockDataOrder)
                {
                    if (names[info.Index] >= 0) WriteName(destination, info.Name);
                }

                foreach (UnknownBlockDataType type in unknown)
                {
                    if (names[declared + type.Index] >= 0) WriteName(destination, type.NameBytes);
                }
            }

            WriteVarint(destination, (uint)entries);
            foreach (KeyValuePair<Chunk.BlockDataKey, object> pair in table)
            {
                IBlockDataType type = pair.Key.Type;
                int index = IndexOf(type, replicatedOnly, out bool written);
                if (!written) continue;
                WriteVarint(destination, (uint)pair.Key.LocalIndex);
                WriteVarint(destination, (uint)names[index]);
                destination.GetSpan(sizeof(uint));
                destination.Advance(sizeof(uint));
                int start = destination.WrittenCount;
                type.Serialize(pair.Value, destination);
                destination.WriteUInt32At(start - sizeof(uint), (uint)(destination.WrittenCount - start));
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(names);
        }
    }

    // The place of a type in the table of names: declared types first, then unknown ones that reads kept.
    [HotPath]
    private int IndexOf(IBlockDataType type, bool replicatedOnly, out bool written)
    {
        if (_blockData.TryGetValue(type, out BlockDataInfo? info))
        {
            written = !replicatedOnly || info.IsReplicated;
            return info.Index;
        }

        if (type is UnknownBlockDataType unknown)
        {
            written = !replicatedOnly;
            return _blockData.Count + unknown.Index;
        }

        throw new InvalidOperationException($"The block data type '{type.Name}' is not declared to the chunk serialization.");
    }

    [HotPath]
    private void WriteTicks(Grid grid, Chunk chunk, ChunkBuffer destination)
    {
        List<ChunkContent.ScheduledTickValue> ticks = _ticks.Value!;
        ticks.Clear();
        if (_loader.TryGetEntry(grid, chunk.Coordinate, out ChunkEntry? entry)) BlockTicks.CopyScheduled(entry!, chunk, ticks);
        WriteVarint(destination, (uint)ticks.Count);
        foreach (ChunkContent.ScheduledTickValue tick in ticks)
        {
            WriteVarint(destination, (uint)tick.LocalIndex);
            WriteVarint(destination, tick.Target);
        }

        ticks.Clear();
    }

    private static bool TryReadPalette(ref Reader reader, ChunkContent destination, in ChunkReadOptions options, int stateCount, out string? error)
    {
        if (!reader.TryVarint(out ulong count)) return Malformed(ref reader, out error);
        if (count is 0 or > MaxPaletteEntries) return Fail(out error, $"A palette of {count} entries is out of range.");
        IChunkStateMap? states = options.States;
        bool hasOriginals = false;
        uint[] entries = ArrayPool<uint>.Shared.Rent((int)count);
        uint[] originals = ArrayPool<uint>.Shared.Rent((int)count);
        try
        {
            for (int i = 0; i < (int)count; i++)
            {
                if (!reader.TryVarint(out ulong stored)) return Malformed(ref reader, out error);
                if (stored > uint.MaxValue) return Fail(out error, $"The palette entry {stored} is out of range.");
                uint state = (uint)stored;
                if (states is not null && !states.TryToLocal((uint)stored, out state)) return Fail(out error, $"The palette entry {stored} stands for no block state of this context.");
                if (state >= (uint)stateCount) return Fail(out error, $"The block state {state} is not in the registry, which holds {stateCount} states.");
                entries[i] = state;
                originals[i] = options.KeepUnknown && states is not null ? states.GetOriginal((uint)stored) : 0;
                if (originals[i] > ushort.MaxValue) return Fail(out error, $"The original state {originals[i]} is out of range.");
                hasOriginals |= originals[i] != 0;
            }

            Span<uint> cells = destination.States;
            ulong[]? originalWords = hasOriginals ? destination.GetOriginalWords() : null;
            if (count == 1)
            {
                cells.Fill(entries[0]);
                if (originalWords is not null) Array.Fill(originalWords, Fill(DenseChannelBits.Sixteen, originals[0]));
                error = null;
                return true;
            }

            if (!reader.TryByte(out byte bits)) return Truncated(out error);
            if (bits != BitsFor((int)count)) return Fail(out error, $"A palette of {count} entries does not use {bits} bits per index.");
            if (!reader.TryBytes(WordsFor(bits) * sizeof(ulong), out ReadOnlySpan<byte> words)) return Truncated(out error);
            int perWord = 64 / bits;
            ulong mask = (1UL << bits) - 1;
            for (int w = 0, cell = 0; cell < Chunk.Volume; w++)
            {
                ulong word = BinaryPrimitives.ReadUInt64LittleEndian(words[(w * sizeof(ulong))..]);
                for (int i = 0; i < perWord; i++, cell++)
                {
                    int index = (int)((word >> (i * bits)) & mask);
                    if (index >= (int)count) return Fail(out error, $"Cell {cell} uses the palette index {index}, beyond its {count} entries.");
                    cells[cell] = entries[index];
                    if (originalWords is not null) originalWords[cell >> 2] |= (ulong)originals[index] << ((cell & 3) * 16);
                }
            }

            error = null;
            return true;
        }
        finally
        {
            ArrayPool<uint>.Shared.Return(entries);
            ArrayPool<uint>.Shared.Return(originals);
        }
    }

    private static bool TryReadNatural(ref Reader reader, ChunkContent destination, out string? error)
    {
        if (!reader.TryByte(out byte present)) return Truncated(out error);
        if (present > 1) return Fail(out error, $"The natural flags start with {present}, neither 0 nor 1.");
        if (present == 1)
        {
            ulong[] natural = destination.GetNaturalWords();
            if (!reader.TryBytes(natural.Length * sizeof(ulong), out ReadOnlySpan<byte> bytes)) return Truncated(out error);
            ReadWords(bytes, natural);
        }

        error = null;
        return true;
    }

    private bool TryReadChannels(ref Reader reader, ChunkContent destination, in ChunkReadOptions options, bool hasIdentities, out string? error)
    {
        if (!reader.TryVarint(out ulong count)) return Malformed(ref reader, out error);
        for (ulong c = 0; c < count; c++)
        {
            if (!reader.TryName(out string? name)) return Malformed(ref reader, out error);
            if (!reader.TryByte(out byte bits)) return Truncated(out error);
            if (!reader.TryVarint(out ulong defaultValue)) return Malformed(ref reader, out error);
            byte identityBits = 0;
            if (hasIdentities && !reader.TryByte(out identityBits)) return Truncated(out error);
            DenseChannelDefinition definition;
            if (_channelsByName.TryGetValue(name!, out ChannelInfo? info))
            {
                definition = info.Definition;
                if (options.ReplicatedOnly && !definition.IsReplicated) return Fail(out error, $"The channel '{name}' does not travel to clients.");
                if (bits != (byte)definition.Bits) return Fail(out error, $"The channel '{name}' has {(int)definition.Bits} bits per value, not {bits}.");
                if (identityBits != (definition.Identities?.Bits ?? 0)) return Fail(out error, $"The channel '{name}' has {definition.Identities?.Bits ?? 0} bits of identity, not {identityBits}.");
            }
            else if (!options.KeepUnknown || name == Chunk.NaturalChannelName)
            {
                return Fail(out error, $"The channel '{name}' is not declared in this context.");
            }
            else
            {
                if (bits is not (1 or 8 or 16 or 32)) return Fail(out error, $"The channel '{name}' has {bits} bits per value, which no channel has.");
                if (bits < 32 && defaultValue >= 1UL << bits || defaultValue > uint.MaxValue) return Fail(out error, $"The default value {defaultValue} of the channel '{name}' does not fit in {bits} bits.");
                if (identityBits > Math.Min(16, (int)bits)) return Fail(out error, $"The channel '{name}' has {identityBits} bits of identity in values of {bits} bits.");
                if (identityBits != 0 && (defaultValue & ((1UL << identityBits) - 1)) != 0) return Fail(out error, $"The default value {defaultValue} of the channel '{name}' holds an identity.");
                definition = GetUnknownChannel(name!, (DenseChannelBits)bits, (uint)defaultValue, identityBits);
            }

            uint[]? identities = null;
            if (identityBits != 0 && !TryReadIdentities(ref reader, definition, out identities, out error)) return false;

            ulong[] words = destination.GetChannelWords(definition);
            if (!reader.TryBytes(words.Length * sizeof(ulong), out ReadOnlySpan<byte> bytes)) return Truncated(out error);
            ReadWords(bytes, words);
            if (identities is not null && !TryTranslate(words, definition, identities, out error)) return false;
        }

        error = null;
        return true;
    }

    // The index in this context of each name of the table, by position; the position 0 stands for no name.
    private static bool TryReadIdentities(ref Reader reader, DenseChannelDefinition definition, out uint[]? identities, out string? error)
    {
        identities = null;
        IChannelIdentities names = definition.Identities!;
        if (!reader.TryVarint(out ulong count)) return Malformed(ref reader, out error);
        if (count >= 1UL << names.Bits) return Fail(out error, $"The channel '{definition.Name}' names {count} identities, more than its values hold.");
        if (count > (ulong)reader.Remaining) return Truncated(out error);
        var read = new uint[(int)count + 1];
        for (int i = 1; i < read.Length; i++)
        {
            if (!reader.TryName(out string? name)) return Malformed(ref reader, out error);
            if (name!.Length == 0 || Encoding.UTF8.GetByteCount(name) > MaxIdentityBytes) return Fail(out error, $"An identity of the channel '{definition.Name}' has an empty name, or one of more than {MaxIdentityBytes} bytes.");
            if (!names.TryGetIdentity(name, out read[i])) return Fail(out error, $"The channel '{definition.Name}' cannot hold '{name}' in this context.");
        }

        identities = read;
        error = null;
        return true;
    }

    private static bool TryTranslate(ulong[] words, DenseChannelDefinition definition, uint[] identities, out string? error)
    {
        int bits = (int)definition.Bits;
        ulong valueMask = (1UL << bits) - 1;
        ulong mask = (1UL << definition.Identities!.Bits) - 1;
        ulong last = 0;
        ulong lastLocal = 0;
        for (int w = 0; w < words.Length; w++)
        {
            ulong word = words[w];
            if (word != last)
            {
                last = word;
                lastLocal = 0;
                for (int shift = 0; shift < 64; shift += bits)
                {
                    ulong value = (word >> shift) & valueMask;
                    ulong position = value & mask;
                    if (position >= (ulong)identities.Length) return Fail(out error, $"The channel '{definition.Name}' uses the identity {position}, beyond the {identities.Length - 1} of its table.");
                    lastLocal |= ((value & ~mask) | identities[position]) << shift;
                }
            }

            words[w] = lastLocal;
        }

        error = null;
        return true;
    }

    private bool TryReadBlockData(ref Reader reader, ChunkContent destination, in ChunkReadOptions options, out string? error)
    {
        if (!reader.TryVarint(out ulong nameCount)) return Malformed(ref reader, out error);
        if (!options.KeepUnknown && nameCount > (ulong)_blockData.Count) return Fail(out error, $"The chunk names {nameCount} block data types; {_blockData.Count} are declared.");

        // Each name takes a byte at least: a count beyond what is left is a truncation, refused before anything is allocated.
        if (nameCount > (ulong)reader.Remaining) return Truncated(out error);
        var types = new IBlockDataType[(int)nameCount];
        for (int i = 0; i < types.Length; i++)
        {
            if (!reader.TryName(out string? name)) return Malformed(ref reader, out error);
            if (_blockDataByName.TryGetValue(name!, out BlockDataInfo? info))
            {
                if (options.ReplicatedOnly && !info.IsReplicated) return Fail(out error, $"The block data type '{name}' does not travel to clients.");
                types[i] = info.Type;
            }
            else if (options.KeepUnknown)
            {
                types[i] = GetUnknownBlockDataType(name!);
            }
            else
            {
                return Fail(out error, $"The block data type '{name}' is not declared in this context.");
            }
        }

        if (!reader.TryVarint(out ulong count)) return Malformed(ref reader, out error);
        for (ulong e = 0; e < count; e++)
        {
            if (!reader.TryVarint(out ulong localIndex)) return Malformed(ref reader, out error);
            if (localIndex >= Chunk.Volume) return Fail(out error, $"The block data cell {localIndex} is outside the chunk.");
            if (!reader.TryVarint(out ulong nameIndex)) return Malformed(ref reader, out error);
            if (nameIndex >= nameCount) return Fail(out error, $"The block data names the type {nameIndex}, beyond the {nameCount} of its table.");
            if (!reader.TryUInt32(out uint length)) return Truncated(out error);
            if (!reader.TryBytes(length, out ReadOnlySpan<byte> bytes)) return Truncated(out error);
            IBlockDataType type = types[(int)nameIndex];
            object? value;
            try
            {
                value = type.Deserialize(bytes);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return Fail(out error, $"The block data '{type.Name}' of cell {localIndex} cannot be read: {exception.Message}");
            }

            if (value is null || !type.DataType.IsInstanceOfType(value)) return Fail(out error, $"The block data '{type.Name}' of cell {localIndex} is not a {type.DataType.Name}.");
            destination.AddBlockData(type, (int)localIndex, value);
        }

        error = null;
        return true;
    }

    // One definition per name, width, default, and bits of identity, shared by every chunk of the context.
    private DenseChannelDefinition GetUnknownChannel(string name, DenseChannelBits bits, uint defaultValue, int identityBits)
    {
        lock (_unknownLock)
        {
            if (!_unknownChannels.TryGetValue((name, bits, defaultValue, identityBits), out DenseChannelDefinition? definition))
            {
                definition = new DenseChannelDefinition(name, bits, defaultValue)
                {
                    UnknownName = Encoding.UTF8.GetBytes(name),
                    Identities = identityBits == 0 ? null : new UnknownIdentities(identityBits),
                };
                _unknownChannels.Add((name, bits, defaultValue, identityBits), definition);
            }

            return definition;
        }
    }

    private UnknownBlockDataType GetUnknownBlockDataType(string name)
    {
        lock (_unknownLock)
        {
            if (!_unknownBlockDataByName.TryGetValue(name, out UnknownBlockDataType? type))
            {
                type = new UnknownBlockDataType(name, _unknownBlockData.Length);
                _unknownBlockDataByName.Add(name, type);
                Volatile.Write(ref _unknownBlockData, [.. _unknownBlockData, type]);
            }

            return type;
        }
    }

    private static bool TryReadTicks(ref Reader reader, ChunkContent destination, out string? error)
    {
        if (!reader.TryVarint(out ulong count)) return Malformed(ref reader, out error);
        for (ulong t = 0; t < count; t++)
        {
            if (!reader.TryVarint(out ulong localIndex) || !reader.TryVarint(out ulong target)) return Malformed(ref reader, out error);
            if (localIndex >= Chunk.Volume) return Fail(out error, $"The scheduled tick of cell {localIndex} is outside the chunk.");
            destination.AddScheduledTick((int)localIndex, target);
        }

        error = null;
        return true;
    }

    [HotPath]
    private static void WriteByte(ChunkBuffer destination, byte value)
    {
        destination.GetSpan(1)[0] = value;
        destination.Advance(1);
    }

    [HotPath]
    private static void WriteVarint(ChunkBuffer destination, ulong value)
    {
        Span<byte> span = destination.GetSpan(10);
        int length = 0;
        while (value >= 0x80)
        {
            span[length++] = (byte)(value | 0x80);
            value >>= 7;
        }

        span[length++] = (byte)value;
        destination.Advance(length);
    }

    [HotPath]
    private static void WriteName(ChunkBuffer destination, byte[] name)
    {
        WriteVarint(destination, (uint)name.Length);
        name.CopyTo(destination.GetSpan(name.Length));
        destination.Advance(name.Length);
    }

    [HotPath]
    private static void WriteWords(ChunkBuffer destination, ReadOnlySpan<ulong> words)
    {
        int length = words.Length * sizeof(ulong);
        Span<byte> span = destination.GetSpan(length);
        if (BitConverter.IsLittleEndian)
        {
            MemoryMarshal.AsBytes(words).CopyTo(span);
        }
        else
        {
            for (int i = 0; i < words.Length; i++) BinaryPrimitives.WriteUInt64LittleEndian(span[(i * sizeof(ulong))..], words[i]);
        }

        destination.Advance(length);
    }

    private static void ReadWords(ReadOnlySpan<byte> bytes, ulong[] words)
    {
        for (int i = 0; i < words.Length; i++) words[i] = BinaryPrimitives.ReadUInt64LittleEndian(bytes[(i * sizeof(ulong))..]);
    }

    // The word that holds a value in each of its slots.
    [HotPath]
    private static ulong Fill(DenseChannelBits bits, uint value)
    {
        ulong fill = 0;
        for (int shift = 0; shift < 64; shift += (int)bits) fill |= (ulong)value << shift;
        return fill;
    }

    // The width of the indices of a palette, as Palette chooses it.
    [HotPath]
    private static int BitsFor(int count) => count <= 2 ? 1 : count <= 4 ? 2 : count <= 16 ? 4 : count <= 256 ? 8 : 16;

    [HotPath]
    private static int WordsFor(int bits) => Chunk.Volume / (64 / bits);

    private static bool Malformed(ref Reader reader, out string? error) =>
        Fail(out error, reader.Overlong ? "A variable-length integer of the chunk is too long." : "The chunk is truncated.");

    private static bool Truncated(out string? error) => Fail(out error, "The chunk is truncated.");

    private static bool Fail(out string? error, string message)
    {
        error = message;
        return false;
    }

    private void RequireOpen()
    {
        if (_blocks is not null) throw new InvalidOperationException("Channels and block data types are declared to the chunk serialization before nVoxel starts.");
    }

    private sealed class BlockDataInfo(IBlockDataType type, byte[] name, bool isReplicated, int index)
    {
        public readonly IBlockDataType Type = type;
        public readonly byte[] Name = name;
        public readonly bool IsReplicated = isReplicated;
        public readonly int Index = index;
    }

    private sealed class ChannelInfo(DenseChannelDefinition definition, byte[] name, string ownerId)
    {
        public readonly string OwnerId = ownerId;
        public DenseChannelWriter? Writer;
        public readonly DenseChannelDefinition Definition = definition;
        public readonly byte[] Name = name;
    }

    /// <summary>The palette of a chunk whose cells are told apart by their original state too, and the index of each cell in it.</summary>
    private sealed class SplitPalette
    {
        private readonly Dictionary<ulong, ushort> _indices = [];

        /// <summary>Gets the entries: the number of the original state in the high half, the state in the low one. The first is the air.</summary>
        public List<ulong> Keys { [HotPath] get; } = [];

        public ushort[] Cells { [HotPath] get; } = new ushort[Chunk.Volume];

        [HotPath]
        public void Clear()
        {
            _indices.Clear();
            Keys.Clear();
            IndexOf(0);
        }

        [HotPath]
        public ushort IndexOf(ulong key)
        {
            if (_indices.TryGetValue(key, out ushort index)) return index;
            index = (ushort)Keys.Count;
            _indices.Add(key, index);
            Keys.Add(key);
            return index;
        }
    }

    /// <summary>Reads the bytes of a chunk, front to back, without ever reading past them.</summary>
    private ref struct Reader(ReadOnlySpan<byte> source)
    {
        private readonly ReadOnlySpan<byte> _source = source;
        private int _position;

        public readonly int Remaining => _source.Length - _position;

        // Whether the last failure was a variable-length integer longer than 64 bits.
        public bool Overlong { get; private set; }

        public bool TryByte(out byte value)
        {
            if (_position >= _source.Length)
            {
                value = 0;
                return false;
            }

            value = _source[_position++];
            return true;
        }

        public bool TryUInt32(out uint value)
        {
            if (Remaining < sizeof(uint))
            {
                value = 0;
                return false;
            }

            value = BinaryPrimitives.ReadUInt32LittleEndian(_source[_position..]);
            _position += sizeof(uint);
            return true;
        }

        public bool TryVarint(out ulong value)
        {
            value = 0;
            for (int shift = 0; shift < 64; shift += 7)
            {
                if (!TryByte(out byte b)) return false;

                // The tenth byte holds the last bit of 64.
                if (shift == 63 && b > 1)
                {
                    Overlong = true;
                    return false;
                }

                value |= (ulong)(b & 0x7F) << shift;
                if (b < 0x80) return true;
            }

            Overlong = true;
            return false;
        }

        public bool TryBytes(long length, out ReadOnlySpan<byte> bytes)
        {
            if (length > Remaining)
            {
                bytes = default;
                return false;
            }

            bytes = _source.Slice(_position, (int)length);
            _position += (int)length;
            return true;
        }

        public bool TryName(out string? name)
        {
            name = null;
            if (!TryVarint(out ulong length) || !TryBytes((long)Math.Min(length, int.MaxValue + 1UL), out ReadOnlySpan<byte> bytes)) return false;
            name = Encoding.UTF8.GetString(bytes);
            return true;
        }
    }
}
