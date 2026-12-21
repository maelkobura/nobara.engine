// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Items;
using Nobara.Storage.Records;
using Nobara.Storage.Tests.Support;
using static Nobara.Storage.Tests.Support.StorageHarness;

namespace Nobara.Storage.Tests;

public sealed class IdentityTests : IDisposable
{
    private readonly StorageHarness _harness = new StorageHarness().Start();

    public void Dispose() => _harness.Dispose();

    private IItemStacks Stacks => _harness.Stacks;

    [Fact]
    public void AnItemWithTheFreePropertyReceivesAnIdentityWithoutANetwork()
    {
        ItemType relic = _harness.Item(Relic);

        ItemStack first = Stacks.Create(relic);
        ItemStack second = Stacks.Create(relic);

        Assert.True(Stacks.HasUniqueIdentity(relic));
        Assert.False(Stacks.HasUniqueIdentity(_harness.Item(Blade)));
        Assert.Equal(new UniqueItemId(1), first.Identity);
        Assert.Equal(new UniqueItemId(2), second.Identity);
        Assert.Equal(3ul, Stacks.NextIdentity);
        Assert.Equal(first.Identity, first.Components.Get(Stacks.Identity));
        Assert.Null(Stacks.Create(_harness.Item(Blade)).Identity);
    }

    [Fact]
    public void TheCounterAlsoGivesTheIdentitiesOfCreatedComponents()
    {
        ItemType relic = _harness.Item(Relic);

        ItemStack stack = Stacks.Create(relic, 1, relic.Components);

        Assert.Equal(new UniqueItemId(1), stack.Identity);
        Assert.Throws<ArgumentException>(() => Stacks.Create(relic, 1, relic.Components.With(Stacks.Identity, new UniqueItemId(9))));
    }

    [Fact]
    public void AStackWithAnIdentityHoldsOneItemAndMergesWithNothing()
    {
        ItemType relic = _harness.Item(Relic);
        ItemStack stack = Stacks.Create(relic);

        Assert.Equal(1, stack.MaxCount);
        Assert.False(stack.CanStackWith(stack));
        Assert.False(stack.CanStackWith(Stacks.Create(relic)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Stacks.Create(relic, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => stack.WithCount(2));
    }

    [Fact]
    public void SplittingGivesTheIdentityAwayWithoutCopyingIt()
    {
        ItemStack stack = Stacks.Create(_harness.Item(Relic));

        (ItemStack taken, ItemStack left) = stack.Split(1);

        Assert.Equal(stack.Identity, taken.Identity);
        Assert.True(left.IsEmpty);
        Assert.Null(left.Identity);
    }

    [Fact]
    public void AnIdentityIsNeverSetNorReset()
    {
        ItemStack stack = Stacks.Create(_harness.Item(Relic));

        Assert.Throws<ArgumentException>(() => stack.With(Stacks.Identity, new UniqueItemId(7)));
        Assert.Throws<ArgumentException>(() => Stacks.Create(_harness.Item(Blade)).With(Stacks.Identity, new UniqueItemId(7)));
        Assert.Throws<ArgumentException>(() => stack.Reset(Stacks.Identity));
        Assert.Equal(stack.Identity, stack.With(_harness.Probe.Mark, 3).Identity);
    }

    [Fact]
    public void AnIdentityIsAssignedToOneItemWithoutOne()
    {
        ItemType blade = _harness.Item(Blade);

        ItemStack unique = Stacks.AssignIdentity(Stacks.Create(blade));

        Assert.Equal(new UniqueItemId(1), unique.Identity);
        Assert.Equal(1, unique.MaxCount);
        Assert.False(unique.CanStackWith(Stacks.Create(blade)));
        Assert.Throws<InvalidOperationException>(() => Stacks.AssignIdentity(Stacks.Create(blade, 2)));
        Assert.Throws<InvalidOperationException>(() => Stacks.AssignIdentity(unique));
        Assert.Throws<InvalidOperationException>(() => Stacks.AssignIdentity(ItemStack.Empty));
        Assert.Equal(2ul, Stacks.NextIdentity);
    }

    [Fact]
    public void AStackKeepsItsIdentity()
    {
        ItemStack stack = Stacks.Create(_harness.Item(Relic));

        Assert.Throws<ArgumentException>(() => stack.Without(Stacks.Identity));
        Assert.Throws<ArgumentException>(() => Stacks.Create(_harness.Item(Blade)).Without(Stacks.Identity));
    }

    [Fact]
    public void LoadingTheCounterNeverMovesItBack()
    {
        ItemStackRecord record = Stacks.ToRecord(Stacks.Create(_harness.Item(Relic)));
        using StorageHarness other = new StorageHarness().Start();
        StackComponentRecord identity = record.Components.Single(c => c.Name == other.Stacks.Identity.Name);
        identity.Value = other.Stacks.Identity.WriteValue(new UniqueItemId(50));

        ItemStack read = other.Stacks.FromRecord(record);
        Assert.Equal(new UniqueItemId(50), read.Identity);
        Assert.Equal(51ul, other.Stacks.NextIdentity);

        other.Internal.LoadIdentities(10);
        Assert.Equal(51ul, other.Stacks.NextIdentity);

        other.Internal.LoadIdentities(100);
        Assert.Equal(100ul, other.Stacks.NextIdentity);
        Assert.Equal(new UniqueItemId(100), other.Stacks.Create(other.Item(Relic)).Identity);
    }
}
