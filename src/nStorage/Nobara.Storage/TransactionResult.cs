// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Storage;

/// <summary>What an operation does when it cannot move every item it asks for.</summary>
public enum TransferMode
{
    /// <summary>It is refused, and the transaction with it.</summary>
    Exact,

    /// <summary>
    /// It moves as many as it can, possibly none, and is never refused. It
    /// moves none when the items left could not stay where they were.
    /// <see cref="InventoryTransaction.GetTransferred"/> tells how many.
    /// </summary>
    UpTo,
}

/// <summary>Why a transaction is refused.</summary>
public enum TransactionRefusal
{
    /// <summary>It is not refused.</summary>
    None,

    /// <summary>An inventory does not have the version that the transaction requires.</summary>
    Version,

    /// <summary>A slot that must hold a stack is empty.</summary>
    EmptySlot,

    /// <summary>A slot does not hold as many items as asked.</summary>
    NotEnough,

    /// <summary>The slot, or a cell that the stack would cover, holds a stack that does not merge with it.</summary>
    Occupied,

    /// <summary>The section has no room, or the stack would leave the grid.</summary>
    NoSpace,

    /// <summary>The stack would hold more items than the slot or the item allows.</summary>
    StackLimit,

    /// <summary>The tags or the predicate of the slot refuse the item.</summary>
    Filter,

    /// <summary>Items do not go into the slot.</summary>
    InsertForbidden,

    /// <summary>Items do not go out of the slot.</summary>
    ExtractForbidden,

    /// <summary>The inventory, or another one that the transaction changed, already holds the same unique identity; or several items with one identity are asked for.</summary>
    DuplicateIdentity,

    /// <summary>An acceptance rule refuses the changes; <see cref="TransactionResult.Rule"/> names it.</summary>
    Rule,

    /// <summary>On a client, a section is hidden from it: <see cref="InventorySection.IsHidden"/>.</summary>
    Hidden,

    /// <summary>An inventory is closed (<see cref="Inventory.IsClosed"/>); or, on a client, the server cannot be asked, since this client sent too many requests.</summary>
    Unavailable,
}

/// <summary>Whether a transaction is accepted, and otherwise why not.</summary>
/// <param name="Refusal">The reason, or <see cref="TransactionRefusal.None"/>.</param>
/// <param name="Operation">The operation refused, as the method that added it returned it; -1 when the reason is not one operation.</param>
/// <param name="Rule">The name of the acceptance rule that refuses, or <see langword="null"/>.</param>
/// <param name="Request">On a client, the number of the request sent to the server, which <see cref="IInventoryReceiver.OnRequestSettled"/> gives back; 0 when nothing was sent.</param>
public readonly record struct TransactionResult(TransactionRefusal Refusal, int Operation = -1, string? Rule = null, uint Request = 0)
{
    /// <summary>Gets whether the transaction is accepted. On a client, a transaction with a <see cref="Request"/> is predicted, and the server may still refuse it.</summary>
    public bool IsAccepted => Refusal == TransactionRefusal.None;
}
