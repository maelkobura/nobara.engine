// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.CompilerServices;
using Nobara.Items;
using Nobara.Storage.Tests.Support;
using static Nobara.Storage.Tests.Support.StorageHarness;

namespace Nobara.Storage.Tests;

public sealed class StackInternerTests : IDisposable
{
    private readonly StorageHarness _harness = new StorageHarness().Start();

    public void Dispose() => _harness.Dispose();

    private StackInterner Interner => _harness.Internal.Interner;

    private ItemComponentType<int> MarkType => _harness.Probe.Mark;

    [Fact]
    public void TenThousandIdenticalStacksShareOneSet()
    {
        ItemType blade = _harness.Item(Blade);
        int entries = Interner.Entries;

        var stacks = new ItemStack[10_000];
        for (int i = 0; i < stacks.Length; i++)
        {
            stacks[i] = _harness.Stacks.Create(blade).With(MarkType, 42);
        }

        Assert.All(stacks, s => Assert.Same(stacks[0].Differences, s.Differences));
        Assert.Equal(entries + 1, Interner.Entries);
        Assert.Equal(1, Interner.CountAlive());
    }

    [Fact]
    public void TheSetOfAnItemWithoutDifferencesIsNotInTheWeakTable()
    {
        ItemStack stack = _harness.Stacks.Create(_harness.Item(Blade));

        Assert.Same(Interner.Default(_harness.Item(Blade)), stack.Differences);
        Assert.Equal(0, Interner.Entries);
    }

    [Fact]
    public void TheSetsThatNoStackHoldsAreSwept()
    {
        ItemStack kept = _harness.Stacks.Create(_harness.Item(Blade)).With(MarkType, -1);
        StackComponents set = kept.Differences;
        int missing = StackInterner.MinimumSweep - Interner.Entries - 1;

        InternGarbage(missing);
        Assert.Equal(StackInterner.MinimumSweep - 1, Interner.Entries);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        // The entry that reaches the threshold sweeps the dead ones.
        ItemStack last = _harness.Stacks.Create(_harness.Item(Blade)).With(MarkType, -2);

        Assert.True(Interner.Entries <= 2, $"{Interner.Entries} entries are left after the sweep.");
        Assert.Equal(2, Interner.CountAlive());
        Assert.Same(set, _harness.Stacks.Create(_harness.Item(Blade)).With(MarkType, -1).Differences);
        Assert.Same(last.Differences, _harness.Stacks.Create(_harness.Item(Blade)).With(MarkType, -2).Differences);
        GC.KeepAlive(set);
    }

    /// <summary>Interns sets that no stack keeps, in a frame of their own so that nothing holds them after.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void InternGarbage(int count)
    {
        ItemType blade = _harness.Item(Blade);
        for (int i = 0; i < count; i++)
        {
            _ = _harness.Stacks.Create(blade).With(MarkType, 1000 + i);
        }
    }
}
