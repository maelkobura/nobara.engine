// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Save;

/// <summary>
/// A group of the storage contract: a logical path, such as
/// <c>dimensions/overworld/terrain/0.0.0</c>, that holds slots. A group is
/// either named, whose slots are designated by a text, or indexed, with a
/// fixed number of numbered slots.
/// </summary>
/// <remarks>
/// <para>
/// nSave chooses the groups so that what is read together is stored
/// together; a backend makes of each group whatever suits its medium, such as
/// a file or a container. A path has one kind: the same path cannot be
/// named in one key and indexed in another, nor indexed with two slot counts.
/// </para>
/// <para>
/// A path is made of segments separated by <c>/</c>. A segment holds
/// lowercase ASCII letters, digits, <c>.</c>, <c>_</c> and <c>-</c>, does not
/// start with <c>.</c>, and has at most <see cref="MaxSegmentLength"/>
/// characters; the whole path has at most <see cref="MaxPathLength"/>.
/// </para>
/// </remarks>
public readonly struct StorageGroup : IEquatable<StorageGroup>
{
    /// <summary>The longest path, in characters.</summary>
    public const int MaxPathLength = 240;

    /// <summary>The longest segment of a path, in characters.</summary>
    public const int MaxSegmentLength = 64;

    /// <summary>The most slots of an indexed group.</summary>
    public const int MaxSlotCount = 65536;

    private StorageGroup(string path, int slotCount)
    {
        Path = path;
        SlotCount = slotCount;
    }

    /// <summary>Gets the logical path of the group.</summary>
    public string Path { get; }

    /// <summary>Gets the number of slots of an indexed group, or 0 for a named group.</summary>
    public int SlotCount { get; }

    /// <summary>Gets whether the group is indexed: its slots are numbered from 0 to <see cref="SlotCount"/> excluded.</summary>
    public bool IsIndexed => SlotCount > 0;

    /// <summary>Gets whether the value is a group, and not the default value.</summary>
    public bool IsValid => Path is not null;

    /// <summary>Creates a named group, whose slots are designated by a text.</summary>
    /// <param name="path">The logical path.</param>
    /// <returns>The group.</returns>
    /// <exception cref="ArgumentException">The path is not valid.</exception>
    public static StorageGroup Named(string path)
    {
        CheckPath(path);
        return new StorageGroup(path, 0);
    }

    /// <summary>Creates an indexed group, with a fixed number of numbered slots.</summary>
    /// <param name="path">The logical path.</param>
    /// <param name="slotCount">The number of slots, from 1 to <see cref="MaxSlotCount"/>.</param>
    /// <returns>The group.</returns>
    /// <exception cref="ArgumentException">The path is not valid.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slotCount"/> is out of its bounds.</exception>
    public static StorageGroup Indexed(string path, int slotCount)
    {
        CheckPath(path);
        ArgumentOutOfRangeException.ThrowIfLessThan(slotCount, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(slotCount, MaxSlotCount);
        return new StorageGroup(path, slotCount);
    }

    /// <summary>Tells whether a text is a valid path of a group.</summary>
    /// <param name="path">The text.</param>
    /// <returns><see langword="true"/> when it is valid.</returns>
    public static bool IsValidPath(string? path) => path is not null && FindPathError(path) is null;

    /// <inheritdoc/>
    public bool Equals(StorageGroup other) => string.Equals(Path, other.Path, StringComparison.Ordinal) && SlotCount == other.SlotCount;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is StorageGroup other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Path is null ? 0 : StringComparer.Ordinal.GetHashCode(Path), SlotCount);

    /// <inheritdoc/>
    public override string ToString() => IsIndexed ? $"{Path} [{SlotCount} slots]" : Path ?? string.Empty;

    /// <summary>Tells whether two groups are the same.</summary>
    /// <param name="left">A group.</param>
    /// <param name="right">Another group.</param>
    /// <returns><see langword="true"/> when they are equal.</returns>
    public static bool operator ==(StorageGroup left, StorageGroup right) => left.Equals(right);

    /// <summary>Tells whether two groups differ.</summary>
    /// <param name="left">A group.</param>
    /// <param name="right">Another group.</param>
    /// <returns><see langword="true"/> when they are not equal.</returns>
    public static bool operator !=(StorageGroup left, StorageGroup right) => !left.Equals(right);

    private static void CheckPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (FindPathError(path) is { } error)
        {
            throw new ArgumentException($"'{path}' is not a valid storage group path: {error}.", nameof(path));
        }
    }

    private static string? FindPathError(string path)
    {
        if (path.Length == 0)
        {
            return "it is empty";
        }

        if (path.Length > MaxPathLength)
        {
            return $"it is longer than {MaxPathLength} characters";
        }

        int start = 0;
        for (int i = 0; i <= path.Length; i++)
        {
            if (i < path.Length && path[i] != '/')
            {
                char c = path[i];
                if (!(c is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '-'))
                {
                    return $"'{c}' is not allowed; use lowercase letters, digits, '.', '_' and '-'";
                }

                continue;
            }

            int length = i - start;
            if (length == 0)
            {
                return "a segment is empty";
            }

            if (length > MaxSegmentLength)
            {
                return $"a segment is longer than {MaxSegmentLength} characters";
            }

            if (path[start] == '.')
            {
                return "a segment starts with '.'";
            }

            start = i + 1;
        }

        return null;
    }
}

/// <summary>
/// A key of the storage contract: a group and one of its slots. The slot of
/// a named group is a text, the slot of an indexed group a number.
/// </summary>
/// <remarks>
/// A slot name has from 1 to <see cref="MaxNameLength"/> characters, none of
/// them a control character. Names are compared ordinally, case included.
/// </remarks>
public readonly struct StorageKey : IEquatable<StorageKey>
{
    /// <summary>The longest name of a slot, in characters.</summary>
    public const int MaxNameLength = 200;

    private StorageKey(StorageGroup group, string? name, int index)
    {
        Group = group;
        Name = name;
        Index = index;
    }

    /// <summary>Gets the group.</summary>
    public StorageGroup Group { get; }

    /// <summary>Gets the name of the slot in a named group, or <see langword="null"/> in an indexed group.</summary>
    public string? Name { get; }

    /// <summary>Gets the number of the slot in an indexed group, or -1 in a named group.</summary>
    public int Index { get; }

    /// <summary>Creates the key of a slot of a named group.</summary>
    /// <param name="group">The group, named.</param>
    /// <param name="name">The name of the slot.</param>
    /// <returns>The key.</returns>
    /// <exception cref="ArgumentException">The group is indexed or not valid, or the name is not valid.</exception>
    public static StorageKey Named(StorageGroup group, string name)
    {
        if (!group.IsValid || group.IsIndexed)
        {
            throw new ArgumentException($"Group '{group}' is not a named group.", nameof(group));
        }

        ArgumentNullException.ThrowIfNull(name);
        if (!IsValidName(name))
        {
            throw new ArgumentException($"'{name}' is not a valid slot name: it needs 1 to {MaxNameLength} characters, none of them a control character.", nameof(name));
        }

        return new StorageKey(group, name, -1);
    }

    /// <summary>Creates the key of a slot of an indexed group.</summary>
    /// <param name="group">The group, indexed.</param>
    /// <param name="index">The number of the slot, from 0 to <see cref="StorageGroup.SlotCount"/> excluded.</param>
    /// <returns>The key.</returns>
    /// <exception cref="ArgumentException">The group is named or not valid.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is out of the slots of the group.</exception>
    public static StorageKey Indexed(StorageGroup group, int index)
    {
        if (!group.IsIndexed)
        {
            throw new ArgumentException($"Group '{group}' is not an indexed group.", nameof(group));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, group.SlotCount);
        return new StorageKey(group, null, index);
    }

    /// <summary>Tells whether a text is a valid slot name.</summary>
    /// <param name="name">The text.</param>
    /// <returns><see langword="true"/> when it is valid.</returns>
    public static bool IsValidName(string? name)
    {
        if (name is null || name.Length is 0 or > MaxNameLength)
        {
            return false;
        }

        foreach (char c in name)
        {
            if (char.IsControl(c))
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc/>
    public bool Equals(StorageKey other) => Group.Equals(other.Group) && string.Equals(Name, other.Name, StringComparison.Ordinal) && Index == other.Index;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is StorageKey other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Group, Name is null ? 0 : StringComparer.Ordinal.GetHashCode(Name), Index);

    /// <inheritdoc/>
    public override string ToString() => Name is null ? $"{Group.Path}#{Index}" : $"{Group.Path}:{Name}";

    /// <summary>Tells whether two keys are the same.</summary>
    /// <param name="left">A key.</param>
    /// <param name="right">Another key.</param>
    /// <returns><see langword="true"/> when they are equal.</returns>
    public static bool operator ==(StorageKey left, StorageKey right) => left.Equals(right);

    /// <summary>Tells whether two keys differ.</summary>
    /// <param name="left">A key.</param>
    /// <param name="right">Another key.</param>
    /// <returns><see langword="true"/> when they are not equal.</returns>
    public static bool operator !=(StorageKey left, StorageKey right) => !left.Equals(right);
}
