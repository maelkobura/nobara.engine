// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace Nobara.Save.Disk;

/// <summary>Whether the slots of a container are numbered or named.</summary>
internal enum ContainerKind : byte
{
    /// <summary>A fixed number of numbered slots: a region (<c>.nbr</c>).</summary>
    Indexed = 1,

    /// <summary>Slots designated by a name (<c>.nbw</c>).</summary>
    Named = 2,
}

/// <summary>Where a blob lies in a container: its first segment, its length, and its checksum.</summary>
/// <param name="FirstSegment">The first of the consecutive segments of the blob; 0 for an empty blob, since segment 0 is the header.</param>
/// <param name="Length">The length of the blob, in bytes.</param>
/// <param name="Checksum">The CRC-32C of the blob.</param>
internal readonly record struct SlotEntry(uint FirstSegment, int Length, uint Checksum)
{
    /// <summary>Gets the number of segments the blob occupies.</summary>
    /// <param name="segmentSize">The size of a segment.</param>
    /// <returns>The number of segments.</returns>
    public int SegmentCount(int segmentSize) => (int)(((long)Length + segmentSize - 1) / segmentSize);
}

/// <summary>A root of a container: which directory is current, numbered by publication.</summary>
/// <param name="Sequence">The number of the publication; the valid root with the highest number is current.</param>
/// <param name="Directory">Where the directory lies.</param>
internal readonly record struct ContainerRoot(ulong Sequence, SlotEntry Directory);

/// <summary>
/// The binary layout of a container. Every number is little-endian.
/// </summary>
/// <remarks>
/// <para>
/// Segment 0 holds the header: the signature, the version of the format, the
/// kind, the size of a segment, and the number of slots, then two roots. The
/// body is the other segments, of fixed size. A blob occupies consecutive
/// segments; the directory, which lists the slot entries, is a blob too.
/// </para>
/// <para>
/// A publication writes a new directory out of place, then overwrites the
/// older root with a higher sequence number. A torn root fails its checksum,
/// so the other one, still valid, stays current.
/// </para>
/// </remarks>
internal static class ContainerFormat
{
    /// <summary>The version of the format that this code writes and reads.</summary>
    public const ushort Version = 1;

    /// <summary>The bytes of the header that segment 0 uses.</summary>
    public const int HeaderLength = 128;

    /// <summary>The smallest segment.</summary>
    public const int MinSegmentSize = 512;

    /// <summary>The largest segment.</summary>
    public const int MaxSegmentSize = 1 << 16;

    /// <summary>The offset of the first root.</summary>
    public const int RootOffset = 64;

    /// <summary>The length of a root.</summary>
    public const int RootLength = 32;

    /// <summary>The length of the fixed part of the header, which its checksum covers with the checksum itself.</summary>
    private const int FixedHeaderLength = 64;

    /// <summary>Gets the signature: a byte above ASCII, <c>NBC</c>, then the bytes that a text transfer would alter.</summary>
    public static ReadOnlySpan<byte> Signature => [0x89, (byte)'N', (byte)'B', (byte)'C', 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Writes the header of a new container, with two empty roots.</summary>
    /// <param name="destination">At least <see cref="HeaderLength"/> bytes, cleared.</param>
    /// <param name="kind">The kind.</param>
    /// <param name="segmentSize">The size of a segment, a power of two.</param>
    /// <param name="slotCount">The number of slots of an indexed container, or 0.</param>
    public static void WriteHeader(Span<byte> destination, ContainerKind kind, int segmentSize, int slotCount)
    {
        Signature.CopyTo(destination);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[8..], Version);
        destination[10] = (byte)kind;
        destination[11] = (byte)BitOperations.Log2((uint)segmentSize);
        BinaryPrimitives.WriteInt32LittleEndian(destination[12..], slotCount);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[(FixedHeaderLength - 4)..], Crc32C.Compute(destination[..(FixedHeaderLength - 4)]));
    }

    /// <summary>Reads the fixed part of a header.</summary>
    /// <param name="source">The first bytes of the file.</param>
    /// <param name="kind">Receives the kind.</param>
    /// <param name="segmentSize">Receives the size of a segment.</param>
    /// <param name="slotCount">Receives the number of slots, 0 for a named container.</param>
    /// <returns>Why the header is refused, or <see cref="StorageFailure.None"/>.</returns>
    public static StorageFailure ReadHeader(ReadOnlySpan<byte> source, out ContainerKind kind, out int segmentSize, out int slotCount)
    {
        kind = default;
        segmentSize = 0;
        slotCount = 0;
        if (source.Length < Signature.Length || !source[..Signature.Length].SequenceEqual(Signature))
        {
            return source.Length < Signature.Length && Signature.StartsWith(source) ? StorageFailure.Truncated : StorageFailure.UnknownFormat;
        }

        if (source.Length < HeaderLength)
        {
            return StorageFailure.Truncated;
        }

        // The version comes before the checksum: a later version may lay out
        // or cover its header otherwise.
        if (BinaryPrimitives.ReadUInt16LittleEndian(source[8..]) != Version)
        {
            return StorageFailure.UnsupportedVersion;
        }

        if (BinaryPrimitives.ReadUInt32LittleEndian(source[(FixedHeaderLength - 4)..]) != Crc32C.Compute(source[..(FixedHeaderLength - 4)]))
        {
            return StorageFailure.Corrupted;
        }

        kind = (ContainerKind)source[10];
        int shift = source[11];
        slotCount = BinaryPrimitives.ReadInt32LittleEndian(source[12..]);
        bool validKind = kind == ContainerKind.Named ? slotCount == 0 : kind == ContainerKind.Indexed && slotCount is >= 1 and <= StorageGroup.MaxSlotCount;
        if (!validKind || shift < BitOperations.Log2(MinSegmentSize) || shift > BitOperations.Log2(MaxSegmentSize))
        {
            return StorageFailure.Corrupted;
        }

        segmentSize = 1 << shift;
        return StorageFailure.None;
    }

    /// <summary>Writes a root.</summary>
    /// <param name="destination"><see cref="RootLength"/> bytes.</param>
    /// <param name="index">Which root, 0 or 1: its checksum covers it, so that a root copied to the other place is refused.</param>
    /// <param name="root">The root.</param>
    public static void WriteRoot(Span<byte> destination, int index, in ContainerRoot root)
    {
        destination[..RootLength].Clear();
        BinaryPrimitives.WriteUInt64LittleEndian(destination, root.Sequence);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[8..], root.Directory.FirstSegment);
        BinaryPrimitives.WriteInt32LittleEndian(destination[12..], root.Directory.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[16..], root.Directory.Checksum);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[(RootLength - 4)..], RootChecksum(destination, index));
    }

    /// <summary>Reads a root.</summary>
    /// <param name="source"><see cref="RootLength"/> bytes.</param>
    /// <param name="index">Which root, 0 or 1.</param>
    /// <param name="root">Receives the root when it is valid.</param>
    /// <returns><see langword="true"/> when the root is valid; <see langword="false"/> when it is blank or fails its checksum.</returns>
    public static bool TryReadRoot(ReadOnlySpan<byte> source, int index, out ContainerRoot root)
    {
        root = default;
        if (BinaryPrimitives.ReadUInt32LittleEndian(source[(RootLength - 4)..]) != RootChecksum(source, index))
        {
            return false;
        }

        int length = BinaryPrimitives.ReadInt32LittleEndian(source[12..]);
        if (length < 0)
        {
            return false;
        }

        root = new ContainerRoot(
            BinaryPrimitives.ReadUInt64LittleEndian(source),
            new SlotEntry(BinaryPrimitives.ReadUInt32LittleEndian(source[8..]), length, BinaryPrimitives.ReadUInt32LittleEndian(source[16..])));
        return root.Sequence > 0;
    }

    /// <summary>Tells whether a root was never written.</summary>
    /// <param name="source"><see cref="RootLength"/> bytes.</param>
    /// <returns><see langword="true"/> when every byte is 0.</returns>
    public static bool IsBlank(ReadOnlySpan<byte> source) => !source[..RootLength].ContainsAnyExcept((byte)0);

    /// <summary>Gets the length of the directory of an indexed container.</summary>
    /// <param name="count">The number of slots that hold a blob.</param>
    /// <returns>The length, in bytes.</returns>
    public static int IndexedDirectoryLength(int count) => 4 + (count * 16);

    /// <summary>Writes the directory of an indexed container: the count, then each slot that holds a blob, by number.</summary>
    /// <param name="entries">The entries, by slot; <see langword="null"/> for an empty slot.</param>
    /// <returns>The directory.</returns>
    public static byte[] WriteIndexedDirectory(SlotEntry?[] entries)
    {
        int count = entries.Count(entry => entry is not null);
        byte[] bytes = new byte[IndexedDirectoryLength(count)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, count);
        int position = 4;
        for (int slot = 0; slot < entries.Length; slot++)
        {
            if (entries[slot] is { } entry)
            {
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(position), slot);
                WriteEntry(bytes.AsSpan(position + 4), entry);
                position += 16;
            }
        }

        return bytes;
    }

    /// <summary>Reads the directory of an indexed container.</summary>
    /// <param name="source">The directory.</param>
    /// <param name="slotCount">The number of slots.</param>
    /// <returns>The entries by slot, or <see langword="null"/> when the directory is malformed.</returns>
    public static SlotEntry?[]? ReadIndexedDirectory(ReadOnlySpan<byte> source, int slotCount)
    {
        if (source.Length < 4)
        {
            return null;
        }

        int count = BinaryPrimitives.ReadInt32LittleEndian(source);
        if (count < 0 || count > slotCount || source.Length != IndexedDirectoryLength(count))
        {
            return null;
        }

        var entries = new SlotEntry?[slotCount];
        int previous = -1;
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> record = source.Slice(4 + (i * 16), 16);
            int slot = BinaryPrimitives.ReadInt32LittleEndian(record);
            if (slot <= previous || slot >= slotCount || ReadEntry(record[4..]) is not { } entry)
            {
                return null;
            }

            entries[slot] = entry;
            previous = slot;
        }

        return entries;
    }

    /// <summary>Writes the directory of a named container: the count, then each name in UTF-8 with its entry, in ordinal order.</summary>
    /// <param name="entries">The entries by name.</param>
    /// <returns>The directory.</returns>
    public static byte[] WriteNamedDirectory(IReadOnlyDictionary<string, SlotEntry> entries)
    {
        string[] names = entries.Keys.Order(StringComparer.Ordinal).ToArray();
        int length = 4;
        foreach (string name in names)
        {
            length += 2 + Encoding.UTF8.GetByteCount(name) + 12;
        }

        byte[] bytes = new byte[length];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, names.Length);
        int position = 4;
        foreach (string name in names)
        {
            int nameLength = Encoding.UTF8.GetBytes(name, bytes.AsSpan(position + 2));
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(position), (ushort)nameLength);
            position += 2 + nameLength;
            WriteEntry(bytes.AsSpan(position), entries[name]);
            position += 12;
        }

        return bytes;
    }

    /// <summary>Reads the directory of a named container.</summary>
    /// <param name="source">The directory.</param>
    /// <returns>The entries by name, or <see langword="null"/> when the directory is malformed.</returns>
    public static Dictionary<string, SlotEntry>? ReadNamedDirectory(ReadOnlySpan<byte> source)
    {
        if (source.Length < 4)
        {
            return null;
        }

        int count = BinaryPrimitives.ReadInt32LittleEndian(source);
        if (count < 0 || count > source.Length / 15)
        {
            return null;
        }

        var entries = new Dictionary<string, SlotEntry>(count, StringComparer.Ordinal);
        var decoder = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        int position = 4;
        string? previous = null;
        for (int i = 0; i < count; i++)
        {
            if (source.Length < position + 2)
            {
                return null;
            }

            int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(source[position..]);
            position += 2;
            if (source.Length < position + nameLength + 12)
            {
                return null;
            }

            string name;
            try
            {
                name = decoder.GetString(source.Slice(position, nameLength));
            }
            catch (DecoderFallbackException)
            {
                return null;
            }

            position += nameLength;
            if (!StorageKey.IsValidName(name) || (previous is not null && string.CompareOrdinal(previous, name) >= 0) || ReadEntry(source.Slice(position, 12)) is not { } entry)
            {
                return null;
            }

            entries.Add(name, entry);
            previous = name;
            position += 12;
        }

        return position == source.Length ? entries : null;
    }

    private static uint RootChecksum(ReadOnlySpan<byte> root, int index) => Crc32C.Compute(root[..(RootLength - 4)], (uint)(index + 1));

    private static void WriteEntry(Span<byte> destination, in SlotEntry entry)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(destination, entry.FirstSegment);
        BinaryPrimitives.WriteInt32LittleEndian(destination[4..], entry.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[8..], entry.Checksum);
    }

    private static SlotEntry? ReadEntry(ReadOnlySpan<byte> source)
    {
        var entry = new SlotEntry(BinaryPrimitives.ReadUInt32LittleEndian(source), BinaryPrimitives.ReadInt32LittleEndian(source[4..]), BinaryPrimitives.ReadUInt32LittleEndian(source[8..]));
        bool empty = entry.Length == 0;
        return entry.Length < 0 || (empty ? entry.FirstSegment != 0 || entry.Checksum != 0 : entry.FirstSegment == 0) ? null : entry;
    }
}

/// <summary>The CRC-32C (Castagnoli) of bytes, with the instructions of the processor when it has them.</summary>
internal static class Crc32C
{
    /// <summary>Computes the CRC-32C of bytes.</summary>
    /// <param name="data">The bytes.</param>
    /// <param name="seed">A value mixed in first, so that the same bytes give another checksum in another place; 0 for the plain CRC-32C.</param>
    /// <returns>The checksum.</returns>
    public static uint Compute(ReadOnlySpan<byte> data, uint seed = 0)
    {
        uint crc = ~0u;
        if (seed != 0)
        {
            crc = BitOperations.Crc32C(crc, seed);
        }

        while (data.Length >= 8)
        {
            crc = BitOperations.Crc32C(crc, BinaryPrimitives.ReadUInt64LittleEndian(data));
            data = data[8..];
        }

        foreach (byte value in data)
        {
            crc = BitOperations.Crc32C(crc, value);
        }

        return ~crc;
    }
}
