// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Items;
using Nobara.Network;
using Nobara.Save.Tests.Support;
using Nobara.Storage.Build;
using Nobara.Storage.Tests.Support;
using Nobara.Voxel;

namespace Nobara.Storage.Tests;

/// <summary>What nStorage offers according to the other modules of the distribution, and to the side.</summary>
public sealed class DistributionTests
{
    [Fact]
    public void WithoutASaveBlocksAndEntitiesHaveInventories()
    {
        using var harness = new SaveHarness { WithSave = false, WithSession = true, Resources = SaveHarness.Compile(AttachmentSuite.Content, (typeof(StorageModule), new InventoryPlugin())) };
        harness.Modules.Add((NetworkModule.ModuleId, typeof(NetworkModule)));
        harness.Modules.Add((StorageModule.ModuleId, typeof(StorageModule)));
        harness.OnInitialize = context => context.Resolve<IEntityWorlds>().RegisterComponent<Health>(context, "example.save.health");
        using Engine engine = harness.Start();
        IInventoryOwners owners = harness.Context.Resolve<IInventoryOwners>();

        Assert.Equal(
            [InventoryOwnerKind.Block, InventoryOwnerKind.Entity],
            Enum.GetValues<InventoryOwnerKind>().Where(owners.Supports));
        Assert.Throws<InvalidOperationException>(() => owners.TryGet(InventoryOwner.OfKey("example.save.vault"), out _));
        Assert.Throws<InvalidOperationException>(() => owners.GetOrCreate(InventoryOwner.OfPlayer(Guid.NewGuid(), "example.save.bag")));

        Assert.True(harness.Context.Resolve<IEntityWorlds>().TryGet(DimensionId.Default, out EntityWorld? world));
        EntityId mule = world.Instantiate(harness.Context.Resolve<IEntityWorlds>().GetDefinition("entity:example.save.mule"));
        Inventory load = owners.GetOrCreate(InventoryOwner.OfEntity(DimensionId.Default, mule));
        ItemStack coins = harness.Context.Resolve<IItemStacks>().Create(harness.Context.Resolve<IItemRegistry>().Get("item:example.save.coin"), 5);
        Assert.Equal(5, harness.Context.Resolve<IItemTransfers>().Insert(load, coins, default, AccessMode.Apply));
        var remains = new List<InventoryRemains>();
        owners.SubscribeDestroyed(harness.Context, remains.Add);
        world.Destroy(mule);
        harness.Tick(engine);
        harness.Tick(engine);

        // Without a transform, the entity had no place.
        InventoryRemains found = Assert.Single(remains);
        Assert.Equal((null, coins), (found.Place, found.Stacks.Single()));
    }

    [Fact]
    public void WithoutAnyWorldModuleOnlyTheInventoriesOfTheGameRemain()
    {
        using StorageHarness server = new StorageHarness(Side.Server).Start();
        IInventoryOwners owners = server.Probe.Context.Resolve<IInventoryOwners>();
        Assert.All(Enum.GetValues<InventoryOwnerKind>(), kind => Assert.False(owners.Supports(kind)));
        Assert.Throws<InvalidOperationException>(() => owners.GetLayout(InventoryOwner.OfBlock(1, 2, 3, 4)));
        Assert.Throws<InvalidOperationException>(() => owners.TryGet(default, out _));
    }

    [Fact]
    public void AClientHasNeitherOwnersNorTransfers()
    {
        using StorageHarness client = new StorageHarness().Start();
        Assert.False(client.Probe.Context.TryResolve(out IInventoryOwners? _));
        Assert.False(client.Probe.Context.TryResolve(out IItemTransfers? _));
    }

    [Fact]
    public void AClosedInventoryLeavesItsClients()
    {
        using var rig = new InventoryRig();
        (Inventory chest, Inventory copy) = rig.Open();
        InventoryView view = rig.Pair.Server.Inventories.Open(chest, rig.Pair.ServerConnection, InventoryAccess.Viewer);

        ((Inventories)rig.Pair.Server.Inventories).Close(chest);
        rig.Pair.Pump();

        Assert.Equal((true, true, true, 0), (chest.IsClosed, copy.IsClosed, view.IsRevoked, rig.ServerSide.ObjectCount));
        Assert.Equal([$"closed {chest.Id}"], rig.Log);
        view.Dispose();
        Assert.Throws<InvalidOperationException>(() => rig.Pair.Server.Inventories.Open(chest, rig.Pair.ServerConnection, InventoryAccess.Viewer));
    }
}
