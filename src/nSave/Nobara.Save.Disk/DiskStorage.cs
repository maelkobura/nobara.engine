// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;
using Microsoft.Win32.SafeHandles;
using Nobara.Core;

[assembly: ModuleEntry(typeof(Nobara.Save.Disk.DiskModule))]

namespace Nobara.Save.Disk;

/// <summary>
/// The module of the file system backend: it registers the backend
/// <c>disk</c> with nSave, which keeps each world in a folder of the
/// <c>worlds</c> folder of the engine paths.
/// </summary>
public sealed class DiskModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.save.disk";

    /// <inheritdoc/>
    public void Initialize(ModuleContext context) =>
        context.Resolve<IStorageBackends>().Register(context, new DiskStorageBackend(context.Paths.Worlds));
}

/// <summary>The points of a commit after which a test can stop it, as a crash would.</summary>
internal enum CommitStep
{
    /// <summary>A file has its new blobs and its new directory flushed to the medium (step 1).</summary>
    FilePrepared,

    /// <summary>The journal is written, not yet flushed (step 2).</summary>
    JournalWritten,

    /// <summary>The journal is flushed: the batch is committed (end of step 2).</summary>
    JournalFlushed,

    /// <summary>A new file has its final name, and its folder is flushed (step 3).</summary>
    FileRenamed,

    /// <summary>A file has its new root written and flushed (step 3).</summary>
    RootWritten,

    /// <summary>The journal is emptied, not yet flushed (step 4).</summary>
    JournalEmptied,

    /// <summary>The empty journal is flushed (end of step 4).</summary>
    JournalCleared,
}

/// <summary>How the disk backend lays out its files: for the tests and the measurements, which compare layouts.</summary>
internal sealed record DiskStorageOptions
{
    /// <summary>
    /// Gets the size of a segment of a new container, a power of two from 512
    /// bytes to 64 KiB. A blob takes whole segments, and a compressed chunk
    /// takes about 2 KiB: segments of 1 KiB lose a quarter as much room as
    /// segments of 4 KiB, and read as fast.
    /// </summary>
    public int SegmentSize { get; init; } = 1024;

    /// <summary>Gets the number of segments by which a container grows at least.</summary>
    public int GrowthSegments { get; init; } = 16;

    /// <summary>Gets the largest blob.</summary>
    public long MaxBlobSize { get; init; } = 64L << 20;

    /// <summary>
    /// Gets an action run after each step of a commit. A test makes it throw:
    /// an exception that is not a <see cref="StorageException"/> stops the
    /// commit where it is, with nothing undone, as a crash would; a
    /// <see cref="StorageException"/> is a failing medium.
    /// </summary>
    public Action<CommitStep>? AfterStep { get; init; }
}

/// <summary>
/// The file system backend. A world is a folder; a named group is a
/// container file <c>.nbw</c>, an indexed group a container file <c>.nbr</c>,
/// at the path of the group within the folder.
/// </summary>
internal sealed class DiskStorageBackend(string root, DiskStorageOptions? options = null) : IStorageBackend
{
    /// <summary>The extension of a named container.</summary>
    public const string NamedExtension = ".nbw";

    /// <summary>The extension of an indexed container.</summary>
    public const string IndexedExtension = ".nbr";

    /// <summary>The extension that a new container has until the commit that first publishes it.</summary>
    public const string TemporaryExtension = ".tmp";

    /// <summary>The name of the journal in the folder of a world.</summary>
    public const string JournalFileName = "journal.nbj";

    private readonly HashSet<string> _open = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets the folder of the worlds.</summary>
    public string Root { get; } = root;

    /// <summary>Gets the layout of the files.</summary>
    public DiskStorageOptions Options { get; } = options ?? new DiskStorageOptions();

    /// <inheritdoc/>
    public string Name => "disk";

    /// <summary>Gets the extension of the container of a kind.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>The extension, with its dot.</returns>
    public static string Extension(ContainerKind kind) => kind == ContainerKind.Indexed ? IndexedExtension : NamedExtension;

    /// <inheritdoc/>
    public IReadOnlyList<string> ListWorlds() => StorageErrors.Run(Root, () =>
        System.IO.Directory.Exists(Root)
            ? System.IO.Directory.EnumerateDirectories(Root).Select(Path.GetFileName).Where(WorldNames.IsValid).Select(name => name!).ToArray()
            : []);

    /// <inheritdoc/>
    public bool WorldExists(string name)
    {
        WorldNames.Check(name);
        return Find(name) is not null;
    }

    /// <inheritdoc/>
    public IStorageWorld CreateWorld(string name)
    {
        WorldNames.Check(name);
        lock (_open)
        {
            if (Find(name) is not null)
            {
                throw new StorageException(StorageFailure.WorldExists, $"World '{name}' exists already.");
            }

            string folder = Path.Combine(Root, name);
            FileSystemSync.CreateFolder(folder);
            DiskWorld world;
            try
            {
                world = DiskWorld.Open(this, name, folder);
            }
            catch (StorageException)
            {
                // A world that could not start leaves no folder behind, so
                // that creating it again does not find it existing.
                try
                {
                    System.IO.Directory.Delete(folder, recursive: true);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // The first failure is the one to report.
                }

                throw;
            }

            _open.Add(name);
            return world;
        }
    }

    /// <inheritdoc/>
    public IStorageWorld OpenWorld(string name)
    {
        WorldNames.Check(name);
        lock (_open)
        {
            string folder = Find(name) ?? throw new StorageException(StorageFailure.WorldNotFound, $"World '{name}' does not exist.");
            if (_open.Contains(name))
            {
                throw new StorageException(StorageFailure.WorldLocked, $"World '{name}' is open already.");
            }

            DiskWorld world = DiskWorld.Open(this, Path.GetFileName(folder), folder);
            _open.Add(name);
            return world;
        }
    }

    /// <inheritdoc/>
    public void DeleteWorld(string name)
    {
        WorldNames.Check(name);
        lock (_open)
        {
            string folder = Find(name) ?? throw new StorageException(StorageFailure.WorldNotFound, $"World '{name}' does not exist.");
            if (_open.Contains(name))
            {
                throw new StorageException(StorageFailure.WorldLocked, $"World '{name}' is open.");
            }

            // Taking the lock refuses a world that another process has open;
            // it is released just before the folder goes.
            SessionLock.Acquire(folder, name).Dispose();
            StorageErrors.Run(folder, () => System.IO.Directory.Delete(folder, recursive: true));
        }
    }

    /// <summary>Marks a world closed.</summary>
    /// <param name="name">The name of the world.</param>
    public void Release(string name)
    {
        lock (_open)
        {
            _open.Remove(name);
        }
    }

    /// <summary>Finds the folder of a world, whatever the case of its name on the file system.</summary>
    private string? Find(string name) => StorageErrors.Run(Root, () =>
        System.IO.Directory.Exists(Root)
            ? System.IO.Directory.EnumerateDirectories(Root).FirstOrDefault(folder => string.Equals(Path.GetFileName(folder), name, StringComparison.OrdinalIgnoreCase))
            : null);
}

/// <summary>A container that a world has open, with the group it holds.</summary>
/// <param name="group">The group.</param>
/// <param name="file">The container.</param>
/// <param name="isNew">Whether the file still has its temporary name, before the commit that first publishes it.</param>
internal sealed class OpenFile(StorageGroup group, ContainerFile file, bool isNew)
{
    /// <summary>Gets the group.</summary>
    public StorageGroup Group { get; } = group;

    /// <summary>Gets the container.</summary>
    public ContainerFile File { get; } = file;

    /// <summary>Gets or sets whether the file still has its temporary name.</summary>
    public bool IsNew { get; set; } = isNew;
}

/// <summary>
/// A world open in the disk backend: its folder, its session lock, its
/// journal, and the containers opened so far.
/// </summary>
/// <remarks>
/// <para>
/// A commit that touches several files, or creates one, goes through the
/// journal, in four steps: each file has its new blobs and its new directory
/// flushed; the journal records the root that each file will take, and is
/// flushed, which commits the batch; each file has its root written (a new
/// file takes its final name first); the journal is emptied. Opening the
/// world replays a complete journal and ignores an incomplete one, so the
/// world is always the one of the last commit. A commit that touches one
/// existing file needs no journal: a container publishes atomically by itself.
/// </para>
/// <para>
/// A new container is created under a temporary name, and takes its final
/// name only when a commit publishes it: a file that no commit published is
/// deleted when the world is opened next.
/// </para>
/// </remarks>
internal sealed class DiskWorld : IStorageWorld
{
    private const int MaxAbsentGroups = 16_384;

    private readonly DiskStorageBackend _backend;
    private readonly SessionLock _lock;
    private readonly SafeFileHandle _journal;
    private readonly Lock _gate = new();
    private readonly ReaderWriterLockSlim _visible = new(LockRecursionPolicy.NoRecursion);
    private readonly Dictionary<string, OpenFile> _files = new(StringComparer.Ordinal);
    private readonly List<DiskBatch> _batches = [];

    // The groups that have no file: the world is locked, so only this object creates one.
    private readonly HashSet<string> _absent = new(StringComparer.Ordinal);
    private readonly Lock _commit = new();
    private string? _broken;
    private bool _closed;

    private DiskWorld(DiskStorageBackend backend, string name, string folder, SessionLock sessionLock, SafeFileHandle journal)
    {
        _backend = backend;
        Name = name;
        Folder = folder;
        _lock = sessionLock;
        _journal = journal;
    }

    /// <inheritdoc/>
    public string Name { get; }

    /// <summary>Gets the folder of the world.</summary>
    public string Folder { get; }

    /// <summary>Gets the path of the journal.</summary>
    public string JournalPath => Path.Combine(Folder, DiskStorageBackend.JournalFileName);

    /// <summary>Gets the layout of the files.</summary>
    public DiskStorageOptions Options => _backend.Options;

    /// <inheritdoc/>
    public StorageLimits Limits
    {
        get
        {
            long? available;
            try
            {
                available = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(Folder))!).AvailableFreeSpace;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                available = null;
            }

            return new StorageLimits(Options.MaxBlobSize, available);
        }
    }

    /// <summary>
    /// Opens the world in a folder: takes its session lock, creates its
    /// journal if it has none, replays the journal when it is complete, then
    /// deletes the containers that no commit published.
    /// </summary>
    /// <param name="backend">The backend.</param>
    /// <param name="name">The name of the world.</param>
    /// <param name="folder">Its folder, which exists.</param>
    /// <returns>The world.</returns>
    /// <exception cref="StorageException">The world is open elsewhere, or its journal or a file it names cannot be read.</exception>
    public static DiskWorld Open(DiskStorageBackend backend, string name, string folder)
    {
        SessionLock sessionLock = SessionLock.Acquire(folder, name);
        SafeFileHandle? journal = null;
        try
        {
            string path = Path.Combine(folder, DiskStorageBackend.JournalFileName);
            bool existed = File.Exists(path);
            journal = StorageErrors.Run(path, () => File.OpenHandle(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
            if (!existed)
            {
                FileSystemSync.FlushFolder(folder);
            }

            Recover(folder, path, journal);
            return new DiskWorld(backend, name, folder, sessionLock, journal);
        }
        catch
        {
            journal?.Dispose();
            sessionLock.Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    public StorageRead Read(in StorageKey key, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        CheckOpen();
        return ReadCommitted(key, destination, 0);
    }

    /// <inheritdoc/>
    public void Read(ReadOnlySpan<StorageKey> keys, Span<StorageRead> results, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (results.Length < keys.Length)
        {
            throw new ArgumentException("There are fewer results than keys.", nameof(results));
        }

        CheckOpen();
        int offset = 0;
        for (int i = 0; i < keys.Length; i++)
        {
            results[i] = ReadCommitted(keys[i], destination, offset);
            offset += results[i].Length;
        }
    }

    /// <inheritdoc/>
    public IReadOnlyList<StorageGroup> ListGroups()
    {
        CheckUsable();
        var groups = new List<StorageGroup>();
        string[] files = StorageErrors.Run(Folder, () => System.IO.Directory.GetFiles(Folder, "*.nb?", SearchOption.AllDirectories));
        foreach (string path in files)
        {
            string extension = Path.GetExtension(path);
            if (extension is not (DiskStorageBackend.NamedExtension or DiskStorageBackend.IndexedExtension))
            {
                continue;
            }

            string relative = Path.GetRelativePath(Folder, path);
            string groupPath = relative[..^extension.Length].Replace(Path.DirectorySeparatorChar, '/');
            if (!StorageGroup.IsValidPath(groupPath))
            {
                continue;
            }

            ContainerFile file = OpenExisting(groupPath, path).File;
            _visible.EnterReadLock();
            try
            {
                if (file.Count > 0)
                {
                    groups.Add(file.Kind == ContainerKind.Indexed ? StorageGroup.Indexed(groupPath, file.SlotCount) : StorageGroup.Named(groupPath));
                }
            }
            finally
            {
                _visible.ExitReadLock();
            }
        }

        return groups;
    }

    /// <inheritdoc/>
    public IReadOnlyList<StorageKey> ListSlots(StorageGroup group)
    {
        CheckOpen();
        (OpenFile? file, StorageFailure failure) = Find(group, create: false);
        if (failure != StorageFailure.None)
        {
            throw new StorageException(failure, failure == StorageFailure.GroupMismatch ? $"Group '{group}' is stored with another kind." : $"Group '{group}' cannot be listed: {failure}.");
        }

        if (file is null)
        {
            return [];
        }

        int[] indices;
        string[] names;
        _visible.EnterReadLock();
        try
        {
            (indices, names) = file.File.ListSlots();
        }
        finally
        {
            _visible.ExitReadLock();
        }

        return group.IsIndexed ? indices.Select(index => StorageKey.Indexed(group, index)).ToArray() : names.Select(name => StorageKey.Named(group, name)).ToArray();
    }

    /// <inheritdoc/>
    public IStorageBatch OpenBatch()
    {
        lock (_gate)
        {
            CheckUsable();
            var batch = new DiskBatch(this);
            _batches.Add(batch);
            return batch;
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        DiskBatch[] batches;
        lock (_gate)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            batches = _batches.ToArray();
        }

        foreach (DiskBatch batch in batches)
        {
            batch.Abandon();
        }

        // Nothing is written here: a new container left with its temporary
        // name is deleted when the world is opened next, as after a crash.
        lock (_commit)
        {
            lock (_gate)
            {
                foreach (OpenFile file in _files.Values)
                {
                    file.File.Dispose();
                }

                _files.Clear();
            }

            _journal.Dispose();
            _lock.Dispose();
        }

        _backend.Release(Name);
    }

    /// <summary>Reads the committed blob of a key.</summary>
    public StorageRead ReadCommitted(in StorageKey key, IBufferWriter<byte> destination, int offset)
    {
        (OpenFile? file, StorageFailure failure) = Find(key.Group, create: false);
        if (failure != StorageFailure.None)
        {
            return StorageRead.Failed(failure);
        }

        if (file is null)
        {
            return StorageRead.Absent;
        }

        _visible.EnterReadLock();
        try
        {
            return file.File.Read(key.Index, key.Name, destination, offset);
        }
        finally
        {
            _visible.ExitReadLock();
        }
    }

    /// <summary>
    /// Finds the container of a group, opening it, or creating it under its
    /// temporary name when asked. A group stored with another kind, or
    /// another slot count, is a mismatch; a container that cannot be opened,
    /// or a world that failed after a commit, is a failure.
    /// </summary>
    public (OpenFile? File, StorageFailure Failure) Find(in StorageGroup group, bool create)
    {
        lock (_gate)
        {
            CheckOpen();
            if (_broken is not null)
            {
                return (null, StorageFailure.IOError);
            }

            if (_files.TryGetValue(group.Path, out OpenFile? known))
            {
                return known.Group == group ? (known, StorageFailure.None) : (null, StorageFailure.GroupMismatch);
            }

            if (!create && _absent.Contains(group.Path))
            {
                return (null, StorageFailure.None);
            }

            string named = FilePath(group.Path, DiskStorageBackend.NamedExtension);
            string indexed = FilePath(group.Path, DiskStorageBackend.IndexedExtension);
            string own = group.IsIndexed ? indexed : named;
            string other = group.IsIndexed ? named : indexed;
            if (File.Exists(other))
            {
                return (null, StorageFailure.GroupMismatch);
            }

            try
            {
                if (File.Exists(own))
                {
                    OpenFile existing = OpenExisting(group.Path, own);
                    return existing.File.SlotCount != group.SlotCount ? (null, StorageFailure.GroupMismatch) : (existing, StorageFailure.None);
                }

                if (!create)
                {
                    // A world that generates goes through many regions that it never saves: the set starts again rather than grow with them.
                    if (_absent.Count >= MaxAbsentGroups)
                    {
                        _absent.Clear();
                    }

                    _absent.Add(group.Path);
                    return (null, StorageFailure.None);
                }

                _absent.Remove(group.Path);
                var created = new OpenFile(group, CreateFile(own + DiskStorageBackend.TemporaryExtension, group), isNew: true);
                _files.Add(group.Path, created);
                return (created, StorageFailure.None);
            }
            catch (StorageException exception)
            {
                return (null, exception.Reason);
            }
        }
    }

    /// <summary>
    /// Commits a batch: its changes, file by file, through the journal when
    /// they touch several files or create one. Batches commit one at a time,
    /// in the order in which they were opened.
    /// </summary>
    /// <param name="batch">The batch.</param>
    /// <param name="files">The changes of each file.</param>
    /// <exception cref="StorageException">The medium failed before the batch was committed: the committed data is intact. Or the one file of the batch failed while it published, and the outcome is unknown.</exception>
    public void Commit(DiskBatch batch, IReadOnlyList<(OpenFile File, SlotUpdate[] Updates)> files)
    {
        lock (_commit)
        {
            lock (_gate)
            {
                CheckUsable();
                if (_batches.Count == 0 || _batches[0] != batch)
                {
                    throw new InvalidOperationException("A batch opened before this one is still open: batches are committed in the order in which they were opened.");
                }
            }

            if (files.Count == 0)
            {
                return;
            }

            ContainerRoot[] roots = Prepare(files);
            bool journaled = files.Count > 1 || files.Any(file => file.File.IsNew);
            if (journaled)
            {
                WriteJournal(files, roots);
            }

            try
            {
                for (int i = 0; i < files.Count; i++)
                {
                    OpenFile file = files[i].File;
                    if (file.IsNew)
                    {
                        Rename(file);
                        Step(CommitStep.FileRenamed);
                    }

                    file.File.WriteRoot(roots[i]);
                    Step(CommitStep.RootWritten);
                }
            }
            catch (StorageException exception) when (journaled)
            {
                // The journal holds the commit: the next opening completes it.
                // Until then, the files disagree with what this world holds.
                lock (_gate)
                {
                    _broken = $"A commit of world '{Name}' failed after the batch was committed, and is completed when the world is opened again: {exception.Message}";
                }

                return;
            }

            _visible.EnterWriteLock();
            try
            {
                for (int i = 0; i < files.Count; i++)
                {
                    files[i].File.File.Install(roots[i]);
                }
            }
            finally
            {
                _visible.ExitWriteLock();
            }

            if (journaled)
            {
                ClearJournal();
            }
        }
    }

    /// <summary>Forgets a batch that is no longer open.</summary>
    public void Forget(DiskBatch batch)
    {
        lock (_gate)
        {
            _batches.Remove(batch);
        }
    }

    private static void Recover(string folder, string path, SafeFileHandle journal)
    {
        long length = StorageErrors.Run(path, () => RandomAccess.GetLength(journal));
        if (length > int.MaxValue)
        {
            throw new StorageException(StorageFailure.Corrupted, $"'{path}' is not a readable journal: it is too large.");
        }

        byte[] bytes = new byte[length];
        StorageErrors.Run(path, () =>
        {
            int total = 0;
            while (total < bytes.Length)
            {
                int read = RandomAccess.Read(journal, bytes.AsSpan(total), total);
                if (read == 0)
                {
                    break;
                }

                total += read;
            }
        });

        StorageFailure failure = JournalFormat.Read(bytes, out JournalState state, out JournalEntry[] entries);
        if (failure != StorageFailure.None)
        {
            throw new StorageException(failure, $"'{path}' is not a readable journal: {failure}.");
        }

        if (state == JournalState.Complete)
        {
            foreach (JournalEntry entry in entries)
            {
                Replay(folder, entry);
            }
        }

        if (state != JournalState.Empty)
        {
            StorageErrors.Run(path, () =>
            {
                RandomAccess.SetLength(journal, 0);
                RandomAccess.FlushToDisk(journal);
            });
        }

        DeleteUnpublished(folder);
    }

    /// <summary>
    /// Applies an entry of a complete journal to its file: gives a new file
    /// its final name, then writes the root, unless the file has a root of
    /// that sequence or a later one already. Replaying twice does nothing more.
    /// </summary>
    private static void Replay(string folder, in JournalEntry entry)
    {
        string final = Path.Combine(folder, entry.GroupPath) + DiskStorageBackend.Extension(entry.Kind);
        if (!File.Exists(final))
        {
            string temporary = final + DiskStorageBackend.TemporaryExtension;
            if (!entry.IsNew || !File.Exists(temporary))
            {
                throw new StorageException(StorageFailure.Corrupted, $"The journal of '{folder}' names '{final}', which does not exist.");
            }

            StorageErrors.Run(final, () => File.Move(temporary, final));
            FileSystemSync.FlushFolder(Path.GetDirectoryName(final)!);
        }

        using SafeFileHandle handle = StorageErrors.Run(final, () => File.OpenHandle(final, FileMode.Open, FileAccess.ReadWrite, FileShare.None));
        byte[] header = new byte[ContainerFormat.HeaderLength];
        int read = StorageErrors.Run(final, () =>
        {
            int total = 0;
            while (total < header.Length && RandomAccess.Read(handle, header.AsSpan(total), total) is var count and > 0)
            {
                total += count;
            }

            return total;
        });
        StorageFailure failure = ContainerFormat.ReadHeader(header.AsSpan(0, read), out ContainerKind kind, out _, out _);
        if (failure != StorageFailure.None || kind != entry.Kind)
        {
            throw new StorageException(failure == StorageFailure.None ? StorageFailure.Corrupted : failure, $"The journal of '{folder}' cannot be replayed: '{final}' is not a readable container of its kind.");
        }

        for (int index = 0; index < 2; index++)
        {
            ReadOnlySpan<byte> root = header.AsSpan(ContainerFormat.RootOffset + (index * ContainerFormat.RootLength), ContainerFormat.RootLength);
            if (ContainerFormat.TryReadRoot(root, index, out ContainerRoot current) && current.Sequence >= entry.Root.Sequence)
            {
                return;
            }
        }

        byte[] bytes = new byte[ContainerFormat.RootLength];
        ContainerFormat.WriteRoot(bytes, entry.RootIndex, entry.Root);
        int offset = ContainerFormat.RootOffset + (entry.RootIndex * ContainerFormat.RootLength);
        StorageErrors.Run(final, () =>
        {
            RandomAccess.Write(handle, bytes, offset);
            RandomAccess.FlushToDisk(handle);
        });
    }

    /// <summary>Deletes the containers that still have their temporary name: no commit published them.</summary>
    private static void DeleteUnpublished(string folder)
    {
        string[] files = StorageErrors.Run(folder, () => System.IO.Directory.GetFiles(folder, "*" + DiskStorageBackend.TemporaryExtension, SearchOption.AllDirectories));
        foreach (string path in files)
        {
            string final = path[..^DiskStorageBackend.TemporaryExtension.Length];
            if (Path.GetExtension(final) is DiskStorageBackend.NamedExtension or DiskStorageBackend.IndexedExtension)
            {
                StorageErrors.Run(path, () => File.Delete(path));
            }
        }
    }

    private ContainerRoot[] Prepare(IReadOnlyList<(OpenFile File, SlotUpdate[] Updates)> files)
    {
        var roots = new ContainerRoot[files.Count];
        int prepared = 0;
        try
        {
            for (int i = 0; i < files.Count; i++)
            {
                roots[i] = files[i].File.File.Prepare(files[i].Updates);
                prepared = i + 1;
                Step(CommitStep.FilePrepared);
            }
        }
        catch (StorageException)
        {
            for (int i = 0; i < prepared; i++)
            {
                files[i].File.File.CancelPrepared();
            }

            throw;
        }

        return roots;
    }

    private void WriteJournal(IReadOnlyList<(OpenFile File, SlotUpdate[] Updates)> files, ContainerRoot[] roots)
    {
        var entries = new JournalEntry[files.Count];
        for (int i = 0; i < files.Count; i++)
        {
            OpenFile file = files[i].File;
            entries[i] = new JournalEntry(file.Group.Path, file.File.Kind, file.IsNew, file.File.NextRootIndex, roots[i]);
        }

        byte[] bytes = JournalFormat.Write(entries);
        try
        {
            StorageErrors.Run(JournalPath, () =>
            {
                RandomAccess.SetLength(_journal, 0);
                RandomAccess.Write(_journal, bytes, 0);
            });
            Step(CommitStep.JournalWritten);
            StorageErrors.Run(JournalPath, () => RandomAccess.FlushToDisk(_journal));
        }
        catch (StorageException)
        {
            // Emptying the journal makes sure that the batch is not
            // committed; when even that fails, nobody knows.
            try
            {
                StorageErrors.Run(JournalPath, () =>
                {
                    RandomAccess.SetLength(_journal, 0);
                    RandomAccess.FlushToDisk(_journal);
                });
            }
            catch (StorageException)
            {
                lock (_gate)
                {
                    _broken = $"The journal of world '{Name}' failed while a commit wrote it: the commit is completed or dropped when the world is opened again.";
                }

                throw;
            }

            foreach ((OpenFile file, _) in files)
            {
                file.File.CancelPrepared();
            }

            throw;
        }

        Step(CommitStep.JournalFlushed);
    }

    private void Rename(OpenFile file)
    {
        string temporary = file.File.Path;
        string final = temporary[..^DiskStorageBackend.TemporaryExtension.Length];
        StorageErrors.Run(final, () => File.Move(temporary, final));
        file.File.MovedTo(final);
        file.IsNew = false;
        FileSystemSync.FlushFolder(Path.GetDirectoryName(final)!);
    }

    private void ClearJournal()
    {
        try
        {
            StorageErrors.Run(JournalPath, () => RandomAccess.SetLength(_journal, 0));
            Step(CommitStep.JournalEmptied);
            StorageErrors.Run(JournalPath, () => RandomAccess.FlushToDisk(_journal));
            Step(CommitStep.JournalCleared);
        }
        catch (StorageException)
        {
            // A journal left behind is replayed when the world is opened
            // next, which changes nothing: every root it names is written.
            // The next commit through the journal replaces it.
        }
    }

    private void Step(CommitStep step) => Options.AfterStep?.Invoke(step);

    private OpenFile OpenExisting(string groupPath, string path)
    {
        lock (_gate)
        {
            if (_files.TryGetValue(groupPath, out OpenFile? known))
            {
                return known;
            }

            ContainerFile file = ContainerFile.Open(path, Options.GrowthSegments);
            StorageGroup group = file.Kind == ContainerKind.Indexed ? StorageGroup.Indexed(groupPath, file.SlotCount) : StorageGroup.Named(groupPath);
            var open = new OpenFile(group, file, isNew: false);
            _files.Add(groupPath, open);
            return open;
        }
    }

    // A method of its own: the lambda would otherwise allocate its closure at each call of Find.
    private ContainerFile CreateFile(string path, in StorageGroup group)
    {
        string folder = Path.GetDirectoryName(path)!;
        FileSystemSync.CreateFolder(folder);
        ContainerFile file = ContainerFile.Create(path, group.IsIndexed ? ContainerKind.Indexed : ContainerKind.Named, group.SlotCount, Options.SegmentSize, Options.GrowthSegments);
        try
        {
            // The entry of the temporary file must be on the medium before a
            // journal names it, or a crash leaves the journal pointing at
            // nothing.
            FileSystemSync.FlushFolder(folder);
        }
        catch
        {
            file.Dispose();
            throw;
        }

        return file;
    }

    private string FilePath(string groupPath, string extension) => Path.Combine(Folder, groupPath) + extension;

    private void CheckOpen() => ObjectDisposedException.ThrowIf(_closed, this);

    private void CheckUsable()
    {
        CheckOpen();
        if (_broken is { } reason)
        {
            throw new StorageException(StorageFailure.IOError, reason);
        }
    }
}

/// <summary>
/// A batch of the disk backend: its blobs are written out of place as they
/// come, and published at the commit. Where each one lies is known in memory
/// only: after a crash, nothing refers to their segments, which are free.
/// </summary>
internal sealed class DiskBatch(DiskWorld world) : IStorageBatch
{
    private readonly Dictionary<StorageKey, (OpenFile File, SlotEntry? Entry)> _changes = [];
    private bool _released;

    /// <inheritdoc/>
    public bool IsOpen { get; private set; } = true;

    /// <inheritdoc/>
    public StorageFailure Failure { get; private set; }

    /// <inheritdoc/>
    public void Write(in StorageKey key, ReadOnlySpan<byte> blob)
    {
        CheckOpen();
        if (blob.Length > world.Options.MaxBlobSize)
        {
            throw Fail(StorageFailure.BlobTooLarge, $"A blob of {blob.Length} bytes is larger than {world.Options.MaxBlobSize} bytes.");
        }

        (OpenFile? file, StorageFailure failure) = world.Find(key.Group, create: true);
        if (file is null)
        {
            throw Fail(failure, $"Group '{key.Group}' cannot be written: {failure}.");
        }

        SlotEntry entry;
        try
        {
            entry = file.File.Write(blob);
        }
        catch (StorageException exception)
        {
            Fail(exception.Reason, exception.Message);
            throw;
        }

        Replace(key, file, entry);
    }

    /// <inheritdoc/>
    public void Delete(in StorageKey key)
    {
        CheckOpen();
        (OpenFile? file, StorageFailure failure) = world.Find(key.Group, create: false);
        if (failure != StorageFailure.None)
        {
            throw Fail(failure, $"Group '{key.Group}' cannot be written: {failure}.");
        }

        if (file is not null)
        {
            Replace(key, file, null);
        }
        else if (_changes.Remove(key, out (OpenFile File, SlotEntry? Entry) previous) && previous.Entry is { } written)
        {
            previous.File.File.Discard(written);
        }
    }

    /// <inheritdoc/>
    public StorageRead Read(in StorageKey key, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (_released)
        {
            throw new InvalidOperationException("The batch is committed or abandoned.");
        }

        if (_changes.TryGetValue(key, out (OpenFile File, SlotEntry? Entry) change))
        {
            return change.Entry is { } entry ? change.File.File.Read(entry, destination, 0) : StorageRead.Absent;
        }

        return world.ReadCommitted(key, destination, 0);
    }

    /// <inheritdoc/>
    public void Commit()
    {
        CheckOpen();
        (OpenFile File, SlotUpdate[] Updates)[] files = _changes
            .GroupBy(change => change.Value.File)
            .Select(file => (file.Key, file.Select(change => new SlotUpdate(change.Key.Index, change.Key.Name, change.Value.Entry)).ToArray()))
            .ToArray();
        try
        {
            world.Commit(this, files);
        }
        catch (StorageException exception)
        {
            Fail(exception.Reason, exception.Message);
            throw;
        }

        // The blobs are published: closing must not free them.
        _changes.Clear();
        Abandon();
    }

    /// <inheritdoc/>
    public void Abandon()
    {
        if (_released)
        {
            return;
        }

        _released = true;
        Close();
        foreach ((OpenFile file, SlotEntry? entry) in _changes.Values)
        {
            if (entry is { } written)
            {
                file.File.Discard(written);
            }
        }

        _changes.Clear();
    }

    /// <inheritdoc/>
    public void Dispose() => Abandon();

    private void Replace(in StorageKey key, OpenFile file, SlotEntry? entry)
    {
        if (_changes.TryGetValue(key, out (OpenFile File, SlotEntry? Entry) previous) && previous.Entry is { } written)
        {
            previous.File.File.Discard(written);
        }

        _changes[key] = (file, entry);
    }

    private StorageException Fail(StorageFailure reason, string message)
    {
        Failure = reason;
        Close();
        return new StorageException(reason, message);
    }

    // The batch takes nothing more and leaves the order of commits; a failed one keeps its blobs until it is abandoned.
    private void Close()
    {
        IsOpen = false;
        world.Forget(this);
    }

    private void CheckOpen()
    {
        if (!IsOpen)
        {
            throw new InvalidOperationException(Failure == StorageFailure.None ? "The batch is committed or abandoned." : $"The batch failed: {Failure}.");
        }
    }
}
