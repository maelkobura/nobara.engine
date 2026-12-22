// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Items;
using Nobara.Network;
using Nobara.Storage.Records;

namespace Nobara.Storage;

/// <summary>
/// Creates stacks of items, interns their components, gives unique
/// identities, and writes stacks to a save and to the network. There is one
/// per context; resolve it with <c>context.Resolve&lt;IItemStacks&gt;()</c>
/// once nStorage has started.
/// </summary>
/// <remarks>
/// <para>
/// The table of interned components belongs to the context: a set that no
/// stack holds any more is collected, and its entry swept later. Creating and
/// reading stacks may happen on any thread, such as in the jobs that read a
/// save; giving identities happens on the loop thread.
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

    /// <summary>
    /// Writes a stack as a save holds it: the item by its object identifier,
    /// and each difference by the name of its type, with the version and the
    /// message of its value.
    /// </summary>
    /// <param name="stack">The stack, not empty.</param>
    /// <returns>The record.</returns>
    /// <exception cref="ItemComponentNotSerializableException">A component that differs has no protobuf message.</exception>
    ItemStackRecord ToRecord(in ItemStack stack);

    /// <summary>
    /// Reads a stack that <see cref="ToRecord"/> wrote, possibly in a context
    /// with other indices. A component of a module absent from this context
    /// is kept as it is, and written again unchanged. So is a stack whose
    /// item no module of this context defines: it is read as a stack of the
    /// placeholder (<see cref="IItemRegistry.Placeholder"/>), with the same
    /// number of items, which <see cref="ToRecord"/> writes as the stack it
    /// stands for.
    /// </summary>
    /// <param name="record">The record.</param>
    /// <returns>The stack.</returns>
    /// <exception cref="ItemStackFormatException">The record holds no item, or holds a value that is not a valid message of its type.</exception>
    ItemStack FromRecord(ItemStackRecord record);

    /// <summary>
    /// Writes a stack to the network: the item by its session index, and each
    /// difference by the session index of its type and the message of its
    /// value. The components of absent modules, and what a placeholder stands
    /// for, are left out. The empty stack takes one byte.
    /// </summary>
    /// <param name="writer">The writer.</param>
    /// <param name="stack">The stack.</param>
    /// <param name="connection">The connection the bytes go to, whose session tables translate the indices.</param>
    /// <exception cref="ItemComponentNotSerializableException">A component that differs has no protobuf message.</exception>
    /// <exception cref="InvalidOperationException">The session tables of the connection have not arrived, or the server lacks the item or a component.</exception>
    void Write(ref BitWriter writer, in ItemStack stack, NetworkConnection connection);

    /// <summary>
    /// Reads a stack that <see cref="Write"/> wrote on the other side. A
    /// server refuses a unique identity that a client sends, and every side
    /// refuses more items than the maximum of the item.
    /// </summary>
    /// <param name="reader">The reader.</param>
    /// <param name="connection">The connection the bytes came from.</param>
    /// <param name="stack">The stack, or the empty stack when the bytes are not valid.</param>
    /// <returns><see langword="true"/> when the bytes are a valid stack; otherwise the reader is marked failed.</returns>
    bool TryRead(ref BitReader reader, NetworkConnection connection, out ItemStack stack);
}

/// <summary>A stack that a save holds cannot be read.</summary>
public sealed class ItemStackFormatException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What is wrong.</param>
    public ItemStackFormatException(string message)
        : base(message)
    {
    }
}
