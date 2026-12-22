// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Network;

namespace Nobara.Storage;

/// <summary>A kind of change of a replicated inventory.</summary>
internal enum InventoryWireRecord : byte
{
    /// <summary>A section of the layout, sent after the state, before the stacks.</summary>
    Section,

    /// <summary>A slot whose stack is taken out.</summary>
    Clear,

    /// <summary>A stack placed in a slot, in place of the one there.</summary>
    Put,

    /// <summary>The version, after the changes of a transaction.</summary>
    Version,
}

/// <summary>
/// The types that carry the inventories between a server and its clients.
/// Client and server declare them alike.
/// </summary>
/// <remarks>
/// Integers are of variable length, unless a size is given.
/// <list type="bullet">
/// <item>The state: the identifier of the inventory, its version, whether every section is sent (1 bit), the number of sections, then the object identifier of the layout (a string, empty for a layout from code).</item>
/// <item>A change: its kind (2 bits), then its fields, which <see cref="InventoryServer"/> writes and <see cref="InventoryClient"/> reads.</item>
/// <item>A request: the operations of a transaction, which <see cref="InventoryTransaction"/> writes and reads.</item>
/// </list>
/// </remarks>
internal sealed class InventoryWire
{
    /// <summary>The longest name of a layout or of a section, in UTF-8 bytes.</summary>
    public const int MaxNameBytes = 1024;

    /// <summary>The largest state, in bytes.</summary>
    public const int MaxStateSize = MaxNameBytes + 32;

    /// <summary>The largest change, in bytes: a stack and its components.</summary>
    public const int MaxChangeSize = 60_000;

    /// <summary>The requests that a client sends per second at most, after a burst of <see cref="InventoryClient.MaxPending"/>.</summary>
    public const double RequestsPerSecond = 30;

    /// <summary>The largest request, in bytes: its header, its inventories, and its operations.</summary>
    public const int MaxRequestSize = 8 + (InventoryTransaction.MaxRequestInventories * 28) + (InventoryTransaction.MaxRequestOperations * 24);

    public InventoryWire(INetwork network)
    {
        Inventory = network.Objects.DeclareBytes("storage.inventory", MaxStateSize, MaxChangeSize);
        Request = network.Objects.DeclareByteIntent(Inventory, "storage.request", MaxRequestSize, new MessageRate(RequestsPerSecond * 1.5, InventoryClient.MaxPending * 2));
    }

    /// <summary>Gets the type of the replicated inventories.</summary>
    public ReplicatedByteObjectType Inventory { get; }

    /// <summary>
    /// Gets the type of the requests. The server accepts more than a client
    /// sends, as the network may deliver at once those of several seconds:
    /// only a modified client goes past the rate, and is rejected.
    /// </summary>
    public ByteObjectIntentType Request { get; }
}
