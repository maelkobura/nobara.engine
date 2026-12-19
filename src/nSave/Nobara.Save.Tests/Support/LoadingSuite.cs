// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using Nobara.Blocks;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Save.Records;
using Nobara.Voxel;
using F = Nobara.Formats;

namespace Nobara.Save.Tests.Support;

/// <summary>
/// What a game gets back from a world, on any backend: a chunk that leaves
/// memory returns as it left, whether a save point committed it or not, and
/// after a crash only what a point committed exists. The tests of each
/// backend run this suite.
/// </summary>
public abstract class LoadingSuite
{
    private const string WorldName = "Alpha";

    private static readonly ChunkCoordinate Origin = new(0, 0, 0);
    private static readonly ChunkCoordinate Next = new(1, 0, 0);
    private static readonly ChunkCoordinate Far = new(31_250_000, 2, -31_250_000);

    private static readonly DenseChannelDefinition Wetness = new("example.save.wetness", DenseChannelBits.Eight, 4);

    private static readonly BlockDataType<int> Label = new(
        "example.save.label",
        static (value, writer) =>
        {
            BinaryPrimitives.WriteInt32LittleEndian(writer.GetSpan(sizeof(int)), value);
            writer.Advance(sizeof(int));
        },
        static source => BinaryPrimitives.ReadInt32LittleEndian(source));

    /// <summary>Gets the backend of the test: the same for every engine of a test.</summary>
    protected abstract IStorageBackend Backend { get; }

    [Fact]
    public void AWorldLeavesMemoryAndComesBackIdentical()
    {
        string[] expected;
        int[] heights;
        uint version;
        using (SaveGame game = Start(create: true))
        {
            foreach (ChunkCoordinate coordinate in new[] { Origin, Far })
            {
                Chunk chunk = game.Load(coordinate);
                BlockCoordinate corner = VoxelCoordinates.ToBlock(coordinate, new LocalBlockCoordinate(0, 0, 0));
                game.Place([.. Enumerable.Range(0, 64).Select(i => new BlockPlacement(new BlockCoordinate(corner.X + (i & 31), corner.Y, corner.Z + (i >> 5)), game.LampState(i % 16)))]);
                chunk.SetChannel(Wetness, 3, 200);
                chunk.SetBlockData(Label, 5, 1234);
                game.Place(new BlockCoordinate(corner.X + 7, corner.Y + 20, corner.Z + 9), 3);
                Assert.True(game.Context.Resolve<IBlockTicks>().Schedule(game.Terrain, corner, 100_000));
            }

            game.SpawnPig(new WorldPosition(Far.X, Far.Y, Far.Z, new(31.75f, 0.5f, 0.25f)), 4);
            game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 5);
            Assert.True(game.Save().Succeeded);
            (expected, heights, version) = Describe(game, Far);

            game.UnloadAll();
            Assert.Empty(game.LivingPigs());
            Verify(game);
            Assert.Equal((0, 0), (game.Save().Chunks, game.Saves.LastPoint!.Entities));
            game.EndSession();
        }

        // Every state of the lamp has another index here.
        using SaveGame second = Start(create: false, blocks: SaveGame.Anvil + SaveGame.Lamp);
        Assert.Empty(second.LivingPigs());
        Verify(second);

        // What was loaded did not change: nothing is written for it.
        Assert.Equal((0, 0), (second.Save().Chunks, second.Saves.LastPoint!.Entities));

        void Verify(SaveGame game)
        {
            game.Load([Origin, Far]);
            game.Tick();
            foreach (ChunkCoordinate coordinate in new[] { Origin, Far })
            {
                (string[] blocks, int[] column, uint loaded) = Describe(game, coordinate);
                Assert.Equal(expected, blocks);
                Assert.True(game.Terrain.Storage.TryGetChunk(coordinate, out Chunk? chunk));
                Assert.Equal((200u, 4u), (chunk!.GetChannel(Wetness, 3), chunk.GetChannel(Wetness, 4)));
                Assert.Equal(1234, chunk.GetBlockData(Label, 5));
                if (coordinate != Far) continue;
                Assert.Equal(heights, column);
                Assert.Equal(version, loaded);
            }

            Assert.Equal([(1UL, 4), (2UL, 5)], game.LivingPigs().OrderBy(p => p.Health));
            WorldPosition far = game.World.Read(game.Find(1), game.Context.Resolve<IEntityWorlds>().WorldTransform).Position;
            Assert.Equal(new WorldPosition(Far.X, Far.Y, Far.Z, new(31.75f, 0.5f, 0.25f)), far);
            Assert.True(game.World.TryGetDefinition(game.Find(1), out EntityDefinition? definition));
            Assert.Equal(SaveGame.Pig, definition.ObjectId);

            Assert.Equal(1, game.Context.Resolve<IBlockTicks>().CountScheduled(game.Terrain, Far));
        }
    }

    [Fact]
    public void WhatLeavesMemoryBetweenTwoPointsIsReadAgainFromTheCacheAndIsLostInACrash()
    {
        using (SaveGame game = Start(create: true))
        {
            Change(game, game.Load(Origin), 1);
            game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 1);
            Assert.True(game.Save().Succeeded);

            Change(game, Resident(game, Origin), 2);
            game.World.Set(game.Find(1), game.Health, new Health { Value = 2 });
            game.SpawnPig(WorldPosition.FromBlocks(2, 1, 1), 7);
            game.UnloadAll();
            Assert.Empty(game.LivingPigs());
            AssertSaved(game, 1, [(1UL, 1)]);

            game.Load(Origin);
            game.Tick();
            Assert.Equal(game.LampState(2), Resident(game, Origin).GetState(0));
            Assert.Equal([(1UL, 2), (2UL, 7)], game.LivingPigs());

            // It leaves and returns again, from the same cache.
            game.UnloadAll();
            Change(game, game.Load(Origin), 3);
            game.UnloadAll();
            AssertSaved(game, 1, [(1UL, 1)]);

            // The session ends without a point, as after a crash.
        }

        using (SaveGame game = Start(create: false))
        {
            Assert.Equal(game.LampState(1), game.Load(Origin).GetState(0));
            game.Tick();
            Assert.Equal([(1UL, 1)], game.LivingPigs());

            Change(game, Resident(game, Origin), 4);
            game.UnloadAll();
            SavePointResult point = game.Save();
            Assert.True(point.Succeeded && point.BytesWritten > 0);
            Assert.Equal(1, point.Chunks);
            AssertSaved(game, 4, [(1UL, 1)]);
        }
    }

    [Fact]
    public void AChunkThatLeavesMemoryWhileAPointIsWrittenBelongsToTheNextOne()
    {
        var gated = new GatedBackend(Backend);
        using (SaveGame game = Start(create: true, backend: gated))
        {
            Chunk chunk = game.Load(Origin);
            Change(game, chunk, 1);
            game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 1);
            gated.Close();
            Task<SavePointResult> first = game.Saves.RequestPoint();
            game.Tick();
            Change(game, chunk, 2);
            game.World.Set(game.Find(1), game.Health, new Health { Value = 2 });
            game.UnloadAll();

            // Neither point is written: the chunk is read again from what waits for the second one.
            Assert.False(first.IsCompleted);
            Assert.Equal(game.LampState(2), game.Load(Origin).GetState(0));
            game.Tick();
            Assert.Equal([(1UL, 2)], game.LivingPigs());

            // What did not change since the first point was captured is read from it.
            game.UnloadAll();
            gated.Open();
            Assert.True(game.Wait(first).Succeeded);
            AssertSaved(game, 1, [(1UL, 1)]);
            Assert.Equal(1, game.Save().Chunks);
            AssertSaved(game, 2, [(1UL, 2)]);
        }
    }

    [Fact]
    public void AChunkAbsentFromTheSaveComesFromTheNextProvider()
    {
        Generator generator = null!;
        Action<SaveGame> configure = game => OnInitialize(game, context =>
        {
            generator = new Generator();
            context.Resolve<IChunkLoading>().AddProvider(context, generator);
        });
        using (SaveGame game = Start(create: true, configure: configure))
        {
            generator.State = game.LampState(9);
            Assert.Equal(game.LampState(9), game.Load(Origin).GetState(100));
            Change(game, Resident(game, Origin), 1);

            // A pig in a chunk that nobody changed: the save holds the pig, and the generator still makes the blocks.
            game.Load(Next);
            game.SpawnPig(WorldPosition.FromBlocks(33, 1, 1), 6);
            game.UnloadAll();
            Assert.True(game.Save().Succeeded);
        }

        using (SaveGame game = Start(create: false, configure: configure))
        {
            generator.State = game.LampState(10);
            Assert.Equal(game.LampState(1), game.Load(Origin).GetState(0));
            Assert.Equal(game.LampState(9), Resident(game, Origin).GetState(100));
            Assert.Equal(0, generator.Produced);
            game.Load([new ChunkCoordinate(0, 5, 0)]);
            Assert.Equal(1, generator.Produced);
        }
    }

    [Fact]
    public void AnEntityThatWalksBetweenLoadedAndUnloadedChunksIsNeverLostNorDoubled()
    {
        using SaveGame game = Start(create: true);
        game.Load([Origin, Next]);
        EntityId walker = game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 1);
        game.SpawnPig(WorldPosition.FromBlocks(33, 1, 1), 2);
        game.SpawnPig(WorldPosition.FromBlocks(34, 1, 1), 3);
        Assert.True(game.Save().Succeeded);
        game.UnloadAll();
        Assert.Empty(game.LivingPigs());

        // One walks into the chunk that is not loaded; the one that the save holds there stays.
        game.Load(Origin);
        game.Tick();
        walker = game.Find(1);
        game.Move(walker, WorldPosition.FromBlocks(35, 1, 1));
        Assert.True(game.Save().Succeeded);
        AssertPigs(Origin);
        AssertPigs(Next, (1, 1), (2, 2), (3, 3));

        // The chunk loads around the walker: it is not created twice.
        game.Load(Next);
        game.Tick();
        Assert.Equal([(1UL, 1), (2UL, 2), (3UL, 3)], game.LivingPigs());
        Assert.Equal(walker, game.Find(1));

        // Out again, then dead in a chunk that is not loaded: the save forgets it.
        game.UnloadAll();
        Assert.Empty(game.LivingPigs());
        game.Load(Next);
        game.Tick();
        walker = game.Find(1);
        game.Move(walker, WorldPosition.FromBlocks(1, 1, 1));
        Assert.True(game.Save().Succeeded);
        game.World.Destroy(walker);
        game.Load(Origin);
        game.Tick(2);
        Assert.Equal([(2UL, 2), (3UL, 3)], game.LivingPigs());
        Assert.True(game.Save().Succeeded);
        AssertPigs(Origin);
        AssertPigs(Next, (2, 2), (3, 3));

        void AssertPigs(ChunkCoordinate chunk, params (ulong, int)[] pigs)
        {
            using var reader = new SavedWorldReader(game);
            Assert.Equal(pigs, reader.Pigs(chunk));
        }
    }

    [Fact]
    public void AnEntityAttachedToOneThatLeavesMemoryStays()
    {
        using SaveGame game = Start(create: true);
        game.Load(Origin);
        EntityId mount = game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 1);
        EntityId passenger = game.SpawnPig(WorldPosition.FromBlocks(40, 1, 1), 2);
        EntityId rein = game.World.Create();
        game.World.SetParent(passenger, mount, OrphanPolicy.Destroy);
        game.World.SetParent(rein, mount, OrphanPolicy.Destroy);

        game.UnloadAll();

        Assert.False(game.World.IsAlive(mount));
        Assert.False(game.World.IsAlive(rein));
        Assert.True(game.World.IsAlive(passenger));
        Assert.True(game.World.GetParent(passenger).IsNull);
    }

    [Fact]
    public void ABatchThatWritesInAChunkOfTheSaveWithoutLoadingItDoesNotReplaceIt()
    {
        // A chunk that nothing holds stays for a while: long enough to take a ticket on it.
        using SaveGame game = Start(create: true, configure: g => g.Harness.Setting("voxel.unloadDelay", "20000"));
        Change(game, game.Load(Origin), 1);
        game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 3);
        Assert.True(game.Save().Succeeded);
        game.UnloadAll();

        game.Place(new BlockCoordinate(5, 5, 5), 8);
        game.Place(new BlockCoordinate(37, 5, 5), 8);

        // They are in memory already, so nothing is read. The delay counts ticks, and many pass while a slow disk commits a point.
        game.Load([Origin, Next]);
        Assert.True(game.Save().Succeeded);
        AssertSaved(game, 1, [(1UL, 3)]);
        Assert.Contains(game.Harness.Log.Entries, e => e.ToString().Contains("without being loaded", StringComparison.Ordinal));

        // The save had nothing for the other one: it is saved, and saved again.
        game.Place(new BlockCoordinate(32, 0, 0), 9);
        Assert.True(game.Save().Succeeded);
        using var reader = new SavedWorldReader(game);
        Assert.Equal("block:example.save.lamp[level=9]", reader.FirstBlock(game, Next));
    }

    [Fact]
    public void WhatTheMediumRefusesStaysInMemoryUntilAPointSucceeds()
    {
        var gated = new GatedBackend(Backend);
        using SaveGame game = Start(create: true, backend: gated);
        Change(game, game.Load(Origin), 1);
        game.UnloadAll();
        Change(game, game.Load(Next), 2);
        gated.FailWrites = StorageFailure.OutOfSpace;
        game.UnloadAll();
        game.Harness.TickUntil(game.Engine, () => game.Harness.Log.Entries.Any(e => e.ToString().Contains("It stays in memory", StringComparison.Ordinal)));

        // The first one was in the batch that failed, the second one never was.
        Assert.Equal(game.LampState(1), game.Load(Origin).GetState(0));
        Assert.Equal(game.LampState(2), game.Load(Next).GetState(0));
        Assert.False(game.Save().Succeeded);
        game.UnloadAll();
        Assert.Equal(game.LampState(1), game.Load(Origin).GetState(0));

        gated.FailWrites = StorageFailure.None;
        Assert.True(game.Save().Succeeded);
        AssertSaved(game, 1, []);
        using var reader = new SavedWorldReader(game);
        Assert.Equal("block:example.save.lamp[level=2]", reader.FirstBlock(game, Next));
    }

    [Fact]
    public void AReadThatFailsDuringAPointDoesNotKeepTheNextOnesFromSucceeding()
    {
        var gated = new GatedBackend(Backend);
        using SaveGame game = Start(create: true, backend: gated);
        game.Load([Origin, Next]);
        game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 1);
        game.SpawnPig(WorldPosition.FromBlocks(33, 1, 1), 2);
        Assert.True(game.Save().Succeeded);
        game.UnloadAll();

        // One pig walks into a chunk that only the save holds, and a changed chunk leaves memory.
        Change(game, game.Load(Origin), 1);
        game.Tick();
        game.Move(game.Find(1), WorldPosition.FromBlocks(35, 1, 1));
        game.UnloadAll();
        game.Tick();
        gated.FailReads = StorageFailure.IOError;
        Assert.Equal(StorageFailure.IOError, game.Save().Failure);

        gated.FailReads = StorageFailure.None;
        Assert.True(game.Save().Succeeded);
        using var reader = new SavedWorldReader(game);
        Assert.Equal("block:example.save.lamp[level=1]", reader.FirstBlock(game, Origin));
        Assert.Equal([(1UL, 1), (2UL, 2)], reader.Pigs(Next));
    }

    [Fact]
    public void ReloadingAChunkThatABatchMadeBringsTheEntitiesOfTheSave()
    {
        using SaveGame game = Start(create: true, configure: g => g.Harness.Setting("voxel.unloadDelay", "20000"));
        Change(game, game.Load(Origin), 1);
        game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 1);
        Assert.True(game.Save().Succeeded);
        game.UnloadAll();

        game.Place(new BlockCoordinate(5, 5, 5), 3);
        game.Load(Origin);
        Assert.Empty(game.LivingPigs());
        game.Context.Resolve<IChunkLoading>().Reload(game.Terrain, Origin);
        game.Harness.TickUntil(game.Engine, () => game.LivingPigs().Length > 0);
        Assert.True(game.Save().Succeeded);
        using var reader = new SavedWorldReader(game);
        Assert.Equal([(1UL, 1)], reader.Pigs(Origin));
    }

    [Fact]
    public void TheHeightsOfAColumnAreKnownBeforeItsHighChunksLoad()
    {
        var high = new ChunkCoordinate(0, 9, 0);
        using (SaveGame game = Start(create: true))
        {
            game.Load([Origin, high]);
            game.Place(new BlockCoordinate(3, 2, 4), 1);
            game.Place(new BlockCoordinate(3, 300, 4), 1);
            game.UnloadAll();

            // Only the low chunk changes while the high one is not loaded: the column keeps its roof.
            game.Load(Origin);
            game.Place(new BlockCoordinate(6, 2, 4), 1);
            game.UnloadAll();
            Assert.True(game.Save().Succeeded);
        }

        using SaveGame second = Start(create: false);
        second.Load([new ChunkCoordinate(0, 1, 0)]);
        IHeightMaps heights = second.Context.Resolve<IHeightMaps>();
        Assert.True(heights.TryGetHeight(second.Terrain, 3, 4, out int roof));
        Assert.True(heights.TryGetHeight(second.Terrain, 6, 4, out int floor));
        Assert.Equal((300, 2), (roof, floor));
    }

    [Fact]
    public void AChunkThatThisContextCannotReadFailsWithItsReasonAndStaysInTheSave()
    {
        using (SaveGame game = Start(create: true, blocks: SaveGame.Anvil + SaveGame.Lamp))
        {
            game.Load(Origin).SetState(0, game.Blocks.Get("block:example.save.anvil").FirstState + 3);
            game.Load(Next);
            game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 3);
            Assert.True(game.Save().Succeeded);
        }

        using (SaveGame game = Start(create: false))
        {
            using ChunkTicket ticket = game.Context.Resolve<IChunkLoading>().AddTicket(game.Context, game.Terrain, Origin, TicketLevel.Loaded);
            game.Harness.TickUntil(game.Engine, () => game.Context.Resolve<IChunkLoading>().GetStatus(game.Terrain, Origin).State == ChunkLoadState.Failed);
            Assert.Contains(game.Harness.Log.Entries, e => e.ToString().Contains("block:example.save.anvil[wear=3]", StringComparison.Ordinal));
            Assert.True(game.Save().Succeeded);
        }

        using var saved = new SavedWorldReader(Backend, WorldName);
        Assert.Contains("block:example.save.anvil[wear=3]", saved.Chunk(Origin)!.BlockStates);
        Assert.Equal([(1UL, 3)], saved.Pigs(Origin));
    }

    [Fact]
    public void WhatAnAbsentModuleSavedIsReportedAndGoesThroughMemoryUntouched()
    {
        StorageKey key = SaveKeys.TerrainChunk(DimensionId.Default, Origin);
        var lost = new ComponentRecord { Type = "example.gone.mood", Version = 2, Data = Google.Protobuf.ByteString.CopyFrom(1, 2, 3) };
        var section = new Section { Module = "example.gone", Name = "scent", Version = 4, Data = Google.Protobuf.ByteString.CopyFrom(9) };
        using (SaveGame game = Start(create: true))
        {
            Change(game, game.Load(Origin), 1);
            game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 3);
            Assert.True(game.Save().Succeeded);
        }

        using (var world = new SavedWorldReader(Backend, WorldName))
        {
            WorldRecord metadata = world.Metadata;
            metadata.Modules.Add(new ModuleVersion { Id = "example.gone", Version = "1.2.0" });
            world.Overwrite(SaveKeys.WorldMetadata, metadata);
            ChunkRecord chunk = world.Chunk(Origin)!;
            chunk.Entities[0].Components.Add(lost);
            chunk.Sections.Add(section);
            world.Overwrite(key, chunk);
        }

        using (SaveGame game = Start(create: false))
        {
            Assert.Contains(game.Harness.Log.Entries, e => e.Level == Core.Logging.LogLevel.Warning && e.ToString().Contains("'example.gone' 1.2.0", StringComparison.Ordinal));
            Change(game, game.Load(Origin), 2);
            game.Tick();
            game.World.Set(game.Find(1), game.Health, new Health { Value = 4 });
            game.UnloadAll();
            Assert.True(game.Save().Succeeded);
        }

        using var saved = new SavedWorldReader(Backend, WorldName);
        ChunkRecord written = saved.Chunk(Origin)!;
        Assert.Equal(section, Assert.Single(written.Sections));
        Assert.Contains(lost, written.Entities[0].Components);
        Assert.Equal([(1UL, 4)], saved.Pigs(Origin));
    }

    private SaveGame Start(bool create, string blocks = SaveGame.Lamp, IStorageBackend? backend = null, Action<SaveGame>? configure = null) =>
        SaveGame.Start(backend ?? Backend, WorldName, create, blocks, game =>
        {
            OnInitialize(game, context =>
            {
                IChunkSerialization serialization = context.Resolve<IChunkSerialization>();
                serialization.Declare(context, Wetness);
                serialization.Declare(context, Label);
            });
            configure?.Invoke(game);
        });

    private static void OnInitialize(SaveGame game, Action<ModuleContext> then)
    {
        Action<ModuleContext>? initialize = game.Harness.OnInitialize;
        game.Harness.OnInitialize = context =>
        {
            initialize?.Invoke(context);
            then(context);
        };
    }

    private static void Change(SaveGame game, Chunk chunk, int level) => chunk.SetState(0, game.LampState(level));

    private static Chunk Resident(SaveGame game, ChunkCoordinate coordinate)
    {
        Assert.True(game.Terrain.Storage.TryGetChunk(coordinate, out Chunk? chunk));
        return chunk!;
    }

    private static (string[] Blocks, int[] Heights, uint Version) Describe(SaveGame game, ChunkCoordinate coordinate)
    {
        Chunk chunk = Resident(game, coordinate);
        int[] heights = new int[1024];
        Assert.True(game.Context.Resolve<IHeightMaps>().CopyColumn(game.Terrain, coordinate.X, coordinate.Z, heights));
        return (Enumerable.Range(0, Chunk.Volume).Select(i => game.Blocks.Describe(chunk.GetState(i))).ToArray(), heights, chunk.Version);
    }

    // What the last point committed for the first chunk, which the cache must not touch.
    private static void AssertSaved(SaveGame game, int level, (ulong, int)[] pigs)
    {
        using var reader = new SavedWorldReader(game);
        Assert.Equal($"block:example.save.lamp[level={level}]", reader.FirstBlock(game, Origin));
        Assert.Equal(pigs, reader.Pigs(Origin));
    }

    /// <summary>A generator that fills every chunk with one state.</summary>
    private sealed class Generator : IChunkProvider
    {
        private int _produced;

        public uint State { get; set; }

        public int Produced => Volatile.Read(ref _produced);

        public bool Accepts(in ChunkRequest request) => request.IsTerrain;

        [HotPath]
        public void Produce(in ChunkRequest request, Span<uint> states)
        {
            states.Fill(State);
            Interlocked.Increment(ref _produced);
        }
    }
}
