// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Network;

namespace Nobara.Storage.Tests.Samples;

/// <summary>The server side of the guide "Open a shared container": who sees which inventory.</summary>
internal sealed class ChestServer(IInventories inventories)
{
    private readonly Dictionary<NetworkConnection, InventoryView> _open = [];

    /// <summary>Sends the inventory of a player to that player, for as long as the connection lasts.</summary>
    public void OnPlayerEntered(NetworkConnection connection, Inventory player) => inventories.Open(player, connection, InventoryAccess.Owner);

    /// <summary>Opens a chest to a player who uses it, in place of the one that was open.</summary>
    public void OnChestUsed(NetworkConnection connection, Inventory chest)
    {
        OnChestLeft(connection);
        _open[connection] = inventories.Open(chest, connection, InventoryAccess.Viewer);
    }

    /// <summary>Closes the chest that a player has open, once the player walks away.</summary>
    public void OnChestLeft(NetworkConnection connection)
    {
        if (_open.Remove(connection, out InventoryView? view))
        {
            view.Dispose();
        }
    }
}

/// <summary>The client side of the guide: a screen that shows an open chest.</summary>
internal sealed class ChestScreen : IInventoryReceiver
{
    private readonly InventoryTransaction _transaction;

    public ChestScreen(ModuleContext context, IInventories inventories)
    {
        _transaction = inventories.CreateTransaction();
        inventories.Receive(context, this);
        inventories.Subscribe(context, OnChanged);
    }

    /// <summary>Gets the chest on the screen, or <see langword="null"/>.</summary>
    public Inventory? Chest { get; private set; }

    /// <summary>Gets the inventory of the player, once received.</summary>
    public Inventory? Player { get; private set; }

    /// <summary>Gets the slots that the screen drew again.</summary>
    public int Redrawn { get; private set; }

    /// <summary>Gets the number of requests that the server refused.</summary>
    public int Refused { get; private set; }

    public void OnOpened(Inventory inventory)
    {
        if (inventory.Layout.ObjectId == "inventory:example.arms.player")
        {
            Player = inventory;
        }
        else
        {
            Chest = inventory;
        }
    }

    public void OnClosed(Inventory inventory)
    {
        if (Chest == inventory)
        {
            Chest = null;
        }
    }

    public void OnRequestSettled(uint request, bool accepted) => Refused += accepted ? 0 : 1;

    /// <summary>Takes a stack out of the chest: the screen shows it at once.</summary>
    public bool Take(int slot)
    {
        if (Chest is null || Player is null)
        {
            return false;
        }

        _transaction.Clear();
        _transaction.Move(Chest["main"].Slot(slot), Player["bag"], TransferMode.UpTo);
        return _transaction.Apply(new InventoryCause("example.arms.take")).IsAccepted;
    }

    private void OnChanged(in InventoryChanges changes) => Redrawn += changes.Slots.Length;
}
