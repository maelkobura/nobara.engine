// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Resources;
using Nobara.Items;
using Nobara.Storage.Records;

namespace Nobara.Storage;

/// <summary>
/// The table of the component sets of one context. It holds the set of each
/// item without differences for good, and the other sets weakly: a set that
/// no stack holds any more is collected, and its entry is swept later.
/// </summary>
/// <remarks>
/// <para>
/// Interning may happen on any thread, such as in the jobs that read a save:
/// the table takes a lock. Comparing stacks never touches it.
/// </para>
/// <para>
/// Dead entries are swept once the table has twice as many entries as it had
/// live ones after the previous sweep, and at least <see cref="MinimumSweep"/>:
/// the cost of a sweep is spread over the sets interned since, and one sweep
/// walks the entries once, without moving any set.
/// </para>
/// </remarks>
internal sealed class StackInterner
{
    /// <summary>The number of entries below which the table is never swept.</summary>
    internal const int MinimumSweep = 1024;

    private readonly Lock _lock = new();
    private readonly Dictionary<int, List<WeakReference<StackComponents>>> _buckets = [];
    private StackComponents?[] _defaults = [];
    private readonly FreeProperty? _uniqueProperty;
    private readonly IItemRegistry _items;
    private Uniqueness?[] _unique = [];
    private int _entries;
    private int _nextSweep = MinimumSweep;

    public StackInterner(IItemRegistry items, ItemComponentType<UniqueItemId> identity, FreeProperty? uniqueProperty)
    {
        _items = items;
        Identity = identity;
        _uniqueProperty = uniqueProperty;
    }

    /// <summary>Gets the component type of the unique identity.</summary>
    public ItemComponentType<UniqueItemId> Identity { get; }

    /// <summary>Gets the item that stands for unknown ones, whose stacks never merge.</summary>
    public ItemType Placeholder => _items.Placeholder;

    /// <summary>Gets the number of entries, dead or alive, of the weak part of the table.</summary>
    public int Entries
    {
        get
        {
            lock (_lock)
            {
                return _entries;
            }
        }
    }

    /// <summary>Gets the number of sets of the weak part that are still alive.</summary>
    /// <returns>The number of live sets.</returns>
    public int CountAlive()
    {
        lock (_lock)
        {
            int alive = 0;
            foreach (List<WeakReference<StackComponents>> bucket in _buckets.Values)
            {
                foreach (WeakReference<StackComponents> entry in bucket)
                {
                    if (entry.TryGetTarget(out _))
                    {
                        alive++;
                    }
                }
            }

            return alive;
        }
    }

    /// <summary>Gets the set of an item without differences.</summary>
    public StackComponents Default(ItemType item)
    {
        StackComponents?[] defaults = Volatile.Read(ref _defaults);
        if ((uint)item.Index < (uint)defaults.Length && defaults[item.Index] is { } known && ReferenceEquals(known.Item, item))
        {
            return known;
        }

        lock (_lock)
        {
            defaults = _defaults;
            if (item.Index >= defaults.Length)
            {
                Array.Resize(ref defaults, Math.Max(item.Index + 1, defaults.Length * 2));
            }
            else if (defaults[item.Index] is { } existing && ReferenceEquals(existing.Item, item))
            {
                return existing;
            }
            else
            {
                defaults = (StackComponents?[])defaults.Clone();
            }

            var created = new StackComponents(this, item, ItemComponents.Empty, [], []);
            defaults[item.Index] = created;
            Volatile.Write(ref _defaults, defaults);
            return created;
        }
    }

    /// <summary>Gets the interned set of an item with differences, which the caller has normalized.</summary>
    /// <param name="item">The item.</param>
    /// <param name="changed">The values that differ from the defaults of the item.</param>
    /// <param name="removed">The default components removed, sorted by name.</param>
    /// <param name="unknown">The components of absent modules, sorted by name.</param>
    /// <param name="original">What a save holds of the stack when its item is unknown, without its count; never changed after.</param>
    /// <returns>The set that every stack with these differences shares.</returns>
    public StackComponents Intern(ItemType item, ItemComponents changed, ItemComponentType[] removed, UnknownComponent[] unknown, ItemStackRecord? original = null)
    {
        if (changed.Count == 0 && removed.Length == 0 && unknown.Length == 0 && original is null)
        {
            return Default(item);
        }

        var candidate = new StackComponents(this, item, changed, removed, unknown, original);
        lock (_lock)
        {
            if (!_buckets.TryGetValue(candidate.Hash, out List<WeakReference<StackComponents>>? bucket))
            {
                bucket = [];
                _buckets.Add(candidate.Hash, bucket);
            }

            foreach (WeakReference<StackComponents> entry in bucket)
            {
                if (entry.TryGetTarget(out StackComponents? existing) && existing.SameAs(candidate))
                {
                    return existing;
                }
            }

            bucket.Add(new WeakReference<StackComponents>(candidate));
            _entries++;
            if (_entries >= _nextSweep)
            {
                Sweep();
            }

            return candidate;
        }
    }

    /// <summary>
    /// Tells whether an item receives a unique identity: whether its resource
    /// sets the free property <c>UniqueIdentity</c>. The answer is kept with the
    /// resource it was read from, and read again once the item reloads.
    /// </summary>
    public bool IsUnique(ItemType item)
    {
        Uniqueness?[] known = Volatile.Read(ref _unique);
        if ((uint)item.Index < (uint)known.Length && known[item.Index] is { } entry && ReferenceEquals(entry.Data, item.Data))
        {
            return entry.Unique;
        }

        bool unique = _uniqueProperty is not null && _uniqueProperty.TryGet(item.Data, out GenericElement? element)
            && element.Value is { } value && value.TryGetBoolean(out bool set) && set;
        lock (_lock)
        {
            Uniqueness?[] copy = _unique;
            copy = item.Index < copy.Length ? (Uniqueness?[])copy.Clone() : [.. copy, .. new Uniqueness?[item.Index + 1 - copy.Length]];
            copy[item.Index] = new Uniqueness(item.Data, unique);
            Volatile.Write(ref _unique, copy);
        }

        return unique;
    }

    /// <summary>Gets the set of an item with effective components, as a stack would have them.</summary>
    /// <param name="item">The item.</param>
    /// <param name="components">The components the stack has, defaults included.</param>
    /// <returns>The interned set of the differences.</returns>
    public StackComponents FromComponents(ItemType item, ItemComponents components)
    {
        ItemComponents defaults = item.Components;
        ItemComponents changed = ItemComponents.Empty;
        foreach (ItemComponentType type in components.Types)
        {
            object value = components.GetValue(type)!;
            object? fallback = defaults.GetValue(type);
            if (fallback is null || !type.AreEqual(fallback, value))
            {
                changed = changed.WithValue(type, value);
            }
        }

        var removed = new List<ItemComponentType>();
        foreach (ItemComponentType type in defaults.Types)
        {
            if (!components.Contains(type))
            {
                removed.Add(type);
            }
        }

        return Intern(item, changed, Sorted(removed), []);
    }

    /// <summary>Gets the set with a component set to a value.</summary>
    public StackComponents WithValue(StackComponents set, ItemComponentType type, object value)
    {
        object? fallback = set.Item.Components.GetValue(type);
        ItemComponents changed = fallback is not null && type.AreEqual(fallback, value)
            ? set.Changed.Without(type)
            : set.Changed.WithValue(type, value);
        ItemComponentType[] removed = Remove(set.RemovedSpan, type);
        return ReferenceEquals(changed, set.Changed) && removed.Length == set.RemovedSpan.Length
            ? set
            : Intern(set.Item, changed, removed, set.UnknownSpan.ToArray(), set.Original);
    }

    /// <summary>Gets the set without a component.</summary>
    public StackComponents WithoutValue(StackComponents set, ItemComponentType type)
    {
        ItemComponents changed = set.Changed.Without(type);
        ItemComponentType[] removed = set.RemovedSpan.ToArray();
        if (set.Item.Components.Contains(type) && Array.IndexOf(removed, type) < 0)
        {
            removed = Sorted([.. removed, type]);
        }

        return ReferenceEquals(changed, set.Changed) && removed.Length == set.RemovedSpan.Length
            ? set
            : Intern(set.Item, changed, removed, set.UnknownSpan.ToArray(), set.Original);
    }

    /// <summary>Gets the set where a component has the default of the item.</summary>
    public StackComponents Reset(StackComponents set, ItemComponentType type)
    {
        ItemComponents changed = set.Changed.Without(type);
        ItemComponentType[] removed = Remove(set.RemovedSpan, type);
        return ReferenceEquals(changed, set.Changed) && removed.Length == set.RemovedSpan.Length
            ? set
            : Intern(set.Item, changed, removed, set.UnknownSpan.ToArray(), set.Original);
    }

    /// <summary>Sorts component types by name, the order of <see cref="StackComponents.Removed"/>.</summary>
    internal static ItemComponentType[] Sorted(IEnumerable<ItemComponentType> types)
    {
        ItemComponentType[] sorted = [.. types];
        Array.Sort(sorted, (a, b) => string.CompareOrdinal(a.Name, b.Name));
        return sorted;
    }

    private static ItemComponentType[] Remove(ReadOnlySpan<ItemComponentType> removed, ItemComponentType type)
    {
        int index = removed.IndexOf(type);
        if (index < 0)
        {
            return removed.ToArray();
        }

        var result = new ItemComponentType[removed.Length - 1];
        removed[..index].CopyTo(result);
        removed[(index + 1)..].CopyTo(result.AsSpan(index));
        return result;
    }

    /// <summary>Removes the entries of the sets that were collected. Call it with the lock held.</summary>
    private void Sweep()
    {
        List<int>? emptied = null;
        int alive = 0;
        foreach ((int hash, List<WeakReference<StackComponents>> bucket) in _buckets)
        {
            bucket.RemoveAll(entry => !entry.TryGetTarget(out _));
            alive += bucket.Count;
            if (bucket.Count == 0)
            {
                (emptied ??= []).Add(hash);
            }
        }

        if (emptied is not null)
        {
            foreach (int hash in emptied)
            {
                _buckets.Remove(hash);
            }
        }

        _entries = alive;
        _nextSweep = Math.Max(MinimumSweep, alive * 2);
    }

    /// <summary>Whether an item receives a unique identity, as its resource said.</summary>
    private sealed record Uniqueness(ResourceData Data, bool Unique);
}
