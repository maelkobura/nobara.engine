// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;
using System.Collections;
using Microsoft.Win32.SafeHandles;

namespace Nobara.Save.Disk;

/// <summary>A change of one slot that a publication applies: a new entry, or <see langword="null"/> to empty the slot.</summary>
/// <param name="Index">The number of the slot of an indexed container, or -1.</param>
/// <param name="Name">The name of the slot of a named container, or <see langword="null"/>.</param>
/// <param name="Entry">The new entry, written by <see cref="ContainerFile.Write"/>, or <see langword="null"/>.</param>
internal readonly record struct SlotUpdate(int Index, string? Name, SlotEntry? Entry);

/// <summary>
/// A container file: blobs in slots, written out of place in segments of
/// fixed size, so that the committed version of a blob stays readable until
/// a publication replaces it (see <see cref="ContainerFormat"/>).
/// </summary>
/// <remarks>
/// <para>
/// Writing a blob and publishing it are two steps. <see cref="Write"/> puts a
/// blob in free segments and returns where it lies; nothing refers to it yet.
/// <see cref="Prepare"/> writes a directory that refers to new entries, and
/// <see cref="Apply"/> makes that directory current by rewriting one root.
/// Segments written but never published are free again when the file is
/// opened next.
/// </para>
/// <para>
/// Any thread may read, write, and discard at once. One publication at a time
/// runs, from <see cref="Prepare"/> to <see cref="Apply"/>.
/// </para>
/// </remarks>
internal sealed class ContainerFile : IDisposable
{
    private readonly SafeFileHandle _handle;
    private bool _ownsHandle = true;
    private readonly int _growth;
    private readonly Lock _gate = new();
    private readonly ReaderWriterLockSlim _reads = new(LockRecursionPolicy.NoRecursion);
    private readonly BitArray _used;
    private Directory _current;
    private ContainerRoot _root;
    private int _rootIndex;
    private int _segmentCount;
    private Prepared? _prepared;
    private bool _disposed;
    private bool _broken;

    private ContainerFile(string path, SafeFileHandle handle, ContainerKind kind, int segmentSize, int slotCount, int growth, Directory current, ContainerRoot root, int rootIndex, int segmentCount)
    {
        Path = path;
        _handle = handle;
        Kind = kind;
        SegmentSize = segmentSize;
        SlotCount = slotCount;
        _growth = growth;
        _current = current;
        _root = root;
        _rootIndex = rootIndex;
        _segmentCount = segmentCount;
        _used = new BitArray(Math.Max(segmentCount, 1));
        _used[0] = true;
    }

    /// <summary>Gets the path of the file, which <see cref="MovedTo"/> changes.</summary>
    public string Path { get; private set; }

    /// <summary>Gets the root that the next publication writes, 0 or 1: the one that is not current.</summary>
    public int NextRootIndex => 1 - _rootIndex;

    /// <summary>Gets the kind of the container.</summary>
    public ContainerKind Kind { get; }

    /// <summary>Gets the size of a segment, in bytes.</summary>
    public int SegmentSize { get; }

    /// <summary>Gets the number of slots of an indexed container, or 0.</summary>
    public int SlotCount { get; }

    /// <summary>Gets the number of segments of the file, header included.</summary>
    public int SegmentCount
    {
        get
        {
            lock (_gate)
            {
                return _segmentCount;
            }
        }
    }

    /// <summary>Gets the number of segments in use: the header, the current directory, the published blobs, and the blobs written but not yet published or discarded.</summary>
    public int UsedSegments
    {
        get
        {
            lock (_gate)
            {
                int used = 0;
                for (int i = 0; i < _segmentCount; i++)
                {
                    used += _used[i] ? 1 : 0;
                }

                return used;
            }
        }
    }

    /// <summary>Gets or sets an action run just before a root is written, which a test makes throw to simulate a failing medium.</summary>
    internal Action? BeforeRootWrite { get; set; }

    /// <summary>Gets the number of slots that hold a published blob.</summary>
    public int Count => _current.Count;

    /// <summary>Creates a container, replacing any file at the path.</summary>
    /// <param name="path">The path of the file; its folder exists.</param>
    /// <param name="kind">The kind.</param>
    /// <param name="slotCount">The number of slots of an indexed container, or 0.</param>
    /// <param name="segmentSize">The size of a segment, a power of two.</param>
    /// <param name="growth">The number of segments by which the file grows at least.</param>
    /// <returns>The container, empty.</returns>
    public static ContainerFile Create(string path, ContainerKind kind, int slotCount, int segmentSize, int growth)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(segmentSize, ContainerFormat.MinSegmentSize);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(segmentSize, ContainerFormat.MaxSegmentSize);
        if (!int.IsPow2(segmentSize))
        {
            throw new ArgumentException("The size of a segment is a power of two.", nameof(segmentSize));
        }

        SafeFileHandle handle = StorageErrors.Run(path, () => File.OpenHandle(path, FileMode.Create, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete));
        try
        {
            byte[] header = new byte[segmentSize];
            ContainerFormat.WriteHeader(header, kind, segmentSize, slotCount);
            StorageErrors.Run(path, () =>
            {
                RandomAccess.Write(handle, header, 0);
                RandomAccess.FlushToDisk(handle);
            });
            Directory empty = kind == ContainerKind.Indexed ? Directory.Indexed(new SlotEntry?[slotCount], 0) : Directory.Named(new Dictionary<string, SlotEntry>(StringComparer.Ordinal));
            return new ContainerFile(path, handle, kind, segmentSize, slotCount, Math.Max(1, growth), empty, default, 1, 1);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Opens a container: reads its header, takes the valid root with the
    /// highest sequence number, reads its directory, and rebuilds the map of
    /// free segments from it.
    /// </summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="growth">The number of segments by which the file grows at least.</param>
    /// <returns>The container.</returns>
    /// <exception cref="StorageException">The file cannot be read, or is truncated, corrupted, or in an unknown format.</exception>
    public static ContainerFile Open(string path, int growth)
    {
        SafeFileHandle handle = StorageErrors.Run(path, () => File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete));
        try
        {
            return Load(path, handle, Math.Max(1, growth), ownsHandle: true);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    /// <summary>Opens a container on a handle that the caller keeps and disposes: the tests that truncate a file step by step use it.</summary>
    /// <param name="path">The path of the file, for messages.</param>
    /// <param name="handle">The handle, open for reading and writing.</param>
    /// <param name="growth">The number of segments by which the file grows at least.</param>
    /// <returns>The container; disposing it leaves the handle open.</returns>
    /// <exception cref="StorageException">The file is truncated, corrupted, or in an unknown format.</exception>
    internal static ContainerFile OpenBorrowed(string path, SafeFileHandle handle, int growth) => Load(path, handle, Math.Max(1, growth), ownsHandle: false);

    /// <summary>Gets the entry of a slot, as published.</summary>
    /// <param name="index">The number of the slot of an indexed container.</param>
    /// <param name="name">The name of the slot of a named container.</param>
    /// <param name="entry">Receives the entry.</param>
    /// <returns><see langword="true"/> when the slot holds a blob.</returns>
    public bool TryGetEntry(int index, string? name, out SlotEntry entry) => _current.TryGet(index, name, out entry);

    /// <summary>Lists the slots that hold a published blob: numbers for an indexed container, names in ordinal order for a named one.</summary>
    /// <returns>The numbers, or the names.</returns>
    public (int[] Indices, string[] Names) ListSlots() => _current.List();

    /// <summary>Reads the published blob of a slot.</summary>
    /// <param name="index">The number of the slot of an indexed container.</param>
    /// <param name="name">The name of the slot of a named container.</param>
    /// <param name="destination">Receives the blob.</param>
    /// <param name="offset">The offset that the result reports, where the blob starts in what the request wrote.</param>
    /// <returns>What the read found.</returns>
    public StorageRead Read(int index, string? name, IBufferWriter<byte> destination, int offset)
    {
        _reads.EnterReadLock();
        try
        {
            return _current.TryGet(index, name, out SlotEntry entry) ? ReadEntry(entry, destination, offset) : StorageRead.Absent;
        }
        finally
        {
            _reads.ExitReadLock();
        }
    }

    /// <summary>Reads a blob that <see cref="Write"/> wrote, published or not, and not discarded.</summary>
    /// <param name="entry">Where it lies.</param>
    /// <param name="destination">Receives the blob.</param>
    /// <param name="offset">The offset that the result reports.</param>
    /// <returns>What the read found.</returns>
    public StorageRead Read(in SlotEntry entry, IBufferWriter<byte> destination, int offset)
    {
        _reads.EnterReadLock();
        try
        {
            return ReadEntry(entry, destination, offset);
        }
        finally
        {
            _reads.ExitReadLock();
        }
    }

    /// <summary>Writes a blob in free consecutive segments, growing the file when needed. Nothing refers to it until it is published.</summary>
    /// <param name="blob">The blob.</param>
    /// <returns>Where it lies.</returns>
    /// <exception cref="StorageException">The medium is full or fails; the published data is intact.</exception>
    public SlotEntry Write(ReadOnlySpan<byte> blob)
    {
        if (blob.IsEmpty)
        {
            return default;
        }

        uint first = Allocate(blob.Length);
        try
        {
            WriteAt(first, blob);
        }
        catch
        {
            Release(new SlotEntry(first, blob.Length, 0));
            throw;
        }

        return new SlotEntry(first, blob.Length, Crc32C.Compute(blob));
    }

    /// <summary>Frees the segments of a blob that <see cref="Write"/> wrote and that will never be published.</summary>
    /// <param name="entry">Where it lies.</param>
    public void Discard(in SlotEntry entry) => Release(entry);

    /// <summary>
    /// Writes the directory that a publication of updates would make current,
    /// out of place, and flushes the file: every blob it refers to is then on
    /// the medium. The published state does not change until
    /// <see cref="Apply"/>.
    /// </summary>
    /// <param name="updates">The changes, in order; the last change of a slot wins.</param>
    /// <returns>The root to apply.</returns>
    /// <exception cref="InvalidOperationException">A publication is prepared and not applied.</exception>
    /// <exception cref="StorageException">The medium is full or fails; the published data is intact.</exception>
    public ContainerRoot Prepare(ReadOnlySpan<SlotUpdate> updates)
    {
        if (_prepared is not null)
        {
            throw new InvalidOperationException($"A publication of '{Path}' is prepared and not applied.");
        }

        Directory next = _current.With(updates, Kind, SlotCount, out List<SlotEntry> replaced);
        byte[] bytes = next.Serialize();
        SlotEntry directory = Write(bytes);
        try
        {
            StorageErrors.Run(Path, () => RandomAccess.FlushToDisk(_handle));
        }
        catch
        {
            Release(directory);
            throw;
        }

        var root = new ContainerRoot(_root.Sequence + 1, directory);
        _prepared = new Prepared(root, next, replaced);
        return root;
    }

    /// <summary>
    /// Makes a prepared directory current: overwrites the older root, flushes
    /// the file, then frees the segments that only the previous directory
    /// referred to. Applying a root that is current already does nothing.
    /// </summary>
    /// <param name="root">The root that <see cref="Prepare"/> returned.</param>
    /// <exception cref="InvalidOperationException">The root is not the one prepared.</exception>
    /// <exception cref="StorageException">The medium fails: the root may or may not be written, so the container frees nothing and refuses writes until it is opened again.</exception>
    public void Apply(in ContainerRoot root)
    {
        WriteRoot(root);
        Install(root);
    }

    /// <summary>
    /// Writes a prepared root over the older root and flushes the file: the
    /// new directory is current on the medium. What this container reads
    /// does not change until <see cref="Install"/>. Writing a root that is
    /// current already does nothing.
    /// </summary>
    /// <param name="root">The root that <see cref="Prepare"/> returned.</param>
    /// <exception cref="InvalidOperationException">The root is not the one prepared.</exception>
    /// <exception cref="StorageException">The medium fails: the root may or may not be written, so the container frees nothing and refuses writes until it is opened again.</exception>
    public void WriteRoot(in ContainerRoot root)
    {
        if (root == _root)
        {
            return;
        }

        if (_prepared is not { } prepared || prepared.Root != root)
        {
            throw new InvalidOperationException($"The root of sequence {root.Sequence} is not the one prepared for '{Path}'.");
        }

        int index = NextRootIndex;
        byte[] bytes = new byte[ContainerFormat.RootLength];
        ContainerFormat.WriteRoot(bytes, index, root);
        try
        {
            StorageErrors.Run(Path, () =>
            {
                BeforeRootWrite?.Invoke();
                RandomAccess.Write(_handle, bytes, ContainerFormat.RootOffset + (index * ContainerFormat.RootLength));
                RandomAccess.FlushToDisk(_handle);
            });
        }
        catch (StorageException)
        {
            // The new root may be on the medium or not: no segment can be
            // trusted free any more, so nothing is freed and nothing more is
            // written until the file is opened again, which rebuilds the map.
            lock (_gate)
            {
                _broken = true;
                _prepared = null;
            }

            throw;
        }
    }

    /// <summary>
    /// Makes a root that <see cref="WriteRoot"/> wrote current for the readers
    /// of this container, then frees the segments that only the previous
    /// directory referred to. Installing a root that is current already does
    /// nothing.
    /// </summary>
    /// <param name="root">The root written.</param>
    /// <exception cref="InvalidOperationException">The root is not the one prepared.</exception>
    public void Install(in ContainerRoot root)
    {
        if (root == _root)
        {
            return;
        }

        if (_prepared is not { } prepared || prepared.Root != root)
        {
            throw new InvalidOperationException($"The root of sequence {root.Sequence} is not the one prepared for '{Path}'.");
        }

        int index = NextRootIndex;
        SlotEntry previousDirectory = _root.Directory;
        _reads.EnterWriteLock();
        try
        {
            _current = prepared.Directory;
            _root = root;
            _rootIndex = index;
            _prepared = null;
        }
        finally
        {
            _reads.ExitWriteLock();
        }

        Release(previousDirectory);
        foreach (SlotEntry entry in prepared.Replaced)
        {
            Release(entry);
        }
    }

    /// <summary>Records that the file was renamed while it was open.</summary>
    /// <param name="path">Its new path.</param>
    public void MovedTo(string path) => Path = path;

    /// <summary>Abandons a prepared publication and frees its directory.</summary>
    public void CancelPrepared()
    {
        if (_prepared is { } prepared)
        {
            _prepared = null;
            Release(prepared.Root.Directory);
        }
    }

    /// <summary>Publishes updates at once: <see cref="Prepare"/>, then <see cref="Apply"/>.</summary>
    /// <exception cref="StorageException">The medium is full or fails.</exception>
    /// <param name="updates">The changes.</param>
    public void Publish(ReadOnlySpan<SlotUpdate> updates)
    {
        Apply(Prepare(updates));
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            if (_ownsHandle)
            {
                _handle.Dispose();
            }

            _reads.Dispose();
        }
    }

    private static ContainerFile Load(string path, SafeFileHandle handle, int growth, bool ownsHandle)
    {
        long length = StorageErrors.Run(path, () => RandomAccess.GetLength(handle));
        byte[] header = new byte[ContainerFormat.HeaderLength];
        int read = StorageErrors.Run(path, () => ReadFully(handle, header, 0));
        StorageFailure failure = ContainerFormat.ReadHeader(header.AsSpan(0, read), out ContainerKind kind, out int segmentSize, out int slotCount);
        if (failure != StorageFailure.None)
        {
            throw new StorageException(failure, $"'{path}' is not a readable container: {Describe(failure)}.");
        }

        // The valid root with the highest sequence number is current. A root
        // that fails its checksum was torn while it was written: the other
        // one is the state before. Two damaged roots mean real damage.
        ReadOnlySpan<byte> roots = header.AsSpan(ContainerFormat.RootOffset, 2 * ContainerFormat.RootLength);
        bool validA = ContainerFormat.TryReadRoot(roots[..ContainerFormat.RootLength], 0, out ContainerRoot rootA);
        bool validB = ContainerFormat.TryReadRoot(roots[ContainerFormat.RootLength..], 1, out ContainerRoot rootB);
        bool blankA = ContainerFormat.IsBlank(roots[..ContainerFormat.RootLength]);
        bool blankB = ContainerFormat.IsBlank(roots[ContainerFormat.RootLength..]);
        ContainerRoot root = default;
        int rootIndex = 1;
        if (validA && (!validB || rootA.Sequence > rootB.Sequence))
        {
            (root, rootIndex) = (rootA, 0);
        }
        else if (validB)
        {
            (root, rootIndex) = (rootB, 1);
        }
        else if (!blankA && !blankB)
        {
            throw new StorageException(StorageFailure.Corrupted, $"'{path}' is not a readable container: both of its roots are damaged.");
        }

        long segmentCount = (length + segmentSize - 1) / segmentSize;
        Directory directory;
        if (root.Sequence == 0)
        {
            directory = kind == ContainerKind.Indexed ? Directory.Indexed(new SlotEntry?[slotCount], 0) : Directory.Named(new Dictionary<string, SlotEntry>(StringComparer.Ordinal));
        }
        else
        {
            byte[] bytes = new byte[root.Directory.Length];
            long offset = (long)root.Directory.FirstSegment * segmentSize;
            if (root.Directory.Length == 0 || root.Directory.FirstSegment == 0 || offset + bytes.Length > length)
            {
                throw new StorageException(StorageFailure.Truncated, $"'{path}' is not a readable container: its directory lies beyond the end of the file.");
            }

            StorageErrors.Run(path, () => ReadFully(handle, bytes, offset));
            if (Crc32C.Compute(bytes) != root.Directory.Checksum)
            {
                throw new StorageException(StorageFailure.Corrupted, $"'{path}' is not a readable container: its directory fails its checksum.");
            }

            directory = (kind == ContainerKind.Indexed
                ? ContainerFormat.ReadIndexedDirectory(bytes, slotCount) is { } slots ? Directory.Indexed(slots, slots.Count(e => e is not null)) : null
                : ContainerFormat.ReadNamedDirectory(bytes) is { } names ? Directory.Named(names) : null)
                ?? throw new StorageException(StorageFailure.Corrupted, $"'{path}' is not a readable container: its directory is malformed.");
        }

        // Segments that the directory refers to beyond the end of the file
        // count as used, so that growing the file never hands them out: a
        // read of their blob reports the truncation.
        long highest = segmentCount;
        foreach (SlotEntry entry in directory.Entries().Append(root.Directory))
        {
            highest = Math.Max(highest, entry.FirstSegment + (long)entry.SegmentCount(segmentSize));
        }

        if (highest > int.MaxValue)
        {
            throw new StorageException(StorageFailure.Corrupted, $"'{path}' is not a readable container: an entry lies beyond any possible file.");
        }

        var file = new ContainerFile(path, handle, kind, segmentSize, slotCount, growth, directory, root, rootIndex, (int)highest) { _ownsHandle = ownsHandle };
        foreach (SlotEntry entry in directory.Entries().Append(root.Directory))
        {
            if (!file.Mark(entry))
            {
                throw new StorageException(StorageFailure.Corrupted, $"'{path}' is not a readable container: two blobs share a segment.");
            }
        }

        return file;
    }

    private static int ReadFully(SafeFileHandle handle, Span<byte> destination, long offset)
    {
        int total = 0;
        while (total < destination.Length)
        {
            int read = RandomAccess.Read(handle, destination[total..], offset + total);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

    private static string Describe(StorageFailure failure) => failure switch
    {
        StorageFailure.Truncated => "it ends inside its header",
        StorageFailure.UnknownFormat => "its signature is not the one of a container",
        StorageFailure.UnsupportedVersion => $"its format is not version {ContainerFormat.Version}",
        _ => "its header is damaged",
    };

    private StorageRead ReadEntry(in SlotEntry entry, IBufferWriter<byte> destination, int offset)
    {
        if (entry.Length == 0)
        {
            return StorageRead.Found(offset, 0);
        }

        Span<byte> target = destination.GetSpan(entry.Length)[..entry.Length];
        int read;
        try
        {
            read = ReadFully(_handle, target, (long)entry.FirstSegment * SegmentSize);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return StorageRead.Failed(StorageErrors.Classify(exception));
        }

        if (read < entry.Length)
        {
            return StorageRead.Failed(StorageFailure.Truncated);
        }

        if (Crc32C.Compute(target) != entry.Checksum)
        {
            return StorageRead.Failed(StorageFailure.Corrupted);
        }

        destination.Advance(entry.Length);
        return StorageRead.Found(offset, entry.Length);
    }

    private void WriteAt(uint first, ReadOnlySpan<byte> blob)
    {
        long offset = (long)first * SegmentSize;
        try
        {
            RandomAccess.Write(_handle, blob, offset);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw StorageErrors.Wrap(Path, exception);
        }
    }

    private uint Allocate(int length)
    {
        int count = (int)(((long)length + SegmentSize - 1) / SegmentSize);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_broken)
            {
                throw new StorageException(StorageFailure.IOError, $"'{Path}' failed while it published, and takes no write until it is opened again.");
            }

            int run = 0;
            for (int segment = 1; segment < _segmentCount; segment++)
            {
                run = _used[segment] ? 0 : run + 1;
                if (run == count)
                {
                    int first = segment - count + 1;
                    MarkRange(first, count);
                    return (uint)first;
                }
            }

            // No run is long enough: the file grows by whole blocks of
            // segments, from the free segments at its end.
            int start = _segmentCount - run;
            int grown = Math.Max(start + count, _segmentCount + _growth);
            StorageErrors.Run(Path, () => RandomAccess.SetLength(_handle, (long)grown * SegmentSize));
            if (_used.Length < grown)
            {
                _used.Length = Math.Max(grown, _used.Length * 2);
            }

            _segmentCount = grown;
            MarkRange(start, count);
            return (uint)start;
        }
    }

    private void MarkRange(int first, int count)
    {
        for (int i = first; i < first + count; i++)
        {
            _used[i] = true;
        }
    }

    private bool Mark(in SlotEntry entry)
    {
        int count = entry.SegmentCount(SegmentSize);
        for (long i = entry.FirstSegment; i < entry.FirstSegment + count; i++)
        {
            if (_used[(int)i])
            {
                return false;
            }

            _used[(int)i] = true;
        }

        return true;
    }

    private void Release(in SlotEntry entry)
    {
        int count = entry.SegmentCount(SegmentSize);
        if (count == 0)
        {
            return;
        }

        lock (_gate)
        {
            if (_broken)
            {
                return;
            }

            for (long i = entry.FirstSegment; i < entry.FirstSegment + count; i++)
            {
                _used[(int)i] = false;
            }
        }
    }

    private sealed record Prepared(ContainerRoot Root, Directory Directory, List<SlotEntry> Replaced);

    /// <summary>The published entries of a container, never changed: a publication builds a new one.</summary>
    private sealed class Directory
    {
        private readonly SlotEntry?[]? _indexed;
        private readonly Dictionary<string, SlotEntry>? _named;

        private Directory(SlotEntry?[]? indexed, Dictionary<string, SlotEntry>? named, int count)
        {
            _indexed = indexed;
            _named = named;
            Count = count;
        }

        public int Count { get; }

        public static Directory Indexed(SlotEntry?[] entries, int count) => new(entries, null, count);

        public static Directory Named(Dictionary<string, SlotEntry> entries) => new(null, entries, entries.Count);

        public bool TryGet(int index, string? name, out SlotEntry entry)
        {
            if (_indexed is not null)
            {
                if ((uint)index < (uint)_indexed.Length && _indexed[index] is { } found)
                {
                    entry = found;
                    return true;
                }

                entry = default;
                return false;
            }

            return _named!.TryGetValue(name ?? string.Empty, out entry);
        }

        public IEnumerable<SlotEntry> Entries() => _indexed is not null ? _indexed.Where(e => e is not null).Select(e => e!.Value) : _named!.Values;

        public (int[] Indices, string[] Names) List() => _indexed is not null
            ? (Enumerable.Range(0, _indexed.Length).Where(i => _indexed[i] is not null).ToArray(), [])
            : ([], _named!.Keys.Order(StringComparer.Ordinal).ToArray());

        public Directory With(ReadOnlySpan<SlotUpdate> updates, ContainerKind kind, int slotCount, out List<SlotEntry> replaced)
        {
            replaced = [];
            if (kind == ContainerKind.Indexed)
            {
                var entries = (SlotEntry?[])_indexed!.Clone();
                foreach (SlotUpdate update in updates)
                {
                    if ((uint)update.Index >= (uint)slotCount)
                    {
                        throw new ArgumentOutOfRangeException(nameof(updates), $"Slot {update.Index} is not a slot of a container of {slotCount} slots.");
                    }

                    if (entries[update.Index] is { } old && _indexed[update.Index] == old)
                    {
                        replaced.Add(old);
                    }

                    entries[update.Index] = update.Entry;
                }

                return Indexed(entries, entries.Count(e => e is not null));
            }

            var named = new Dictionary<string, SlotEntry>(_named!, StringComparer.Ordinal);
            foreach (SlotUpdate update in updates)
            {
                string name = update.Name ?? throw new ArgumentException("A slot of a named container has a name.", nameof(updates));
                if (named.TryGetValue(name, out SlotEntry old) && _named!.TryGetValue(name, out SlotEntry published) && published == old)
                {
                    replaced.Add(old);
                }

                if (update.Entry is { } entry)
                {
                    named[name] = entry;
                }
                else
                {
                    named.Remove(name);
                }
            }

            return Named(named);
        }

        public byte[] Serialize() => _indexed is not null ? ContainerFormat.WriteIndexedDirectory(_indexed) : ContainerFormat.WriteNamedDirectory(_named!);
    }
}
