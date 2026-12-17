// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;
using Nobara.Core;
using Nobara.Core.Memory;

namespace Nobara.Voxel;

/// <summary>The allowed widths of a dense per-block channel.</summary>
public enum DenseChannelBits
{
    /// <summary>One bit per block.</summary>
    One = 1,
    /// <summary>Eight bits per block.</summary>
    Eight = 8,
    /// <summary>Sixteen bits per block.</summary>
    Sixteen = 16,
    /// <summary>Thirty-two bits per block.</summary>
    ThirtyTwo = 32,
}

/// <summary>Declares a dense channel that a module can attach to chunks.</summary>
public sealed class DenseChannelDefinition
{
    /// <summary>Declares a channel.</summary>
    /// <param name="name">The qualified name, unique to the declaring module.</param>
    /// <param name="bits">The width of one value.</param>
    /// <param name="defaultValue">The value of an unallocated channel.</param>
    public DenseChannelDefinition(string name, DenseChannelBits bits, uint defaultValue = 0)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (bits is not (DenseChannelBits.One or DenseChannelBits.Eight or DenseChannelBits.Sixteen or DenseChannelBits.ThirtyTwo))
        {
            throw new ArgumentOutOfRangeException(nameof(bits));
        }

        uint max = bits == DenseChannelBits.ThirtyTwo ? uint.MaxValue : (1u << (int)bits) - 1;
        if (defaultValue > max) throw new ArgumentOutOfRangeException(nameof(defaultValue));
        Name = name;
        Bits = bits;
        DefaultValue = defaultValue;
    }

    /// <summary>Gets the qualified channel name.</summary>
    public string Name { get; }

    /// <summary>Gets the width of one channel value.</summary>
    public DenseChannelBits Bits { get; }

    /// <summary>Gets the value returned before the channel is allocated.</summary>
    public uint DefaultValue { get; }

    /// <summary>
    /// Gets whether the channel travels with its chunks to the clients of a
    /// server. <see langword="false"/> by default: a channel that only the
    /// server reads, such as the natural flag, stays on the server.
    /// </summary>
    public bool IsReplicated { get; init; }

    /// <summary>
    /// Gets whether no module declares the channel: a read that keeps unknown
    /// types (<see cref="ChunkReadOptions.KeepUnknown"/>) met it in a chunk,
    /// such as one of a module absent from this context. The chunk keeps its
    /// values, and writes them again as it read them.
    /// </summary>
    public bool IsUnknown => UnknownName is not null;

    /// <summary>Gets the name of an unknown channel in UTF-8, as the chunk serialization writes it, or <see langword="null"/> for a declared one.</summary>
    internal byte[]? UnknownName { get; init; }

    /// <summary>Gets the number of 64-bit words that hold the values of one chunk.</summary>
    internal int WordCount => VoxelCoordinates.ChunkVolume / (64 / (int)Bits);
}

/// <summary>A lazily allocated dense array of values for one chunk.</summary>
public sealed class DenseChannel : IDisposable
{
    private readonly DenseChannelDefinition _definition;
    private readonly int _valuesPerWord;
    private NativeArray<ulong>? _words;

    internal DenseChannel(DenseChannelDefinition definition) => (_definition, _valuesPerWord) = (definition, 64 / (int)definition.Bits);

    /// <summary>Gets the declaration of this channel.</summary>
    public DenseChannelDefinition Definition
    {
        [HotPath]
        get => _definition;
    }

    /// <summary>Gets whether storage has been allocated because a value differs from the default.</summary>
    public bool IsAllocated => _words is not null;

    /// <summary>Reads a value without allocating.</summary>
    /// <param name="index">The local block index.</param>
    /// <returns>The value, or the declared default.</returns>
    [HotPath]
    public uint Get(int index)
    {
        RequireIndex(index);
        if (_words is null) return _definition.DefaultValue;
        int bits = (int)_definition.Bits;
        int shift = (index % _valuesPerWord) * bits;
        return (uint)((_words[index / _valuesPerWord] >> shift) & Mask(bits));
    }

    /// <summary>Writes a value, allocating storage at the first non-default value.</summary>
    /// <param name="index">The local block index.</param>
    /// <param name="value">The value in the declared range.</param>
    /// <returns><see langword="true"/> when the value changed.</returns>
    public bool Set(int index, uint value)
    {
        RequireIndex(index);
        uint max = _definition.Bits == DenseChannelBits.ThirtyTwo ? uint.MaxValue : (1u << (int)_definition.Bits) - 1;
        if (value > max) throw new ArgumentOutOfRangeException(nameof(value));
        uint old = Get(index);
        if (old == value) return false;
        if (_words is null)
        {
            _words = new NativeArray<ulong>((VoxelCoordinates.ChunkVolume + _valuesPerWord - 1) / _valuesPerWord);
            if (_definition.DefaultValue != 0)
            {
                for (int i = 0; i < VoxelCoordinates.ChunkVolume; i++) SetAllocated(i, _definition.DefaultValue);
            }
        }

        SetAllocated(index, value);
        return true;
    }

    /// <summary>Releases storage when every cell has returned to the default value.</summary>
    /// <returns><see langword="true"/> when storage was released.</returns>
    public bool Compact()
    {
        if (_words is null) return false;
        for (int i = 0; i < VoxelCoordinates.ChunkVolume; i++)
        {
            if (Get(i) != _definition.DefaultValue) return false;
        }

        _words.Dispose();
        _words = null;
        return true;
    }

    /// <summary>Releases the native channel storage.</summary>
    public void Dispose()
    {
        _words?.Dispose();
        _words = null;
        GC.SuppressFinalize(this);
    }

    /// <summary>Gets the packed values, or an empty span when the channel is not allocated.</summary>
    internal ReadOnlySpan<ulong> Words
    {
        [HotPath]
        get => _words is null ? default : _words.AsSpan();
    }

    /// <summary>Replaces every value with packed words, as <see cref="Words"/> gives them.</summary>
    /// <param name="words">The words: <see cref="DenseChannelDefinition.WordCount"/> of them.</param>
    internal void Load(ReadOnlySpan<ulong> words)
    {
        if (words.Length != _definition.WordCount) throw new ArgumentException("A channel is loaded with all its words.", nameof(words));
        _words ??= new NativeArray<ulong>(_definition.WordCount);
        words.CopyTo(_words.AsSpan());
    }

    private void SetAllocated(int index, uint value)
    {
        int bits = (int)_definition.Bits;
        int shift = (index % _valuesPerWord) * bits;
        ulong mask = Mask(bits) << shift;
        _words![index / _valuesPerWord] = (_words[index / _valuesPerWord] & ~mask) | ((ulong)value << shift);
    }

    [HotPath]
    private static ulong Mask(int bits) => bits == 32 ? uint.MaxValue : (1UL << bits) - 1;

    [HotPath]
    private static void RequireIndex(int index)
    {
        if ((uint)index >= VoxelCoordinates.ChunkVolume) throw new ArgumentOutOfRangeException(nameof(index));
    }
}

/// <summary>Declares storage and serialization for one kind of block data.</summary>
public interface IBlockDataType
{
    /// <summary>Gets the qualified type name.</summary>
    string Name { get; }

    /// <summary>Gets the CLR type stored by the declaration.</summary>
    Type DataType { get; }

    /// <summary>Serializes a value, for a save or the network (<see cref="IChunkSerialization"/>).</summary>
    /// <remarks>It runs while chunks are written, which may be in a job: an implementation checked by the analyzers is checked as hot path code.</remarks>
    [HotPath]
    void Serialize(object value, IBufferWriter<byte> destination);

    /// <summary>Deserializes one value.</summary>
    object Deserialize(ReadOnlySpan<byte> source);

    /// <summary>Rotates a value by one quarter turn around the vertical axis.</summary>
    object Rotate(object value);

    /// <summary>
    /// Gets whether the values travel with their chunks to the clients of a
    /// server. <see langword="false"/> by default: data that only the server
    /// reads, such as the inventory of a chest, stays on the server.
    /// </summary>
    bool IsReplicated => false;
}

/// <summary>Reads one typed block data value from serialized bytes.</summary>
/// <typeparam name="T">The value type.</typeparam>
public delegate T BlockDataDeserializer<T>(ReadOnlySpan<byte> source);

/// <summary>Typed declaration of a block data type.</summary>
/// <typeparam name="T">The value stored by each block instance.</typeparam>
public sealed class BlockDataType<T> : IBlockDataType
{
    private readonly Action<T, IBufferWriter<byte>> _serialize;
    private readonly BlockDataDeserializer<T> _deserialize;
    private readonly Func<T, T> _rotate;

    /// <summary>Declares a block data type.</summary>
    /// <param name="name">The qualified name.</param>
    /// <param name="serialize">The serializer.</param>
    /// <param name="deserialize">The deserializer.</param>
    /// <param name="rotate">The optional quarter-turn operation; identity by default.</param>
    public BlockDataType(string name, Action<T, IBufferWriter<byte>> serialize, BlockDataDeserializer<T> deserialize, Func<T, T>? rotate = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(serialize);
        ArgumentNullException.ThrowIfNull(deserialize);
        Name = name;
        _serialize = serialize;
        _deserialize = deserialize;
        _rotate = rotate ?? (static value => value);
    }

    /// <inheritdoc/>
    public string Name { get; }

    /// <inheritdoc/>
    public Type DataType => typeof(T);

    /// <inheritdoc/>
    public bool IsReplicated { get; init; }

    /// <inheritdoc/>
    public void Serialize(object value, IBufferWriter<byte> destination) => _serialize((T)value, destination);

    /// <inheritdoc/>
    public object Deserialize(ReadOnlySpan<byte> source) => _deserialize(source)!;

    /// <inheritdoc/>
    public object Rotate(object value) => _rotate((T)value)!;
}

/// <summary>
/// A block data type that no module of the context declares, which a read
/// that keeps unknown types (<see cref="ChunkReadOptions.KeepUnknown"/>) met:
/// its values are the bytes it was written with, kept as they are.
/// </summary>
internal sealed class UnknownBlockDataType : IBlockDataType
{
    public UnknownBlockDataType(string name, int index)
    {
        Name = name;
        NameBytes = System.Text.Encoding.UTF8.GetBytes(name);
        Index = index;
    }

    public string Name { get; }

    /// <summary>Gets the name in UTF-8, as the chunk serialization writes it.</summary>
    public byte[] NameBytes { get; }

    /// <summary>Gets the place of the type among the unknown types of the context.</summary>
    public int Index { get; }

    public Type DataType => typeof(byte[]);

    [HotPath]
    public void Serialize(object value, IBufferWriter<byte> destination)
    {
        var bytes = (byte[])value;
        bytes.CopyTo(destination.GetSpan(bytes.Length));
        destination.Advance(bytes.Length);
    }

    public object Deserialize(ReadOnlySpan<byte> source) => source.ToArray();

    // Its module would know how to turn it; without it, the value is copied as it is, as for a type without rotation.
    public object Rotate(object value) => value;

    public override string ToString() => $"{Name} (unknown)";
}
