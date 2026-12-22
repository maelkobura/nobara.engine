// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Items;

namespace Nobara.Storage.Tests.Samples;

/// <summary>
/// The code of the guide "Build an inventory": the chest and the inventory of
/// the player of a fictional game of arms. Its layouts are in
/// <c>inventories.nof</c>.
/// </summary>
internal sealed class Camp
{
    /// <summary>The most a player carries, in items.</summary>
    public const int MaxCarried = 200;

    private IInventories _inventories = null!;
    private InventoryTransaction _transaction = null!;

    /// <summary>Gets the number of times the equipment of the player changed.</summary>
    public int EquipmentChanges { get; private set; }

    /// <summary>Called while the module initializes, on every side.</summary>
    public void Register(ModuleContext context, ItemComponentType<Engraving> engraving)
    {
        _inventories = context.Resolve<IInventories>();
        _inventories.RegisterPredicate(context, "example.arms.engraved", (in ItemStack stack) => stack.Components.Contains(engraving));
        _transaction = _inventories.CreateTransaction();
    }

    /// <summary>Creates a chest, on the server.</summary>
    public Inventory CreateChest() => _inventories.Create(_inventories.GetLayout("inventory:example.arms.chest"));

    /// <summary>Creates the inventory of a player, with its limit, on the server.</summary>
    public Inventory CreatePlayer(ModuleContext context)
    {
        Inventory player = _inventories.Create(_inventories.GetLayout("inventory:example.arms.player"));
        player.AddRule("example.arms.weight", IsCarried);
        player.Subscribe(context, OnPlayerChanged);
        return player;
    }

    /// <summary>Takes a stack out of a chest: as much of it as the player has room for.</summary>
    public int Loot(Inventory chest, int slot, Inventory player)
    {
        _transaction.Clear();
        int moved = _transaction.Move(chest["main"].Slot(slot), player["bag"], TransferMode.UpTo);
        TransactionResult result = _transaction.Apply(new InventoryCause("example.arms.loot", player));
        return result.IsAccepted ? _transaction.GetTransferred(moved) : 0;
    }

    /// <summary>Tells how many items of a kind a section still takes.</summary>
    public int RoomFor(InventorySection section, in ItemStack stack)
    {
        _transaction.Clear();
        int inserted = _transaction.Insert(section, stack, count: 10_000, TransferMode.UpTo);
        return _transaction.Simulate().IsAccepted ? _transaction.GetTransferred(inserted) : 0;
    }

    private static bool IsCarried(in InventoryChanges changes)
    {
        int carried = 0;
        foreach (InventorySection section in changes.Inventory.Sections)
        {
            foreach (PlacedStack placed in section.Stacks)
            {
                carried += placed.Stack.Count;
            }
        }

        return carried <= MaxCarried;
    }

    private void OnPlayerChanged(in InventoryChanges changes)
    {
        foreach (SlotChange change in changes.Slots)
        {
            if (change.Section.Name == "equipment")
            {
                EquipmentChanges++;
            }
        }
    }
}
