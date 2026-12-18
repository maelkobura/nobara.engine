// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;
using Nobara.Voxel;

namespace Nobara.Save;

/// <summary>
/// Records as blobs: serialized with protobuf, then compressed, and back. A
/// read that fails is an exception, so that a blob that cannot be read is
/// never taken for an absent one.
/// </summary>
/// <remarks>Any thread may call it.</remarks>
internal sealed class StoredRecords(SaveCompression compression)
{
    /// <summary>The largest record read, once decompressed, in bytes.</summary>
    public const int MaxRecordSize = 256 << 20;

    private readonly ThreadLocal<(ChunkBuffer Plain, ChunkBuffer Packed)> _scratch = new(static () => (new ChunkBuffer(), new ChunkBuffer()));

    /// <summary>Serializes and compresses a record.</summary>
    /// <param name="record">The record.</param>
    /// <returns>The blob.</returns>
    public byte[] Encode(IMessage record)
    {
        (ChunkBuffer plain, ChunkBuffer packed) = Scratch();
        int size = record.CalculateSize();
        record.WriteTo(plain.GetSpan(Math.Max(1, size))[..size]);
        plain.Advance(size);
        compression.Compress(plain.WrittenSpan, packed);
        return packed.WrittenSpan.ToArray();
    }

    /// <summary>Reads the committed record of a key.</summary>
    /// <typeparam name="T">The record.</typeparam>
    /// <param name="storage">The world.</param>
    /// <param name="key">The key.</param>
    /// <param name="parser">The parser of the record.</param>
    /// <param name="formatVersion">Reads the version of the format from the record.</param>
    /// <returns>The record, or <see langword="null"/> when the key holds none.</returns>
    /// <exception cref="StorageException">Something is stored and cannot be read.</exception>
    public T? Read<T>(IStorageWorld storage, in StorageKey key, MessageParser<T> parser, Func<T, uint> formatVersion)
        where T : class, IMessage<T>
    {
        (ChunkBuffer plain, ChunkBuffer packed) = Scratch();
        StorageRead read = storage.Read(key, packed);
        if (read.Status == StorageReadStatus.Absent) return null;
        StorageFailure failure = read.Failure;
        T? record = null;
        if (read.IsFound)
        {
            failure = compression.TryDecompress(packed.WrittenSpan.Slice(read.Offset, read.Length), plain, MaxRecordSize, out _)
                ? SaveFormat.TryRead(parser, plain.WrittenSpan, formatVersion, out record)
                : StorageFailure.Corrupted;
        }

        return record ?? throw new StorageException(failure, $"The record '{key}' of world '{storage.Name}' cannot be read: {failure}.");
    }

    private (ChunkBuffer Plain, ChunkBuffer Packed) Scratch()
    {
        (ChunkBuffer plain, ChunkBuffer packed) = _scratch.Value;
        plain.Clear();
        packed.Clear();
        return (plain, packed);
    }
}
