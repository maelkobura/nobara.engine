// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.Text;

namespace Nobara.Save.Disk;

/// <summary>An update of the index of one container file, recorded in the journal.</summary>
/// <param name="GroupPath">The logical path of the group whose container is updated.</param>
/// <param name="Kind">The kind of the container.</param>
/// <param name="IsNew">Whether the file still has its temporary name and must be renamed to its final one.</param>
/// <param name="RootIndex">Which root of the container to overwrite, 0 or 1.</param>
/// <param name="Root">The root to write there.</param>
internal readonly record struct JournalEntry(string GroupPath, ContainerKind Kind, bool IsNew, int RootIndex, ContainerRoot Root);

/// <summary>What a journal file holds.</summary>
internal enum JournalState
{
    /// <summary>The file is empty: no commit is pending.</summary>
    Empty,

    /// <summary>The file was torn while it was written: the commit did not happen and the journal is ignored.</summary>
    Incomplete,

    /// <summary>The file is whole: its updates must be applied.</summary>
    Complete,
}

/// <summary>
/// The binary layout of the journal of a world. Every number is little-endian.
/// </summary>
/// <remarks>
/// <para>
/// The journal lists the root that each container of a commit receives. It
/// holds a header (the signature, the version, a reserved field, and the number
/// of entries), the entries, an end marker, and the CRC-32C of everything
/// before it. The commit happens when the whole journal reaches the medium.
/// </para>
/// <para>
/// A journal that ends early, lacks its marker, or fails its checksum was torn
/// before the commit took place, so it is ignored. A whole journal whose content
/// breaks the rules is corrupted, and a journal of another version is refused
/// rather than ignored.
/// </para>
/// </remarks>
internal static class JournalFormat
{
    /// <summary>The version of the format that this code writes and reads.</summary>
    public const ushort Version = 1;

    /// <summary>The length of the header: signature, version, reserved field, count.</summary>
    private const int HeaderLength = 16;

    /// <summary>The length of the end marker and the checksum.</summary>
    private const int TrailerLength = 8;

    /// <summary>The length of an entry without its path.</summary>
    private const int FixedEntryLength = 6 + 20;

    /// <summary>The flag of an entry whose file still has its temporary name.</summary>
    private const byte NewFileFlag = 1;

    /// <summary>Gets the signature: a byte above ASCII, <c>NBJ</c>, then the bytes that a text transfer would alter.</summary>
    public static ReadOnlySpan<byte> Signature => [0x89, (byte)'N', (byte)'B', (byte)'J', 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Gets the end marker, <c>END</c> and a line feed.</summary>
    private static ReadOnlySpan<byte> EndMarker => [(byte)'E', (byte)'N', (byte)'D', 0x0A];

    /// <summary>Writes a journal.</summary>
    /// <param name="entries">The updates, at most one per group.</param>
    /// <returns>The whole file.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="entries"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">An entry is not valid, or two entries name the same group.</exception>
    public static byte[] Write(IReadOnlyList<JournalEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var paths = new HashSet<string>(StringComparer.Ordinal);
        int length = HeaderLength + TrailerLength;
        foreach (JournalEntry entry in entries)
        {
            if (!IsValid(entry))
            {
                throw new ArgumentException($"The journal entry of '{entry.GroupPath}' is not valid.", nameof(entries));
            }

            if (!paths.Add(entry.GroupPath))
            {
                throw new ArgumentException($"The group '{entry.GroupPath}' appears twice in the journal.", nameof(entries));
            }

            length += FixedEntryLength + Encoding.UTF8.GetByteCount(entry.GroupPath);
        }

        byte[] bytes = new byte[length];
        Span<byte> span = bytes;
        Signature.CopyTo(span);
        BinaryPrimitives.WriteUInt16LittleEndian(span[8..], Version);
        BinaryPrimitives.WriteInt32LittleEndian(span[12..], entries.Count);
        int position = HeaderLength;
        foreach (JournalEntry entry in entries)
        {
            span[position] = (byte)entry.Kind;
            span[position + 1] = entry.IsNew ? NewFileFlag : (byte)0;
            span[position + 2] = (byte)entry.RootIndex;
            int pathLength = Encoding.UTF8.GetBytes(entry.GroupPath, span[(position + 6)..]);
            BinaryPrimitives.WriteUInt16LittleEndian(span[(position + 4)..], (ushort)pathLength);
            position += 6 + pathLength;
            BinaryPrimitives.WriteUInt64LittleEndian(span[position..], entry.Root.Sequence);
            BinaryPrimitives.WriteUInt32LittleEndian(span[(position + 8)..], entry.Root.Directory.FirstSegment);
            BinaryPrimitives.WriteInt32LittleEndian(span[(position + 12)..], entry.Root.Directory.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(span[(position + 16)..], entry.Root.Directory.Checksum);
            position += 20;
        }

        EndMarker.CopyTo(span[position..]);
        position += EndMarker.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(span[position..], Crc32C.Compute(span[..position]));
        return bytes;
    }

    /// <summary>Reads a journal.</summary>
    /// <param name="source">The whole file.</param>
    /// <param name="state">Receives what the file holds, when it is not refused.</param>
    /// <param name="entries">Receives the updates of a complete journal, or an empty array.</param>
    /// <returns>
    /// <see cref="StorageFailure.UnknownFormat"/> for a file that is not a journal,
    /// <see cref="StorageFailure.UnsupportedVersion"/> for a journal of another version,
    /// <see cref="StorageFailure.Corrupted"/> for a whole journal with invalid content,
    /// or <see cref="StorageFailure.None"/>.
    /// </returns>
    public static StorageFailure Read(ReadOnlySpan<byte> source, out JournalState state, out JournalEntry[] entries)
    {
        state = JournalState.Incomplete;
        entries = [];
        if (source.IsEmpty)
        {
            state = JournalState.Empty;
            return StorageFailure.None;
        }

        // A torn write may leave zeros where the signature goes, or only its
        // first bytes; anything else is another file.
        ReadOnlySpan<byte> head = source[..Math.Min(Signature.Length, source.Length)];
        bool zeros = !head.ContainsAnyExcept((byte)0);
        if (!zeros && !Signature.StartsWith(head))
        {
            return StorageFailure.UnknownFormat;
        }

        if (zeros || source.Length < Signature.Length + 2)
        {
            return StorageFailure.None;
        }

        // The version comes before the checksum: a journal of another version
        // must never be ignored as torn.
        if (BinaryPrimitives.ReadUInt16LittleEndian(source[8..]) != Version)
        {
            return StorageFailure.UnsupportedVersion;
        }

        if (source.Length < HeaderLength + TrailerLength
            || !source[^TrailerLength..^4].SequenceEqual(EndMarker)
            || BinaryPrimitives.ReadUInt32LittleEndian(source[^4..]) != Crc32C.Compute(source[..^4]))
        {
            return StorageFailure.None;
        }

        // From here the checksum holds: the journal was written whole, so
        // content that does not add up is damage, never a torn write, and
        // ignoring it would drop a committed batch.
        int end = source.Length - TrailerLength;
        int count = BinaryPrimitives.ReadInt32LittleEndian(source[12..]);
        if (source[10] != 0 || source[11] != 0 || count < 0)
        {
            return StorageFailure.Corrupted;
        }

        if (count > (end - HeaderLength) / FixedEntryLength)
        {
            return StorageFailure.Corrupted;
        }

        var result = new JournalEntry[count];
        var paths = new HashSet<string>(count, StringComparer.Ordinal);
        var decoder = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        int position = HeaderLength;
        for (int i = 0; i < count; i++)
        {
            if (end - position < FixedEntryLength)
            {
                return StorageFailure.Corrupted;
            }

            ReadOnlySpan<byte> fixedPart = source.Slice(position, 6);
            int pathLength = BinaryPrimitives.ReadUInt16LittleEndian(fixedPart[4..]);
            if (end - position < FixedEntryLength + pathLength)
            {
                return StorageFailure.Corrupted;
            }

            string path;
            try
            {
                path = decoder.GetString(source.Slice(position + 6, pathLength));
            }
            catch (DecoderFallbackException)
            {
                return StorageFailure.Corrupted;
            }

            position += 6 + pathLength;
            ReadOnlySpan<byte> root = source.Slice(position, 20);
            position += 20;
            byte flags = fixedPart[1];
            var entry = new JournalEntry(
                path,
                (ContainerKind)fixedPart[0],
                (flags & NewFileFlag) != 0,
                fixedPart[2],
                new ContainerRoot(
                    BinaryPrimitives.ReadUInt64LittleEndian(root),
                    new SlotEntry(BinaryPrimitives.ReadUInt32LittleEndian(root[8..]), BinaryPrimitives.ReadInt32LittleEndian(root[12..]), BinaryPrimitives.ReadUInt32LittleEndian(root[16..]))));
            if ((flags & ~NewFileFlag) != 0 || fixedPart[3] != 0 || !IsValid(entry) || !paths.Add(path))
            {
                return StorageFailure.Corrupted;
            }

            result[i] = entry;
        }

        if (position != end)
        {
            return StorageFailure.Corrupted;
        }

        state = JournalState.Complete;
        entries = result;
        return StorageFailure.None;
    }

    private static bool IsValid(in JournalEntry entry) =>
        entry.Kind is ContainerKind.Indexed or ContainerKind.Named
        && entry.RootIndex is 0 or 1
        && StorageGroup.IsValidPath(entry.GroupPath)
        && Encoding.UTF8.GetByteCount(entry.GroupPath) <= ushort.MaxValue
        && entry.Root.Sequence != 0
        && entry.Root.Directory.Length > 0
        && entry.Root.Directory.FirstSegment != 0;
}
