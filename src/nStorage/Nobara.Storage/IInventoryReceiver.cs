// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Storage;

/// <summary>
/// What a client hears of the inventories that its server opens to it, on the
/// loop thread, in the phase <c>Input</c>, once what the server sent in one
/// of its frames is applied. Set it with <see cref="IInventories.Receive"/>.
/// The changes of their content go to the subscribers, as on the server.
/// </summary>
public interface IInventoryReceiver
{
    /// <summary>The server opened an inventory: it holds its content already.</summary>
    /// <param name="inventory">The inventory.</param>
    void OnOpened(Inventory inventory)
    {
    }

    /// <summary>The client no longer receives an inventory: the server closed it, the connection closed, or the session ended.</summary>
    /// <param name="inventory">The inventory, with the last content that the client knew.</param>
    void OnClosed(Inventory inventory)
    {
    }

    /// <summary>
    /// The server answered a request, and the inventories show the result.
    /// A request that gets no answer in five seconds is reported as refused.
    /// Those that wait when the connection closes are dropped without a call.
    /// </summary>
    /// <param name="request">The number that <see cref="TransactionResult.Request"/> gave.</param>
    /// <param name="accepted">Whether the server applied the transaction.</param>
    void OnRequestSettled(uint request, bool accepted)
    {
    }
}

/// <summary>What a receiver hears.</summary>
internal enum ReceiverEventKind
{
    Opened,
    Closed,
    Settled,
}

/// <summary>One thing that a receiver hears, queued until the content is up to date.</summary>
internal readonly record struct ReceiverEvent(ReceiverEventKind Kind, Inventory? Inventory, uint Request = 0, bool Accepted = false);
