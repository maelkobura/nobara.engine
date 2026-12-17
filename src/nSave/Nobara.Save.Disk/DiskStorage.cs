// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;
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
}

/// <summary>
/// The file system backend. A world is a folder; a named group is a
/// container file <c>.nbw</c>, an indexed group a container file <c>.nbr</c>,
/// at the path of the group within the folder.
/// </summary>
/// <remarks>
/// A world is open once within the process. A commit publishes each file in
/// turn, so it is atomic for each file but not yet over several files.
/// </remarks>
internal sealed class DiskStorageBackend(string root, DiskStorageOptions? options = null) : IStorageBackend
{
    /// <summary>The extension of a named container.</summary>
    public const string NamedExtension = ".nbw";

    /// <summary>The extension of an indexed container.</summary>
    public const string IndexedExtension = ".nbr";

    private readonly HashSet<string> _open = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets the folder of the worlds.</summary>
    public string Root { get; } = root;

    /// <summary>Gets the layout of the files.</summary>
    public DiskStorageOptions Options { get; } = options ?? new DiskStorageOptions();

    /// <inheritdoc/>
    public string Name => "disk";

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
            StorageErrors.Run(folder, () => System.IO.Directory.CreateDirectory(folder));
            _open.Add(name);
            return new DiskWorld(this, name, folder);
        }
    }

    /// <inheritdoc/>
    public IStorageWorld OpenWorld(string name)
    {
        WorldNames.Check(name);
        lock (_open)
        {
            string folder = Find(name) ?? throw new StorageException(StorageFailure.WorldNotFound, $"World '{name}' does not exist.");
            if (!_open.Add(name))
            {
                throw new StorageException(StorageFailure.WorldLocked, $"World '{name}' is open already.");
            }

            return new DiskWorld(this, Path.GetFileName(folder), folder);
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

/// <summary>A world open in the disk backend: its folder, and the containers opened so far.</summary>
internal sealed class DiskWorld : IStorageWorld
{
    private readonly DiskStorageBackend _backend;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (StorageGroup Group, ContainerFile File)> _files = new(StringComparer.Ordinal);
    private readonly List<DiskBatch> _batches = [];
    private readonly Lock _commit = new();
    private bool _closed;

    public DiskWorld(DiskStorageBackend backend, string name, string folder)
    {
        _backend = backend;
        Name = name;
        Folder = folder;
    }

    /// <inheritdoc/>
    public string Name { get; }

    /// <summary>Gets the folder of the world.</summary>
    public string Folder { get; }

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
        CheckOpen();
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

            ContainerFile file = OpenExisting(groupPath, path);
            if (file.Count > 0)
            {
                groups.Add(file.Kind == ContainerKind.Indexed ? StorageGroup.Indexed(groupPath, file.SlotCount) : StorageGroup.Named(groupPath));
            }
        }

        return groups;
    }

    /// <inheritdoc/>
    public IReadOnlyList<StorageKey> ListSlots(StorageGroup group)
    {
        CheckOpen();
        (ContainerFile? file, StorageFailure failure) = Find(group, create: false);
        if (failure != StorageFailure.None)
        {
            throw new StorageException(failure, $"Group '{group}' is stored with another kind.");
        }

        if (file is null)
        {
            return [];
        }

        (int[] indices, string[] names) = file.ListSlots();
        return group.IsIndexed ? indices.Select(index => StorageKey.Indexed(group, index)).ToArray() : names.Select(name => StorageKey.Named(group, name)).ToArray();
    }

    /// <inheritdoc/>
    public IStorageBatch OpenBatch()
    {
        lock (_gate)
        {
            CheckOpen();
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

        lock (_gate)
        {
            foreach ((_, ContainerFile file) in _files.Values)
            {
                file.Dispose();
            }

            _files.Clear();
        }

        _backend.Release(Name);
    }

    /// <summary>Reads the committed blob of a key.</summary>
    public StorageRead ReadCommitted(in StorageKey key, IBufferWriter<byte> destination, int offset)
    {
        (ContainerFile? file, StorageFailure failure) = Find(key.Group, create: false);
        if (failure != StorageFailure.None)
        {
            return StorageRead.Failed(failure);
        }

        return file is null ? StorageRead.Absent : file.Read(key.Index, key.Name, destination, offset);
    }

    /// <summary>
    /// Finds the container of a group, opening it, or creating it when asked.
    /// A group stored with another kind, or another slot count, is a
    /// mismatch; a container that cannot be opened is a failure.
    /// </summary>
    public (ContainerFile? File, StorageFailure Failure) Find(in StorageGroup group, bool create)
    {
        lock (_gate)
        {
            CheckOpen();
            if (_files.TryGetValue(group.Path, out (StorageGroup Group, ContainerFile File) known))
            {
                return known.Group == group ? (known.File, StorageFailure.None) : (null, StorageFailure.GroupMismatch);
            }

            string named = FilePath(group.Path, DiskStorageBackend.NamedExtension);
            string indexed = FilePath(group.Path, DiskStorageBackend.IndexedExtension);
            string own = group.IsIndexed ? indexed : named;
            string other = group.IsIndexed ? named : indexed;
            if (File.Exists(other))
            {
                return (null, StorageFailure.GroupMismatch);
            }

            ContainerFile file;
            try
            {
                if (File.Exists(own))
                {
                    file = OpenExisting(group.Path, own);
                    if (file.SlotCount != group.SlotCount)
                    {
                        return (null, StorageFailure.GroupMismatch);
                    }

                    return (file, StorageFailure.None);
                }

                if (!create)
                {
                    return (null, StorageFailure.None);
                }

                file = CreateFile(own, group);
            }
            catch (StorageException exception)
            {
                return (null, exception.Reason);
            }

            _files.Add(group.Path, (group, file));
            return (file, StorageFailure.None);
        }
    }

    /// <summary>Runs a commit, one at a time, in the order in which batches were opened.</summary>
    public void Commit(DiskBatch batch, Action publish)
    {
        lock (_commit)
        {
            lock (_gate)
            {
                CheckOpen();
                if (_batches.Count == 0 || _batches[0] != batch)
                {
                    throw new InvalidOperationException("A batch opened before this one is still open: batches are committed in the order in which they were opened.");
                }
            }

            publish();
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

    private ContainerFile OpenExisting(string groupPath, string path)
    {
        lock (_gate)
        {
            if (_files.TryGetValue(groupPath, out (StorageGroup Group, ContainerFile File) known))
            {
                return known.File;
            }

            ContainerFile file = ContainerFile.Open(path, Options.GrowthSegments);
            StorageGroup group = file.Kind == ContainerKind.Indexed ? StorageGroup.Indexed(groupPath, file.SlotCount) : StorageGroup.Named(groupPath);
            _files.Add(groupPath, (group, file));
            return file;
        }
    }

    // A method of its own: the lambda would otherwise allocate its closure at each call of Find.
    private ContainerFile CreateFile(string path, in StorageGroup group)
    {
        StorageErrors.Run(path, () => System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!));
        return ContainerFile.Create(path, group.IsIndexed ? ContainerKind.Indexed : ContainerKind.Named, group.SlotCount, Options.SegmentSize, Options.GrowthSegments);
    }

    private string FilePath(string groupPath, string extension) => Path.Combine(Folder, groupPath) + extension;

    private void CheckOpen() => ObjectDisposedException.ThrowIf(_closed, this);
}

/// <summary>A batch of the disk backend: its blobs are written out of place as they come, and published at the commit.</summary>
internal sealed class DiskBatch(DiskWorld world) : IStorageBatch
{
    private readonly Dictionary<StorageKey, (ContainerFile File, SlotEntry? Entry)> _changes = [];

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

        (ContainerFile? file, StorageFailure failure) = world.Find(key.Group, create: true);
        if (file is null)
        {
            throw Fail(failure, $"Group '{key.Group}' cannot be written: {failure}.");
        }

        SlotEntry entry;
        try
        {
            entry = file.Write(blob);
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
        (ContainerFile? file, StorageFailure failure) = world.Find(key.Group, create: false);
        if (failure != StorageFailure.None)
        {
            throw Fail(failure, $"Group '{key.Group}' cannot be written: {failure}.");
        }

        if (file is not null)
        {
            Replace(key, file, null);
        }
        else if (_changes.Remove(key, out (ContainerFile File, SlotEntry? Entry) previous) && previous.Entry is { } written)
        {
            previous.File.Discard(written);
        }
    }

    /// <inheritdoc/>
    public StorageRead Read(in StorageKey key, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        CheckOpen();
        if (_changes.TryGetValue(key, out (ContainerFile File, SlotEntry? Entry) change))
        {
            return change.Entry is { } entry ? change.File.Read(entry, destination, 0) : StorageRead.Absent;
        }

        return world.ReadCommitted(key, destination, 0);
    }

    /// <inheritdoc/>
    public void Commit()
    {
        CheckOpen();
        world.Commit(this, () =>
        {
            try
            {
                foreach (IGrouping<ContainerFile, KeyValuePair<StorageKey, (ContainerFile File, SlotEntry? Entry)>> file in _changes.GroupBy(change => change.Value.File).ToArray())
                {
                    SlotUpdate[] updates = file.Select(change => new SlotUpdate(change.Key.Index, change.Key.Name, change.Value.Entry)).ToArray();
                    file.Key.Publish(updates);
                    foreach (KeyValuePair<StorageKey, (ContainerFile File, SlotEntry? Entry)> change in file)
                    {
                        _changes.Remove(change.Key);
                    }
                }
            }
            catch (StorageException exception)
            {
                Fail(exception.Reason, exception.Message);
                throw;
            }

            Close();
        });
    }

    /// <inheritdoc/>
    public void Abandon()
    {
        if (IsOpen)
        {
            Close();
        }
    }

    /// <inheritdoc/>
    public void Dispose() => Abandon();

    private void Replace(in StorageKey key, ContainerFile file, SlotEntry? entry)
    {
        if (_changes.TryGetValue(key, out (ContainerFile File, SlotEntry? Entry) previous) && previous.Entry is { } written)
        {
            previous.File.Discard(written);
        }

        _changes[key] = (file, entry);
    }

    private StorageException Fail(StorageFailure reason, string message)
    {
        Failure = reason;
        Close();
        return new StorageException(reason, message);
    }

    private void Close()
    {
        IsOpen = false;
        foreach ((ContainerFile file, SlotEntry? entry) in _changes.Values)
        {
            if (entry is { } written)
            {
                file.Discard(written);
            }
        }

        _changes.Clear();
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
