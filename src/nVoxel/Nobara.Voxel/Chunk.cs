// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Jobs;

namespace Nobara.Voxel;

/// <summary>A 32³ cube of block states and per-block metadata.</summary>
public sealed class Chunk : IDisposable
{
    /// <summary>The number of cells in a chunk.</summary>
    public const int Volume = VoxelCoordinates.ChunkVolume;

    /// <summary>The name of the built-in natural channel.</summary>
    public const string NaturalChannelName = "nobara.voxel.natural";

    /// <summary>The built-in channel that identifies blocks untouched since generation.</summary>
    public static DenseChannelDefinition NaturalChannel { get; } = new(NaturalChannelName, DenseChannelBits.One, 1);

    // The number of the original state of each cell that holds another one in its place (IOriginalStates), 0 for the others.
    private static readonly DenseChannelDefinition s_originalChannel = new("nobara.voxel.original", DenseChannelBits.Sixteen);

    private JobData? _access;
    private readonly DenseChannel _originals = new(s_originalChannel);
    private readonly Dictionary<DenseChannelDefinition, DenseChannel> _channels = [];
    private readonly Dictionary<DenseChannelDefinition, DenseChannel>.ValueCollection _channelValues;
    private readonly Dictionary<BlockDataKey, object> _blockData = [];
    private readonly DenseChannel _natural = new(NaturalChannel);
    private Palette _palette;
    private bool _disposed;

    /// <summary>Creates an air-filled chunk.</summary>
    /// <param name="coordinate">The coordinate of the chunk in its grid.</param>
    /// <param name="access">The job data used to check concurrent access, or <see langword="null"/> for a standalone chunk.</param>
    public Chunk(ChunkCoordinate coordinate, JobData? access = null)
    {
        Coordinate = coordinate;
        _access = access;
        _palette = new Palette();

        // Taken once here, so that writing the chunk, in a job, allocates nothing.
        _channelValues = _channels.Values;
    }

    /// <summary>Gets the coordinate of the chunk in its grid.</summary>
    public ChunkCoordinate Coordinate { get; }

    internal JobData AccessData
    {
        get => _access ?? throw new InvalidOperationException("The chunk has no job access declaration.");
    }

    /// <summary>Gets the version, incremented when a block or metadata value changes.</summary>
    public uint Version { get; private set; }

    /// <summary>
    /// Gets a number that changes each time a module attaches block data in
    /// place (<see cref="AttachBlockData"/>) or tells that a value it attached
    /// changed (<see cref="MarkBlockDataChanged"/>). <see cref="Version"/>
    /// does not count them, since nothing that a client or a mesh reads
    /// changed: a reader that keeps a copy of the chunk with its block data,
    /// such as a save, compares both.
    /// </summary>
    public uint BlockDataVersion { get; private set; }

    /// <summary>
    /// Gets a number that changes each time a <see cref="DenseChannelWriter"/>
    /// writes in the chunk, such as the one of a fluid simulation.
    /// <see cref="Version"/> does not count those writes, so that work done
    /// from the blocks still stands: a reader that keeps a copy of the chunk
    /// with its channels, such as a save or a chunk ready to send, compares
    /// both.
    /// </summary>
    public uint ChannelVersion { [HotPath] get; private set; }

    /// <summary>Gets the compact block-state palette.</summary>
    public Palette Palette
    {
        [HotPath]
        get => _palette;
    }

    /// <summary>Reads a block state by its local index.</summary>
    [HotPath]
    public uint GetState(int localIndex)
    {
        RequireAlive();
        _access?.CheckRead();
        return _palette.Get(localIndex);
    }

    /// <summary>Reads a block state by its local coordinate.</summary>
    [HotPath]
    public uint GetState(LocalBlockCoordinate local) => GetState(VoxelCoordinates.ToIndex(local));

    /// <summary>Changes a block state. The low-level operation is exposed for chunk storage and tests.</summary>
    /// <param name="localIndex">The local cell index.</param>
    /// <param name="state">The runtime nBlocks state index.</param>
    /// <param name="natural">Whether the new cell remains natural.</param>
    /// <returns><see langword="true"/> when the state changed.</returns>
    internal bool SetState(int localIndex, uint state, bool natural = false)
    {
        BlockApplyResult result = ApplyState(localIndex, state, natural);
        if (result.OldState != result.NewState) DetachAndReset(localIndex);
        return result.OldState != result.NewState;
    }

    internal BlockApplyResult ApplyState(int localIndex, uint state, bool? natural)
    {
        RequireAlive();
        _access?.CheckWrite();
        uint oldState = _palette.Get(localIndex);
        bool changed = _palette.Set(localIndex, state);

        // The original state goes with the block it was saved with. A split or a merge gives it to an empty cell just before the block.
        if (changed && oldState != 0) _originals.Set(localIndex, 0);
        bool naturalChanged = natural is { } value && _natural.Set(localIndex, value ? 1u : 0u);
        if (changed || naturalChanged)
        {
            Version++;
        }

        return new BlockApplyResult(oldState, state, false, null);
    }

    /// <summary>Writes every cell of a chunk from a provider, keeping cells natural.</summary>
    /// <param name="states">The 32,768 states, by local index.</param>
    /// <param name="changes">Receives the cells whose state changed, or <see langword="null"/> when nobody reads them.</param>
    internal void Fill(ReadOnlySpan<uint> states, List<VoxelBlockChange>? changes)
    {
        RequireAlive();
        _access?.CheckWrite();
        if (states.Length != Volume) throw new ArgumentException("A chunk is filled with one state per cell.", nameof(states));
        if (_palette.IsUniform && _palette.GetEntry(0) == 0 && states.IndexOfAnyExcept(states[0]) < 0)
        {
            // A uniform result, such as solid stone, stays in uniform mode.
            uint uniform = states[0];
            if (uniform == 0) return;
            _palette.Dispose();
            _palette = new Palette(uniform);
            if (changes is not null)
            {
                for (int i = 0; i < Volume; i++) changes.Add(new VoxelBlockChange(i, 0, uniform, false, null));
            }

            Version++;
            return;
        }

        bool changed = false;
        for (int i = 0; i < Volume; i++)
        {
            uint old = _palette.Get(i);
            if (old == states[i]) continue;
            _palette.Set(i, states[i]);
            changes?.Add(new VoxelBlockChange(i, old, states[i], false, null));
            changed = true;
        }

        if (changed) Version++;
    }

    /// <summary>Takes, in a chunk of air that just entered its grid, the cells that a job prepared, keeping them natural.</summary>
    internal void Take(PreparedChunk prepared)
    {
        RequireAlive();
        _access?.CheckWrite();
        if (prepared.IsUniform && prepared.Entries[0] == 0) return;
        ReplacePalette(prepared);
        Version++;
    }

    /// <summary>Replaces every cell with those that a job prepared, keeping the metadata.</summary>
    /// <param name="prepared">The new cells.</param>
    /// <param name="states">The 32,768 states they were prepared from.</param>
    /// <param name="previous">A buffer of 32,768 states, which receives the cells before.</param>
    /// <param name="changes">Receives the cells whose state changed, in local-index order.</param>
    internal void Replace(PreparedChunk prepared, ReadOnlySpan<uint> states, Span<uint> previous, List<VoxelBlockChange> changes)
    {
        RequireAlive();
        _access?.CheckWrite();
        _palette.CopyTo(previous);
        for (int i = previous.CommonPrefixLength(states); i < Volume; i++)
        {
            if (previous[i] != states[i]) changes.Add(new VoxelBlockChange(i, previous[i], states[i], false, null));
        }

        if (changes.Count == 0) return;
        ReplacePalette(prepared);
        Version++;
    }

    private void ReplacePalette(PreparedChunk prepared)
    {
        _palette.Dispose();
        _palette = prepared.IsUniform ? new Palette(prepared.Entries[0]) : new Palette(prepared.Entries, prepared.Words, prepared.Bits);
    }

    internal RemovedBlockData? DetachAndReset(int localIndex)
    {
        RequireAlive();
        _access?.CheckWrite();
        RemovedBlockData? removed = DetachBlockData(localIndex);
        bool changed = removed is not null | _originals.Set(localIndex, 0);
        foreach (DenseChannel channel in _channels.Values)
        {
            if (channel.Get(localIndex) != channel.Definition.DefaultValue)
            {
                channel.Set(localIndex, channel.Definition.DefaultValue);
                changed = true;
            }
        }

        if (changed) Version++;
        return removed;
    }

    /// <summary>Reads whether a block is natural without allocating the natural channel.</summary>
    [HotPath]
    public bool IsNatural(int localIndex)
    {
        RequireAlive();
        _access?.CheckRead();
        return _natural.Get(localIndex) != 0;
    }

    /// <summary>Sets the natural flag of a block.</summary>
    /// <returns><see langword="true"/> when the flag changed.</returns>
    internal bool SetNatural(int localIndex, bool natural)
    {
        RequireAlive();
        _access?.CheckWrite();
        bool changed = _natural.Set(localIndex, natural ? 1u : 0u);
        if (changed) Version++;
        return changed;
    }

    /// <summary>
    /// Reads the number of the state that a cell was saved with, when this
    /// context lacks it and the cell holds another one in its place. Breaking
    /// or replacing the block forgets it.
    /// </summary>
    /// <param name="localIndex">The local index of the cell.</param>
    /// <returns>The number, whose identifier <see cref="IOriginalStates"/> gives, or 0 when the cell holds its own state.</returns>
    [HotPath]
    public uint GetOriginalState(int localIndex)
    {
        RequireAlive();
        _access?.CheckRead();
        return _originals.Get(localIndex);
    }

    /// <summary>Gets whether a cell holds another state than the one it was saved with (<see cref="GetOriginalState"/>).</summary>
    public bool HasOriginalStates
    {
        [HotPath]
        get
        {
            RequireAlive();
            _access?.CheckRead();
            return _originals.Words.IndexOfAnyExcept(0UL) >= 0;
        }
    }

    /// <summary>Reads a declared dense channel, returning its default when it has not been allocated.</summary>
    [HotPath]
    public uint GetChannel(DenseChannelDefinition definition, int localIndex)
    {
        ArgumentNullException.ThrowIfNull(definition);
        RequireAlive();
        _access?.CheckRead();
        if (ReferenceEquals(definition, NaturalChannel)) return _natural.Get(localIndex);
        return _channels.TryGetValue(definition, out DenseChannel? channel) ? channel.Get(localIndex) : definition.DefaultValue;
    }

    /// <summary>Writes a declared dense channel.</summary>
    /// <returns><see langword="true"/> when the value changed.</returns>
    internal bool SetChannel(DenseChannelDefinition definition, int localIndex, uint value)
    {
        ArgumentNullException.ThrowIfNull(definition);
        RequireAlive();
        _access?.CheckWrite();
        DenseChannel channel = ReferenceEquals(definition, NaturalChannel) ? _natural : GetChannelCore(definition);
        bool changed = channel.Set(localIndex, value);
        if (changed) Version++;
        return changed;
    }

    /// <summary>Copies the values of a dense channel, those of every cell, for work that reads many of them.</summary>
    /// <param name="definition">The channel.</param>
    /// <param name="values">Receives the 32,768 values, by local index: the default of the channel where it holds nothing.</param>
    /// <returns><see langword="false"/> when the channel has no storage in this chunk: every value is the default.</returns>
    /// <exception cref="ArgumentException"><paramref name="values"/> does not hold one value per cell.</exception>
    [HotPath]
    public bool CopyChannel(DenseChannelDefinition definition, Span<uint> values)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (values.Length != Volume) throw new ArgumentException("A channel is copied to one value per cell.", nameof(values));
        RequireAlive();
        _access?.CheckRead();
        DenseChannel? channel = ReferenceEquals(definition, NaturalChannel) ? _natural : _channels.GetValueOrDefault(definition);
        if (channel is null)
        {
            values.Fill(definition.DefaultValue);
            return false;
        }

        channel.CopyTo(values);
        return channel.IsAllocated;
    }

    /// <summary>Copies the values of a dense channel of 16 bits at most, those of every cell.</summary>
    /// <param name="definition">The channel.</param>
    /// <param name="values">Receives the 32,768 values, by local index: the default of the channel where it holds nothing.</param>
    /// <returns><see langword="false"/> when the channel has no storage in this chunk: every value is the default.</returns>
    /// <exception cref="ArgumentException"><paramref name="values"/> does not hold one value per cell, or the values of the channel are wider.</exception>
    [HotPath]
    public bool CopyChannel(DenseChannelDefinition definition, Span<ushort> values)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (values.Length != Volume) throw new ArgumentException("A channel is copied to one value per cell.", nameof(values));
        if (definition.Bits == DenseChannelBits.ThirtyTwo) throw new ArgumentException("The values of the channel do not fit in 16 bits.", nameof(definition));
        RequireAlive();
        _access?.CheckRead();
        DenseChannel? channel = ReferenceEquals(definition, NaturalChannel) ? _natural : _channels.GetValueOrDefault(definition);
        if (channel is null)
        {
            values.Fill((ushort)definition.DefaultValue);
            return false;
        }

        channel.CopyTo(values);
        return channel.IsAllocated;
    }

    /// <summary>
    /// Copies the values of a dense channel in a box of cells into a larger
    /// block of values, such as the copy of a chunk with a border from its neighbors.
    /// </summary>
    /// <param name="definition">The channel.</param>
    /// <param name="from">The lowest corner of the box.</param>
    /// <param name="to">The highest corner of the box, included.</param>
    /// <param name="values">Receives the values, from the one of <paramref name="from"/>: the default of the channel where it holds nothing.</param>
    /// <param name="rowStride">The distance between two values that follow each other along Z.</param>
    /// <param name="layerStride">The distance between two values that follow each other along Y.</param>
    /// <exception cref="ArgumentException"><paramref name="to"/> is below <paramref name="from"/>, or the values do not have the room of the box.</exception>
    [HotPath]
    public void CopyChannel(DenseChannelDefinition definition, LocalBlockCoordinate from, LocalBlockCoordinate to, Span<uint> values, int rowStride, int layerStride)
    {
        ArgumentNullException.ThrowIfNull(definition);
        (int width, int depth, int height) = (to.X - from.X + 1, to.Z - from.Z + 1, to.Y - from.Y + 1);
        if (width < 1 || depth < 1 || height < 1) throw new ArgumentException("The box goes from its lowest corner to its highest one.", nameof(to));
        if (rowStride < width || layerStride < rowStride || ((height - 1) * (long)layerStride) + ((depth - 1) * (long)rowStride) + width > values.Length) throw new ArgumentException("The values do not have the room of the box.", nameof(values));
        RequireAlive();
        _access?.CheckRead();
        DenseChannel? channel = ReferenceEquals(definition, NaturalChannel) ? _natural : _channels.GetValueOrDefault(definition);
        for (int y = 0; y < height; y++)
        {
            for (int z = 0; z < depth; z++)
            {
                Span<uint> row = values.Slice((y * layerStride) + (z * rowStride), width);
                if (channel is null) row.Fill(definition.DefaultValue);
                else channel.CopyTo(VoxelCoordinates.ToIndex(new LocalBlockCoordinate(from.X, from.Y + y, from.Z + z)), row);
            }
        }
    }

    /// <summary>Tells whether a channel has storage in this chunk: without it, every cell holds the default value.</summary>
    /// <param name="definition">The channel.</param>
    /// <returns><see langword="true"/> when it has.</returns>
    [HotPath]
    public bool HasChannel(DenseChannelDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        RequireAlive();
        _access?.CheckRead();
        return ReferenceEquals(definition, NaturalChannel) ? _natural.IsAllocated : _channels.TryGetValue(definition, out DenseChannel? channel) && channel.IsAllocated;
    }

    /// <summary>Writes some cells of a channel for its writer, which counts in <see cref="ChannelVersion"/> only.</summary>
    [HotPath]
    internal int WriteChannel(DenseChannelDefinition definition, ReadOnlySpan<DenseChannelWrite> writes, Span<ulong> changed)
    {
        RequireWritable(changed);
        int count = -1;
        try
        {
            count = GetChannelCore(definition).Write(writes, changed);
        }
        finally
        {
            // A value refused leaves those before it written.
            if (count != 0) ChannelVersion++;
        }

        return count;
    }

    /// <summary>Writes every cell of a channel for its writer, which counts in <see cref="ChannelVersion"/> only.</summary>
    [HotPath]
    internal int WriteChannel(DenseChannelDefinition definition, ReadOnlySpan<uint> values, Span<ulong> changed)
    {
        if (values.Length != Volume) throw new ArgumentException("A channel is written with one value per cell.", nameof(values));
        RequireWritable(changed);
        int count = -1;
        try
        {
            count = GetChannelCore(definition).Write(values, changed);
        }
        finally
        {
            // A value refused leaves those before it written.
            if (count != 0) ChannelVersion++;
        }

        return count;
    }

    /// <summary>Releases the storage of a channel whose cells all hold the default: what the chunk holds does not change.</summary>
    internal bool ReleaseChannel(DenseChannelDefinition definition)
    {
        RequireAlive();
        _access?.CheckWrite();
        return _channels.TryGetValue(definition, out DenseChannel? channel) && channel.Compact();
    }

    [HotPath]
    private void RequireWritable(Span<ulong> changed)
    {
        if (!changed.IsEmpty && changed.Length != Volume / 64) throw new ArgumentException("The cells that change are marked in 512 words.", nameof(changed));
        RequireAlive();
        _access?.CheckWrite();
    }

    /// <summary>Releases dense channels whose cells all hold their defaults.</summary>
    public void CompactChannels()
    {
        RequireAlive();
        if (_natural.Compact()) Version++;
        _originals.Compact();
        foreach (DenseChannel channel in _channels.Values) if (channel.Compact()) Version++;
    }

    /// <summary>Reads block data attached to a cell.</summary>
    /// <returns>The value, or <see langword="null"/> when this cell has no such data.</returns>
    [HotPath]
    public T GetBlockData<T>(BlockDataType<T> type, int localIndex)
    {
        ArgumentNullException.ThrowIfNull(type);
        RequireAlive();
        _access?.CheckRead();
        return _blockData.TryGetValue(new BlockDataKey(localIndex, type), out object? value) ? (T)value : default!;
    }

    /// <summary>Reads the block data of one type, whatever its value type, attached to a cell.</summary>
    /// <param name="type">The declared data type.</param>
    /// <param name="localIndex">The local index of the cell.</param>
    /// <param name="value">Receives the value the chunk holds: not a copy, so do not change it.</param>
    /// <returns><see langword="true"/> when the cell holds data of that type.</returns>
    [HotPath]
    public bool TryGetBlockDataValue(IBlockDataType type, int localIndex, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out object? value)
    {
        ArgumentNullException.ThrowIfNull(type);
        RequireAlive();
        _access?.CheckRead();
        return _blockData.TryGetValue(new BlockDataKey(localIndex, type), out value);
    }

    /// <summary>Gets a view of the block data of a cell, which reads the chunk as it is when the view is read.</summary>
    /// <param name="localIndex">The local index of the cell.</param>
    /// <returns>The view.</returns>
    public BlockDataView GetBlockDataView(int localIndex)
    {
        RequireAlive();
        if ((uint)localIndex >= Volume) throw new ArgumentOutOfRangeException(nameof(localIndex));
        return new BlockDataView(this, localIndex);
    }

    /// <summary>
    /// Copies the block data of a cell into a frozen view, which a background
    /// job may read while the chunk changes: each value is serialized and
    /// deserialized by its type, so the copy shares nothing with the chunk.
    /// </summary>
    /// <param name="localIndex">The local index of the cell.</param>
    /// <returns>The copy, or <see cref="BlockDataView.Empty"/> when the cell has no block data.</returns>
    /// <remarks>It allocates: copy only the cells that a consumer needs, such as those of instance-dependent shapes.</remarks>
    public BlockDataView CopyBlockData(int localIndex)
    {
        RequireAlive();
        if ((uint)localIndex >= Volume) throw new ArgumentOutOfRangeException(nameof(localIndex));
        _access?.CheckRead();
        List<BlockDataEntry>? entries = null;
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        foreach ((BlockDataKey key, object value) in _blockData)
        {
            if (key.LocalIndex != localIndex) continue;
            buffer.ResetWrittenCount();
            key.Type.Serialize(value, buffer);
            (entries ??= []).Add(new BlockDataEntry(key.Type, key.Type.Deserialize(buffer.WrittenSpan)));
        }

        return entries is null ? BlockDataView.Empty : new BlockDataView([.. entries]);
    }

    /// <summary>Adds every value of block data of the chunk to a list, in no particular order.</summary>
    /// <param name="values">Receives the values: not copies, so do not change them.</param>
    public void GetBlockData(ICollection<CellBlockData> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        RequireAlive();
        _access?.CheckRead();
        foreach ((BlockDataKey key, object value) in _blockData) values.Add(new CellBlockData(key.LocalIndex, key.Type, value));
    }

    /// <summary>
    /// Attaches block data to a cell at once, on the loop thread, when the
    /// cell has none of that type: for a value that a module makes at its
    /// first use and then changes in place, such as an inventory.
    /// </summary>
    /// <param name="type">The type of the data, declared to <see cref="IChunkSerialization"/>, whose <see cref="IBlockDataType.IsReplicated"/> is <see langword="false"/>.</param>
    /// <param name="localIndex">The local index of the cell.</param>
    /// <param name="value">The value, of <see cref="IBlockDataType.DataType"/>.</param>
    /// <returns><see langword="false"/> when the cell already has data of that type, which stays.</returns>
    /// <remarks>
    /// Nobody is notified: only the module knows the value.
    /// <see cref="IVoxelBatches.WriteMetadata"/> writes data that others
    /// follow or that clients receive. A tick system that calls it declares
    /// <see cref="IVoxelWorlds.ChunkAccess"/> among its writes.
    /// </remarks>
    /// <exception cref="ArgumentException">The type is replicated, or the value is of another type.</exception>
    public bool AttachBlockData(IBlockDataType type, int localIndex, object value)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(value);
        RequireAlive();
        if ((uint)localIndex >= Volume) throw new ArgumentOutOfRangeException(nameof(localIndex));
        if (type.IsReplicated) throw new ArgumentException($"The block data '{type.Name}' is replicated: write it with a batch, which clients receive.", nameof(type));
        if (!type.DataType.IsInstanceOfType(value)) throw new ArgumentException($"The block data '{type.Name}' holds {type.DataType}, not {value.GetType()}.", nameof(value));
        _access?.CheckWrite();
        if (!_blockData.TryAdd(new BlockDataKey(localIndex, type), value)) return false;
        BlockDataVersion++;
        return true;
    }

    /// <summary>
    /// Tells that a module changed, in place, a block data value that the
    /// chunk holds, so that a save writes the chunk again. Call it on the
    /// loop thread right after the change.
    /// </summary>
    /// <remarks>
    /// It checks no declared access, so that the module may call it wherever
    /// its value changes. The module changes no value while a job reads the
    /// chunk, such as in a serializer.
    /// </remarks>
    [HotPath]
    public void MarkBlockDataChanged()
    {
        RequireAlive();
        BlockDataVersion++;
    }

    /// <summary>Attaches or replaces block data on a cell.</summary>
    /// <returns><see langword="true"/> when the stored value changed.</returns>
    internal bool SetBlockData<T>(BlockDataType<T> type, int localIndex, T value)
    {
        ArgumentNullException.ThrowIfNull(type);
        RequireAlive();
        _access?.CheckWrite();
        var key = new BlockDataKey(localIndex, type);
        if (_blockData.TryGetValue(key, out object? old) && EqualityComparer<T>.Default.Equals((T)old, value)) return false;
        _blockData[key] = value!;
        Version++;
        return true;
    }

    /// <summary>Attaches, replaces or removes the block data of one type on a cell.</summary>
    /// <param name="type">The type of the data.</param>
    /// <param name="localIndex">The local index of the cell.</param>
    /// <param name="value">The new value, or <see langword="null"/> to remove the data of that type.</param>
    /// <param name="previous">Receives the value before, or <see langword="null"/> when the cell had none.</param>
    /// <returns><see langword="true"/> when the cell holds another value than before.</returns>
    internal bool ApplyBlockData(IBlockDataType type, int localIndex, object? value, out object? previous)
    {
        ArgumentNullException.ThrowIfNull(type);
        RequireAlive();
        _access?.CheckWrite();
        var key = new BlockDataKey(localIndex, type);
        bool had = _blockData.TryGetValue(key, out previous);
        if (value is null)
        {
            if (!had) return false;
            _blockData.Remove(key);
            Version++;
            return true;
        }

        if (had && Equals(previous, value)) return false;
        _blockData[key] = value;
        Version++;
        return true;
    }

    internal void SetBlockDataValue(IBlockDataType type, int localIndex, object value)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(value);
        RequireAlive();
        _access?.CheckWrite();
        _blockData[new BlockDataKey(localIndex, type)] = value;
        Version++;
    }

    /// <summary>Tells whether a channel holds a value other than its default in a cell; the natural flag does not count.</summary>
    internal bool HasChannelValue(int index)
    {
        RequireAlive();
        _access?.CheckRead();
        foreach (DenseChannel channel in _channels.Values)
        {
            if (channel.Get(index) != channel.Definition.DefaultValue) return true;
        }

        return false;
    }

    internal void CopyCellMetadataTo(Chunk destination, int sourceIndex, int destinationIndex, int quarterTurns = 0, bool keepsOriginal = true)
    {
        ArgumentNullException.ThrowIfNull(destination);
        RequireAlive();
        destination.RequireAlive();
        _access?.CheckRead();
        destination._access?.CheckWrite();

        if (_natural.Get(sourceIndex) != destination._natural.Get(destinationIndex))
        {
            destination._natural.Set(destinationIndex, _natural.Get(sourceIndex));
            destination.Version++;
        }

        // Copied over whatever the destination had: a block is about to take the cell.
        if (destination._originals.Set(destinationIndex, keepsOriginal ? _originals.Get(sourceIndex) : 0)) destination.Version++;

        foreach (DenseChannel channel in _channels.Values)
        {
            uint value = channel.Get(sourceIndex);
            if (value != channel.Definition.DefaultValue)
            {
                destination.SetChannel(channel.Definition, destinationIndex, value);
            }
        }

        foreach ((BlockDataKey key, object value) in _blockData.Where(pair => pair.Key.LocalIndex == sourceIndex))
        {
            object copy = quarterTurns == 0 ? value : BlockRotation.RotateData(key.Type, value, quarterTurns);
            destination.SetBlockDataValue(key.Type, destinationIndex, copy);
        }
    }

    internal void RotateBlockData(int localIndex, int quarterTurns = 1)
    {
        RequireAlive();
        _access?.CheckWrite();
        foreach (BlockDataKey key in _blockData.Keys.Where(k => k.LocalIndex == localIndex).ToArray())
        {
            _blockData[key] = BlockRotation.RotateData(key.Type, _blockData[key], quarterTurns);
        }

        Version++;
    }

    /// <summary>Removes all metadata attached to a cell.</summary>
    internal void RemoveBlockData(int localIndex)
    {
        RequireAlive();
        _access?.CheckWrite();
        bool changed = false;
        foreach (BlockDataKey key in _blockData.Keys.Where(k => k.LocalIndex == localIndex).ToArray()) changed |= _blockData.Remove(key);
        if (changed) Version++;
    }

    /// <summary>Gets the packed natural flags, or an empty span when every cell is natural.</summary>
    internal ReadOnlySpan<ulong> NaturalWords
    {
        [HotPath]
        get
        {
            RequireAlive();
            _access?.CheckRead();
            return _natural.Words;
        }
    }

    /// <summary>Gets the dense channels that have been written at least once; some may hold only defaults.</summary>
    internal Dictionary<DenseChannelDefinition, DenseChannel>.ValueCollection Channels
    {
        [HotPath]
        get
        {
            RequireAlive();
            _access?.CheckRead();
            return _channelValues;
        }
    }

    /// <summary>Gets the block data of every cell.</summary>
    internal Dictionary<BlockDataKey, object> BlockDataTable
    {
        [HotPath]
        get
        {
            RequireAlive();
            _access?.CheckRead();
            return _blockData;
        }
    }

    /// <summary>Takes the job data of the grid that the chunk enters, when it was filled before its grid existed.</summary>
    internal void Join(JobData access) => _access = access;

    /// <summary>Takes the version of another copy of the chunk, such as the one of a server.</summary>
    internal void SetVersion(uint version)
    {
        RequireAlive();
        _access?.CheckWrite();
        Version = version;
    }

    /// <summary>Replaces the natural flags, the dense channels, and the block data with those of a content.</summary>
    /// <returns><see langword="true"/> when the chunk had metadata or the content brings some.</returns>
    internal bool ReplaceMetadata(ChunkContent content)
    {
        RequireAlive();
        _access?.CheckWrite();
        bool changed = _blockData.Count > 0 || _channels.Count > 0 || _natural.IsAllocated || _originals.IsAllocated;
        _blockData.Clear();
        foreach (DenseChannel channel in _channels.Values) channel.Dispose();
        _channels.Clear();
        _natural.Dispose();
        _originals.Dispose();
        if (content.Originals is { } originals)
        {
            _originals.Load(originals);
            changed = true;
        }

        if (content.Natural is { } natural)
        {
            _natural.Load(natural);
            changed = true;
        }

        foreach (ChunkContent.ChannelValues channel in content.ChannelList)
        {
            GetChannelCore(channel.Definition).Load(channel.Words);
            changed = true;
        }

        foreach (ChunkContent.BlockDataValue value in content.BlockDataList)
        {
            _blockData[new BlockDataKey(value.LocalIndex, value.Type)] = value.Value;
            changed = true;
        }

        if (changed) Version++;
        return changed;
    }

    /// <summary>Tells whether the chunk has a block: a cell that is not air.</summary>
    /// <returns><see langword="true"/> when it has one. The answer is quick unless the chunk lost its last block.</returns>
    public bool HasBlocks()
    {
        RequireAlive();
        _access?.CheckRead();
        if (_palette.IsUniform) return _palette.GetEntry(0) != 0;
        for (int i = 0; i < Volume; i++)
        {
            if (_palette.Get(i) != 0) return true;
        }

        return false;
    }

    /// <summary>
    /// Tells whether the chunk holds nothing that an absent chunk of a grid
    /// that keeps its chunks would lack: no block, no block data, and no
    /// value of a dense channel other than its default. The natural flags do
    /// not count, nor do the scheduled ticks, which are not in the chunk.
    /// </summary>
    /// <returns><see langword="true"/> when it is empty.</returns>
    public bool IsEmpty()
    {
        if (HasBlocks() || _blockData.Count > 0) return false;
        foreach (DenseChannel channel in _channels.Values)
        {
            if (!channel.IsAllocated) continue;
            for (int i = 0; i < Volume; i++)
            {
                if (channel.Get(i) != channel.Definition.DefaultValue) return false;
            }
        }

        return true;
    }

    /// <summary>Compacts the palette in a background-friendly operation.</summary>
    public void CompactPalette()
    {
        RequireAlive();
        _palette.Compact(Volume);
    }

    /// <summary>Copies this chunk and optional neighboring border chunks into an immutable snapshot.</summary>
    /// <param name="borders">Neighbor chunks whose cells are needed by a consumer.</param>
    /// <returns>The frozen copy.</returns>
    public ChunkSnapshot CopyFrozen(params Chunk[] borders)
    {
        RequireAlive();
        ArgumentNullException.ThrowIfNull(borders);
        _access?.CheckRead();
        var copy = new uint[Volume];
        for (int i = 0; i < Volume; i++) copy[i] = _palette.Get(i);
        var borderCopies = new Dictionary<ChunkCoordinate, uint[]>(borders.Length);
        foreach (Chunk border in borders)
        {
            ArgumentNullException.ThrowIfNull(border);
            var values = new uint[Volume];
            for (int i = 0; i < Volume; i++) values[i] = border.GetState(i);
            borderCopies[border.Coordinate] = values;
        }

        return new ChunkSnapshot(Coordinate, Version, copy, borderCopies);
    }

    /// <summary>Releases palette, channel and metadata storage.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _palette.Dispose();
        _natural.Dispose();
        _originals.Dispose();
        foreach (DenseChannel channel in _channels.Values) channel.Dispose();
        _channels.Clear();
        _blockData.Clear();
        GC.SuppressFinalize(this);
    }

    [AllocatingWork("The storage of a channel, created at its first write in a chunk.")]
    private DenseChannel GetChannelCore(DenseChannelDefinition definition)
    {
        if (!_channels.TryGetValue(definition, out DenseChannel? channel))
        {
            channel = new DenseChannel(definition);
            _channels.Add(definition, channel);
        }

        return channel;
    }

    private void ResetMetadata(int localIndex)
    {
        RemoveBlockData(localIndex);
        foreach (DenseChannel channel in _channels.Values) channel.Set(localIndex, channel.Definition.DefaultValue);
    }

    private RemovedBlockData? DetachBlockData(int localIndex)
    {
        List<BlockDataEntry>? values = null;
        foreach (BlockDataKey key in _blockData.Keys.Where(k => k.LocalIndex == localIndex).ToArray())
        {
            values ??= [];
            values.Add(new BlockDataEntry(key.Type, _blockData[key]));
            _blockData.Remove(key);
        }

        return values is null ? null : new RemovedBlockData(values);
    }

    [HotPath]
    private void RequireAlive() => ObjectDisposedException.ThrowIf(_disposed, this);

    internal readonly struct BlockDataKey : IEquatable<BlockDataKey>
    {
        [HotPath]
        public BlockDataKey(int localIndex, IBlockDataType type) => (LocalIndex, Type) = (localIndex, type);

        public int LocalIndex { get; }

        public IBlockDataType Type { get; }

        public bool Equals(BlockDataKey other) => LocalIndex == other.LocalIndex && ReferenceEquals(Type, other.Type);

        public override bool Equals(object? obj) => obj is BlockDataKey other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(LocalIndex, Type);
    }
}

internal readonly struct BlockApplyResult
{
    [HotPath]
    public BlockApplyResult(uint oldState, uint newState, bool dataChanged, RemovedBlockData? removedData) =>
        (OldState, NewState, DataChanged, RemovedData) = (oldState, newState, dataChanged, removedData);

    public uint OldState { get; }
    public uint NewState { get; }
    public bool DataChanged { get; }
    public RemovedBlockData? RemovedData { get; }
}

/// <summary>An immutable chunk copy suitable for a mesher, lighting job, or serializer.</summary>
public sealed class ChunkSnapshot
{
    private readonly uint[] _states;
    private readonly IReadOnlyDictionary<ChunkCoordinate, uint[]> _borders;

    internal ChunkSnapshot(ChunkCoordinate coordinate, uint version, uint[] states, IReadOnlyDictionary<ChunkCoordinate, uint[]> borders) =>
        (Coordinate, Version, _states, _borders) = (coordinate, version, states, borders);

    /// <summary>Gets the coordinate of the copied chunk.</summary>
    public ChunkCoordinate Coordinate { get; }

    /// <summary>Gets the source version.</summary>
    public uint Version { get; }

    /// <summary>Reads a copied cell of the main chunk.</summary>
    [HotPath]
    public uint GetState(int localIndex) => _states[localIndex];

    /// <summary>Reads a copied cell of a requested border chunk.</summary>
    /// <returns><see langword="true"/> when that border was requested.</returns>
    [HotPath]
    public bool TryGetBorderState(ChunkCoordinate coordinate, int localIndex, out uint state)
    {
        if (_borders.TryGetValue(coordinate, out uint[]? values))
        {
            state = values[localIndex];
            return true;
        }

        state = 0;
        return false;
    }
}
