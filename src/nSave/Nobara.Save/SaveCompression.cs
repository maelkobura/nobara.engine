// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;
using System.Buffers.Binary;
using ZstdSharp;

namespace Nobara.Save;

/// <summary>
/// The compression of the save format: each blob is one zstd frame, which
/// records the size of its content and a checksum of it. nSave compresses blobs before it hands
/// them to the backend, whatever the backend.
/// </summary>
/// <remarks>
/// Any thread may compress and decompress at once. Each thread keeps its own
/// zstd contexts, so that once they exist, and the destination has grown,
/// neither direction allocates.
/// </remarks>
public sealed class SaveCompression
{
    /// <summary>The lowest level.</summary>
    public const int MinLevel = 1;

    /// <summary>The highest level.</summary>
    public const int MaxLevel = 19;

    /// <summary>The default level, a balance between speed and size.</summary>
    public const int DefaultLevel = 3;

    private readonly ThreadLocal<Compressor> _compressors;
    private readonly ThreadLocal<Decompressor> _decompressors = new(static () => new Decompressor());

    /// <summary>Initializes a new instance of the <see cref="SaveCompression"/> class.</summary>
    /// <param name="level">The level, from <see cref="MinLevel"/> to <see cref="MaxLevel"/>: higher is smaller and slower.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="level"/> is out of its bounds.</exception>
    public SaveCompression(int level = DefaultLevel)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(level, MinLevel);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(level, MaxLevel);
        Level = level;
        _compressors = new ThreadLocal<Compressor>(() =>
        {
            var compressor = new Compressor(level);
            compressor.SetParameter(ZstdSharp.Unsafe.ZSTD_cParameter.ZSTD_c_checksumFlag, 1);
            return compressor;
        });
    }

    /// <summary>Gets the level.</summary>
    public int Level { get; }

    /// <summary>Compresses data into one frame, written after what the destination holds.</summary>
    /// <param name="source">The data.</param>
    /// <param name="destination">Receives the frame.</param>
    /// <returns>The length of the frame, in bytes.</returns>
    public int Compress(ReadOnlySpan<byte> source, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        Compressor compressor = _compressors.Value!;
        Span<byte> target = destination.GetSpan(Compressor.GetCompressBound(source.Length));
        int length = compressor.Wrap(source, target);
        destination.Advance(length);
        return length;
    }

    /// <summary>
    /// Decompresses one frame, written after what the destination holds.
    /// Malformed input is refused, never thrown.
    /// </summary>
    /// <param name="source">The frame, and nothing after it.</param>
    /// <param name="destination">Receives the data.</param>
    /// <param name="maxLength">The largest content accepted, in bytes: a frame that announces more is refused before anything is allocated.</param>
    /// <param name="length">Receives the length of the data, or 0.</param>
    /// <returns><see langword="false"/> when the frame is malformed, does not record its content size, announces more than <paramref name="maxLength"/>, or is followed by other bytes.</returns>
    public bool TryDecompress(ReadOnlySpan<byte> source, IBufferWriter<byte> destination, int maxLength, out int length)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentOutOfRangeException.ThrowIfNegative(maxLength);
        length = 0;
        if (!TryReadContentSize(source, out ulong size) || size > (ulong)maxLength)
        {
            return false;
        }

        Decompressor decompressor = _decompressors.Value!;
        Span<byte> target = destination.GetSpan(Math.Max(1, (int)size))[..(int)size];
        int written;
        try
        {
            written = decompressor.Unwrap(source, target);
        }
        catch (ZstdException)
        {
            return false;
        }

        if (written != (int)size)
        {
            return false;
        }

        destination.Advance(written);
        length = written;
        return true;
    }

    /// <summary>Reads the content size from the header of a zstd frame (RFC 8878, section 3.1.1.1).</summary>
    private static bool TryReadContentSize(ReadOnlySpan<byte> frame, out ulong size)
    {
        size = 0;
        const uint Magic = 0xFD2FB528;
        if (frame.Length < 5 || BinaryPrimitives.ReadUInt32LittleEndian(frame) != Magic)
        {
            return false;
        }

        byte descriptor = frame[4];
        int sizeFlag = descriptor >> 6;
        bool singleSegment = (descriptor & 0x20) != 0;
        int position = 5 + (singleSegment ? 0 : 1) + (descriptor & 3) switch { 0 => 0, 1 => 1, 2 => 2, _ => 4 };
        int fieldSize = sizeFlag switch { 0 => singleSegment ? 1 : 0, 1 => 2, 2 => 4, _ => 8 };
        if (fieldSize == 0 || frame.Length < position + fieldSize)
        {
            return false;
        }

        ReadOnlySpan<byte> field = frame.Slice(position, fieldSize);
        size = fieldSize switch
        {
            1 => field[0],
            2 => BinaryPrimitives.ReadUInt16LittleEndian(field) + 256u,
            4 => BinaryPrimitives.ReadUInt32LittleEndian(field),
            _ => BinaryPrimitives.ReadUInt64LittleEndian(field),
        };
        return true;
    }
}
