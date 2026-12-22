// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Logging;
using Nobara.Storage.Tests.Support;
using static Nobara.Storage.Tests.Support.StorageHarness;

namespace Nobara.Storage.Tests;

/// <summary>The acceptance rules and the subscribers of the inventories.</summary>
public sealed class NotificationTests : IDisposable
{
    private readonly StorageHarness _harness = new StorageHarness().Start();
    private readonly InventoryTransaction _transaction;
    private readonly Inventory _chest;
    private readonly Inventory _player;

    public NotificationTests()
    {
        _transaction = _harness.Inventories.CreateTransaction();
        _chest = _harness.Inventories.Create(new InventoryLayout(SectionLayout.List("main", 9)));
        _player = _harness.Inventories.Create(new InventoryLayout(SectionLayout.List("hotbar", 3), SectionLayout.Grid("bag", 4, 4)));
    }

    public void Dispose() => _harness.Dispose();

    private ItemStack Create(string item, int count = 1) => _harness.Stacks.Create(_harness.Item(item), count);

    private TransactionResult Insert(InventorySection section, ItemStack stack)
    {
        _transaction.Clear();
        _transaction.Insert(section, stack);
        return _transaction.Apply(new InventoryCause("example.arms.fill"));
    }

    [Fact]
    public void ARuleSeesTheResultAndRefusesTheWholeTransaction()
    {
        ItemStack before = default, after = default;
        ulong version = 0;
        string? cause = null;
        InventoryRegistration rule = _player.AddRule("example.arms.weight", (in InventoryChanges changes) =>
        {
            (before, after, version, cause) = (changes.Slots[0].Before, changes.Inventory["hotbar"][0], changes.Version, changes.Cause.Name);
            return after.Count <= 10;
        });
        Assert.True(Insert(_player["hotbar"], Create(Blade, 6)).IsAccepted);
        Assert.True(Insert(_chest["main"], Create(Blade, 8)).IsAccepted);

        _transaction.Clear();
        _transaction.Move(_chest["main"].Slot(0), _player["hotbar"].Slot(0));
        TransactionResult result = _transaction.Apply(new InventoryCause("example.arms.loot"));

        Assert.Equal(new TransactionResult(TransactionRefusal.Rule, Rule: "example.arms.weight"), result);
        Assert.Equal((6, 14, 2UL, "example.arms.loot"), (before.Count, after.Count, version, cause));
        Assert.Equal((6, 8), (_player["hotbar"][0].Count, _chest["main"][0].Count));
        rule.Dispose();
        Assert.True(rule.IsRevoked);
        Assert.True(_transaction.Apply().IsAccepted);
    }

    [Fact]
    public void ARuleRunsNoTransactionAndItsExceptionLeavesNoTrace()
    {
        InventoryTransaction nested = _harness.Inventories.CreateTransaction();
        nested.Insert(_chest["main"], Create(Pebble));
        using (_chest.AddRule("example.arms.nested", (in InventoryChanges _) => nested.Apply().IsAccepted))
        {
            Assert.Throws<InvalidOperationException>(() => Insert(_chest["main"], Create(Blade)));
        }

        using (_chest.AddRule("example.arms.self", (in InventoryChanges _) =>
        {
            _transaction.Clear();
            return true;
        }))
        {
            Assert.Throws<InvalidOperationException>(() => Insert(_chest["main"], Create(Blade)));
        }

        // The operation passed before the rule threw: it moved nothing all the same.
        _transaction.Clear();
        _transaction.Insert(_chest["main"], Create(Blade));
        _transaction.Extract(_chest["main"].Slot(0));
        _transaction.Insert(_chest["main"], Create(Pebble));
        using (_chest.AddRule("example.arms.broken", (in InventoryChanges _) => throw new InvalidDataException("broken rule")))
        {
            Assert.Throws<InvalidDataException>(() => _transaction.Apply());
        }

        Assert.Equal((0, true), (_transaction.GetTransferred(0), _transaction.GetExtracted(1).IsEmpty));
        Assert.True(_chest["main"][0].IsEmpty);
        Assert.Equal(0UL, _chest.Version);
        Assert.True(Insert(_chest["main"], Create(Blade)).IsAccepted);
    }

    [Fact]
    public void SubscribersReceiveOneBatchPerInventoryWithTheNetChanges()
    {
        var journal = new List<string>();
        var player = new object();
        void Write(string who, in InventoryChanges changes)
        {
            Assert.Same(player, changes.Cause.Source);
            var slots = new List<string>();
            foreach (SlotChange slot in changes.Slots)
            {
                slots.Add($"{slot.Section.Name}[{slot.Slot}] {slot.Before.Count}>{slot.After.Count}{(slot.IsRotated ? "r" : "")}");
            }

            journal.Add($"{who} #{changes.Inventory.Id} v{changes.Version} {changes.Cause.Name}: {string.Join(", ", slots)}");
        }

        Insert(_chest["main"], Create(Chest, 5));
        InventoryRegistration all = _harness.Inventories.Subscribe(_harness.Probe.Context, (in InventoryChanges c) => Write("all", c));
        InventoryRegistration one = _player.Subscribe(_harness.Probe.Context, (in InventoryChanges c) => Write("player", c));

        _transaction.Clear();
        _transaction.Move(_chest["main"].Slot(0), _chest["main"].Slot(1));
        _transaction.Move(_chest["main"].Slot(1), _chest["main"].Slot(0));
        _transaction.Split(_chest["main"].Slot(0), _player["bag"].Cell(1, 0), 2, rotated: true);
        _transaction.Move(_chest["main"].Slot(0), _player["hotbar"].Slot(2), 1);
        Assert.True(_transaction.Apply(new InventoryCause("example.arms.loot", player)).IsAccepted);

        Assert.Equal(
            [
                "all #1 v2 example.arms.loot: main[0] 5>2",
                "player #2 v1 example.arms.loot: bag[1] 0>2r, hotbar[2] 0>1",
                "all #2 v1 example.arms.loot: bag[1] 0>2r, hotbar[2] 0>1",
            ],
            journal);
        all.Dispose();
        one.Dispose();
        Insert(_player["hotbar"], Create(Pebble));
        Assert.Equal(3, journal.Count);
    }

    [Fact]
    public void AHandlerAppliesATransactionWhoseChangesComeAfter()
    {
        var journal = new List<(string, ulong)>();
        InventoryTransaction reward = _harness.Inventories.CreateTransaction();
        reward.Insert(_chest["main"], Create(Pebble));
        _chest.Subscribe(_harness.Probe.Context, (in InventoryChanges changes) =>
        {
            journal.Add(("first", changes.Version));
            if (changes.Version == 1)
            {
                Assert.True(reward.Apply().IsAccepted);
            }
        });
        _chest.Subscribe(_harness.Probe.Context, (in InventoryChanges changes) => journal.Add(("second", changes.Version)));

        Assert.True(Insert(_chest["main"], Create(Blade)).IsAccepted);

        Assert.Equal([("first", 1UL), ("second", 1UL), ("first", 2UL), ("second", 2UL)], journal);
    }

    [Fact]
    public void AHandlerThatThrowsFollowsTheErrorPolicyOnceTheTransactionIsApplied()
    {
        _chest.Subscribe(_harness.Probe.Context, (in InventoryChanges _) => throw new InvalidDataException("broken handler"));

        // The distribution of the tests stops at the first error.
        Core.EngineStopException stop = Assert.Throws<Core.EngineStopException>(() => Insert(_chest["main"], Create(Blade)));

        Assert.IsType<InvalidDataException>(stop.InnerException);
        Assert.Equal((1, 1UL), (_chest["main"][0].Count, _chest.Version));
    }
}
