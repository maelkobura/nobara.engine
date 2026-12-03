// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;
using System.Numerics;
using System.Text;
using System.Text.Unicode;
using Nobara.Core;
using Nobara.Core.Mathematics;

namespace Nobara.Network;

/// <summary>
/// Reads the values that a <see cref="BitWriter"/> wrote, bit by bit, with no
/// allocation, and refuses malformed input without throwing.
/// </summary>
/// <remarks>
/// <para>
/// Each method reads what the method of the same name of
/// <see cref="BitWriter"/> wrote, with the same arguments. A read past the
/// end of the input, or of a value that its encoding cannot produce (out of
/// its bounds, not finite, an overlong variable-length integer, invalid
/// UTF-8), sets <see cref="HasError"/> and returns a default value; that read
/// and every later one then read nothing. The reader never reads outside its
/// span and never throws for its input; it throws only for an argument that is
/// a programming error, such as a number of bits out of range.
/// </para>
/// <para>
/// Input that arrives from the network is not trusted: check
/// <see cref="HasError"/> once all values are read, before using any of them.
/// </para>
/// </remarks>
[HotPath]
public ref struct BitReader
{
    private readonly ReadOnlySpan<byte> _buffer;
    private readonly int _bitLength;
    private int _bitPosition;

    /// <summary>Initializes a reader at the start of a span.</summary>
    /// <param name="buffer">The bytes to read.</param>
    public BitReader(ReadOnlySpan<byte> buffer)
        : this(buffer, buffer.Length * 8)
    {
    }

    /// <summary>Initializes a reader of the first bits of a span.</summary>
    /// <param name="buffer">The bytes to read.</param>
    /// <param name="bitLength">The number of bits to read, from 0 to the bits of <paramref name="buffer"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bitLength"/> is out of range.</exception>
    public BitReader(ReadOnlySpan<byte> buffer, int bitLength)
    {
        if (bitLength < 0 || bitLength > buffer.Length * 8L)
        {
            throw new ArgumentOutOfRangeException(nameof(bitLength), bitLength, "The length is out of the span.");
        }

        _buffer = buffer;
        _bitLength = bitLength;
        _bitPosition = 0;
        HasError = false;
    }

    /// <summary>Gets the number of bits read.</summary>
    public readonly int BitPosition => _bitPosition;

    /// <summary>Gets the number of bits left to read.</summary>
    public readonly int RemainingBits => _bitLength - _bitPosition;

    /// <summary>Gets a value indicating whether a read failed; the values read are then not to be used.</summary>
    public bool HasError { readonly get; private set; }

    /// <summary>Marks the reader as failed, for a value that the caller found not valid.</summary>
    public void Fail() => HasError = true;

    /// <summary>Reads a value on a number of bits.</summary>
    /// <param name="count">The number of bits, from 0 to 64.</param>
    /// <returns>The value, or 0 when the read fails.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is out of range.</exception>
    public ulong ReadBits(int count)
    {
        if ((uint)count > 64)
        {
            ThrowBitCount(count);
        }

        if (HasError || count > RemainingBits)
        {
            HasError = true;
            return 0;
        }

        ulong value = 0;
        int shift = 0;
        while (shift < count)
        {
            int index = _bitPosition >> 3;
            int offset = _bitPosition & 7;
            int taken = Math.Min(8 - offset, count - shift);
            ulong bits = (ulong)((_buffer[index] >> offset) & ((1 << taken) - 1));
            value |= bits << shift;
            shift += taken;
            _bitPosition += taken;
        }

        return value;
    }

    /// <summary>Reads a boolean on one bit.</summary>
    /// <returns>The value, or <see langword="false"/> when the read fails.</returns>
    public bool ReadBool() => ReadBits(1) != 0;

    /// <summary>Reads a byte on 8 bits.</summary>
    /// <returns>The value, or 0 when the read fails.</returns>
    public byte ReadByte() => (byte)ReadBits(8);

    /// <summary>Reads a signed byte on 8 bits.</summary>
    /// <returns>The value, or 0 when the read fails.</returns>
    public sbyte ReadSByte() => (sbyte)(byte)ReadBits(8);

    /// <summary>Reads an unsigned 16-bit integer on 16 bits.</summary>
    /// <returns>The value, or 0 when the read fails.</returns>
    public ushort ReadUInt16() => (ushort)ReadBits(16);

    /// <summary>Reads a signed 16-bit integer on 16 bits.</summary>
    /// <returns>The value, or 0 when the read fails.</returns>
    public short ReadInt16() => (short)(ushort)ReadBits(16);

    /// <summary>Reads an unsigned 32-bit integer on 32 bits.</summary>
    /// <returns>The value, or 0 when the read fails.</returns>
    public uint ReadUInt32() => (uint)ReadBits(32);

    /// <summary>Reads a signed 32-bit integer on 32 bits.</summary>
    /// <returns>The value, or 0 when the read fails.</returns>
    public int ReadInt32() => (int)(uint)ReadBits(32);

    /// <summary>Reads an unsigned 64-bit integer on 64 bits.</summary>
    /// <returns>The value, or 0 when the read fails.</returns>
    public ulong ReadUInt64() => ReadBits(64);

    /// <summary>Reads a signed 64-bit integer on 64 bits.</summary>
    /// <returns>The value, or 0 when the read fails.</returns>
    public long ReadInt64() => (long)ReadBits(64);

    /// <summary>Reads an integer between two bounds.</summary>
    /// <param name="min">The smallest value, included.</param>
    /// <param name="max">The largest value, included; not smaller than <paramref name="min"/>.</param>
    /// <returns>The value, or <paramref name="min"/> when the read fails, also for a value above <paramref name="max"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="max"/> is smaller than <paramref name="min"/>.</exception>
    public long ReadRanged(long min, long max)
    {
        int bits = BitWriter.RangeBits(min, max);
        ulong code = ReadBits(bits);
        if (code > unchecked((ulong)(max - min)))
        {
            HasError = true;
            return min;
        }

        return unchecked(min + (long)code);
    }

    /// <summary>Reads flags on the bits that a mask needs.</summary>
    /// <param name="mask">The bits that the flags may hold.</param>
    /// <returns>The flags, or 0 when the read fails, also for a bit outside the mask.</returns>
    public ulong ReadFlags(ulong mask)
    {
        ulong value = ReadBits(QuantizedFloat.BitsFor(mask));
        if ((value & ~mask) != 0)
        {
            HasError = true;
            return 0;
        }

        return value;
    }

    /// <summary>Reads an unsigned 32-bit integer in groups of 7 bits.</summary>
    /// <returns>The value, or 0 when the read fails, also for more than 5 groups or a value above 32 bits.</returns>
    public uint ReadVarUInt32() => (uint)ReadVarUInt(5, 32);

    /// <summary>Reads a signed 32-bit integer zigzag-encoded in groups of 7 bits.</summary>
    /// <returns>The value, or 0 when the read fails.</returns>
    public int ReadVarInt32()
    {
        uint value = ReadVarUInt32();
        return (int)(value >> 1) ^ -(int)(value & 1);
    }

    /// <summary>Reads an unsigned 64-bit integer in groups of 7 bits.</summary>
    /// <returns>The value, or 0 when the read fails, also for more than 10 groups or a value above 64 bits.</returns>
    public ulong ReadVarUInt64() => ReadVarUInt(10, 64);

    /// <summary>Reads a signed 64-bit integer zigzag-encoded in groups of 7 bits.</summary>
    /// <returns>The value, or 0 when the read fails.</returns>
    public long ReadVarInt64()
    {
        ulong value = ReadVarUInt64();
        return (long)(value >> 1) ^ -(long)(value & 1);
    }

    /// <summary>Reads a float on 32 bits.</summary>
    /// <returns>The value, or 0 when the read fails, also for a value that is not finite.</returns>
    public float ReadSingle()
    {
        float value = BitConverter.UInt32BitsToSingle((uint)ReadBits(32));
        if (!float.IsFinite(value))
        {
            HasError = true;
            return 0;
        }

        return value;
    }

    /// <summary>Reads a double on 64 bits.</summary>
    /// <returns>The value, or 0 when the read fails, also for a value that is not finite.</returns>
    public double ReadDouble()
    {
        double value = BitConverter.UInt64BitsToDouble(ReadBits(64));
        if (!double.IsFinite(value))
        {
            HasError = true;
            return 0;
        }

        return value;
    }

    /// <summary>Reads a quantized float.</summary>
    /// <param name="quantization">The quantization it was written with.</param>
    /// <returns>The value, or the smallest value when the read fails, also for a code above the steps.</returns>
    public float ReadQuantized(in QuantizedFloat quantization)
    {
        ulong code = ReadBits(quantization.BitCount);
        if (code > quantization.Steps)
        {
            HasError = true;
            return quantization.Min;
        }

        return quantization.Dequantize((uint)code);
    }

    /// <summary>Reads a vector on 64 bits.</summary>
    /// <returns>The vector.</returns>
    public Vector2 ReadVector2() => new(ReadSingle(), ReadSingle());

    /// <summary>Reads a vector with each component quantized.</summary>
    /// <param name="quantization">The quantization of each component.</param>
    /// <returns>The vector.</returns>
    public Vector2 ReadVector2(in QuantizedFloat quantization) => new(ReadQuantized(quantization), ReadQuantized(quantization));

    /// <summary>Reads a vector on 96 bits.</summary>
    /// <returns>The vector.</returns>
    public Vector3 ReadVector3() => new(ReadSingle(), ReadSingle(), ReadSingle());

    /// <summary>Reads a vector with each component quantized.</summary>
    /// <param name="quantization">The quantization of each component.</param>
    /// <returns>The vector.</returns>
    public Vector3 ReadVector3(in QuantizedFloat quantization) => new(ReadQuantized(quantization), ReadQuantized(quantization), ReadQuantized(quantization));

    /// <summary>Reads a compressed rotation.</summary>
    /// <param name="bitsPerComponent">The number of bits per component it was written with.</param>
    /// <returns>A unit quaternion, or the identity when the read fails.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bitsPerComponent"/> is out of range.</exception>
    public Quaternion ReadQuaternion(int bitsPerComponent = CompressedQuaternion.DefaultBitsPerComponent)
    {
        ulong code = ReadBits(CompressedQuaternion.BitCount(bitsPerComponent));
        return HasError ? Quaternion.Identity : CompressedQuaternion.Decode(code, bitsPerComponent);
    }

    /// <summary>Reads a position in the world written without loss.</summary>
    /// <returns>The position, or the origin when the read fails, also for a position in the chunk out of its bounds.</returns>
    public WorldPosition ReadWorldPosition()
    {
        int x = ReadVarInt32();
        int y = ReadVarInt32();
        int z = ReadVarInt32();
        Vector3 local = ReadVector3();
        if (!InChunk(local.X, x, false) || !InChunk(local.Y, y, false) || !InChunk(local.Z, z, false))
        {
            HasError = true;
        }

        return HasError ? default : new WorldPosition(x, y, z, local);
    }

    /// <summary>Reads a position in the world written with its position in the chunk quantized.</summary>
    /// <param name="local">The quantization it was written with.</param>
    /// <returns>The position, or the origin when the read fails, also for a position in the chunk out of its bounds.</returns>
    public WorldPosition ReadWorldPosition(in QuantizedFloat local)
    {
        int x = ReadVarInt32();
        int y = ReadVarInt32();
        int z = ReadVarInt32();
        Vector3 offset = ReadVector3(local);
        if (!InChunk(offset.X, x, true) || !InChunk(offset.Y, y, true) || !InChunk(offset.Z, z, true))
        {
            HasError = true;
        }

        return HasError ? default : new WorldPosition(x, y, z, offset);
    }

    /// <summary>Reads raw bytes, from the next byte boundary.</summary>
    /// <param name="destination">Receives the bytes; its length is the number of bytes read.</param>
    /// <returns><see langword="true"/> when the bytes were read; otherwise <paramref name="destination"/> is left unchanged.</returns>
    public bool ReadBytes(scoped Span<byte> destination)
    {
        if (!AlignToByte() || destination.Length > RemainingBits / 8)
        {
            HasError = true;
            return false;
        }

        _buffer.Slice(_bitPosition >> 3, destination.Length).CopyTo(destination);
        _bitPosition += destination.Length * 8;
        return true;
    }

    /// <summary>Reads a string into a span of characters, with no allocation.</summary>
    /// <param name="destination">Receives the characters.</param>
    /// <param name="maxBytes">The largest length in UTF-8 bytes, as written.</param>
    /// <returns>The number of characters read, or 0 when the read fails, also for a longer string, invalid UTF-8, or a destination too small.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxBytes"/> is negative.</exception>
    public int ReadString(scoped Span<char> destination, int maxBytes)
    {
        if (!TryReadUtf8(maxBytes, out ReadOnlySpan<byte> bytes))
        {
            return 0;
        }

        OperationStatus status = Utf8.ToUtf16(bytes, destination, out _, out int written, replaceInvalidSequences: false);
        if (status != OperationStatus.Done)
        {
            HasError = true;
            return 0;
        }

        return written;
    }

    /// <summary>Reads a string. It allocates the string: meant for the connection handshake.</summary>
    /// <param name="maxBytes">The largest length in UTF-8 bytes, as written.</param>
    /// <returns>The string, or an empty string when the read fails, also for a longer string or invalid UTF-8.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxBytes"/> is negative.</exception>
    public string ReadString(int maxBytes)
    {
        if (!TryReadUtf8(maxBytes, out ReadOnlySpan<byte> bytes))
        {
            return string.Empty;
        }

        if (!Utf8.IsValid(bytes))
        {
            HasError = true;
            return string.Empty;
        }

        return Encoding.UTF8.GetString(bytes);
    }

    /// <summary>Moves to the next byte boundary, skipping the padding bits.</summary>
    /// <returns><see langword="true"/> when the reader is aligned without error.</returns>
    public bool AlignToByte()
    {
        ReadBits((8 - (_bitPosition & 7)) & 7);
        return !HasError;
    }

    private bool TryReadUtf8(int maxBytes, out ReadOnlySpan<byte> bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);
        bytes = default;
        uint length = ReadVarUInt32();
        if (HasError || length > (uint)maxBytes || !AlignToByte() || length > (uint)(RemainingBits / 8))
        {
            HasError = true;
            return false;
        }

        bytes = _buffer.Slice(_bitPosition >> 3, (int)length);
        _bitPosition += (int)length * 8;
        return true;
    }

    private ulong ReadVarUInt(int maxGroups, int valueBits)
    {
        ulong value = 0;
        for (int group = 0; group < maxGroups; group++)
        {
            ulong bits = ReadBits(8);
            if (HasError)
            {
                return 0;
            }

            int shift = group * 7;
            ulong payload = bits & 0x7F;
            if (shift + 7 > valueBits && (payload >> (valueBits - shift)) != 0)
            {
                break;
            }

            value |= payload << shift;
            if ((bits & 0x80) == 0)
            {
                return value;
            }
        }

        HasError = true;
        return 0;
    }

    private static bool InChunk(float local, int chunk, bool allowEdge)
    {
        if (!(local >= 0f))
        {
            return false;
        }

        // A local value on the far edge carries into the next chunk, which must exist.
        return local < WorldPosition.ChunkSize || (allowEdge && local == WorldPosition.ChunkSize && chunk != int.MaxValue);
    }

    private static void ThrowBitCount(int count) => throw new ArgumentOutOfRangeException(nameof(count), count, "A read takes 0 to 64 bits.");
}
