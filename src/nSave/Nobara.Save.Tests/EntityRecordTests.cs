// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Google.Protobuf;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Save.Records;
using Nobara.Save.Tests.Samples;
using Nobara.Save.Tests.Schemas;
using Nobara.Save.Tests.Support;

namespace Nobara.Save.Tests;

/// <summary>
/// Persistent components and entity records: what makes an entity
/// persistent, its persistent identifier, references between entities, and
/// the components of a module absent when the world is read again.
/// </summary>
public sealed class EntityRecordTests : IDisposable
{
    private const string Pig = "entity:example.save.pig";

    private const string Resources = """
        <Entity><Name>Pig</Name><Content>
          <Component ref="example.save.health"><Value>10</Value><Maximum>10</Maximum></Component>
          <Component ref="example.save.spark"><Life>2</Life></Component>
        </Content></Entity>
        """;

    private readonly List<SaveHarness> _harnesses = [];
    private ComponentType<Health> _health;
    private ComponentType<Leash> _leash;
    private ComponentType<Spark> _spark;

    public void Dispose()
    {
        foreach (SaveHarness harness in _harnesses) harness.Dispose();
    }

    [Fact]
    public void APersistentEntityRoundTripsWithItsDefinitionComponentsAndPosition()
    {
        var position = new WorldTransform(new WorldPosition(1_000_000, -3, 7, new Vector3(1.5f, 2.25f, 31.75f)), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f), Vector3.One);
        byte[] written;
        ulong next;
        using (Start(withModule: true))
        {
            EntityWorld world = World;
            EntityId pig = world.Instantiate(Worlds.GetDefinition(Pig));
            world.Set(pig, _health, new Health { Value = 3, Maximum = 10 });
            world.Add(pig, Worlds.WorldTransform, position);
            var ids = new PersistentIds();

            EntityRecord record = Records.Write(world, pig, ids)!;

            Assert.Equal(1UL, record.PersistentId);
            Assert.Equal(Pig, record.Definition);
            Assert.Equal(["nobara.entity.transform", "example.save.health"], record.Components.Select(c => c.Type));
            Assert.Equal(2UL, ids.Next);
            written = record.ToByteArray();
            next = ids.Next;
        }

        using Engine second = Start(withModule: true);
        EntityWorld read = World;
        var readIds = new PersistentIds(next);
        EntityId[] created = new EntityId[1];
        var problems = new List<string>();

        Records.Read(read, [EntityRecord.Parser.ParseFrom(written)], readIds, created, problems);

        Assert.Empty(problems);
        Assert.Equal(new Health { Value = 3, Maximum = 10 }, read.Read(created[0], _health));
        Assert.Equal(position, read.Read(created[0], Worlds.WorldTransform));
        Assert.Equal(2f, read.Read(created[0], _spark).Life);
        Assert.Equal(written, Records.Write(read, created[0], readIds)!.ToByteArray());
    }

    [Fact]
    public void AnEntityWithoutAPersistentComponentIsNotSaved()
    {
        using Engine engine = Start(withModule: true);
        EntityWorld world = World;
        EntityId spark = world.Create(world.GetArchetype(Worlds.WorldTransform, _spark));
        world.Set(spark, _spark, new Spark { Life = 0.5f });
        var ids = new PersistentIds();

        Assert.False(Persistent.IsPersistent(world, spark));
        Assert.Null(Records.Write(world, spark, ids));
        Assert.Equal(1UL, ids.Next);
        Assert.Equal(0UL, new PersistentReferences(world, ids.For(world), Persistent).GetId(spark));
    }

    [Fact]
    public void PersistentIdentifiersAreNeverGivenTwice()
    {
        using Engine engine = Start(withModule: true);
        EntityWorld world = World;
        var ids = new PersistentIds();
        EntityId[] pigs = [.. Enumerable.Range(0, 3).Select(_ => world.Create(world.GetArchetype(_health)))];
        Assert.Equal([1UL, 2UL, 3UL], pigs.Select(p => Records.Write(world, p, ids)!.PersistentId));

        world.Destroy(pigs[1]);
        ids.For(world).Forget(pigs[1]);
        EntityId late = world.Create(world.GetArchetype(_health));
        Assert.Equal(4UL, Records.Write(world, late, ids)!.PersistentId);

        // Read from a save, an identifier moves the counter past it; a taken identifier is refused.
        var problems = new List<string>();
        EntityId[] created = new EntityId[2];
        var saved = new EntityRecord { PersistentId = 10, Components = { HealthRecordOf(5) } };
        Records.Read(world, [saved, new EntityRecord(saved)], ids, created, problems);
        Assert.False(created[0].IsNull);
        Assert.True(created[1].IsNull);
        Assert.Contains("10", Assert.Single(problems));
        Assert.Equal(11UL, ids.Next);
    }

    [Fact]
    public void AComponentOfAnAbsentModuleIsWrittenAgainByteForByte()
    {
        byte[] written;
        using (Start(withModule: true))
        {
            EntityWorld world = World;
            EntityId pig = world.Create(world.GetArchetype(Worlds.WorldTransform, _health));
            world.Set(pig, _health, new Health { Value = 7, Maximum = 9 });
            world.Set(pig, Worlds.WorldTransform, WorldTransform.At(WorldPosition.FromBlocks(5, 6, 7)));
            written = Records.Write(world, pig, new PersistentIds())!.ToByteArray();
        }

        using Engine second = Start(withModule: false);
        EntityWorld read = World;
        var ids = new PersistentIds();
        EntityId[] created = new EntityId[1];
        var problems = new List<string>();

        Records.Read(read, [EntityRecord.Parser.ParseFrom(written)], ids, created, problems);

        Assert.Empty(problems);
        Assert.False(Worlds.TryGetComponent("example.save.health", out ComponentType _));
        Assert.Equal(WorldTransform.At(WorldPosition.FromBlocks(5, 6, 7)), read.Read(created[0], Worlds.WorldTransform));
        Assert.Equal(written, Records.Write(read, created[0], ids)!.ToByteArray());
    }

    [Fact]
    public void ReferencesBetweenEntitiesAreSavedByPersistentIdentifier()
    {
        byte[][] written;
        using (Start(withModule: true))
        {
            EntityWorld world = World;
            EntityId pig = world.Create(world.GetArchetype(_health));
            EntityId dog = world.Create(world.GetArchetype(_health, _leash));
            EntityId spark = world.Create(world.GetArchetype(_spark));
            EntityId cat = world.Create(world.GetArchetype(_health, _leash));
            world.Set(dog, _leash, new Leash { Target = pig });
            world.Set(cat, _leash, new Leash { Target = spark });
            var ids = new PersistentIds();

            EntityRecord dogRecord = Records.Write(world, dog, ids)!;
            EntityRecord pigRecord = Records.Write(world, pig, ids)!;
            EntityRecord catRecord = Records.Write(world, cat, ids)!;

            // The pig received its identifier when the dog named it.
            Assert.Equal((1UL, 2UL), (dogRecord.PersistentId, pigRecord.PersistentId));
            Assert.Equal(2UL, LeashRecord.Parser.ParseFrom(dogRecord.Components.Single(c => c.Type == "example.save.leash").Data).Target);
            Assert.Equal(0UL, LeashRecord.Parser.ParseFrom(catRecord.Components.Single(c => c.Type == "example.save.leash").Data).Target);
            written = [dogRecord.ToByteArray(), pigRecord.ToByteArray(), catRecord.ToByteArray()];
        }

        using Engine second = Start(withModule: true);
        EntityWorld read = World;
        EntityId[] created = new EntityId[3];
        var problems = new List<string>();

        Records.Read(read, [.. written.Select(EntityRecord.Parser.ParseFrom)], new PersistentIds(), created, problems);

        Assert.Empty(problems);
        Assert.Equal(created[1], read.Read(created[0], _leash).Target);
        Assert.True(read.Read(created[2], _leash).Target.IsNull);
    }

    [Fact]
    public void ComponentsAreMarkedOnceWhileModulesInitialize()
    {
        PersistentComponent? marked = null;
        using Engine engine = Start(withModule: true, also: context =>
        {
            IPersistentComponents persistent = context.Resolve<IPersistentComponents>();
            Assert.Throws<ArgumentException>(() => persistent.Mark(context, _health, new HealthConverter()));
            ComponentType<Spark> spark = _spark;
            Assert.Throws<ArgumentException>(() => persistent.Mark(context, spark, new SparkConverter(), new PersistentComponentOptions { Version = 0 }));
            marked = persistent.Components.Single(c => c.Name == "example.save.health");
        });

        Assert.Equal(SaveHarness.TestModuleId, marked!.ModuleId);
        Assert.Equal(2u, marked.Version);
        Assert.True(Persistent.TryGet("example.save.health", out PersistentComponent? found));
        Assert.Same(marked, found);
        Assert.True(Worlds.GetComponent(_health).TrackChanges);
        Assert.False(Persistent.Components.Single(c => c.Name == "nobara.entity.transform").MakesEntityPersistent);
        Assert.Throws<InvalidOperationException>(() => Persistent.Mark(Context, _spark, new SparkConverter()));
    }

    private ModuleContext Context => _harnesses[^1].Context;

    private IEntityWorlds Worlds => Context.Resolve<IEntityWorlds>();

    private IPersistentComponents Persistent => Context.Resolve<IPersistentComponents>();

    private EntityRecords Records => new((PersistentComponentRegistry)Persistent, Worlds, Context.Resolve<Voxel.IVoxelWorlds>());

    private EntityWorld World
    {
        get
        {
            Assert.True(Worlds.TryGet(DimensionId.Default, out EntityWorld? world));
            return world!;
        }
    }

    private static ComponentRecord HealthRecordOf(int value) =>
        new() { Type = "example.save.health", Version = 2, Data = new HealthRecord { Value = value, Maximum = value }.ToByteString() };

    private Engine Start(bool withModule, Action<ModuleContext>? also = null)
    {
        var harness = new SaveHarness { WithSession = true };
        harness.Backends.Add(new MemoryStorageBackend());
        if (withModule)
        {
            harness.Resources = SaveHarness.Compile(Resources);
            harness.OnInitialize = context =>
            {
                IEntityWorlds worlds = context.Resolve<IEntityWorlds>();
                _health = worlds.RegisterComponent<Health>(context, "example.save.health");
                _leash = worlds.RegisterComponent<Leash>(context, "example.save.leash");
                _spark = worlds.RegisterComponent<Spark>(context, "example.save.spark");
                IPersistentComponents persistent = context.Resolve<IPersistentComponents>();
                persistent.Mark(context, _health, new HealthConverter(), new PersistentComponentOptions { Version = 2 });
                persistent.Mark(context, _leash, new LeashConverter());
                also?.Invoke(context);
            };
        }

        _harnesses.Add(harness);
        Engine engine = harness.Start();
        if (!Worlds.TryGet(DimensionId.Default, out _)) Worlds.Create(Context, DimensionId.Default);
        return engine;
    }

    private struct Health
    {
        public int Value;
        public int Maximum;
    }

    private struct Spark
    {
        public float Life;
    }

    private sealed class HealthConverter : IComponentConverter<Health, HealthRecord>
    {
        public HealthRecord Write(in Health value, PersistentReferences references) => new() { Value = value.Value, Maximum = value.Maximum };

        public Health Read(HealthRecord message, in Health current, uint version, PersistentReferences references)
        {
            Assert.Equal(2u, version);
            return new Health { Value = message.Value, Maximum = message.Maximum };
        }
    }

    private sealed class SparkConverter : IComponentConverter<Spark, HealthRecord>
    {
        public HealthRecord Write(in Spark value, PersistentReferences references) => new();

        public Spark Read(HealthRecord message, in Spark current, uint version, PersistentReferences references) => current;
    }
}
