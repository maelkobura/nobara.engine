// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;
using Nobara.Storage.Records;
using Nobara.Storage.Tests.Samples;
using Nobara.Storage.Tests.Support;

namespace Nobara.Storage.Tests;

/// <summary>Runs the sample of the guide "Declare a persistent item component".</summary>
public sealed class SampleTests : IDisposable
{
    private readonly StorageHarness _harness = new StorageHarness().Start();

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void TheEngravingStaysWithTheSwordInItsRecord()
    {
        Forge forge = _harness.Probe.Forge;

        (ItemStack engraved, ItemStack loaded) = forge.Engrave(_harness.Registry, _harness.Stacks);

        Assert.Equal("Dawnbringer", engraved.Components.Get(forge.Engraving).Text);
        Assert.Equal(engraved, loaded);
    }

    [Fact]
    public void ALongEngravingFromOutsideIsCut()
    {
        Forge forge = _harness.Probe.Forge;
        var record = new ItemStackRecord { Item = StorageHarness.Blade, Count = 1 };
        record.Components.Add(new StackComponentRecord { Name = "example.arms.engraving", Version = 1, Value = new EngravingRecord { Text = new string('x', 40) }.ToByteString() });

        ItemStack loaded = _harness.Stacks.FromRecord(record);

        Assert.Equal(Engraving.MaxLength, loaded.Components.Get(forge.Engraving).Text.Length);
    }
}
