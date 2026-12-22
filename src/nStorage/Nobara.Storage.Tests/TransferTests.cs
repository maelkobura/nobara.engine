// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Items;
using Nobara.Storage.Tests.Support;
using static Nobara.Storage.Tests.Support.StorageHarness;

namespace Nobara.Storage.Tests;

/// <summary>The insertions, the extractions, and the moves over whole inventories, for machines.</summary>
public sealed class TransferTests : IDisposable
{
    private static readonly AccessContext Above = new(BlockFace.Up, "hopper");

    private readonly StorageHarness _harness = new StorageHarness(Side.Server).Start();
    private readonly IItemTransfers _transfers;

    public TransferTests() => _transfers = _harness.Probe.Context.Resolve<IItemTransfers>();

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void AnInsertionFillsTheSectionsInTurnAndReturnsWhatFits()
    {
        Inventory inventory = Create(SectionLayout.List("first", 1), SectionLayout.List("second", 1, new SlotRules { MaxStack = 10 }));

        Assert.Equal(16, _transfers.Insert(inventory, Stack(Blade, 16), Above, AccessMode.Simulate));
        Assert.True(inventory["first"][0].IsEmpty);
        Assert.Equal(0ul, inventory.Version);
        Assert.Equal(12, _transfers.Insert(inventory, Stack(Blade, 12), Above, AccessMode.Apply));
        Assert.Equal(14, _transfers.Insert(inventory, Stack(Blade, 16), Above, AccessMode.Apply));
        Assert.Equal((16, 10), (inventory["first"][0].Count, inventory["second"][0].Count));
        Assert.Equal(0, _transfers.Insert(inventory, Stack(Blade, 1), Above, AccessMode.Apply));
    }

    [Fact]
    public void AnExtractionByNumberTakesOneKindOfStack()
    {
        Inventory inventory = Create(SectionLayout.List("main", 4), SectionLayout.List("rest", 2));
        Put(inventory["main"].Slot(1), Stack(Blade, 10));
        Put(inventory["main"].Slot(2), Stack(Pebble, 3));
        Put(inventory["rest"].Slot(0), Stack(Blade, 16));

        ItemStack seen = _transfers.Extract(inventory, 20, Above, AccessMode.Simulate);
        Assert.Equal((Blade, 20), (seen.Item.ObjectId, seen.Count));
        Assert.Equal(10, inventory["main"][1].Count);

        ItemStack taken = _transfers.Extract(inventory, 20, Above, AccessMode.Apply);
        Assert.Equal((Blade, 20), (taken.Item.ObjectId, taken.Count));
        Assert.Equal((true, 6), (inventory["main"][1].IsEmpty, inventory["rest"][0].Count));

        // The pebbles now come first.
        taken = _transfers.Extract(inventory, 20, Above, AccessMode.Apply);
        Assert.Equal((Pebble, 3), (taken.Item.ObjectId, taken.Count));
    }

    [Fact]
    public void AnExtractionChoosesItsItemsByItemOrByFilter()
    {
        Inventory inventory = Create(SectionLayout.List("main", 4));
        Put(inventory["main"].Slot(0), Stack(Blade, 10));
        Put(inventory["main"].Slot(2), Stack(Pebble, 3));

        Assert.Equal(2, _transfers.Extract(inventory, _harness.Item(Pebble), 2, Above, AccessMode.Apply).Count);
        Assert.Equal(1, _transfers.Extract(inventory, static (in ItemStack s) => s.Item.ObjectId == Pebble, 5, Above, AccessMode.Apply).Count);
        Assert.True(_transfers.Extract(inventory, _harness.Item(Pebble), 1, Above, AccessMode.Apply).IsEmpty);
        Assert.True(_transfers.Extract(inventory, static (in ItemStack _) => false, 1, Above, AccessMode.Apply).IsEmpty);
        Assert.Equal(10, inventory["main"][0].Count);
    }

    [Fact]
    public void AMoveTakesSeveralKindsAndLeavesWhatDoesNotFit()
    {
        Inventory from = Create(SectionLayout.List("main", 4));
        Inventory to = Create(SectionLayout.List("main", 1), SectionLayout.Grid("bag", 1, 1));
        Put(from["main"].Slot(0), Stack(Blade, 10));
        Put(from["main"].Slot(1), Stack(Chest, 1));
        Put(from["main"].Slot(2), Stack(Relic, 1));
        Put(from["main"].Slot(3), Stack(Pebble, 3));

        // The chest is too large for the bag, and the last pebble is beyond the number.
        Assert.Equal(12, _transfers.Move(from, to, 12, Above, AccessMode.Simulate, static (in ItemStack s) => s.Item.ObjectId != Relic));
        Assert.Equal(12, _transfers.Move(from, to, 12, Above, AccessMode.Apply, static (in ItemStack s) => s.Item.ObjectId != Relic));
        Assert.Equal((Blade, 10, Pebble, 2), (to["main"][0].Item.ObjectId, to["main"][0].Count, to["bag"][0].Item.ObjectId, to["bag"][0].Count));
        Assert.Equal((Chest, Relic, 1), (from["main"][1].Item.ObjectId, from["main"][2].Item.ObjectId, from["main"][3].Count));
        Assert.Equal(0, _transfers.Move(from, to, 64, Above, AccessMode.Apply, static (in ItemStack s) => s.Item.ObjectId is Relic or Chest));
        Assert.Throws<ArgumentException>(() => _transfers.Move(from, from, 1, Above, AccessMode.Apply));
    }

    [Fact]
    public void AUniqueItemMovesWithItsIdentity()
    {
        Inventory from = Create(SectionLayout.List("main", 1));
        Inventory to = Create(SectionLayout.List("main", 1));
        ItemStack relic = Stack(Relic, 1);
        Put(from["main"].Slot(0), relic);
        Assert.Equal(1, _transfers.Move(from, to, 64, Above, AccessMode.Apply));
        Assert.Equal((true, relic), (from["main"][0].IsEmpty, to["main"][0]));
    }

    [Fact]
    public void TheRulesOfTheInventoryApply()
    {
        Inventory furnace = Create(
            SectionLayout.List("input", 1, new SlotRules { CanExtract = false }),
            SectionLayout.List("output", 1, new SlotRules { CanInsert = false }));
        Assert.Equal(5, _transfers.Insert(furnace, Stack(Blade, 5), Above, AccessMode.Apply));
        Assert.True(furnace["output"][0].IsEmpty);
        Assert.True(_transfers.Extract(furnace, 5, Above, AccessMode.Apply).IsEmpty);

        InventoryCause cause = default;
        using InventoryRegistration rule = furnace.AddRule("example.arms.closed", (in InventoryChanges c) =>
        {
            cause = c.Cause;
            return false;
        });
        Assert.Equal(0, _transfers.Insert(furnace, Stack(Blade, 5), Above, AccessMode.Apply));
        Assert.Equal((IItemTransfers.Cause, "hopper"), (cause.Name, cause.Source));
        Assert.Equal(5, furnace["input"][0].Count);
    }

    [Fact]
    public void ASubscriberMayMoveItemsInItsTurn()
    {
        Inventory first = Create(SectionLayout.List("main", 1));
        Inventory second = Create(SectionLayout.List("main", 1));
        using InventoryRegistration chain = first.Subscribe(_harness.Probe.Context, (in InventoryChanges c) =>
        {
            if (!first["main"][0].IsEmpty) _transfers.Move(first, second, 64, default, AccessMode.Apply);
        });
        Assert.Equal(7, _transfers.Insert(first, Stack(Blade, 7), Above, AccessMode.Apply));
        Assert.Equal((true, 7), (first["main"][0].IsEmpty, second["main"][0].Count));
    }

    [Fact]
    public void ATransferAllocatesNothing()
    {
        Inventory from = Create(SectionLayout.List("main", 27));
        Inventory to = Create(SectionLayout.List("main", 27), SectionLayout.Grid("bag", 6, 4));
        ItemStack blades = Stack(Blade, 16);
        ItemType pebble = _harness.Item(Pebble);
        Put(from["main"].Slot(20), Stack(Pebble, 30));
        SlotPredicate filter = static (in ItemStack s) => s.Count > 0;

        // The runtime may allocate now and then on this thread, such as while it compiles methods again: a round without allocation must come.
        long allocated = -1;
        int moved = 0;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 200; i++)
            {
                moved += _transfers.Insert(from, blades, Above, AccessMode.Simulate);
                moved += _transfers.Insert(from, blades, Above, AccessMode.Apply);
                moved += _transfers.Move(from, to, 16, Above, AccessMode.Apply, filter);
                moved += _transfers.Extract(to, 16, Above, AccessMode.Apply).Count;
                moved += _transfers.Extract(from, pebble, 1, Above, AccessMode.Simulate).Count;
                moved += _transfers.Extract(from, filter, 1, Above, AccessMode.Simulate).Count;
            }

            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.True(moved > 0);
        Assert.Equal(0, allocated);
    }

    private ItemStack Stack(string item, int count) => _harness.Stacks.Create(_harness.Item(item), count);

    private Inventory Create(params SectionLayout[] sections) => _harness.Inventories.Create(new InventoryLayout(sections));

    private void Put(InventorySlot slot, in ItemStack stack)
    {
        InventoryTransaction transaction = _harness.Inventories.CreateTransaction();
        transaction.Insert(slot, stack);
        Assert.True(transaction.Apply().IsAccepted);
    }
}
