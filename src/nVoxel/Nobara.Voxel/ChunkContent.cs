// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Voxel;

/// <summary>A value of block data and the cell that it is attached to.</summary>
/// <param name="LocalIndex">The local index of the cell in its chunk.</param>
/// <param name="Type">The type of the data.</param>
/// <param name="Value">The value.</param>
public readonly record struct CellBlockData(int LocalIndex, IBlockDataType Type, object Value);

/// <summary>
/// Everything a chunk holds, apart from where it is: its block states, and
/// optionally its version, natural flags, dense channels, block data,
/// scheduled ticks, and the heights of its column. A content provider fills
/// one (<see cref="IChunkContentProvider"/>), and
/// <see cref="IChunkSerialization.TryRead"/> reads one.
/// </summary>
/// <remarks>
/// A content is reused: <see cref="Clear"/> empties it and keeps its memory,
/// so a provider that fills the same contents again allocates nothing more
/// once they have grown. It belongs to one thread at a time.
/// </remarks>
public sealed class ChunkContent
{
    private readonly uint[] _states = new uint[Chunk.Volume];
    private readonly List<ChannelValues> _channels = [];
    private readonly List<ChannelValues> _spareChannels = [];
    private readonly List<BlockDataValue> _blockData = [];
    private readonly List<ScheduledTickValue> _ticks = [];
    private readonly int[] _heights = new int[VoxelCoordinates.ChunkSize * VoxelCoordinates.ChunkSize];

    // Created by the first content that carries them: a client never has any.
    private int[] _generatedHeights = [];
    private int[] _restoredHeights = [];
    private bool _hasGeneratedHeights;
    private bool _hasRestoredHeights;
    private ulong[]? _natural;
    private bool _hasNatural;
    private ulong[]? _originals;
    private bool _hasOriginals;

    /// <summary>Gets the 32,768 block states, by local index (<see cref="VoxelCoordinates.ToIndex(LocalBlockCoordinate)"/>); all air after <see cref="Clear"/>.</summary>
    public Span<uint> States
    {
        [HotPath]
        get => _states;
    }

    /// <summary>Gets the block states as an array, for a reader that outlives a span.</summary>
    internal uint[] StateArray => _states;

    /// <summary>
    /// Gets or sets the version the chunk takes, such as the version of the
    /// same chunk on a server, so that later changes can be checked against
    /// it. <see langword="null"/>: nVoxel numbers the chunk itself.
    /// </summary>
    public uint? Version { get; set; }

    /// <summary>
    /// Gets or sets a callback that nVoxel runs on the loop thread once the
    /// chunk holds this content: its cells, its metadata, and its version. A
    /// provider that must act on a chunk only after its content landed, such
    /// as the network applying later changes to it, sets it from
    /// <see cref="IChunkContentProvider.Produce"/>. It never runs when the
    /// chunk is dropped before the content applies. <see cref="Clear"/> removes it.
    /// </summary>
    public Action? Applied { get; set; }

    /// <summary>Gets whether the provider passed the chunk on to the next provider (<see cref="Decline"/>).</summary>
    public bool IsDeclined { [HotPath] get; private set; }

    /// <summary>
    /// Gets whether a provider made the chunk. <see langword="false"/> while
    /// none has, and still once the content is applied
    /// (<see cref="Applied"/>) when every provider passed the chunk on: it is
    /// then empty because nobody makes it, not because it was made of air.
    /// </summary>
    public bool IsProduced { [HotPath] get; [HotPath] internal set; }

    /// <summary>Gets why the provider refused the chunk (<see cref="Refuse"/>), or <see langword="null"/>.</summary>
    public string? Refusal { [HotPath] get; private set; }

    /// <summary>Gets whether the content carries the heights of the column of the chunk (<see cref="SetColumnHeights"/>).</summary>
    public bool HasColumnHeights { get; private set; }

    /// <summary>Gets the heights of the column, when <see cref="HasColumnHeights"/> is set.</summary>
    public ReadOnlySpan<int> ColumnHeights => HasColumnHeights ? _heights : default;

    /// <summary>Gets the number of block data values.</summary>
    public int BlockDataCount => _blockData.Count;

    /// <summary>Gets the number of scheduled ticks.</summary>
    public int ScheduledTickCount => _ticks.Count;

    /// <summary>Gets whether some cells hold another state than the one they were saved with (<see cref="GetOriginalState"/>).</summary>
    public bool HasOriginalStates => _hasOriginals;

    /// <summary>Gets the numbers of the original states, four per word, or <see langword="null"/>.</summary>
    internal ulong[]? Originals => _hasOriginals ? _originals : null;

    /// <summary>Gets the heights of <see cref="SetGeneratedColumnHeights"/>, empty without any.</summary>
    internal ReadOnlySpan<int> GeneratedColumnHeights => _hasGeneratedHeights ? _generatedHeights : default;

    /// <summary>Gets the heights of <see cref="RestoreGeneratedColumnHeights"/>, empty without any.</summary>
    internal ReadOnlySpan<int> RestoredColumnHeights => _hasRestoredHeights ? _restoredHeights : default;

    /// <summary>Gets which columns the heights serve.</summary>
    internal ColumnHeightsUse HeightsUse { get; private set; }

    internal ReadOnlySpan<ulong> NaturalSpan => _hasNatural ? _natural : default;

    internal ulong[]? Natural => _hasNatural ? _natural : null;

    internal List<ChannelValues> ChannelList
    {
        [HotPath]
        get => _channels;
    }

    internal List<BlockDataValue> BlockDataList
    {
        [HotPath]
        get => _blockData;
    }

    internal List<ScheduledTickValue> TickList
    {
        [HotPath]
        get => _ticks;
    }

    /// <summary>Empties the content: air everywhere, no version, no metadata, no heights. Its memory is kept.</summary>
    [HotPath]
    public void Clear()
    {
        Applied = null;
        IsDeclined = false;
        IsProduced = false;
        Refusal = null;
        HasColumnHeights = false;
        _hasGeneratedHeights = false;
        _hasRestoredHeights = false;
        HeightsUse = ColumnHeightsUse.Always;
        Empty();
    }

    /// <summary>
    /// Passes the chunk on to the next provider, such as a save that looked
    /// for it and does not hold it: <see cref="IChunkContentProvider.Offer"/>
    /// cannot wait for the medium, <see cref="IChunkContentProvider.Produce"/>
    /// can. The blocks and everything that goes with them are dropped; the
    /// heights of the column and <see cref="Applied"/> are kept, and go with
    /// the chunk whichever provider makes it, or with an empty chunk when
    /// none does.
    /// </summary>
    [HotPath]
    public void Decline()
    {
        Empty();
        IsDeclined = true;
    }

    /// <summary>
    /// Refuses the chunk: it exists and cannot be read, so that no other
    /// provider may make it. nVoxel logs the reason, the chunk is
    /// <see cref="ChunkLoadState.Failed"/>, and a world that needs it to
    /// start does not start; unlike an exception, a refusal is not a fault of
    /// the module of the provider.
    /// </summary>
    /// <param name="reason">Why, for the log, such as <c>The record is damaged.</c>.</param>
    [HotPath]
    public void Refuse(string reason) => Refusal = reason ?? string.Empty;

    /// <summary>Starts the content of the provider that follows one that declined, with the heights it left.</summary>
    [HotPath]
    internal void Continue()
    {
        Applied = null;
        IsDeclined = false;
    }

    [HotPath]
    private void Empty()
    {
        Array.Clear(_states);
        Version = null;
        _hasNatural = false;
        _hasOriginals = false;
        foreach (ChannelValues channel in _channels) _spareChannels.Add(channel);
        _channels.Clear();
        _blockData.Clear();
        _ticks.Clear();
    }

    /// <summary>Marks a cell as changed since the generation of the world (not natural), or natural again. Every cell is natural after <see cref="Clear"/>.</summary>
    /// <param name="localIndex">The local index of the cell.</param>
    /// <param name="natural">Whether the cell is natural.</param>
    public void SetNatural(int localIndex, bool natural)
    {
        RequireCell(localIndex);
        if (!_hasNatural)
        {
            if (natural) return;
            _natural ??= new ulong[Chunk.NaturalChannel.WordCount];
            Array.Fill(_natural, ulong.MaxValue);
            _hasNatural = true;
        }

        ulong bit = 1UL << (localIndex & 63);
        if (natural) _natural![localIndex >> 6] |= bit;
        else _natural![localIndex >> 6] &= ~bit;
    }

    /// <summary>Gets the number of the state that a cell was saved with, when this context lacks it (<see cref="IOriginalStates"/>).</summary>
    /// <param name="localIndex">The local index of the cell.</param>
    /// <returns>The number, or 0 when the cell holds its own state.</returns>
    public uint GetOriginalState(int localIndex)
    {
        RequireCell(localIndex);
        return _hasOriginals ? (ushort)(_originals![localIndex >> 2] >> ((localIndex & 3) * 16)) : 0u;
    }

    /// <summary>Sets a value of a dense channel; the other cells keep the default of the channel.</summary>
    /// <param name="channel">The channel.</param>
    /// <param name="localIndex">The local index of the cell.</param>
    /// <param name="value">The value, within the width of the channel.</param>
    /// <exception cref="ArgumentException"><paramref name="channel"/> is the natural channel: use <see cref="SetNatural"/>.</exception>
    public void SetChannel(DenseChannelDefinition channel, int localIndex, uint value)
    {
        ArgumentNullException.ThrowIfNull(channel);
        RequireCell(localIndex);
        if (ReferenceEquals(channel, Chunk.NaturalChannel)) throw new ArgumentException("The natural flags are set with SetNatural.", nameof(channel));
        int bits = (int)channel.Bits;
        uint max = bits == 32 ? uint.MaxValue : (1u << bits) - 1;
        if (value > max) throw new ArgumentOutOfRangeException(nameof(value));
        ulong[] words = GetChannelWords(channel);
        int perWord = 64 / bits;
        int shift = (localIndex % perWord) * bits;
        ulong mask = (bits == 32 ? uint.MaxValue : (1UL << bits) - 1) << shift;
        ref ulong word = ref words[localIndex / perWord];
        word = (word & ~mask) | ((ulong)value << shift);
    }

    /// <summary>Attaches block data to a cell.</summary>
    /// <param name="type">The type of the data.</param>
    /// <param name="localIndex">The local index of the cell.</param>
    /// <param name="value">The value, of the type of <paramref name="type"/>.</param>
    public void AddBlockData(IBlockDataType type, int localIndex, object value)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(value);
        RequireCell(localIndex);
        if (!type.DataType.IsInstanceOfType(value)) throw new ArgumentException($"A value of block data '{type.Name}' is a {type.DataType.Name}.", nameof(value));
        _blockData.Add(new BlockDataValue(type, localIndex, value));
    }

    /// <summary>Gets a value of block data, in the order in which they were added.</summary>
    /// <param name="index">The number of the value, from 0 to <see cref="BlockDataCount"/> excluded.</param>
    /// <returns>The value: not a copy, so do not change it.</returns>
    public CellBlockData GetBlockData(int index)
    {
        BlockDataValue value = _blockData[index];
        return new CellBlockData(value.LocalIndex, value.Type, value.Value);
    }

    /// <summary>Schedules a tick of a cell, on the clock of the dimension, as <see cref="IBlockTicks.Schedule"/> does once the chunk is loaded.</summary>
    /// <param name="localIndex">The local index of the cell.</param>
    /// <param name="target">The tick of the clock of the dimension when the cell ticks.</param>
    public void AddScheduledTick(int localIndex, ulong target)
    {
        RequireCell(localIndex);
        _ticks.Add(new ScheduledTickValue(localIndex, target));
    }

    /// <summary>
    /// Gives the heights of the column of the chunk, as a server knows them
    /// (<see cref="IHeightMaps.CopyColumn"/>): the map of the column keeps the
    /// highest of these and of the blocks in memory, so the height stays known
    /// where the chunks above are not loaded.
    /// </summary>
    /// <param name="heights">The 32 × 32 heights, X first, <see cref="int.MinValue"/> where none is known.</param>
    /// <param name="keepNewer">
    /// Whether the column keeps what it knows when a chunk of it is in memory
    /// already: the heights of a save date from its last save point, and the
    /// blocks may have changed since. A server, whose heights are the latest,
    /// leaves it <see langword="false"/>.
    /// </param>
    public void SetColumnHeights(ReadOnlySpan<int> heights, bool keepNewer = false)
    {
        if (heights.Length != _heights.Length) throw new ArgumentException("A column has 32 × 32 heights.", nameof(heights));
        heights.CopyTo(_heights);
        HasColumnHeights = true;
        HeightsUse = keepNewer ? ColumnHeightsUse.NoChunkInMemory : ColumnHeightsUse.Always;
    }

    /// <summary>
    /// Gives the heights of the column of the chunk as the generation of the
    /// world makes them, before anyone builds or digs. The map keeps them
    /// beside the other heights known from elsewhere: a block built far above
    /// the ground does not hide that the ground is there, and once the ground
    /// is dug, no later call gives it back.
    /// </summary>
    /// <param name="heights">The 32 × 32 heights, X first, <see cref="int.MinValue"/> where the column has no opaque block.</param>
    /// <remarks>
    /// The first content that gives them to a column decides, whether the
    /// column has a chunk in memory or not. Those of a later chunk only
    /// replace the heights that are in that chunk, which its blocks decide.
    /// The ground is taken as dug where the chunk that holds it is in memory
    /// without its block, and once such a chunk loads. A lower height known
    /// in the column proves nothing: the ground was perhaps never made.
    /// </remarks>
    [HotPath]
    public void SetGeneratedColumnHeights(ReadOnlySpan<int> heights)
    {
        if (heights.Length != _heights.Length) throw new ArgumentException("A column has 32 × 32 heights.", nameof(heights));
        if (_generatedHeights.Length == 0) Array.Resize(ref _generatedHeights, _heights.Length);
        heights.CopyTo(_generatedHeights);
        _hasGeneratedHeights = true;
    }

    /// <summary>
    /// Gives back the generated heights of the column of the chunk, as
    /// <see cref="IHeightMaps.CopyGeneratedColumn"/> gave them to a save. A
    /// column that has some in memory keeps them: they are newer.
    /// </summary>
    /// <param name="heights">The 32 × 32 heights, X first, <see cref="int.MinValue"/> where the generation made no opaque block, or where it was dug.</param>
    public void RestoreGeneratedColumnHeights(ReadOnlySpan<int> heights)
    {
        if (heights.Length != _heights.Length) throw new ArgumentException("A column has 32 × 32 heights.", nameof(heights));
        if (_restoredHeights.Length == 0) Array.Resize(ref _restoredHeights, _heights.Length);
        heights.CopyTo(_restoredHeights);
        _hasRestoredHeights = true;
    }

    /// <summary>Gets the words of a channel, all at its default, creating them at the first value.</summary>
    internal ulong[] GetChannelWords(DenseChannelDefinition channel)
    {
        foreach (ChannelValues existing in _channels)
        {
            if (ReferenceEquals(existing.Definition, channel)) return existing.Words;
        }

        ulong[]? words = null;
        for (int i = _spareChannels.Count - 1; i >= 0; i--)
        {
            if (_spareChannels[i].Words.Length != channel.WordCount) continue;
            words = _spareChannels[i].Words;
            _spareChannels.RemoveAt(i);
            break;
        }

        words ??= new ulong[channel.WordCount];
        ulong fill = 0;
        int bits = (int)channel.Bits;
        for (int shift = 0; shift < 64; shift += bits) fill |= (ulong)channel.DefaultValue << shift;
        Array.Fill(words, fill);
        _channels.Add(new ChannelValues(channel, words));
        return words;
    }

    /// <summary>Gets the natural flags to fill, all natural, creating them if needed.</summary>
    internal ulong[] GetNaturalWords()
    {
        _natural ??= new ulong[Chunk.NaturalChannel.WordCount];
        if (!_hasNatural)
        {
            Array.Fill(_natural, ulong.MaxValue);
            _hasNatural = true;
        }

        return _natural;
    }

    /// <summary>Gets the numbers of the original states to fill, all 0, four per word, creating them if needed.</summary>
    internal ulong[] GetOriginalWords()
    {
        _originals ??= new ulong[Chunk.Volume / 4];
        if (!_hasOriginals)
        {
            Array.Clear(_originals);
            _hasOriginals = true;
        }

        return _originals;
    }

    private static void RequireCell(int localIndex)
    {
        if ((uint)localIndex >= Chunk.Volume) throw new ArgumentOutOfRangeException(nameof(localIndex));
    }

    /// <summary>The columns that the heights of a content serve.</summary>
    internal enum ColumnHeightsUse
    {
        /// <summary>Every column: the heights are the latest.</summary>
        Always,

        /// <summary>A column without a chunk in memory.</summary>
        NoChunkInMemory,
    }

    internal readonly record struct ChannelValues(DenseChannelDefinition Definition, ulong[] Words);

    internal readonly record struct BlockDataValue(IBlockDataType Type, int LocalIndex, object Value);

    [HotPath]
    internal readonly record struct ScheduledTickValue(int LocalIndex, ulong Target);
}
