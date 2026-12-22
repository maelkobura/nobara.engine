// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;
using Nobara.Core;

namespace Nobara.Storage;

/// <summary>
/// The inventories of a context: their layouts, their creation, and the
/// transactions that change them. Resolve it with
/// <c>context.Resolve&lt;IInventories&gt;()</c>; there is one per context.
/// </summary>
/// <remarks>
/// The layouts of the resources are ready once nStorage has started. The
/// context keeps no list of the inventories: each lives as long as something
/// refers to it. Use the service on the loop thread.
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
}
