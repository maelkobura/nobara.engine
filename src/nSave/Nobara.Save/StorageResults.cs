// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Save;

/// <summary>Why an operation of the storage contract fails.</summary>
public enum StorageFailure
{
    /// <summary>No failure.</summary>
    None,

    /// <summary>The medium has no room left for the data. The committed data is intact.</summary>
    OutOfSpace,

    /// <summary>A blob is larger than <see cref="StorageLimits.MaxBlobSize"/>. The committed data is intact.</summary>
    BlobTooLarge,

    /// <summary>The medium refuses access to the world, such as a read-only folder.</summary>
    AccessDenied,

    /// <summary>The world named does not exist.</summary>
    WorldNotFound,

    /// <summary>A world of that name exists already.</summary>
    WorldExists,

    /// <summary>The world is open already, here or by another user, and is opened by one user at a time.</summary>
    WorldLocked,

    /// <summary>The name of the world is not valid for this backend.</summary>
    InvalidWorldName,

    /// <summary>A key names a group with another kind, or another slot count, than the group stored at its path.</summary>
    GroupMismatch,

    /// <summary>The stored data ends before it should: part of it was lost.</summary>
    Truncated,

    /// <summary>The stored data does not match its checksum, or is malformed.</summary>
    Corrupted,

    /// <summary>The stored data is not in a format this backend knows.</summary>
    UnknownFormat,

    /// <summary>The stored data is in a later version of the format than this backend reads.</summary>
    UnsupportedVersion,

    /// <summary>Another failure of the medium; the message says which.</summary>
    IOError,
}

/// <summary>An operation of the storage contract failed, for <see cref="Reason"/>.</summary>
public sealed class StorageException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="StorageException"/> class.</summary>
    /// <param name="reason">Why the operation failed.</param>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The exception of the medium, if any.</param>
    public StorageException(StorageFailure reason, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Reason = reason;
    }

    /// <summary>Gets why the operation failed.</summary>
    public StorageFailure Reason { get; }
}

/// <summary>What a read found for a key.</summary>
public enum StorageReadStatus
{
    /// <summary>The key holds a blob, written to the destination.</summary>
    Found,

    /// <summary>The key holds no blob. Only this status means that nothing is stored.</summary>
    Absent,

    /// <summary>
    /// The read failed, for <see cref="StorageRead.Failure"/>: something may be
    /// stored, and must never be taken for absent, so that a later commit does
    /// not overwrite it with new data.
    /// </summary>
    Failed,
}

/// <summary>The result of reading one key.</summary>
/// <remarks>
/// A found blob is written to the destination of the read, at
/// <see cref="Offset"/> bytes after where the read started writing.
/// </remarks>
public readonly record struct StorageRead
{
    /// <summary>Gets what the read found.</summary>
    public StorageReadStatus Status { get; init; }

    /// <summary>Gets why the read failed, or <see cref="StorageFailure.None"/>.</summary>
    public StorageFailure Failure { get; init; }

    /// <summary>Gets where the blob starts in what the read wrote to the destination; 0 unless found.</summary>
    public int Offset { get; init; }

    /// <summary>Gets the length of the blob, in bytes; 0 unless found.</summary>
    public int Length { get; init; }

    /// <summary>Gets whether the key holds a blob.</summary>
    public bool IsFound => Status == StorageReadStatus.Found;

    /// <summary>Gets the result of a key that holds no blob.</summary>
    public static StorageRead Absent => new() { Status = StorageReadStatus.Absent };

    /// <summary>Creates the result of a key that holds a blob.</summary>
    /// <param name="offset">Where the blob starts in what the read wrote.</param>
    /// <param name="length">The length of the blob.</param>
    /// <returns>The result.</returns>
    public static StorageRead Found(int offset, int length) => new() { Status = StorageReadStatus.Found, Offset = offset, Length = length };

    /// <summary>Creates the result of a failed read.</summary>
    /// <param name="failure">Why it failed.</param>
    /// <returns>The result.</returns>
    public static StorageRead Failed(StorageFailure failure) => new() { Status = StorageReadStatus.Failed, Failure = failure };
}

/// <summary>The limits that a backend announces for a world.</summary>
/// <param name="MaxBlobSize">The largest blob, in bytes.</param>
/// <param name="AvailableSpace">The room left on the medium, in bytes, or <see langword="null"/> when the backend cannot tell.</param>
public readonly record struct StorageLimits(long MaxBlobSize, long? AvailableSpace);
