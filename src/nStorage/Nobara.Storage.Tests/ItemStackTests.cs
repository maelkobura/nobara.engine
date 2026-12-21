// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Items;
using Nobara.Storage.Tests.Support;
using static Nobara.Storage.Tests.Support.StorageHarness;

namespace Nobara.Storage.Tests;

public sealed class ItemStackTests : IDisposable
{
    private readonly StorageHarness _harness = new StorageHarness().Start();

    public void Dispose() => _harness.Dispose();

    private IItemStacks Stacks => _harness.Stacks;

    private ItemComponentType<Sword> SwordType => _harness.Probe.Sword;

    private ItemComponentType<int> MarkType => _harness.Probe.Mark;

    private ItemStack Create(string item, int count = 1) => Stacks.Create(_harness.Item(item), count);

    [Fact]
    public void StacksOfTheSameItemWithTheSameComponentsShareTheirComponents()
    {
        ItemStack three = Create(Blade, 3);
        ItemStack five = Create(Blade, 5);

        Assert.Same(three.Differences, five.Differences);
        Assert.True(three.Differences.IsDefault);
        Assert.True(three.CanStackWith(five));
        Assert.NotEqual(three, five);
        Assert.Equal(three, five.WithCount(3));
        Assert.True(three == five.WithCount(3));
    }

    [Fact]
    public void EqualValuesGiveTheSameComponentsAndOtherValuesOthers()
    {
        ItemStack fancy = Create(Blade, 2).With(SwordType, new Sword("Fancy", ["fire", "ice"], 3));
        ItemStack same = Create(Blade, 4).With(SwordType, new Sword("Fancy", ["fire", "ice"], 3));
        ItemStack other = Create(Blade, 2).With(SwordType, new Sword("Fancy", ["fire"], 3));

        Assert.Same(fancy.Differences, same.Differences);
        Assert.True(fancy.CanStackWith(same));
        Assert.NotSame(fancy.Differences, other.Differences);
        Assert.False(fancy.CanStackWith(other));
        Assert.NotEqual(fancy, other);
        Assert.False(Create(Blade).CanStackWith(Create(Pebble)));
    }

    [Fact]
    public void AnExplicitDefaultValueIsTheImplicitDefault()
    {
        ItemStack plain = Create(Blade, 2);

        ItemStack set = plain.With(SwordType, new Sword("Plain", [], 0)).With(MarkType, 1);

        Assert.Same(plain.Differences, set.Differences);
        Assert.True(set.CanStackWith(plain));
        Assert.Same(plain.Differences, plain.With(MarkType, 9).With(MarkType, 1).Differences);
    }

    [Fact]
    public void CreatingWithEveryComponentKeepsOnlyTheDifferences()
    {
        ItemType blade = _harness.Item(Blade);

        ItemStack withDefaults = Stacks.Create(blade, 2, blade.Components);
        ItemStack marked = Stacks.Create(blade, 2, blade.Components.With(MarkType, 5));
        ItemStack unmarked = Stacks.Create(blade, 2, blade.Components.Without(MarkType));

        Assert.Same(Create(Blade).Differences, withDefaults.Differences);
        Assert.Same(Create(Blade).With(MarkType, 5).Differences, marked.Differences);
        Assert.Same(Create(Blade).Without(MarkType).Differences, unmarked.Differences);
    }

    [Fact]
    public void TheEmptyStackMergesWithNothing()
    {
        ItemStack empty = ItemStack.Empty;

        Assert.True(empty.IsEmpty);
        Assert.Equal(0, empty.Count);
        Assert.Equal(default, empty);
        Assert.False(empty.CanStackWith(ItemStack.Empty));
        Assert.False(empty.CanStackWith(Create(Blade)));
        Assert.False(Create(Blade).CanStackWith(empty));
        Assert.Null(empty.Identity);
        Assert.Equal("empty", empty.ToString());
        Assert.Throws<InvalidOperationException>(() => empty.Item);
        Assert.Throws<InvalidOperationException>(() => empty.Components);
        Assert.Throws<InvalidOperationException>(() => empty.WithCount(1));
        Assert.Throws<InvalidOperationException>(() => empty.Split(1));
    }

    [Fact]
    public void ADefaultComponentCanBeChangedRemovedAndReset()
    {
        ItemStack plain = Create(Blade);

        ItemStack marked = plain.With(MarkType, 7);
        ItemStack unmarked = plain.Without(MarkType);

        Assert.Equal(7, marked.Components.Get(MarkType));
        Assert.Equal(new Sword("Plain", [], 0), marked.Components.Get(SwordType), Sword.Equality);
        Assert.Equal([MarkType], marked.Differences.Changed.Types);
        Assert.Empty(marked.Differences.Removed);
        Assert.False(unmarked.Components.Contains(MarkType));
        Assert.True(unmarked.Components.Contains(SwordType));
        Assert.Equal([MarkType], unmarked.Differences.Removed);
        Assert.Equal(0, unmarked.Differences.Changed.Count);
        Assert.Same(plain.Differences, marked.Reset(MarkType).Differences);
        Assert.Same(plain.Differences, unmarked.Reset(MarkType).Differences);
        Assert.Same(plain.Differences, unmarked.With(MarkType, 1).Differences);
        Assert.Same(marked.Differences, unmarked.With(MarkType, 7).Differences);
        Assert.Same(unmarked.Differences, marked.Without(MarkType).Differences);
    }

    [Fact]
    public void AnAddedComponentCanBeRemovedAndReset()
    {
        ItemStack plain = Create(Blade);

        ItemStack folded = plain.With(Stacks.Size, new ItemSize(1, 2));

        Assert.Equal(new ItemSize(1, 2), folded.Components.Get(Stacks.Size));
        Assert.False(plain.Components.Contains(Stacks.Size));
        Assert.Same(plain.Differences, folded.Without(Stacks.Size).Differences);
        Assert.Same(plain.Differences, folded.Reset(Stacks.Size).Differences);
        Assert.Same(plain.Differences, plain.Without(Stacks.Size).Differences);
        Assert.Same(plain.Differences, plain.Reset(Stacks.Size).Differences);
    }

    [Fact]
    public void TheEffectiveComponentsAreTheDefaultsWithTheDifferences()
    {
        ItemType blade = _harness.Item(Blade);

        ItemStack stack = Create(Blade).With(MarkType, 7).With(Stacks.Size, new ItemSize(2, 2)).Without(SwordType);

        Assert.Same(blade.Components, Create(Blade).Components);
        Assert.Equal(blade.Components.Without(SwordType).With(MarkType, 7).With(Stacks.Size, new ItemSize(2, 2)), stack.Components);
        Assert.Same(stack.Components, stack.Components);
    }

    [Fact]
    public void TheCountGoesFromOneToTheMaximumOfTheItem()
    {
        ItemType blade = _harness.Item(Blade);
        ItemType pebble = _harness.Item(Pebble);

        Assert.Equal(16, Create(Blade).MaxCount);
        Assert.Equal(16, Create(Blade, 16).Count);
        Assert.Equal(64, Create(Pebble, 64).Count);
        Assert.Throws<ArgumentOutOfRangeException>(() => Stacks.Create(blade, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Stacks.Create(blade, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Stacks.Create(blade, 17));
        Assert.Throws<ArgumentOutOfRangeException>(() => Stacks.Create(pebble, 65));
        Assert.Throws<ArgumentOutOfRangeException>(() => Stacks.Create(blade, 17, blade.Components));
        Assert.Throws<ArgumentOutOfRangeException>(() => Create(Blade).WithCount(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Create(Blade).WithCount(17));
        Assert.Equal(16, Create(Blade).WithCount(16).Count);
    }

    [Fact]
    public void SplittingTakesPartOfTheItemsOrAllOfThem()
    {
        ItemStack stack = Create(Blade, 10).With(MarkType, 3);

        (ItemStack taken, ItemStack left) = stack.Split(4);
        (ItemStack all, ItemStack none) = stack.Split(10);

        Assert.Equal(4, taken.Count);
        Assert.Equal(6, left.Count);
        Assert.Same(stack.Differences, taken.Differences);
        Assert.Same(stack.Differences, left.Differences);
        Assert.Equal(stack, all);
        Assert.True(none.IsEmpty);
        Assert.Throws<ArgumentOutOfRangeException>(() => stack.Split(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => stack.Split(11));
    }

    [Fact]
    public void ToStringNamesTheCountTheItemAndTheDifferences()
    {
        Assert.Equal("3 × item:example.arms.blade", Create(Blade, 3).ToString());
        Assert.Equal("1 × item:example.arms.blade {+example.arms.mark, -example.arms.sword}", Create(Blade).With(MarkType, 2).Without(SwordType).ToString());
    }

    [Fact]
    public void ComparingTwoStacksAllocatesNothing()
    {
        ItemStack a = Create(Blade, 3).With(MarkType, 4);
        ItemStack b = Create(Blade, 5).With(MarkType, 4);
        ItemStack c = Create(Pebble, 5);
        ItemStack d = Create(Blade, 3).With(MarkType, 4);
        int total = 0;

        // The runtime may allocate now and then on this thread, such as while it compiles methods again: a round without allocation must come.
        long allocated = -1;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
            {
                total += a.CanStackWith(b) ? 1 : 0;
                total += a.CanStackWith(c) ? 1 : 0;
                total += a.Equals(b) ? 1 : 0;
                total += a == d ? 1 : 0;
                total += a != c ? 1 : 0;
                total += a.IsEmpty ? 0 : 1;
                total += ReferenceEquals(a.Item, b.Item) ? 1 : 0;
            }

            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.True(total > 0);
        Assert.Equal(0, allocated);
    }
}
