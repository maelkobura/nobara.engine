// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Items;

namespace Nobara.Storage;

/// <summary>
/// Creates stacks of items, interns their components, and gives unique
/// identities. There is one
/// per context; resolve it with <c>context.Resolve&lt;IItemStacks&gt;()</c>
/// once nStorage has started.
/// </summary>
/// <remarks>
/// <para>
/// The table of interned components belongs to the context: a set that no
/// stack holds any more is collected, and its entry swept later. Creating stacks
/// may happen on any thread; giving identities happens on the loop
/// thread.
/// </para>
/// </remarks>
public interface IItemStacks
{
    /// <summary>Gets the component type <c>nobara.storage.size</c>: the cells an item covers in a spatial grid.</summary>
    ItemComponentType<ItemSize> Size { get; }

    /// <summary>Gets the component type <c>nobara.storage.identity</c>: the unique identity of one item.</summary>
    ItemComponentType<UniqueItemId> Identity { get; }

    /// <summary>
    /// Gets the identity that the next unique item receives. It starts at 1,
    /// only grows, and is saved with the world when nSave is present.
    /// </summary>
    ulong NextIdentity { get; }

    /// <summary>
    /// Creates a stack with the default components of its item. On a server,
    /// or without a connection to one, an item with the free property
    /// <c>UniqueIdentity</c> receives its identity.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="count">The number of items, from 1 to the maximum of the stack.</param>
    /// <returns>The stack.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The number is below 1 or above the maximum.</exception>
    ItemStack Create(ItemType item, int count = 1);

    /// <summary>
    /// Creates a stack with given components: those that differ from the
    /// defaults of the item become the differences of the stack, and the
    /// defaults it lacks are removed.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="count">The number of items, from 1 to the maximum of the stack.</param>
    /// <param name="components">Every component of the stack, defaults included. A unique identity among them is refused.</param>
    /// <returns>The stack.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The number is below 1 or above the maximum.</exception>
    /// <exception cref="ArgumentException">The components hold a unique identity.</exception>
    ItemStack Create(ItemType item, int count, ItemComponents components);

    /// <summary>Tells whether an item receives a unique identity: whether its resource sets the free property <c>UniqueIdentity</c>.</summary>
    /// <param name="item">The item.</param>
    /// <returns><see langword="true"/> when its stacks hold one item each, with an identity.</returns>
    bool HasUniqueIdentity(ItemType item);

    /// <summary>
    /// Gives a stack of one item a new unique identity, from the counter of
    /// the world. Call it on the server, on the loop thread.
    /// </summary>
    /// <param name="stack">A stack of one item without an identity.</param>
    /// <returns>The stack with its identity.</returns>
    /// <exception cref="InvalidOperationException">The stack is empty, holds more than one item, or has an identity; or this context is a client connected to a server.</exception>
    ItemStack AssignIdentity(in ItemStack stack);

    /// <summary>Gets the size of a stack in a spatial grid: its component <c>nobara.storage.size</c>, or one cell.</summary>
    /// <param name="stack">The stack, not empty.</param>
    /// <returns>The size.</returns>
    ItemSize GetSize(in ItemStack stack);
}
