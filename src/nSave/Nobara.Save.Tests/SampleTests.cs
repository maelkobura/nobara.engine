// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Save.Records;
using Nobara.Save.Tests.Samples;
using Nobara.Save.Tests.Support;

namespace Nobara.Save.Tests;

/// <summary>The samples of the guides compile and do what the guides say.</summary>
public sealed class SampleTests : IDisposable
{
    private readonly SaveHarness _harness = new() { WithSession = true };

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void TheHungerOfAnAnimalIsSaved()
    {
        var animals = new FarmAnimals();
        _harness.Backends.Add(new MemoryStorageBackend());
        _harness.OnInitialize = animals.Initialize;
        using Engine engine = _harness.Start();
        IEntityWorlds worlds = _harness.Context.Resolve<IEntityWorlds>();
        if (!worlds.TryGet(DimensionId.Default, out EntityWorld? world)) world = worlds.Create(_harness.Context, DimensionId.Default);
        EntityId cow = world.Create(world.GetArchetype(animals.Hunger));
        world.Set(cow, animals.Hunger, new Hunger { Level = 0.25f, Meals = 12 });
        var records = new EntityRecords((PersistentComponentRegistry)_harness.Context.Resolve<IPersistentComponents>(), worlds);
        var ids = new PersistentIds();

        EntityRecord record = records.Write(world, cow, ids)!;
        world.Set(cow, animals.Hunger, default);
        EntityId[] read = new EntityId[1];
        records.Read(world, [new EntityRecord(record) { PersistentId = 99 }], ids, read, []);

        ComponentRecord hunger = Assert.Single(record.Components);
        Assert.Equal("example.save.hunger", hunger.Type);
        Assert.Equal(1u, hunger.Version);
        Assert.Equal(new Hunger { Level = 0.25f, Meals = 12 }, world.Read(read[0], animals.Hunger));
    }
}
