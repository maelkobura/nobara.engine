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
/// Writes values bit by bit into a span of bytes, lowest bits first, with no
/// allocation.
/// </summary>
/// <remarks>
/// <para>
/// A write that does not fit in the span, or a value that its encoding cannot
/// hold (out of its bounds, not finite, too long), sets
/// <see cref="HasError"/>, and every later write writes nothing. A write of
/// several parts, such as a vector or a string, may have written its first
/// parts before it fails: once <see cref="HasError"/> is set, the content of
/// the span is not to be sent.
/// The writer never throws for a value; it throws only for an argument that
/// is a programming error, such as a number of bits out of range.
/// </para>
/// <para>
/// The writer clears the bytes it writes, so the span may come from a pool
/// with old content. The bits after <see cref="BitPosition"/> in the last
/// byte are zero.
/// </para>
/// <para>
/// The wire format is described in the sheet of the network module. A
/// <see cref="BitReader"/> reads values with the same methods, in the same
/// order and with the same arguments.
/// </para>
/// </remarks>
[HotPath]
public ref struct BitWriter
{
    private readonly Span<byte> _buffer;
    private int _bitPosition;

    /// <summary>Initializes a writer at the start of a span.</summary>
    /// <param name="buffer">The bytes to write into.</param>
    public BitWriter(Span<byte> buffer)
    {
        _buffer = buffer;
        _bitPosition = 0;
        HasError = false;
    }

    /// <summary>Gets the number of bits written.</summary>
    public readonly int BitPosition => _bitPosition;

    /// <summary>Gets the number of bytes written, the last one included even when partly used.</summary>
    public readonly int BytesWritten => (_bitPosition + 7) >> 3;

    /// <summary>Gets the number of bits that still fit in the span.</summary>
    public readonly int RemainingBits => (_buffer.Length * 8) - _bitPosition;

    /// <summary>Gets a value indicating whether a write failed; the content of the span is then not to be sent.</summary>
    public bool HasError { readonly get; private set; }

    /// <summary>Gets the bytes written.</summary>
    public readonly ReadOnlySpan<byte> WrittenSpan => _buffer[..BytesWritten];

    /// <summary>Marks the writer as failed, for a value that the caller found not valid.</summary>
    public void Fail() => HasError = true;

    /// <summary>Writes the lowest bits of a value.</summary>
    /// <param name="value">The value; its bits above <paramref name="count"/> must be zero, or the write fails.</param>
    /// <param name="count">The number of bits, from 0 to 64.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is out of range.</exception>
    public void WriteBits(ulong value, int count)
    {
        if ((uint)count > 64)
        {
            ThrowBitCount(count);
        }

        if (count < 64 && (value >> count) != 0)
        {
            HasError = true;
        }

        if (HasError || count > RemainingBits)
        {
            HasError = true;
            return;
        }

        while (count > 0)
        {
            int index = _bitPosition >> 3;
            int offset = _bitPosition & 7;
            int taken = Math.Min(8 - offset, count);
            int kept = _buffer[index] & ((1 << offset) - 1);
            int bits = (int)(value & ((1u << taken) - 1));
            _buffer[index] = (byte)(kept | (bits << offset));
            value >>= taken;
            count -= taken;
            _bitPosition += taken;
        }
    }

    /// <summary>Writes a boolean on one bit.</summary>
    /// <param name="value">The value.</param>
    public void WriteBool(bool value) => WriteBits(value ? 1u : 0u, 1);

    /// <summary>Writes a byte on 8 bits.</summary>
    /// <param name="value">The value.</param>
    public void WriteByte(byte value) => WriteBits(value, 8);

    /// <summary>Writes a signed byte on 8 bits.</summary>
    /// <param name="value">The value.</param>
    public void WriteSByte(sbyte value) => WriteBits((byte)value, 8);

    /// <summary>Writes an unsigned 16-bit integer on 16 bits.</summary>
    /// <param name="value">The value.</param>
    public void WriteUInt16(ushort value) => WriteBits(value, 16);

    /// <summary>Writes a signed 16-bit integer on 16 bits.</summary>
    /// <param name="value">The value.</param>
    public void WriteInt16(short value) => WriteBits((ushort)value, 16);

    /// <summary>Writes an unsigned 32-bit integer on 32 bits.</summary>
    /// <param name="value">The value.</param>
    public void WriteUInt32(uint value) => WriteBits(value, 32);

    /// <summary>Writes a signed 32-bit integer on 32 bits.</summary>
    /// <param name="value">The value.</param>
    public void WriteInt32(int value) => WriteBits((uint)value, 32);

    /// <summary>Writes an unsigned 64-bit integer on 64 bits.</summary>
    /// <param name="value">The value.</param>
    public void WriteUInt64(ulong value) => WriteBits(value, 64);

    /// <summary>Writes a signed 64-bit integer on 64 bits.</summary>
    /// <param name="value">The value.</param>
    public void WriteInt64(long value) => WriteBits((ulong)value, 64);

    /// <summary>Writes an integer between two bounds, as its offset from the smallest, on the bits that the interval needs.</summary>
    /// <param name="value">The value; out of the bounds, the write fails.</param>
    /// <param name="min">The smallest value, included.</param>
    /// <param name="max">The largest value, included; not smaller than <paramref name="min"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="max"/> is smaller than <paramref name="min"/>.</exception>
    public void WriteRanged(long value, long min, long max)
    {
        int bits = RangeBits(min, max);
        if (value < min || value > max)
        {
            HasError = true;
            return;
        }

        WriteBits(unchecked((ulong)(value - min)), bits);
    }

    /// <summary>Writes flags on the bits that a mask needs: a value with a bit outside the mask fails the write.</summary>
    /// <param name="value">The flags.</param>
    /// <param name="mask">The bits that the flags may hold.</param>
    public void WriteFlags(ulong value, ulong mask)
    {
        if ((value & ~mask) != 0)
        {
            HasError = true;
            return;
        }

        WriteBits(value, QuantizedFloat.BitsFor(mask));
    }

    /// <summary>Writes an unsigned 32-bit integer in groups of 7 bits, 8 bits per group, from 1 to 5 groups.</summary>
    /// <param name="value">The value.</param>
    public void WriteVarUInt32(uint value) => WriteVarUInt64(value);

    /// <summary>Writes a signed 32-bit integer zigzag-encoded in groups of 7 bits, from 1 to 5 groups.</summary>
    /// <param name="value">The value.</param>
    public void WriteVarInt32(int value) => WriteVarUInt64((uint)((value << 1) ^ (value >> 31)));

    /// <summary>Writes an unsigned 64-bit integer in groups of 7 bits, 8 bits per group, from 1 to 10 groups.</summary>
    /// <param name="value">The value.</param>
    public void WriteVarUInt64(ulong value)
    {
        while (value >= 0x80)
        {
            WriteBits((value & 0x7F) | 0x80, 8);
            value >>= 7;
        }

        WriteBits(value, 8);
    }

    /// <summary>Writes a signed 64-bit integer zigzag-encoded in groups of 7 bits, from 1 to 10 groups.</summary>
    /// <param name="value">The value.</param>
    public void WriteVarInt64(long value) => WriteVarUInt64((ulong)((value << 1) ^ (value >> 63)));

    /// <summary>Writes a float on 32 bits.</summary>
    /// <param name="value">The value; not finite, the write fails.</param>
    public void WriteSingle(float value)
    {
        if (!float.IsFinite(value))
        {
            HasError = true;
            return;
        }

        WriteBits(BitConverter.SingleToUInt32Bits(value), 32);
    }

    /// <summary>Writes a double on 64 bits.</summary>
    /// <param name="value">The value; not finite, the write fails.</param>
    public void WriteDouble(double value)
    {
        if (!double.IsFinite(value))
        {
            HasError = true;
            return;
        }

        WriteBits(BitConverter.DoubleToUInt64Bits(value), 64);
    }

    /// <summary>Writes a quantized float on the bits of its quantization.</summary>
    /// <param name="value">The value; clamped to the bounds. Not a number fails the write.</param>
    /// <param name="quantization">The quantization.</param>
    public void WriteQuantized(float value, in QuantizedFloat quantization)
    {
        if (float.IsNaN(value))
        {
            HasError = true;
            return;
        }

        WriteBits(quantization.Quantize(value), quantization.BitCount);
    }

    /// <summary>Writes a vector on 64 bits.</summary>
    /// <param name="value">The vector; a component that is not finite fails the write.</param>
    public void WriteVector2(Vector2 value)
    {
        WriteSingle(value.X);
        WriteSingle(value.Y);
    }

    /// <summary>Writes a vector with each component quantized.</summary>
    /// <param name="value">The vector.</param>
    /// <param name="quantization">The quantization of each component.</param>
    public void WriteVector2(Vector2 value, in QuantizedFloat quantization)
    {
        WriteQuantized(value.X, quantization);
        WriteQuantized(value.Y, quantization);
    }

    /// <summary>Writes a vector on 96 bits.</summary>
    /// <param name="value">The vector; a component that is not finite fails the write.</param>
    public void WriteVector3(Vector3 value)
    {
        WriteSingle(value.X);
        WriteSingle(value.Y);
        WriteSingle(value.Z);
    }

    /// <summary>Writes a vector with each component quantized.</summary>
    /// <param name="value">The vector.</param>
    /// <param name="quantization">The quantization of each component.</param>
    public void WriteVector3(Vector3 value, in QuantizedFloat quantization)
    {
        WriteQuantized(value.X, quantization);
        WriteQuantized(value.Y, quantization);
        WriteQuantized(value.Z, quantization);
    }

    /// <summary>Writes a rotation compressed into three components (see <see cref="CompressedQuaternion"/>).</summary>
    /// <param name="value">The rotation; normalized first. The zero quaternion, the default value of the type, is written as the identity; a value that is not finite fails the write.</param>
    /// <param name="bitsPerComponent">The number of bits per component, from 2 to 20.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bitsPerComponent"/> is out of range.</exception>
    public void WriteQuaternion(Quaternion value, int bitsPerComponent = CompressedQuaternion.DefaultBitsPerComponent)
    {
        float length = value.LengthSquared();
        if (!float.IsFinite(length))
        {
            HasError = true;
            return;
        }

        if (length < 1e-12f)
        {
            // A struct left at its default value holds the zero quaternion, which is no rotation.
            value = Quaternion.Identity;
        }

        WriteBits(CompressedQuaternion.Encode(value, bitsPerComponent), CompressedQuaternion.BitCount(bitsPerComponent));
    }

    /// <summary>Writes a position in the world without loss: the chunk coordinates as signed variable-length integers, then the position in the chunk on 96 bits.</summary>
    /// <param name="value">The position.</param>
    public void WriteWorldPosition(WorldPosition value)
    {
        WriteChunk(value);
        WriteVector3(value.Local);
    }

    /// <summary>Writes a position in the world with its position in the chunk quantized; the chunk coordinates stay exact.</summary>
    /// <param name="value">The position.</param>
    /// <param name="local">The quantization of each component of the position in the chunk, usually from 0 to <see cref="WorldPosition.ChunkSize"/>.</param>
    public void WriteWorldPosition(WorldPosition value, in QuantizedFloat local)
    {
        WriteChunk(value);
        WriteVector3(value.Local, local);
    }

    /// <summary>
    /// Writes raw bytes, from the next byte boundary: the bits left in the
    /// current byte are zero.
    /// </summary>
    /// <param name="value">The bytes; their count is not written.</param>
    public void WriteBytes(scoped ReadOnlySpan<byte> value)
    {
        if (!AlignToByte() || value.Length > RemainingBits / 8)
        {
            HasError = true;
            return;
        }

        value.CopyTo(_buffer[(_bitPosition >> 3)..]);
        _bitPosition += value.Length * 8;
    }

    /// <summary>
    /// Writes a string in UTF-8: its length in bytes as a variable-length
    /// integer, then its bytes from the next byte boundary. Meant for the
    /// connection handshake, not for data sent at each tick.
    /// </summary>
    /// <param name="value">The string; a lone surrogate fails the write.</param>
    /// <param name="maxBytes">The largest length in UTF-8 bytes; a longer string fails the write.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxBytes"/> is negative.</exception>
    public void WriteString(scoped ReadOnlySpan<char> value, int maxBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);
        if (HasError)
        {
            return;
        }

        // A lone surrogate counts as the 3 bytes of its replacement, and fails the encoding below.
        int length = Encoding.UTF8.GetByteCount(value);
        if (length > maxBytes)
        {
            HasError = true;
            return;
        }

        WriteVarUInt32((uint)length);
        if (!AlignToByte() || length > RemainingBits / 8)
        {
            HasError = true;
            return;
        }

        OperationStatus status = Utf8.FromUtf16(value, _buffer[(_bitPosition >> 3)..], out _, out int written, replaceInvalidSequences: false);
        if (status != OperationStatus.Done || written != length)
        {
            HasError = true;
            return;
        }

        _bitPosition += length * 8;
    }

    /// <summary>Moves to the next byte boundary, with zero bits.</summary>
    /// <returns><see langword="true"/> when the writer is aligned without error.</returns>
    public bool AlignToByte()
    {
        int padding = (8 - (_bitPosition & 7)) & 7;
        WriteBits(0, padding);
        return !HasError;
    }

    internal static int RangeBits(long min, long max)
    {
        if (max < min)
        {
            ThrowRange(min, max);
        }

        return QuantizedFloat.BitsFor(unchecked((ulong)(max - min)));
    }

    private void WriteChunk(WorldPosition value)
    {
        WriteVarInt32(value.ChunkX);
        WriteVarInt32(value.ChunkY);
        WriteVarInt32(value.ChunkZ);
    }

    private static void ThrowBitCount(int count) => throw new ArgumentOutOfRangeException(nameof(count), count, "A write takes 0 to 64 bits.");

    private static void ThrowRange(long min, long max) => throw new ArgumentOutOfRangeException(nameof(max), max, $"The largest value is smaller than the smallest, {min}.");
}
