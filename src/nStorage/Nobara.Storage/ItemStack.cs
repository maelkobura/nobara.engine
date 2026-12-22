// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Items;

namespace Nobara.Storage;

/// <summary>
/// A stack of items: an item, a quantity, and the components of the stack,
/// as an interned <see cref="StackComponents"/>. A stack is a value that never
/// changes: every operation returns another stack.
/// </summary>
/// <remarks>
/// <para>
/// Create stacks with <see cref="IItemStacks"/>. The default value is the
/// empty stack: no item, a quantity of 0.
/// </para>
/// <para>
/// Two stacks merge when they have the same item and the same components:
/// <see cref="CanStackWith"/> compares two references and allocates nothing,
/// and so do <see cref="Equals(ItemStack)"/> and the properties.
/// </para>
/// <para>
/// A stack with a <see cref="Identity">unique identity</see> holds one item.
/// Copying the struct copies its identity: whoever stores stacks keeps a
/// stack with an identity in one place. A transaction refuses to put it twice in
/// the inventories that it changes; it does not search the others.
/// </para>
/// </remarks>
public readonly struct ItemStack : IEquatable<ItemStack>
{
    private readonly StackComponents? _components;

    internal ItemStack(StackComponents components, int count)
    {
        _components = components;
        Count = count;
    }

    /// <summary>Gets the empty stack.</summary>
    public static ItemStack Empty => default;

    /// <summary>Gets whether the stack is empty: no item.</summary>
    public bool IsEmpty
    {
        [HotPath]
        get => _components is null;
    }

    /// <summary>Gets the number of items, from 1 to <see cref="MaxCount"/>; 0 for the empty stack.</summary>
    public int Count { get; }

    /// <summary>Gets the item.</summary>
    /// <exception cref="InvalidOperationException">The stack is empty.</exception>
    public ItemType Item
    {
        [HotPath]
        get => Set.Item;
    }

    /// <summary>Gets the interned differences of the stack from the default components of its item.</summary>
    /// <exception cref="InvalidOperationException">The stack is empty.</exception>
    public StackComponents Differences
    {
        [HotPath]
        get => Set;
    }

    /// <summary>Gets the effective components: those of the item, with the differences of the stack.</summary>
    /// <exception cref="InvalidOperationException">The stack is empty.</exception>
    public ItemComponents Components => Set.Components;

    /// <summary>Gets the unique identity of the stack, or <see langword="null"/>.</summary>
    public UniqueItemId? Identity => _components?.Identity;

    /// <summary>
    /// Gets the largest number of items of the stack: 1 for an item with a
    /// unique identity, otherwise the maximum stack size of the item. An
    /// inventory may lower it for a section or a slot.
    /// </summary>
    /// <exception cref="InvalidOperationException">The stack is empty.</exception>
    public int MaxCount
    {
        get
        {
            StackComponents set = Set;
            return set.Identity is not null || set.Owner.IsUnique(set.Item) ? 1 : set.Item.MaxStack;
        }
    }

    private StackComponents Set
    {
        [HotPath]
        get => _components ?? throw new InvalidOperationException("The stack is empty.");
    }

    /// <summary>Compares two stacks: same item, components, and count.</summary>
    public static bool operator ==(ItemStack left, ItemStack right) => left.Equals(right);

    /// <summary>Compares two stacks: another item, other components, or another count.</summary>
    public static bool operator !=(ItemStack left, ItemStack right) => !left.Equals(right);

    /// <summary>
    /// Tells whether this stack and another can merge into one: neither is
    /// empty, they have the same item and the same components, and neither has
    /// a unique identity. The count is not compared. A stack of the
    /// placeholder (<see cref="IItemRegistry.Placeholder"/>) merges with none:
    /// it stands for an item that the context does not know.
    /// </summary>
    /// <param name="other">The other stack.</param>
    /// <returns><see langword="true"/> when they merge.</returns>
    [HotPath]
    public bool CanStackWith(in ItemStack other) =>
        _components is not null && ReferenceEquals(_components, other._components) && _components.Identity is null && !_components.IsPlaceholder;

    /// <summary>Returns the stack with another number of items.</summary>
    /// <param name="count">The number, from 1 to <see cref="MaxCount"/>.</param>
    /// <returns>The stack.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The number is below 1 or above <see cref="MaxCount"/>.</exception>
    /// <exception cref="InvalidOperationException">The stack is empty.</exception>
    public ItemStack WithCount(int count)
    {
        StackComponents set = Set;
        CheckCount(count, MaxCount);
        return new ItemStack(set, count);
    }

    /// <summary>Splits the stack in two.</summary>
    /// <param name="count">The number of items to take, from 1 to <see cref="Count"/>.</param>
    /// <returns>The items taken, and the rest: the empty stack when every item is taken. A unique identity goes with the items taken, and is never copied.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The number is below 1 or above <see cref="Count"/>.</exception>
    /// <exception cref="InvalidOperationException">The stack is empty.</exception>
    public (ItemStack Taken, ItemStack Left) Split(int count)
    {
        StackComponents set = Set;
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, Count);
        return count == Count ? (this, Empty) : (new ItemStack(set, count), new ItemStack(set, Count - count));
    }

    /// <summary>Returns the stack with a component set to a value, added or replaced.</summary>
    /// <typeparam name="T">The type of the values.</typeparam>
    /// <param name="type">The type of the component.</param>
    /// <param name="value">The value. The default value of the item makes the component a difference no more.</param>
    /// <returns>The stack.</returns>
    /// <exception cref="ArgumentException">The type is the unique identity, which <see cref="IItemStacks.AssignIdentity"/> gives.</exception>
    /// <exception cref="InvalidOperationException">The stack is empty.</exception>
    public ItemStack With<T>(ItemComponentType<T> type, T value)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(value);
        StackComponents set = Set;
        if (ReferenceEquals(type, set.Owner.Identity))
        {
            throw new ArgumentException("A unique identity is given by IItemStacks.AssignIdentity, never set.", nameof(type));
        }

        return new ItemStack(set.Owner.WithValue(set, type, value), Count);
    }

    /// <summary>Returns the stack without a component, whether the item or the stack gave it.</summary>
    /// <param name="type">The type of the component.</param>
    /// <returns>The stack; this one when it does not have the component.</returns>
    /// <exception cref="ArgumentException">The type is the unique identity, which a stack keeps.</exception>
    /// <exception cref="InvalidOperationException">The stack is empty.</exception>
    public ItemStack Without(ItemComponentType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        StackComponents set = Set;
        if (ReferenceEquals(type, set.Owner.Identity))
        {
            throw new ArgumentException("A stack keeps its unique identity.", nameof(type));
        }

        return new ItemStack(set.Owner.WithoutValue(set, type), Count);
    }

    /// <summary>Returns the stack with the default value of the item for a component: the difference is dropped.</summary>
    /// <param name="type">The type of the component.</param>
    /// <returns>The stack; this one when the component does not differ.</returns>
    /// <exception cref="ArgumentException">The type is the unique identity, which a stack keeps.</exception>
    /// <exception cref="InvalidOperationException">The stack is empty.</exception>
    public ItemStack Reset(ItemComponentType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        StackComponents set = Set;
        if (ReferenceEquals(type, set.Owner.Identity))
        {
            throw new ArgumentException("A stack keeps its unique identity.", nameof(type));
        }

        return new ItemStack(set.Owner.Reset(set, type), Count);
    }

    /// <inheritdoc/>
    [HotPath]
    public bool Equals(ItemStack other) => ReferenceEquals(_components, other._components) && Count == other.Count;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is ItemStack other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => _components is null ? 0 : HashCode.Combine(_components.Hash, Count);

    /// <summary>Returns the count, the item, and the differences.</summary>
    /// <returns>For example <c>3 × item:example.steak</c>, or <c>empty</c>.</returns>
    public override string ToString() => _components is null ? "empty" : $"{Count} × {_components}";

    /// <summary>Checks a number of items against a maximum.</summary>
    internal static void CheckCount(int count, int max)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, max);
    }
}
