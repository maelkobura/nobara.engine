// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;

namespace Nobara.Save;

/// <summary>
/// The version of the records of the save format, and the checks of a record
/// read from a backend. Records are the messages of <c>Nobara.Save.Records</c>;
/// each one starts with the version of the format it was written with.
/// </summary>
public static class SaveFormat
{
    /// <summary>The version of the format that this version of the module writes, and the newest it reads.</summary>
    public const uint Version = 1;

    /// <summary>
    /// Reads a record from the bytes of a blob, once decompressed, and checks
    /// the version of its format.
    /// </summary>
    /// <typeparam name="T">The record.</typeparam>
    /// <param name="parser">The parser of the record, such as <c>WorldRecord.Parser</c>.</param>
    /// <param name="bytes">The bytes.</param>
    /// <param name="formatVersion">Reads the version of the format from the record.</param>
    /// <param name="record">The record, or <see langword="null"/>.</param>
    /// <returns><see cref="StorageFailure.None"/>, or why the record is refused: <see cref="StorageFailure.Corrupted"/> when the bytes are not a record or the record has no version, <see cref="StorageFailure.UnsupportedVersion"/> when its version is newer than <see cref="Version"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="formatVersion"/> is <see langword="null"/>.</exception>
    public static StorageFailure TryRead<T>(MessageParser<T> parser, ReadOnlySpan<byte> bytes, Func<T, uint> formatVersion, out T? record)
        where T : IMessage<T>
    {
        ArgumentNullException.ThrowIfNull(parser);
        ArgumentNullException.ThrowIfNull(formatVersion);
        record = default;
        T parsed;
        try
        {
            parsed = parser.ParseFrom(bytes);
        }
        catch (InvalidProtocolBufferException)
        {
            return StorageFailure.Corrupted;
        }

        uint version = formatVersion(parsed);
        if (version == 0) return StorageFailure.Corrupted;
        if (version > Version) return StorageFailure.UnsupportedVersion;
        record = parsed;
        return StorageFailure.None;
    }
}
