// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;

namespace Nobara.Save;

/// <summary>
/// A storage backend: where worlds are kept, behind the storage contract of
/// nSave. The contract knows only keys, blobs, and commits: no chunk, no
/// player, and no file.
/// </summary>
/// <remarks>
/// <para>
/// Every backend guarantees that a commit is atomic whatever the size of the
/// batch, that a world reopened after a crash is the one of the last
/// committed batch, and that a world is open for one user at a time. When the
/// medium commits only small updates at once, the backend builds atomicity on
/// top of it.
/// </para>
/// <para>
/// Calls block until the medium answers: make them from background jobs,
/// never from a loop thread. Any thread may call a backend and its worlds;
/// see <see cref="IStorageBatch"/> for batches.
/// </para>
/// </remarks>
public interface IStorageBackend
{
    /// <summary>Gets the name of the backend, which <c>save.backend</c> uses, such as <c>disk</c>.</summary>
    string Name { get; }

    /// <summary>Lists the names of the worlds.</summary>
    /// <returns>The names, in no particular order.</returns>
    /// <exception cref="StorageException">The medium cannot be read.</exception>
    IReadOnlyList<string> ListWorlds();

    /// <summary>Tells whether a world exists.</summary>
    /// <param name="name">The name of the world.</param>
    /// <returns><see langword="true"/> when it exists.</returns>
    /// <exception cref="StorageException">The name is not valid, or the medium cannot be read.</exception>
    bool WorldExists(string name);

    /// <summary>Creates an empty world and opens it.</summary>
    /// <param name="name">The name of the world.</param>
    /// <returns>The world, open; dispose it to close it.</returns>
    /// <exception cref="StorageException">The name is not valid (<see cref="StorageFailure.InvalidWorldName"/>), a world has that name (<see cref="StorageFailure.WorldExists"/>), or the medium fails.</exception>
    IStorageWorld CreateWorld(string name);

    /// <summary>
    /// Opens a world, for this caller only, after recovering it from a crash
    /// when needed: what it holds is the last committed batch.
    /// </summary>
    /// <param name="name">The name of the world.</param>
    /// <returns>The world, open; dispose it to close it.</returns>
    /// <exception cref="StorageException">The world does not exist (<see cref="StorageFailure.WorldNotFound"/>), is open already (<see cref="StorageFailure.WorldLocked"/>), cannot be read, or is in an unknown format.</exception>
    IStorageWorld OpenWorld(string name);

    /// <summary>Deletes a world and everything it holds.</summary>
    /// <param name="name">The name of the world.</param>
    /// <exception cref="StorageException">The world does not exist, is open (<see cref="StorageFailure.WorldLocked"/>), or the medium fails.</exception>
    void DeleteWorld(string name);
}

/// <summary>
/// A world open in a backend: committed blobs to read, and batches that
/// write new ones. Dispose it to close it; its open batches are abandoned.
/// </summary>
/// <remarks>
/// Reads of committed data may run on several threads at once, along with
/// batches. A read writes each blob it finds to a destination buffer, so
/// that reading a blob allocates nothing once the buffer has grown.
/// </remarks>
public interface IStorageWorld : IDisposable
{
    /// <summary>Gets the name of the world.</summary>
    string Name { get; }

    /// <summary>Gets the limits of the backend for this world, measured now.</summary>
    StorageLimits Limits { get; }

    /// <summary>Reads the committed blob of a key.</summary>
    /// <param name="key">The key.</param>
    /// <param name="destination">Receives the blob when it is found.</param>
    /// <returns>What the read found; a failure is reported, not thrown.</returns>
    /// <exception cref="ObjectDisposedException">The world is closed.</exception>
    StorageRead Read(in StorageKey key, IBufferWriter<byte> destination);

    /// <summary>
    /// Reads the committed blobs of several keys in one request, which a
    /// backend may group by group, or send at once to a remote medium.
    /// </summary>
    /// <param name="keys">The keys.</param>
    /// <param name="results">Receives what was found for each key, in the same order; as long as <paramref name="keys"/>.</param>
    /// <param name="destination">Receives the blobs found, one after another.</param>
    /// <exception cref="ArgumentException"><paramref name="results"/> is shorter than <paramref name="keys"/>.</exception>
    /// <exception cref="ObjectDisposedException">The world is closed.</exception>
    void Read(ReadOnlySpan<StorageKey> keys, Span<StorageRead> results, IBufferWriter<byte> destination);

    /// <summary>Lists the groups that hold at least one committed blob.</summary>
    /// <returns>The groups, in no particular order.</returns>
    /// <exception cref="StorageException">The medium fails.</exception>
    IReadOnlyList<StorageGroup> ListGroups();

    /// <summary>Lists the keys of a group that hold a committed blob.</summary>
    /// <param name="group">The group.</param>
    /// <returns>The keys, by slot number or by name in ordinal order.</returns>
    /// <exception cref="StorageException">The group is stored with another kind (<see cref="StorageFailure.GroupMismatch"/>), or the medium fails.</exception>
    IReadOnlyList<StorageKey> ListSlots(StorageGroup group);

    /// <summary>
    /// Opens a batch: writes and deletions that stay outside the committed
    /// data until the batch is committed. Several batches may be open; they
    /// are committed in the order in which they were opened.
    /// </summary>
    /// <returns>The batch.</returns>
    /// <exception cref="ObjectDisposedException">The world is closed.</exception>
    IStorageBatch OpenBatch();
}

/// <summary>
/// A batch of writes and deletions, kept apart from the committed data until
/// <see cref="Commit"/> makes them all committed at once. A batch never
/// committed is thrown away, by <see cref="Abandon"/>, by
/// <see cref="IDisposable.Dispose"/>, or by a crash.
/// </summary>
/// <remarks>
/// One thread at a time uses a batch. The blobs are written as they come, so
/// that the commit itself is short; reading a key through the batch finds
/// what the batch wrote or deleted, then the committed data.
/// <para>
/// A batch that fails takes no more writes, cannot be committed, and no longer
/// holds back the batches opened after it. What it wrote can still be read
/// until it is abandoned or disposed, so that the caller can write it again
/// in another batch: a full medium costs nothing that was written before.
/// </para>
/// </remarks>
public interface IStorageBatch : IDisposable
{
    /// <summary>Gets whether the batch is still open: neither committed, abandoned, nor failed.</summary>
    bool IsOpen { get; }

    /// <summary>Gets why the batch failed, or <see cref="StorageFailure.None"/>.</summary>
    StorageFailure Failure { get; }

    /// <summary>Writes a blob to a key, replacing what the batch held for it.</summary>
    /// <param name="key">The key.</param>
    /// <param name="blob">The blob, copied before the call returns; it may be empty.</param>
    /// <exception cref="StorageException">The blob is too large, the medium is full, or fails: the batch fails, and the committed data is intact.</exception>
    /// <exception cref="InvalidOperationException">The batch is not open.</exception>
    void Write(in StorageKey key, ReadOnlySpan<byte> blob);

    /// <summary>Deletes the blob of a key; deleting an absent key does nothing.</summary>
    /// <param name="key">The key.</param>
    /// <exception cref="StorageException">The key names a group stored with another kind: the batch fails.</exception>
    /// <exception cref="InvalidOperationException">The batch is not open.</exception>
    void Delete(in StorageKey key);

    /// <summary>Reads a key as the batch sees it: what it wrote or deleted, otherwise the committed blob.</summary>
    /// <param name="key">The key.</param>
    /// <param name="destination">Receives the blob when it is found.</param>
    /// <returns>What the read found.</returns>
    /// <exception cref="InvalidOperationException">The batch is committed or abandoned.</exception>
    StorageRead Read(in StorageKey key, IBufferWriter<byte> destination);

    /// <summary>Makes every write and deletion of the batch committed, at once.</summary>
    /// <exception cref="StorageException">The medium fails: the batch fails. The committed data stays as it was, unless the backend cannot tell whether the commit reached the medium, which the message then says.</exception>
    /// <exception cref="InvalidOperationException">The batch is not open, or a batch opened before it is still open.</exception>
    void Commit();

    /// <summary>Throws away every write and deletion of the batch, open or failed; does nothing once it is committed or abandoned.</summary>
    void Abandon();
}
