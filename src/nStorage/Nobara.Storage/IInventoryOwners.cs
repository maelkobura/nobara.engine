// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;

namespace Nobara.Storage;

/// <summary>
/// The inventories of a server that belong to a block, an entity, a player,
/// or a key of the world. Each is saved with its owner when nSave is active.
/// Resolve it with <c>context.Resolve&lt;IInventoryOwners&gt;()</c>, on a
/// server only: a client receives the inventories that the server opens to it.
/// </summary>
/// <remarks>
/// <para>
/// An inventory is created at its first use, by <see cref="GetOrCreate"/>. It
/// lasts as long as its owner is in memory: it is then closed
/// (<see cref="Inventory.IsClosed"/>), its subscribers and its rules are
/// removed, and the clients that receive it stop. Once the owner is back,
/// <see cref="TryGet"/> gives another object with the same content: do not
/// keep an <see cref="Inventory"/> longer than its owner stays.
/// </para>
/// <para>Use it on the loop thread of its context.</para>
/// </remarks>
public interface IInventoryOwners
{
    /// <summary>Tells whether owners of a kind can have an inventory: whether the module they need is in the distribution.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns><see langword="true"/> when the module of the kind is active.</returns>
    bool Supports(InventoryOwnerKind kind);

    /// <summary>Gets the layout that the definition of an owner names: the free property <c>&lt;Inventory&gt;</c> of a block, or the component <c>nobara.storage.inventory</c> of an entity.</summary>
    /// <param name="owner">The owner.</param>
    /// <returns>The layout; <see langword="null"/> when the definition names none, when the owner is not in memory, and for a player or a key.</returns>
    /// <exception cref="InvalidOperationException">The kind of the owner is not supported.</exception>
    InventoryLayout? GetLayout(InventoryOwner owner);

    /// <summary>Finds the inventory of an owner, without creating one.</summary>
    /// <param name="owner">The owner.</param>
    /// <param name="inventory">The inventory, or <see langword="null"/>.</param>
    /// <returns><see langword="false"/> when the owner is not in memory or has none yet, or when the save holds one whose layout is not known: <see cref="GetOrCreate"/> with a layout gives it.</returns>
    /// <remarks>In a tick system, declare the data read: <c>IVoxelWorlds.ChunkAccess</c> for a block, or the component <c>nobara.storage.inventory</c> for an entity.</remarks>
    /// <exception cref="InvalidOperationException">The kind of the owner is not supported, nStorage has not started, or the owner is a key and the session has not started.</exception>
    bool TryGet(InventoryOwner owner, [NotNullWhen(true)] out Inventory? inventory);

    /// <summary>Gets the inventory of an owner, and creates it, empty, when it has none.</summary>
    /// <param name="owner">The owner, in memory: a block of a loaded chunk, an entity alive, a connected player, or a key.</param>
    /// <param name="layout">The layout, or <see langword="null"/> for the one of its definition, then the one that the save names. An inventory in use keeps the one it has.</param>
    /// <returns>The inventory.</returns>
    /// <remarks>
    /// Creating the inventory of a block or of an entity writes its chunk or
    /// its component: in a tick system, declare the data written
    /// (<c>IVoxelWorlds.ChunkAccess</c>, or the component
    /// <c>nobara.storage.inventory</c>). An entity without the component
    /// receives it, which changes the structure of its world.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The kind is not supported, the owner is not in memory, the owner is a key and the session has not started, or no layout is given or known.</exception>
    Inventory GetOrCreate(InventoryOwner owner, InventoryLayout? layout = null);

    /// <summary>
    /// Destroys the inventory of a player or of a key, whose owner does not
    /// tell when it goes, such as the vault of a guild that is dissolved. The
    /// subscribers of <see cref="SubscribeDestroyed"/> receive its content.
    /// </summary>
    /// <param name="owner">The player and the name, or the key.</param>
    /// <returns><see langword="false"/> when there is none.</returns>
    /// <exception cref="ArgumentException">The owner is a block or an entity, whose inventory goes with it.</exception>
    /// <exception cref="InvalidOperationException">The kind is not supported, or the owner is a key and the session has not started.</exception>
    bool Destroy(InventoryOwner owner);

    /// <summary>
    /// Calls a handler with the content of each inventory whose owner is
    /// destroyed: a block broken or replaced, an entity destroyed. Without any
    /// handler, the content is lost.
    /// </summary>
    /// <param name="module">The module that subscribes: an exception of the handler follows its error policy, and the handler is not called while the module is disabled.</param>
    /// <param name="handler">The handler.</param>
    /// <returns>The registration; dispose it to unsubscribe.</returns>
    /// <remarks>
    /// The handler runs at the start of the next frame, outside any tick,
    /// before nSave looks at what changed: it may create entities or run
    /// transactions, and the save holds either the inventory or what the
    /// handler made of it. A block that it places comes with the next tick.
    /// An owner that only leaves memory, with its
    /// chunk, its player, or the session, calls nobody.
    /// </remarks>
    InventoryRegistration SubscribeDestroyed(ModuleContext module, Action<InventoryRemains> handler);
}

/// <summary>What is left of an inventory whose owner was destroyed. The handler that receives it decides what becomes of the items.</summary>
/// <param name="Owner">The owner, which is no more.</param>
/// <param name="Place">Where it was; <see langword="null"/> for a player, a key, or an entity without a place.</param>
/// <param name="Stacks">The stacks it held, never empty: an empty inventory calls nobody. Several handlers receive the same items: one of them takes charge.</param>
public sealed record InventoryRemains(InventoryOwner Owner, InventoryPlace? Place, IReadOnlyList<ItemStack> Stacks);

/// <summary>A place in a world.</summary>
/// <param name="Dimension">The dimension.</param>
/// <param name="Position">The position: the center of a block, or the position of an entity.</param>
public readonly record struct InventoryPlace(DimensionId Dimension, WorldPosition Position);
