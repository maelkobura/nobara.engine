// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Items;

namespace Nobara.Storage;

/// <summary>
/// The item of a stack and how its components differ from the default
/// components of the item: values changed or added, and components removed.
/// A set is interned:
/// every stack of the same item with the same differences holds the same
/// object, so that comparing two stacks compares two references.
/// </summary>
/// <remarks>
/// <para>
/// A set never changes. The operations of <see cref="ItemStack"/> that
/// change a component return a stack with another set, taken from the same
/// table.
/// </para>
/// <para>
/// A change equal to the default value of the item is not a difference: a
/// stack that sets it holds the set of the item alone.
/// </para>
/// </remarks>
public sealed class StackComponents
{
    private readonly ItemComponentType[] _removed;
    private readonly int _hash;
    private Effective? _effective;

    internal StackComponents(StackInterner owner, ItemType item, ItemComponents changed, ItemComponentType[] removed)
    {
        Owner = owner;
        Item = item;
        Changed = changed;
        _removed = removed;
        Removed = Array.AsReadOnly(removed);
        Identity = changed.TryGet(owner.Identity, out UniqueItemId identity) ? identity : null;
        _hash = ComputeHash();
    }

    /// <summary>Gets the item.</summary>
    public ItemType Item { get; }

    /// <summary>Gets the components whose value differs from the default of the item, or that the item does not have.</summary>
    public ItemComponents Changed { get; }

    /// <summary>Gets the default components of the item that the stack does not have, sorted by name.</summary>
    public IReadOnlyList<ItemComponentType> Removed { get; }

    /// <summary>Gets the unique identity of the stack, or <see langword="null"/> when it has none.</summary>
    public UniqueItemId? Identity { get; }

    /// <summary>Gets whether the stack has the default components of its item, and nothing else.</summary>
    public bool IsDefault => Changed.Count == 0 && _removed.Length == 0;

    /// <summary>
    /// Gets the effective components: the default components of the item,
    /// with the changes applied. Computed once, then again only when the item
    /// reloads with other defaults.
    /// </summary>
    public ItemComponents Components
    {
        get
        {
            ItemComponents defaults = Item.Components;
            Effective? effective = _effective;
            return effective is not null && ReferenceEquals(effective.Defaults, defaults) ? effective.Components : Compute(defaults);
        }
    }

    internal StackInterner Owner { get; }

    internal ReadOnlySpan<ItemComponentType> RemovedSpan => _removed;

    /// <summary>Returns the item and the names of the differences.</summary>
    /// <returns>For example <c>item:example.sword {+example.tools.durability, -example.food.edible}</c>.</returns>
    public override string ToString()
    {
        if (IsDefault)
        {
            return Item.ObjectId;
        }

        IEnumerable<string> names = Changed.Types.Select(t => "+" + t.Name)
            .Concat(_removed.Select(t => "-" + t.Name));
        return Item.ObjectId + " {" + string.Join(", ", names) + "}";
    }

    /// <summary>Tells whether two sets hold the same differences, before interning.</summary>
    internal bool SameAs(StackComponents other)
    {
        if (_hash != other._hash || !ReferenceEquals(Item, other.Item) || _removed.Length != other._removed.Length)
        {
            return false;
        }

        for (int i = 0; i < _removed.Length; i++)
        {
            if (!ReferenceEquals(_removed[i], other._removed[i]))
            {
                return false;
            }
        }

        return Changed.Equals(other.Changed);
    }

    /// <summary>Gets the hash of the differences, computed once.</summary>
    internal int Hash => _hash;

    private ItemComponents Compute(ItemComponents defaults)
    {
        ItemComponents components = defaults;
        foreach (ItemComponentType type in _removed)
        {
            components = components.Without(type);
        }

        foreach (ItemComponentType type in Changed.Types)
        {
            components = components.WithValue(type, Changed.GetValue(type)!);
        }

        // One object, so that another thread never sees the components of other defaults.
        _effective = new Effective(defaults, components);
        return components;
    }

    private int ComputeHash()
    {
        var hash = default(HashCode);
        hash.Add(Item.Index);
        hash.Add(Changed.GetHashCode());
        foreach (ItemComponentType type in _removed)
        {
            hash.Add(type.Name, StringComparer.Ordinal);
        }

        return hash.ToHashCode();
    }

    private sealed record Effective(ItemComponents Defaults, ItemComponents Components);
}
