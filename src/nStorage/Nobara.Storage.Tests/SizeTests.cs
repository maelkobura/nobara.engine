// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Items;
using Nobara.Storage.Tests.Support;
using static Nobara.Storage.Tests.Support.StorageHarness;

namespace Nobara.Storage.Tests;

public sealed class SizeTests
{
    [Fact]
    public void AnItemCoversOneCellUnlessItsComponentSaysOtherwise()
    {
        using StorageHarness harness = new StorageHarness().Start();
        IItemStacks stacks = harness.Stacks;

        Assert.Equal(ItemSize.One, stacks.GetSize(stacks.Create(harness.Item(Pebble))));
        Assert.Equal(new ItemSize(2, 3), stacks.GetSize(stacks.Create(harness.Item(Chest))));
        Assert.Equal(new ItemSize(1, 2), stacks.GetSize(stacks.Create(harness.Item(Chest)).With(stacks.Size, new ItemSize(1, 2))));
        Assert.Equal(ItemSize.One, stacks.GetSize(stacks.Create(harness.Item(Chest)).Without(stacks.Size)));
        Assert.Equal("2 × 3", new ItemSize(2, 3).ToString());
    }

    [Theory]
    [InlineData("<Width>0</Width><Height>3</Height>", "0 × 3")]
    [InlineData("<Width>2</Width><Height>-1</Height>", "2 × -1")]
    public void ASizeBelowOneCellFailsTheStart(string values, string size)
    {
        using var harness = new StorageHarness
        {
            Nof = ItemsNof.Replace("<Width>2</Width><Height>3</Height>", values, StringComparison.Ordinal),
        };
        Engine engine = harness.Load();

        EngineStopException stop = Assert.Throws<EngineStopException>(engine.MainContext.Start);

        ItemProblem problem = Assert.Single(Assert.IsType<ItemLoadException>(stop.InnerException).Problems);
        Assert.Equal(Chest, problem.ItemId);
        Assert.Contains(StorageComponents.SizeName, problem.Message, StringComparison.Ordinal);
        Assert.Contains(size, problem.Message, StringComparison.Ordinal);
    }
}
