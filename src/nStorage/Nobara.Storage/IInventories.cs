// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;
using Nobara.Core;
using Nobara.Network;

namespace Nobara.Storage;

/// <summary>
/// The inventories of a context: their layouts, their creation, and the
/// transactions that change them. Resolve it with
/// <c>context.Resolve&lt;IInventories&gt;()</c>; there is one per context.
/// </summary>
/// <remarks>
/// The layouts of the resources are ready once nStorage has started. The
/// context keeps no list of the inventories: each lives as long as something
/// refers to it, except those that a client receives, in
/// <see cref="Received"/>. Use the service on the loop thread.
/// </remarks>
public interface IInventories
{
    /// <summary>Gets the layouts of the <c>Inventory</c> resources, sorted by identifier.</summary>
    /// <exception cref="InvalidOperationException">nStorage has not started.</exception>
    IReadOnlyList<InventoryLayout> Layouts { get; }

    /// <summary>Gets the layout of an <c>Inventory</c> resource, overrides applied.</summary>
    /// <param name="objectId">The identifier: <c>inventory:example.chest</c>.</param>
    /// <returns>The layout.</returns>
    /// <exception cref="KeyNotFoundException">No resource has that identifier.</exception>
    /// <exception cref="InvalidOperationException">nStorage has not started.</exception>
    InventoryLayout GetLayout(string objectId);

    /// <summary>Finds the layout of an <c>Inventory</c> resource, overrides applied.</summary>
    /// <param name="objectId">The identifier: <c>inventory:example.chest</c>.</param>
    /// <param name="layout">The layout, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the resource exists.</returns>
    /// <exception cref="InvalidOperationException">nStorage has not started.</exception>
    bool TryGetLayout(string objectId, [NotNullWhen(true)] out InventoryLayout? layout);

    /// <summary>
    /// Registers a filter written in code under a name, for the
    /// <c>predicate</c> attribute of the layouts. Register it while the module
    /// initializes, on the client and on the server.
    /// </summary>
    /// <param name="module">The module that registers it.</param>
    /// <param name="name">The name: the identifier of the module, a dot, and a lowercase name, such as <c>example.arms.wearable</c>.</param>
    /// <param name="predicate">The filter.</param>
    /// <exception cref="ArgumentException">The name does not start with the identifier of the module, is not valid, or is already registered.</exception>
    /// <exception cref="InvalidOperationException">nStorage has started: the layouts are already read.</exception>
    void RegisterPredicate(ModuleContext module, string name, SlotPredicate predicate);

    /// <summary>Creates an empty inventory.</summary>
    /// <param name="layout">The layout, from a resource or from code.</param>
    /// <returns>The inventory, with its identifier.</returns>
    /// <exception cref="InvalidOperationException">This context is a client connected to a server, which creates the inventories.</exception>
    Inventory Create(InventoryLayout layout);

    /// <summary>Creates an empty transaction. Keep it and <see cref="InventoryTransaction.Clear"/> it to run others without allocating.</summary>
    /// <returns>The transaction.</returns>
    InventoryTransaction CreateTransaction();

    /// <summary>
    /// Calls a handler after each transaction, once per inventory changed,
    /// whatever the inventory. <see cref="Inventory.Subscribe"/> follows one
    /// inventory.
    /// </summary>
    /// <param name="module">The module that subscribes: an exception of the handler follows its error policy, and the handler is not called while the module is disabled.</param>
    /// <param name="handler">The handler.</param>
    /// <returns>The registration; dispose it to unsubscribe.</returns>
    InventoryRegistration Subscribe(ModuleContext module, InventoryHandler handler);

    /// <summary>
    /// On a server, sends an inventory to a client: its content now, then
    /// each change, until the view is disposed. The client may ask for
    /// transactions on it meanwhile, which the rules of the inventory judge.
    /// </summary>
    /// <remarks>
    /// The game opens the inventory of a player to that player as its owner,
    /// and a container to those who open it, once it has checked that they
    /// may: reach, lock, or team. A connection may hold several views of an
    /// inventory, and receives it once, with the widest access among them.
    /// The views end when the connection closes or the session of the world
    /// ends.
    /// </remarks>
    /// <param name="inventory">The inventory.</param>
    /// <param name="connection">A connected client.</param>
    /// <param name="access">What the client receives of it.</param>
    /// <returns>The view; dispose it to close the inventory.</returns>
    /// <exception cref="InvalidOperationException">This context is not a server, the client is not connected, the inventory is closed, or a transaction is being evaluated.</exception>
    /// <exception cref="ArgumentException">The inventory belongs to another context.</exception>
    InventoryView Open(Inventory inventory, NetworkConnection connection, InventoryAccess access);

    /// <summary>Gets the inventories that a client receives now; empty on a server.</summary>
    IReadOnlyCollection<Inventory> Received { get; }

    /// <summary>Finds an inventory that a client receives, by the identifier that the server gave it.</summary>
    /// <param name="id">The identifier: <see cref="Inventory.Id"/>, the same on both sides.</param>
    /// <param name="inventory">The inventory, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the client receives it.</returns>
    bool TryGetReceived(ulong id, [NotNullWhen(true)] out Inventory? inventory);

    /// <summary>On a client, hears the inventories that the server opens and closes, and its answers to the requests.</summary>
    /// <param name="module">The receiving module: an exception of the receiver follows its error policy, and the receiver is not called while the module is disabled.</param>
    /// <param name="receiver">The receiver.</param>
    /// <returns>The registration; dispose it to remove the receiver.</returns>
    /// <exception cref="InvalidOperationException">This context is a server.</exception>
    InventoryRegistration Receive(ModuleContext module, IInventoryReceiver receiver);
}
