// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Items;
using Nobara.Storage.Tests.Support;
using static Nobara.Storage.Tests.Support.StorageHarness;

namespace Nobara.Storage.Tests;

/// <summary>The operations, in lists and in grids, and the atomicity of the transactions.</summary>
public sealed class TransactionTests : IDisposable
{
    private const string Pike = "item:example.arms.pike";

    private readonly StorageHarness _harness = new StorageHarness
    {
        Nof = ItemsNof + """
            <Item><Name>Pike</Name><Content>
              <MaxStack>8</MaxStack>
              <Component ref="nobara.storage.size"><Width>1</Width><Height>3</Height></Component>
            </Content></Item>
            <Tag registry="item"><Name>Weapons</Name><Content><Member>item:example.arms.blade</Member><Member>item:example.arms.relic</Member></Content></Tag>
            <Tag registry="item"><Name>Relics</Name><Content><Member>item:example.arms.relic</Member></Content></Tag>
            """,
    }.Start();

    private readonly InventoryTransaction _transaction;

    public TransactionTests() => _transaction = _harness.Inventories.CreateTransaction();

    public void Dispose() => _harness.Dispose();

    private ItemStack Create(string item, int count = 1) => _harness.Stacks.Create(_harness.Item(item), count);

    private Inventory Create(params SectionLayout[] sections) => _harness.Inventories.Create(new InventoryLayout(sections));

    private InventorySection List(int size, SlotRules? rules = null, Dictionary<int, SlotRules>? slots = null) =>
        Create(SectionLayout.List("main", size, rules, slots))["main"];

    private InventorySection Grid(int width, int height, SlotRules? rules = null) =>
        Create(SectionLayout.Grid("main", width, height, rules))["main"];

    private void Accept(Action<InventoryTransaction> build)
    {
        _transaction.Clear();
        build(_transaction);
        Assert.Equal(new TransactionResult(TransactionRefusal.None), _transaction.Apply());
    }

    /// <summary>Checks that a transaction is refused, for a reason, and that nothing changed.</summary>
    private void Refuse(TransactionRefusal reason, InventorySection section, Action<InventoryTransaction> build)
    {
        string before = Describe(section);
        ulong version = section.Inventory.Version;
        _transaction.Clear();
        build(_transaction);
        TransactionResult result = _transaction.Apply();
        Assert.Equal(reason, result.Refusal);
        Assert.Equal(before, Describe(section));
        Assert.Equal(version, section.Inventory.Version);
        Assert.All(Enumerable.Range(0, _transaction.Count), i => Assert.Equal((0, true), (_transaction.GetTransferred(i), _transaction.GetExtracted(i).IsEmpty)));
    }

    // Every cell, with the origin, the count, and the rotation of the stack that covers it.
    private static string Describe(InventorySection section) => string.Join(' ', Enumerable.Range(0, section.Size).Select(slot =>
        section.TryGetStack(slot, out PlacedStack p) ? $"{p.Slot}:{p.Stack}{(p.IsRotated ? "r" : "")}" : "-"));

    private static int[] Counts(InventorySection section) => [.. Enumerable.Range(0, section.Size).Select(slot => section[slot].Count)];

    [Fact]
    public void AnInsertionFillsTheStacksItMergesWithThenTheFreeSlots()
    {
        InventorySection main = List(4);
        Accept(t =>
        {
            t.Insert(main.Slot(1), Create(Blade, 10));
            t.Insert(main.Slot(2), Create(Pebble, 1));
        });

        Accept(t => Assert.Equal(0, t.Insert(main, Create(Blade), 24)));

        Assert.Equal([16, 16, 1, 2], Counts(main));
        Assert.Equal(24, _transaction.GetTransferred(0));
        Assert.Equal(2UL, main.Inventory.Version);
        Refuse(TransactionRefusal.NoSpace, main, t => t.Insert(main, Create(Blade), 15));
        Accept(t => t.Insert(main, Create(Blade), 15, TransferMode.UpTo));
        Assert.Equal(14, _transaction.GetTransferred(0));
        Accept(t => t.Insert(main, Create(Blade), 15, TransferMode.UpTo));
        Assert.Equal(0, _transaction.GetTransferred(0));
        Assert.Equal(3UL, main.Inventory.Version);
    }

    [Fact]
    public void AnInsertionIntoASlotMergesOrIsRefused()
    {
        InventorySection main = List(2);
        Accept(t => t.Insert(main.Slot(0), Create(Blade, 10)));

        Refuse(TransactionRefusal.Occupied, main, t => t.Insert(main.Slot(0), Create(Pebble)));
        Refuse(TransactionRefusal.Occupied, main, t => t.Insert(main.Slot(0), Create(Blade).With(_harness.Probe.Mark, 5)));
        Refuse(TransactionRefusal.StackLimit, main, t => t.Insert(main.Slot(0), Create(Blade, 7)));
        Accept(t => t.Insert(main.Slot(0), Create(Blade, 7), TransferMode.UpTo));

        Assert.Equal(6, _transaction.GetTransferred(0));
        Assert.Equal([16, 0], Counts(main));
    }

    [Fact]
    public void AnExtractionGivesTheItems()
    {
        InventorySection main = List(2);
        Accept(t => t.Insert(main.Slot(0), Create(Blade, 10)));

        Refuse(TransactionRefusal.EmptySlot, main, t => t.Extract(main.Slot(1)));
        Refuse(TransactionRefusal.NotEnough, main, t => t.Extract(main.Slot(0), 11));
        Accept(t => t.Extract(main.Slot(0), 3));
        Assert.Equal(Create(Blade, 3), _transaction.GetExtracted(0));
        Assert.Equal([7, 0], Counts(main));
        Accept(t => t.Extract(main.Slot(0), 11, TransferMode.UpTo));
        Assert.Equal(Create(Blade, 7), _transaction.GetExtracted(0));
        Accept(t => t.Extract(main.Slot(0), 1, TransferMode.UpTo));
        Assert.True(_transaction.GetExtracted(0).IsEmpty);
        Assert.Equal([0, 0], Counts(main));
    }

    [Fact]
    public void AMoveGoesToAFreeSlotOrMerges()
    {
        InventorySection main = List(4);
        Accept(t =>
        {
            t.Insert(main.Slot(0), Create(Blade, 10));
            t.Insert(main.Slot(1), Create(Blade, 9));
            t.Insert(main.Slot(2), Create(Pebble));
        });

        Accept(t => t.Move(main.Slot(0), main.Slot(3)));
        Assert.Equal([0, 9, 1, 10], Counts(main));
        Refuse(TransactionRefusal.Occupied, main, t => t.Move(main.Slot(3), main.Slot(2)));
        Refuse(TransactionRefusal.StackLimit, main, t => t.Move(main.Slot(3), main.Slot(1)));
        Refuse(TransactionRefusal.EmptySlot, main, t => t.Move(main.Slot(0), main.Slot(1)));
        Refuse(TransactionRefusal.NotEnough, main, t => t.Move(main.Slot(1), main.Slot(0), 10));
        Accept(t => t.Move(main.Slot(3), main.Slot(1), 2));
        Accept(t => t.Move(main.Slot(3), main.Slot(1), TransferMode.UpTo));
        Assert.Equal(5, _transaction.GetTransferred(0));
        Assert.Equal([0, 16, 1, 3], Counts(main));
        ulong version = main.Inventory.Version;
        Accept(t => t.Move(main.Slot(3), main.Slot(3)));
        Accept(t => t.Move(main.Slot(3), main.Slot(2), TransferMode.UpTo));
        Assert.Equal(version, main.Inventory.Version);
        Accept(t => t.Move(main.Slot(3), main));
        Assert.Equal([3, 16, 1, 0], Counts(main));
    }

    [Fact]
    public void ASplitNeedsAFreeSlotAndAMergeAStack()
    {
        InventorySection main = List(3);
        Accept(t => t.Insert(main.Slot(0), Create(Blade, 10)));

        Refuse(TransactionRefusal.NotEnough, main, t => t.Split(main.Slot(0), main.Slot(1), 10));
        Refuse(TransactionRefusal.EmptySlot, main, t => t.Merge(main.Slot(0), main.Slot(1)));
        Accept(t => t.Split(main.Slot(0), main.Slot(1), 4));
        Assert.Equal([6, 4, 0], Counts(main));
        Refuse(TransactionRefusal.Occupied, main, t => t.Split(main.Slot(0), main.Slot(1), 1));
        Accept(t => t.Merge(main.Slot(0), main.Slot(1)));
        Assert.Equal([0, 10, 0], Counts(main));
        Refuse(TransactionRefusal.EmptySlot, main, t => t.Split(main.Slot(0), main.Slot(2), 1));
    }

    [Fact]
    public void ASwapExchangesTwoSlotsOfTwoInventories()
    {
        InventorySection chest = List(2);
        InventorySection hand = List(2, new SlotRules { MaxStack = 5 });
        Accept(t =>
        {
            t.Insert(chest.Slot(0), Create(Blade, 5));
            t.Insert(hand.Slot(0), Create(Pebble, 2));
        });

        Accept(t => t.Swap(chest.Slot(0), hand.Slot(0)));
        Assert.Equal((Create(Pebble, 2), Create(Blade, 5)), (chest[0], hand[0]));
        Accept(t => t.Swap(chest.Slot(1), hand.Slot(0)));
        Assert.Equal((Create(Blade, 5), ItemStack.Empty), (chest[1], hand[0]));
        Refuse(TransactionRefusal.EmptySlot, hand, t => t.Swap(hand.Slot(0), hand.Slot(1)));
        Accept(t => t.Insert(chest.Slot(1), Create(Blade)));
        Refuse(TransactionRefusal.StackLimit, chest, t => t.Swap(hand.Slot(0), chest.Slot(1)));
    }

    [Fact]
    public void AStackCoversTheCellsOfItsSize()
    {
        InventorySection bag = Grid(4, 4);

        // A chest covers 2 × 3 cells.
        Accept(t => t.Insert(bag.Cell(1, 0), Create(Chest)));

        Assert.True(bag.TryGetStack(bag.Cell(2, 2).Index, out PlacedStack placed));
        Assert.Equal(new PlacedStack(1, Create(Chest), false, 2, 3), placed);
        Assert.True(bag.Cell(0, 0).Stack.IsEmpty);
        Assert.True(bag.Cell(1, 3).Stack.IsEmpty);
        Assert.Equal(placed, Assert.Single(All(bag)));
        Refuse(TransactionRefusal.NoSpace, bag, t => t.Insert(bag.Cell(3, 0), Create(Chest)));
        Refuse(TransactionRefusal.NoSpace, bag, t => t.Insert(bag.Cell(0, 2), Create(Chest)));
        Refuse(TransactionRefusal.Occupied, bag, t => t.Insert(bag.Cell(0, 1), Create(Chest)));
        Accept(t => t.Extract(bag.Cell(2, 1)));
        Assert.Equal(Create(Chest), _transaction.GetExtracted(0));
        Assert.All(Enumerable.Range(0, 16), slot => Assert.True(bag[slot].IsEmpty));
    }

    [Fact]
    public void StacksThatMergeShareTheirCells()
    {
        InventorySection bag = Grid(2, 3);
        Accept(t => t.Insert(bag, Create(Pike), 5));

        Accept(t => t.Insert(bag.Cell(0, 2), Create(Pike, 3)));

        Assert.Equal((0, 8), (Assert.Single(All(bag)).Slot, bag[0].Count));
        Accept(t => t.Insert(bag, Create(Pike), 100, TransferMode.UpTo));
        Assert.Equal(8, _transaction.GetTransferred(0));
        Assert.Equal([0, 1], All(bag).Select(p => p.Slot));
    }

    [Fact]
    public void AnInsertionTurnsTheItemWhenItOnlyFitsThatWay()
    {
        InventorySection bag = Grid(4, 2);

        Accept(t => t.Insert(bag, Create(Pike), 8 * 5, TransferMode.UpTo));

        Assert.Equal(16, _transaction.GetTransferred(0));
        Assert.Equal([new PlacedStack(0, Create(Pike, 8), true, 3, 1), new PlacedStack(4, Create(Pike, 8), true, 3, 1)], All(bag));
        Refuse(TransactionRefusal.NoSpace, bag, t => t.Insert(bag.Cell(3, 0), Create(Pike)));
    }

    [Fact]
    public void AStackMovesOverItsOwnCells()
    {
        InventorySection bag = Grid(3, 4);
        Accept(t => t.Insert(bag.Cell(0, 0), Create(Chest)));

        Accept(t => t.Move(bag.Cell(1, 1), bag.Cell(1, 1)));

        Assert.Equal(new PlacedStack(4, Create(Chest), false, 2, 3), Assert.Single(All(bag)));
        Refuse(TransactionRefusal.NoSpace, bag, t => t.Move(bag.Cell(1, 1), bag.Cell(1, 1), rotated: true));
        Accept(t => t.Move(bag.Cell(1, 1), bag.Cell(0, 0), rotated: true));
        Assert.Equal(new PlacedStack(0, Create(Chest), true, 3, 2), Assert.Single(All(bag)));
    }

    [Fact]
    public void ARotationThatDoesNotFitIsRefused()
    {
        InventorySection bag = Grid(3, 4);
        Accept(t => t.Insert(bag.Cell(0, 0), Create(Pike, 2)));

        Accept(t => t.Rotate(bag.Cell(0, 2)));
        Assert.Equal(new PlacedStack(0, Create(Pike, 2), true, 3, 1), Assert.Single(All(bag)));
        Assert.Equal(2UL, bag.Inventory.Version);
        Accept(t => t.Insert(bag.Cell(0, 1), Create(Pebble)));
        Refuse(TransactionRefusal.Occupied, bag, t => t.Rotate(bag.Cell(0, 0)));
        Accept(t => t.Move(bag.Cell(0, 0), bag.Cell(0, 3)));
        Refuse(TransactionRefusal.NoSpace, bag, t => t.Rotate(bag.Cell(2, 3)));
        Refuse(TransactionRefusal.EmptySlot, bag, t => t.Rotate(bag.Cell(2, 2)));
        ulong version = bag.Inventory.Version;
        Accept(t => t.Rotate(bag.Cell(0, 1)));
        Assert.Equal(version, bag.Inventory.Version);
        Assert.Throws<ArgumentException>(() => _transaction.Rotate(List(1).Slot(0)));
    }

    [Fact]
    public void ASwapInAGridNeedsRoomForBothStacks()
    {
        InventorySection bag = Grid(5, 3);
        InventorySection hand = List(1);
        Accept(t =>
        {
            t.Insert(bag.Cell(0, 0), Create(Chest));
            t.Insert(bag.Cell(2, 0), Create(Pebble));
            t.Insert(bag.Cell(3, 0), Create(Blade));
            t.Insert(hand.Slot(0), Create(Pike));
        });

        Accept(t => t.Swap(bag.Cell(1, 2), hand.Slot(0)));
        Assert.Equal((Create(Pike), Create(Chest)), (bag.Cell(0, 2).Stack, hand[0]));
        Refuse(TransactionRefusal.Occupied, bag, t => t.Swap(hand.Slot(0), bag.Cell(2, 0)));
        Accept(t => t.Swap(bag.Cell(2, 0), bag.Cell(0, 1)));
        Assert.Equal((Create(Pebble), Create(Pike)), (bag.Cell(0, 0).Stack, bag.Cell(2, 2).Stack));
    }

    [Fact]
    public void AStackMayChangeItsSizeForItself()
    {
        InventorySection bag = Grid(2, 2);
        ItemStack folded = Create(Chest).With(_harness.Stacks.Size, new ItemSize(2, 1));

        Refuse(TransactionRefusal.NoSpace, bag, t => t.Insert(bag, Create(Chest)));
        Accept(t => t.Insert(bag, folded));

        Assert.Equal(new PlacedStack(0, folded, false, 2, 1), Assert.Single(All(bag)));
    }

    [Fact]
    public void ARefusedOperationCancelsTheOthers()
    {
        InventorySection chest = List(3);
        InventorySection bag = Grid(4, 3);
        Accept(t =>
        {
            t.Insert(chest.Slot(0), Create(Blade, 10));
            t.Insert(bag.Cell(0, 0), Create(Chest));
            t.Insert(bag.Cell(2, 0), Create(Pike, 2));
        });
        string before = Describe(chest) + Describe(bag);

        _transaction.Clear();
        _transaction.Move(chest.Slot(0), bag.Cell(3, 0), 4);
        _transaction.Swap(bag.Cell(0, 0), bag.Cell(2, 0));
        _transaction.Move(bag.Cell(2, 0), chest);
        _transaction.Rotate(bag.Cell(0, 0));
        _transaction.Insert(chest, Create(Blade, 16));
        _transaction.Extract(bag.Cell(0, 0));
        int last = _transaction.Extract(bag.Cell(2, 2));
        TransactionResult result = _transaction.Apply();

        Assert.False(result.IsAccepted);
        Assert.InRange(result.Operation, 0, last);
        Assert.Equal(before, Describe(chest) + Describe(bag));
        Assert.Equal((1UL, 1UL), (chest.Inventory.Version, bag.Inventory.Version));
        Refuse(TransactionRefusal.EmptySlot, chest, t =>
        {
            t.Move(chest.Slot(0), bag.Cell(3, 0), 4);
            t.Insert(chest, Create(Pebble), 65);
            t.Extract(chest.Slot(0));
            t.Extract(chest.Slot(0));
        });
        Assert.Equal(before, Describe(chest) + Describe(bag));
    }

    [Fact]
    public void RandomTransactionsAreAppliedAsSimulatedOrLeaveNoTrace()
    {
        var random = new Random(9);
        InventorySection list = List(6);
        InventorySection grid = Grid(6, 5);
        InventorySection[] sections = [list, grid];
        string[] items = [Blade, Pebble, Chest, Pike];
        int accepted = 0, refused = 0;
        for (int i = 0; i < 4000; i++)
        {
            _transaction.Clear();
            long total = Total();
            int operations = random.Next(1, 5);
            int[] ids = new int[operations];
            bool[] inserts = new bool[operations];
            for (int o = 0; o < operations; o++)
            {
                InventorySlot a = Slot(), b = Slot();
                TransferMode mode = random.Next(2) == 0 ? TransferMode.Exact : TransferMode.UpTo;
                int count = random.Next(1, 12);
                int kind = random.Next(9);
                inserts[o] = kind < 2;
                ids[o] = kind switch
                {
                    0 => _transaction.Insert(a.Section, Create(items[random.Next(4)]), count, mode),
                    1 => _transaction.Insert(a, Create(items[random.Next(4)]), mode, random.Next(2) == 0),
                    2 => _transaction.Extract(a, count, mode),
                    3 => _transaction.Move(a, b, count, mode, random.Next(3) switch { 0 => null, 1 => true, _ => false }),
                    4 => _transaction.Move(a, b.Section, mode),
                    5 => _transaction.Split(a, b, count),
                    6 => _transaction.Merge(a, b, mode),
                    7 => _transaction.Swap(a, b),
                    _ => _transaction.Rotate(grid.Slot(random.Next(grid.Size))),
                };
            }

            string before = Describe(list) + Describe(grid);
            TransactionResult simulated = _transaction.Simulate();
            int[] moved = [.. ids.Select(_transaction.GetTransferred)];
            Assert.Equal(before, Describe(list) + Describe(grid));
            Assert.Equal(simulated, _transaction.Apply());
            Assert.Equal(moved, ids.Select(_transaction.GetTransferred));
            if (!simulated.IsAccepted)
            {
                Assert.Equal(before, Describe(list) + Describe(grid));
                refused++;
                continue;
            }

            accepted++;
            long expected = total;
            for (int o = 0; o < operations; o++)
            {
                expected += inserts[o] ? moved[o] : -_transaction.GetExtracted(ids[o]).Count;
            }

            Assert.Equal(expected, Total());
            CheckCells(grid);
        }

        Assert.True(accepted > 500 && refused > 500, $"{accepted} accepted, {refused} refused");

        InventorySlot Slot()
        {
            InventorySection section = sections[random.Next(2)];
            return section.Slot(random.Next(section.Size));
        }

        long Total() => sections.Sum(s => All(s).Sum(p => (long)p.Stack.Count));
    }

    [Fact]
    public void ASimulationTellsHowManyItemsFitWithoutAnyEffect()
    {
        InventorySection main = List(3);
        Accept(t => t.Insert(main.Slot(0), Create(Blade, 10)));
        string before = Describe(main);
        int calls = 0;
        using InventoryRegistration subscription = main.Inventory.Subscribe(_harness.Probe.Context, (in InventoryChanges _) => calls++);

        _transaction.Clear();
        int inserted = _transaction.Insert(main, Create(Blade), 1000, TransferMode.UpTo);
        Assert.True(_transaction.Simulate().IsAccepted);

        Assert.Equal(38, _transaction.GetTransferred(inserted));
        Assert.Equal((before, 1UL, 0), (Describe(main), main.Inventory.Version, calls));
    }

    [Fact]
    public void TheTagsAndThePredicateFilterTheItems()
    {
        ItemTag weapons = Tag("#example.arms.weapons"), relics = Tag("#example.arms.relics");
        InventorySection main = List(3, new SlotRules { Accept = [weapons] }, new()
        {
            [0] = new SlotRules { Refuse = [relics] },
            [1] = new SlotRules { Predicate = (in ItemStack stack) => stack.Count == 1 && stack.Components.Contains(_harness.Probe.Mark) },
        });

        Refuse(TransactionRefusal.Filter, main, t => t.Insert(main, Create(Pebble)));
        Refuse(TransactionRefusal.Filter, main, t => t.Insert(main.Slot(0), Create(Relic)));
        Refuse(TransactionRefusal.Filter, main, t => t.Insert(main.Slot(1), Create(Relic)));
        Refuse(TransactionRefusal.Filter, main, t => t.Insert(main.Slot(1), Create(Blade).Without(_harness.Probe.Mark)));
        Accept(t => t.Insert(main.Slot(1), Create(Blade, 16)));
        ItemStack relic = Create(Relic);
        Accept(t => t.Insert(main, relic));
        Assert.Equal(relic, main[2]);
        Refuse(TransactionRefusal.Filter, main, t => t.Swap(main.Slot(1), main.Slot(2)));
    }

    [Fact]
    public void TheDirectionsForbidToInsertOrToExtractExceptForTheOwner()
    {
        InventorySection machine = List(2, slots: new() { [0] = new SlotRules { CanExtract = false }, [1] = new SlotRules { CanInsert = false } });
        Accept(t => t.Insert(machine.Slot(0), Create(Blade, 2)));

        Refuse(TransactionRefusal.InsertForbidden, machine, t => t.Insert(machine.Slot(1), Create(Pebble)));
        Refuse(TransactionRefusal.ExtractForbidden, machine, t => t.Extract(machine.Slot(0)));
        Refuse(TransactionRefusal.ExtractForbidden, machine, t => t.Move(machine.Slot(0), machine.Slot(1)));
        Refuse(TransactionRefusal.ExtractForbidden, machine, t => t.Swap(machine.Slot(0), machine.Slot(1)));
        Accept(t =>
        {
            t.IgnoreDirections = true;
            t.Extract(machine.Slot(0), 1);
            t.Insert(machine.Slot(1), Create(Pebble));
        });
        Accept(t => t.Extract(machine.Slot(1)));
        Assert.False(_transaction.IgnoreDirections);
        Assert.Equal([1, 0], Counts(machine));
        InventorySection shown = List(1, new SlotRules { CanInsert = false }, new() { [0] = new SlotRules { CanInsert = true } });
        Accept(t => t.Insert(shown, Create(Blade)));
    }

    [Fact]
    public void TheMaximumOfASlotLowersTheOneOfTheItem()
    {
        InventorySection main = List(3, new SlotRules { MaxStack = 4 }, new() { [2] = new SlotRules { MaxStack = 100 } });

        Refuse(TransactionRefusal.StackLimit, main, t => t.Insert(main.Slot(0), Create(Blade, 5)));
        Accept(t => t.Insert(main, Create(Blade), 100, TransferMode.UpTo));

        Assert.Equal([4, 4, 16], Counts(main));
        InventorySection bag = Grid(2, 1, new SlotRules { MaxStack = 3 });
        Accept(t => t.Insert(bag, Create(Blade), 100, TransferMode.UpTo));
        Assert.Equal([3, 3], Counts(bag));
    }

    [Fact]
    public void AnItemWithAUniqueIdentityStaysInOnePlace()
    {
        InventorySection main = List(3);
        ItemStack relic = Create(Relic);
        Accept(t => t.Insert(main, relic));

        Refuse(TransactionRefusal.DuplicateIdentity, main, t => t.Insert(main, relic));
        Refuse(TransactionRefusal.DuplicateIdentity, main, t => t.Insert(main, Create(Relic), 2));
        Accept(t => t.Move(main.Slot(0), main.Slot(2)));
        Accept(t => t.Insert(main, Create(Relic)));
        InventorySection first = List(1), second = List(1);
        ItemStack other = Create(Relic);
        Refuse(TransactionRefusal.DuplicateIdentity, first, t =>
        {
            t.Insert(first, other);
            t.Insert(second, other);
        });
        Accept(t =>
        {
            t.Insert(first, other);
            t.Move(first.Slot(0), second);
        });

        Assert.Equal(relic.Identity, main[2].Identity);
        Assert.NotEqual(relic.Identity, main[0].Identity);
    }

    [Fact]
    public void ATransactionRequiresAVersion()
    {
        InventorySection main = List(1);
        Accept(t => t.RequireVersion(main.Inventory, 0));
        Accept(t => t.Insert(main, Create(Blade)));

        Refuse(TransactionRefusal.Version, main, t =>
        {
            t.RequireVersion(main.Inventory, 0);
            t.Insert(main, Create(Blade));
        });
    }

    [Fact]
    public void InvalidOperationsThrowWhenTheyAreAdded()
    {
        InventorySection main = List(2);
        using StorageHarness other = new StorageHarness().Start();
        Inventory foreign = other.Inventories.Create(new InventoryLayout(SectionLayout.List("main", 1)));

        Assert.Throws<ArgumentException>(() => _transaction.Insert(main, ItemStack.Empty));
        Assert.Throws<ArgumentOutOfRangeException>(() => _transaction.Insert(main, Create(Blade), 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => _transaction.Extract(main.Slot(0), 0));
        Assert.Throws<ArgumentException>(() => _transaction.Extract(default));
        Assert.Throws<ArgumentException>(() => _transaction.Move(main.Slot(0), foreign["main"].Slot(0)));
        Assert.Throws<ArgumentException>(() => _transaction.RequireVersion(foreign, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => main.Slot(2));
        Assert.Throws<ArgumentOutOfRangeException>(() => main.Cell(0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => main[-1]);
        Assert.Equal(0, _transaction.Count);
        _transaction.Extract(main.Slot(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => _transaction.GetTransferred(0));
    }

    [Fact]
    public void AReloadedSizeAppliesToTheNextPlacement()
    {
        const string Small = "<Width>1</Width><Height>1</Height>";
        using StorageHarness harness = new StorageHarness { DevelopmentMode = true }.Start();
        InventorySection bag = harness.Inventories.Create(new InventoryLayout(SectionLayout.Grid("main", 2, 3)))["main"];
        InventoryTransaction transaction = harness.Inventories.CreateTransaction();
        transaction.Insert(bag, harness.Stacks.Create(harness.Item(Chest)));
        Assert.True(transaction.Apply().IsAccepted);

        harness.Reload(ItemsNof.Replace("<Width>2</Width><Height>3</Height>", Small, StringComparison.Ordinal));

        Assert.Equal((2, 3), (All(bag)[0].Width, All(bag)[0].Height));
        transaction.Clear();
        transaction.Move(bag.Cell(0, 0), bag.Cell(0, 0));
        Assert.True(transaction.Apply().IsAccepted);
        Assert.Equal((2UL, 1, 1), (bag.Inventory.Version, All(bag)[0].Width, All(bag)[0].Height));
        transaction.Clear();
        transaction.Move(bag.Cell(0, 0), bag.Cell(1, 2));
        Assert.True(transaction.Apply().IsAccepted);
        Assert.Equal((5, 1, 1), (Assert.Single(All(bag)).Slot, All(bag)[0].Width, All(bag)[0].Height));
        Assert.True(bag[0].IsEmpty);
    }

    [Fact]
    public void ASimpleTransactionAllocatesNothing()
    {
        InventorySection chest = List(27);
        InventorySection bag = Grid(6, 4);
        int changes = 0;
        using InventoryRegistration rule = chest.Inventory.AddRule("example.arms.any", (in InventoryChanges c) => c.Slots.Length > 0);
        using InventoryRegistration subscription = chest.Inventory.Subscribe(_harness.Probe.Context, (in InventoryChanges c) => changes += c.Slots.Length);
        ItemStack chests = Create(Chest, 3);
        Accept(t =>
        {
            t.Insert(chest.Slot(3), chests);
            t.Insert(chest.Slot(20), Create(Relic));
        });

        // The runtime may allocate now and then on this thread, such as while it compiles methods again: a round without allocation must come.
        long allocated = -1;
        bool accepted = true;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 200; i++)
            {
                _transaction.Clear();
                _transaction.Move(chest.Slot(3), bag);
                accepted &= _transaction.Simulate().IsAccepted && _transaction.Apply().IsAccepted;
                _transaction.Clear();
                _transaction.Extract(bag.Cell(0, 0), 1);
                _transaction.Move(bag.Cell(0, 0), chest.Slot(3));
                _transaction.Insert(chest, chests, 1);
                _transaction.Move(chest.Slot(20), bag.Cell(5, 3));
                _transaction.Move(bag.Cell(5, 3), chest.Slot(20));
                accepted &= _transaction.Apply().IsAccepted;
            }

            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.True(accepted);
        Assert.True(changes > 0);
        Assert.Equal(0, allocated);
    }

    private static List<PlacedStack> All(InventorySection section)
    {
        var placed = new List<PlacedStack>();
        foreach (PlacedStack stack in section.Stacks)
        {
            placed.Add(stack);
        }

        return placed;
    }

    // Each cell is covered by the one stack whose rectangle holds it.
    private static void CheckCells(InventorySection grid)
    {
        int width = grid.Layout.Width;
        List<PlacedStack> placed = All(grid);
        for (int cell = 0; cell < grid.Size; cell++)
        {
            int[] covering = [.. placed.Where(p =>
                cell % width >= p.Slot % width && cell % width < (p.Slot % width) + p.Width
                && cell / width >= p.Slot / width && cell / width < (p.Slot / width) + p.Height).Select(p => p.Slot)];
            Assert.Equal(grid.TryGetStack(cell, out PlacedStack at) ? [at.Slot] : [], covering);
        }
    }

    private ItemTag Tag(string id) => _harness.Registry.TryGetTag(id, out ItemTag? tag) ? tag : throw new KeyNotFoundException(id);
}
