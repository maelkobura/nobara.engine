// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;
using Nobara.Items;
using Nobara.Storage.Records;
using Nobara.Storage.Tests.Support;
using static Nobara.Storage.Tests.Support.StorageHarness;

namespace Nobara.Storage.Tests;

public sealed class RecordTests : IDisposable
{
    private static readonly Sword Fancy = new("Fancy", ["fire", "ice"], 3);

    private readonly StorageHarness _harness = new StorageHarness().Start();

    public void Dispose() => _harness.Dispose();

    private IItemStacks Stacks => _harness.Stacks;

    private ItemStack Create(string item, int count = 1) => Stacks.Create(_harness.Item(item), count);

    [Fact]
    public void AStackWithoutDifferencesIsItsItemAndItsCount()
    {
        ItemStack stack = Create(Blade, 3);

        ItemStackRecord record = Stacks.ToRecord(stack);

        Assert.Equal(Blade, record.Item);
        Assert.Equal(3u, record.Count);
        Assert.Empty(record.Components);
        Assert.Equal(stack, Stacks.FromRecord(record));
    }

    [Fact]
    public void TheDifferencesAreWrittenByNameSortedAndReadBack()
    {
        ItemStack stack = Create(Blade, 3).With(_harness.Probe.Sword, Fancy).Without(_harness.Probe.Mark).With(Stacks.Size, new ItemSize(1, 2));

        ItemStackRecord record = Stacks.ToRecord(stack);

        Assert.Equal([MarkName, SwordName, StorageComponents.SizeName], record.Components.Select(c => c.Name));
        StackComponentRecord mark = record.Components[0];
        Assert.True(mark.Removed);
        Assert.Equal(0u, mark.Version);
        Assert.True(mark.Value.IsEmpty);
        Assert.Equal(1u, record.Components[1].Version);
        Assert.Equal(stack, Stacks.FromRecord(record));
    }

    [Fact]
    public void AStackIsReadInAContextWithOtherIndices()
    {
        ItemStack stack = Create(Blade, 3).With(_harness.Probe.Sword, Fancy).Without(_harness.Probe.Mark);
        ItemStackRecord record = Stacks.ToRecord(stack);
        using StorageHarness other = new StorageHarness { Nof = ExtraItem + ItemsNof, ExtraComponent = true }.Start();

        ItemStack read = other.Stacks.FromRecord(record);

        Assert.NotEqual(stack.Item.Index, read.Item.Index);
        Assert.NotEqual(_harness.Registry.ComponentTypes.ToList().IndexOf(_harness.Probe.Sword), other.Registry.ComponentTypes.ToList().IndexOf(other.Probe.Sword));
        Assert.Same(other.Item(Blade), read.Item);
        Assert.Equal(3, read.Count);
        Assert.Equal(Fancy, read.Components.Get(other.Probe.Sword), Sword.Equality);
        Assert.False(read.Components.Contains(other.Probe.Mark));
        Assert.Equal(record, other.Stacks.ToRecord(read));
    }

    [Fact]
    public void TheComponentsOfAnAbsentModuleAreKeptAndWrittenAgain()
    {
        ItemStackRecord record = Stacks.ToRecord(Create(Blade, 2).With(_harness.Probe.Sword, Fancy));
        record.Components.Add(new StackComponentRecord { Name = "example.gone.charm", Version = 3, Value = ByteString.CopyFrom(1, 2, 3) });
        record.Components.Add(new StackComponentRecord { Name = "example.gone.curse", Removed = true });
        record.Components.Add(new StackComponentRecord { Name = "example.arms.ghost", Version = 1, Value = ByteString.CopyFrom(4) });
        ItemStackRecord sorted = record.Clone();
        sorted.Components.Clear();
        sorted.Components.AddRange(record.Components.OrderBy(c => c.Name, StringComparer.Ordinal));

        ItemStack read = Stacks.FromRecord(record);

        Assert.Equal(
            [
                new UnknownComponent("example.arms.ghost", 1, ByteString.CopyFrom(4), false),
                new UnknownComponent("example.gone.charm", 3, ByteString.CopyFrom(1, 2, 3), false),
                new UnknownComponent("example.gone.curse", 0, ByteString.Empty, true),
            ],
            read.Differences.Unknown);
        Assert.Equal(Fancy, read.Components.Get(_harness.Probe.Sword), Sword.Equality);
        Assert.Equal(_harness.Item(Blade).Components.Count, read.Components.Count);
        Assert.Equal(sorted, Stacks.ToRecord(read));
        Assert.Same(read.Differences, Stacks.FromRecord(record).Differences);
        Assert.False(read.CanStackWith(Create(Blade).With(_harness.Probe.Sword, Fancy)));
        Assert.Equal(sorted, Stacks.ToRecord(read.With(_harness.Probe.Mark, 1)));
    }

    [Fact]
    public void AStackOfAnUnknownItemOrOfNothingCannotBeRead()
    {
        Assert.Throws<ItemStackFormatException>(() => Stacks.FromRecord(new ItemStackRecord { Item = "item:example.gone.wand", Count = 1 }));
        Assert.Throws<ItemStackFormatException>(() => Stacks.FromRecord(new ItemStackRecord { Item = Blade, Count = 0 }));
        Assert.Throws<ItemStackFormatException>(() => Stacks.FromRecord(new ItemStackRecord { Count = 1 }));
    }

    [Fact]
    public void AComponentWithoutMessageCannotBeWrittenWhenItDiffers()
    {
        ItemStack marked = Create(Blade).With(_harness.Probe.Mark, 5);
        ItemStack unmarked = Create(Blade).Without(_harness.Probe.Mark);

        var exception = Assert.Throws<ItemComponentNotSerializableException>(() => Stacks.ToRecord(marked));

        Assert.Contains(MarkName, exception.Message, StringComparison.Ordinal);
        Assert.Equal(unmarked, Stacks.FromRecord(Stacks.ToRecord(unmarked)));
    }

    [Fact]
    public void ReadingAnIdentityMovesTheCounterPastIt()
    {
        ItemStack relic = Stacks.Create(_harness.Item(Relic));
        ItemStackRecord record = Stacks.ToRecord(relic);
        using StorageHarness other = new StorageHarness().Start();
        record.Components.Single(c => c.Name == StorageComponents.IdentityName).Value = new UniqueItemIdRecord { Value = 41 }.ToByteString();

        ItemStack read = other.Stacks.FromRecord(record);

        Assert.Equal(new UniqueItemId(41), read.Identity);
        Assert.Equal(42ul, other.Stacks.NextIdentity);
        Assert.Equal(relic.Identity, Stacks.FromRecord(Stacks.ToRecord(relic)).Identity);
        Assert.Equal(2ul, Stacks.NextIdentity);
        Assert.Equal(new UniqueItemId(42), other.Stacks.Create(other.Item(Relic)).Identity);
    }

    [Fact]
    public void AKnownComponentWhoseBytesAreNotItsMessageFailsTheRecord()
    {
        ItemStackRecord record = Stacks.ToRecord(Create(Blade, 2).With(_harness.Probe.Sword, Fancy));
        record.Components.Single(c => c.Name == SwordName).Value = ByteString.CopyFrom(0xFF, 0xFF, 0xFF);

        Assert.Throws<ItemStackFormatException>(() => Stacks.FromRecord(record));
    }
}
