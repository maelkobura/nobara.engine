// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Items;
using Nobara.Network;

namespace Nobara.Storage.Tests.Samples;

/// <summary>The code of the guide "Give an inventory to a block or an entity": chests, mules, bags, and a vault.</summary>
internal sealed class Storeroom
{
    private readonly IInventoryOwners _owners;
    private readonly IInventories _inventories;
    private readonly IItemTransfers _transfers;
    private readonly Action<InventoryPlace, ItemStack> _drop;

    /// <summary>Resolves the services while the module initializes, on the server.</summary>
    public Storeroom(ModuleContext context, Action<InventoryPlace, ItemStack> drop)
    {
        _inventories = context.Resolve<IInventories>();
        _owners = context.Resolve<IInventoryOwners>();
        _transfers = context.Resolve<IItemTransfers>();
        _drop = drop;
        _owners.SubscribeDestroyed(context, OnDestroyed);
    }

    /// <summary>Opens the inventory of a block or of an entity to a player, when its definition names one.</summary>
    public InventoryView? Open(NetworkConnection connection, InventoryOwner owner)
    {
        if (_owners.GetLayout(owner) is null)
        {
            return null;
        }

        return _inventories.Open(_owners.GetOrCreate(owner), connection, InventoryAccess.Viewer);
    }

    /// <summary>Gets the bag of a player, which is saved with them.</summary>
    public Inventory GetBag(NetworkPlayer player, InventoryLayout layout) =>
        _owners.GetOrCreate(InventoryOwner.OfPlayer(player.Identity.Uuid, "example.arms.bag"), layout);

    /// <summary>Gets the vault of a guild, which belongs to the world.</summary>
    public Inventory GetVault(int guild, InventoryLayout layout) =>
        _owners.GetOrCreate(InventoryOwner.OfKey($"example.arms.vault/{guild}"), layout);

    /// <summary>Moves one item from a chest to what is under it, as a hopper does.</summary>
    public bool Pour(InventoryOwner chest, InventoryOwner under)
    {
        if (!_owners.TryGet(chest, out Inventory? from) || _owners.GetLayout(under) is null)
        {
            return false;
        }

        Inventory to = _owners.GetOrCreate(under);
        return _transfers.Move(from, to, 1, new AccessContext(BlockFace.Down, this), AccessMode.Apply) == 1;
    }

    private void OnDestroyed(InventoryRemains remains)
    {
        if (remains.Place is not { } place)
        {
            return;
        }

        foreach (ItemStack stack in remains.Stacks)
        {
            _drop(place, stack);
        }
    }
}
