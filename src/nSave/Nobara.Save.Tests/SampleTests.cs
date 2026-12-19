// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Save.Records;
using Nobara.Save.Tests.Samples;
using Nobara.Save.Tests.Support;
using Nobara.Voxel;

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
        var records = new EntityRecords((PersistentComponentRegistry)_harness.Context.Resolve<IPersistentComponents>(), worlds, _harness.Context.Resolve<IVoxelWorlds>());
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
    [Fact]
    public void TheWeatherOfADimensionIsSaved()
    {
        var backend = new MemoryStorageBackend();
        var weather = new FarmWeather();
        using (SaveGame game = SaveGame.Start(backend, "Farm", create: true, configure: g => Also(g, weather.Initialize)))
        {
            weather.Set(DimensionId.Default, new WeatherState(0.5f, 3));
            Assert.True(game.Save().Succeeded);
        }

        var read = new FarmWeather();
        using SaveGame again = SaveGame.Start(backend, "Farm", create: false, configure: g => Also(g, read.Initialize));
        Assert.Equal(new WeatherState(0.5f, 3), read.Get(DimensionId.Default));
    }

    [Fact]
    public void ARiderCallsAHorseThatIsAway()
    {
        var backend = new MemoryStorageBackend();
        var stable = new ChunkCoordinate(40, 0, 0);
        var riders = new FarmRiders();
        using (SaveGame game = SaveGame.Start(backend, "Farm", create: true, configure: g => Also(g, riders.Initialize)))
        {
            game.Load([default, stable]);
            EntityId rider = game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 1);
            EntityId horse = game.SpawnPig(new WorldPosition(stable.X, stable.Y, stable.Z, Vector3.One), 2);
            game.World.Add(rider, riders.Rider, default);
            riders.Leave(game.World, rider, horse, stable);
            Assert.True(game.Save().Succeeded);
        }

        riders = new FarmRiders();
        using SaveGame again = SaveGame.Start(backend, "Farm", create: false, configure: g => Also(g, riders.Initialize));
        again.Load(default(ChunkCoordinate));
        again.Tick();
        EntityId back = again.Find(Assert.Single(again.LivingPigs()).Id);
        EntityId found = default;
        Assert.Equal(EntityReferenceState.NotLoaded, riders.Call(again.World, again.Terrain, back, horse => found = horse));
        again.Harness.TickUntil(again.Engine, () => !found.IsNull);
        Assert.Equal(2, again.World.Read(found, again.Health).Value);

        again.Load(stable);
        Assert.Equal(EntityReferenceState.Loaded, riders.Call(again.World, again.Terrain, back, horse => found = horse));
        again.World.Destroy(found);
        Assert.Equal(EntityReferenceState.Destroyed, riders.Call(again.World, again.Terrain, back, _ => Assert.Fail("The horse is dead.")));
        Assert.True(again.World.Read(back, riders.Rider).Horse.IsNone);
    }

    [Fact]
    public void TheWorldOfAFarmIsOpenedSavedCopiedAndClosed()
    {
        var backend = new MemoryStorageBackend();
        _harness.WithSession = false;
        _harness.Backends.Add(backend);
        using Engine engine = _harness.Start();
        var farm = new FarmWorld(_harness.Context);
        IWorldSaves saves = _harness.Context.Resolve<IWorldSaves>();
        farm.Open("Farm");
        _harness.TickUntil(engine, () => saves.Current is not null);
        Guid id = saves.Current!.Id;

        Task backup = farm.Backup("Farm copy");
        _harness.TickUntil(engine, () => backup.IsCompleted);
        Assert.True(backup.IsCompletedSuccessfully);
        SavePointResult first = saves.LastPoint!;
        farm.Close();
        _harness.TickUntil(engine, () => saves.Current is null);
        Assert.NotSame(first, saves.LastPoint);

        farm.Open("farm copy");
        _harness.TickUntil(engine, () => saves.Current is not null);
        Assert.Equal(new SavedWorld("Farm copy", id), saves.Current);
    }

    private static void Also(SaveGame game, Action<ModuleContext> initialize)
    {
        Action<ModuleContext>? first = game.Harness.OnInitialize;
        game.Harness.OnInitialize = context =>
        {
            first?.Invoke(context);
            initialize(context);
        };
    }
}
