// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using Nobara.Blocks;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Logging;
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
    public void BlockDataChangedInPlaceIsSavedWithItsChunk()
    {
        using (SaveGame game = Start(create: true))
        {
            Chunk chunk = game.Load(Origin);
            int[] box = [1];
            Assert.True(chunk.AttachBlockData(SaveGame.Box, 5, box));
            Assert.Equal(1, game.Save().Chunks);
            Assert.Equal(0, game.Save().Chunks);

            box[0] = 2;
            chunk.MarkBlockDataChanged();
            Assert.Equal(1, game.Save().Chunks);

            // Between two points, the cache takes it as the chunk leaves.
            box[0] = 3;
            chunk.MarkBlockDataChanged();
            game.UnloadAll();
            Assert.Equal([3], game.Load(Origin).GetBlockData(SaveGame.Box, 5));
            Assert.True(game.Save().Succeeded);
        }

        using SaveGame second = Start(create: false);
        Assert.Equal([3], second.Load(Origin).GetBlockData(SaveGame.Box, 5));
        Assert.Equal(0, second.Save().Chunks);
    }

    [Fact]
    public void AChannelWrittenInPlaceIsSavedWithItsChunk()
    {
        using (SaveGame game = Start(create: true))
        {
            Chunk chunk = game.Load(Origin);
            Assert.True(game.Save().Succeeded);
            uint version = chunk.Version;

            game.DampWriter.Set(chunk, 5, 1);
            Assert.Equal(version, chunk.Version);
            Assert.Equal(1, game.Save().Chunks);
            Assert.Equal(0, game.Save().Chunks);

            // Between two points, the cache takes it as the chunk leaves.
            game.DampWriter.Set(chunk, 5, 2);
            game.UnloadAll();
            Assert.Equal(2u, game.Load(Origin).GetChannel(SaveGame.Damp, 5));
            Assert.True(game.Save().Succeeded);
        }

        using SaveGame second = Start(create: false);
        Assert.Equal(2u, second.Load(Origin).GetChannel(SaveGame.Damp, 5));
        Assert.Equal(0, second.Save().Chunks);
    }

    [Fact]
    public void AnEntityThatLeavesWithItsChunkIsToldAsUnloadedAndNotAsDestroyed()
    {
        using SaveGame game = Start(create: true);
        game.Load(Origin);
        EntityId pig = game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 3);
        EntityId piglet = game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 4);
        game.World.SetParent(piglet, pig, OrphanPolicy.Destroy);
        game.World.Destroy(game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 5));
        Assert.Equal([(5, EntityRemovalReason.Destroyed)], game.Removals);

        game.UnloadAll();

        Assert.Equal([(3, EntityRemovalReason.Unloaded), (4, EntityRemovalReason.Unloaded)], game.Removals.Skip(1).Order());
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
    public void AChunkThatAGeneratorMadeIsSavedOnceAndNeverMadeAgain()
    {
        var generator = new Generator();
        Action<SaveGame> configure = WithGenerator(generator);
        using (SaveGame game = Start(create: true, configure: configure))
        {
            generator.State = game.LampState(9);
            game.Load([Origin, Next, Far]);
            Change(game, Resident(game, Origin), 1);

            // A pig in a chunk that nobody changed since it was made.
            game.SpawnPig(WorldPosition.FromBlocks(33, 1, 1), 6);
            Assert.Equal(3, game.Save().Chunks);
            Assert.Equal(0, game.Save().Chunks);
            game.UnloadAll();
            Assert.Equal(0, game.Save().Chunks);
        }

        // Another generator: only what was never made follows it.
        using (SaveGame game = Start(create: false, configure: configure))
        {
            generator.State = game.LampState(10);
            generator.Reset();
            game.Load([Origin, Next, Far]);
            game.Tick();
            Assert.Equal(game.LampState(1), Resident(game, Origin).GetState(0));
            foreach (ChunkCoordinate chunk in new[] { Origin, Next, Far }) Assert.Equal(game.LampState(9), Resident(game, chunk).GetState(100));
            Assert.Equal([(1UL, 6)], game.LivingPigs());
            Assert.Equal(0, generator.Produced);
            Assert.Equal(game.LampState(10), game.Load(new ChunkCoordinate(0, 5, 0)).GetState(0));
            Assert.Equal(1, generator.Produced);
        }
    }

    [Fact]
    public void AChunkThatAGeneratorMadeKeepsTheEntitiesThatTheSaveHadThere()
    {
        // A world saved before its generator came: the save holds the pig, and no blocks.
        using (SaveGame game = Start(create: true))
        {
            game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 6);
            Assert.True(game.Save().Succeeded);
        }

        var generator = new Generator();
        using (SaveGame game = Start(create: false, configure: WithGenerator(generator)))
        {
            generator.State = game.LampState(9);
            game.Load(Origin);
            Assert.Equal(1, game.Save().Chunks);
            AssertSaved(game, 9, [(1UL, 6)]);
            game.World.Destroy(game.Find(1));
            Assert.Equal(1, game.Save().Chunks);
            AssertSaved(game, 9, []);
        }
    }

    [Fact]
    public async Task TheChunksThatTheSaveHoldsAreFoundWithoutLoadingThem()
    {
        var pig = new ChunkCoordinate(0, 5, 0);
        ChunkCoordinate[] chunks = [Origin, Next, pig, Far];
        var generator = new Generator();
        using (SaveGame game = Start(create: true, configure: WithGenerator(generator)))
        {
            Assert.Equal([false, false, false, false], Find(game));

            // In the cache, before any point, then in the point; a chunk with only an entity holds no blocks.
            game.Load([Origin, Far]);
            game.SpawnPig(WorldPosition.FromBlocks(1, 161, 1), 6);
            game.Tick(2);
            game.UnloadAll();
            Assert.Equal([true, false, false, true], Find(game));
            Assert.True(game.Save().Succeeded);
            Assert.Equal([true, false, false, true], Find(game));
            Assert.Throws<ArgumentException>(() => game.Saves.FindSavedChunks(DimensionId.Default, chunks, new bool[3]));
        }

        using SaveGame second = Start(create: false, configure: WithGenerator(generator));
        generator.Reset();
        bool[] found = await Task.Run(() => Find(second));
        Assert.Equal([true, false, false, true], found);
        Assert.Equal((0, 0), (generator.Produced, second.Context.Resolve<IChunkLoading>().LoadedChunks));
        second.EndSession();
        Assert.Equal([false, false, false, false], Find(second));

        bool[] Find(SaveGame game)
        {
            bool[] saved = [true, true, true, true];
            game.Saves.FindSavedChunks(DimensionId.Default, chunks, saved);
            return saved;
        }
    }

    [Fact]
    public void AChunkThatChangesWhileItIsWrittenAsItWasMadeIsSavedAsItChanged()
    {
        var generator = new Generator();
        var gated = new GatedBackend(Backend);
        using SaveGame game = Start(create: true, backend: gated, configure: WithGenerator(generator));
        generator.State = game.LampState(9);
        gated.Close();
        Chunk chunk = game.Load(Origin);
        game.Load(Next);

        // Its first copy waits for the medium.
        game.Tick(3);
        Change(game, chunk, 1);
        Task<SavePointResult> point = game.Saves.RequestPoint();
        game.Tick(2);
        Change(game, chunk, 2);
        gated.Open();
        Assert.True(game.Wait(point).Succeeded);
        AssertSaved(game, 1, []);

        game.UnloadAll();
        Assert.Equal(game.LampState(2), game.Load(Origin).GetState(0));
        Assert.Equal(game.LampState(9), Resident(game, Origin).GetState(1));
        Assert.Equal(1, game.Save().Chunks);
        AssertSaved(game, 2, []);
        Assert.Equal(2, generator.Produced);
    }

    [Fact]
    public void AChunkThatAGeneratorMadeAndThatTheMediumRefusesIsWrittenByTheNextPoint()
    {
        var generator = new Generator();
        var gated = new GatedBackend(Backend);
        using SaveGame game = Start(create: true, backend: gated, configure: WithGenerator(generator));
        generator.State = game.LampState(9);
        gated.FailWrites = StorageFailure.OutOfSpace;
        game.Load(Origin);
        game.Harness.TickUntil(game.Engine, () => game.Harness.Log.Entries.Any(e => e.ToString().Contains("It stays in memory", StringComparison.Ordinal)));
        Assert.False(game.Save().Succeeded);

        gated.FailWrites = StorageFailure.None;
        Assert.True(game.Save().Succeeded);
        AssertSaved(game, 9, []);
        game.UnloadAll();
        Assert.Equal(game.LampState(9), game.Load(Origin).GetState(0));
        Assert.Equal(1, generator.Produced);
    }

    [Fact]
    public void ACrashLosesTheChunksMadeSinceTheLastPointAndTheGeneratorMakesThemAgain()
    {
        var generator = new Generator();
        using (SaveGame game = Start(create: true, configure: WithGenerator(generator)))
        {
            generator.State = game.LampState(9);
            game.Load([Origin, Next]);

            // Out of memory, one is read from the cache.
            game.UnloadAll();
            Assert.Equal(game.LampState(9), game.Load(Origin).GetState(0));
            Assert.Equal(2, generator.Produced);
        }

        using (SaveGame game = Start(create: false, configure: WithGenerator(generator)))
        {
            Assert.Equal(game.LampState(9), game.Load(Origin).GetState(0));
            Assert.Equal(3, generator.Produced);
        }
    }

    [Fact]
    public void WithoutTheGeneratorOfItsDimensionAWorldGivesItsChunksAndRefusesTheOthers()
    {
        var made = new SavedGenerator("generator:example.save.hills", 12);
        var generator = new Generator();
        using (SaveGame game = Start(create: true, configure: WithGenerator(generator, made)))
        {
            Assert.True(game.Saves.TryGetGenerator(DimensionId.Default, out SavedGenerator current));
            Assert.Equal(made, current);

            // Recorded without a request: the game asked for no point.
            game.Harness.TickUntil(game.Engine, () => game.Saves.LastPoint is { Succeeded: true });
            Assert.Throws<ArgumentException>(() => game.Saves.SetGenerator(new DimensionId(40), made));
            Assert.ThrowsAny<ArgumentException>(() => game.Saves.SetGenerator(DimensionId.Default, default));
        }

        using (SaveGame game = Start(create: false, configure: WithGenerator(generator, made)))
        {
            generator.State = game.LampState(9);
            game.Load(Origin);
            Assert.Null(game.Saves.LastPoint);
            Assert.True(game.Save().Succeeded);
        }

        using (SaveGame game = Start(create: false))
        {
            Assert.Equal(game.LampState(9), game.Load(Origin).GetState(0));
            using ChunkTicket ticket = game.Context.Resolve<IChunkLoading>().AddTicket(game.Context, game.Terrain, Next, TicketLevel.Loaded);
            game.Harness.TickUntil(game.Engine, () => game.Context.Resolve<IChunkLoading>().GetStatus(game.Terrain, Next).State == ChunkLoadState.Failed);
            Assert.Contains(game.Harness.Log.Entries, e => e.Level == LogLevel.Error && e.ToString().Contains(made.Id, StringComparison.Ordinal));
            Assert.Contains(game.Harness.Log.Entries, e => e.Level == LogLevel.Warning && e.ToString().Contains(made.Id, StringComparison.Ordinal));
            Assert.True(game.Save().Succeeded);
            using var reader = new SavedWorldReader(game);
            Assert.Equal((made.Id, made.Seed), (reader.Dimension!.Generator, reader.Dimension.Seed));
            game.EndSession();
            Assert.False(game.Saves.TryGetGenerator(DimensionId.Default, out _));
            Assert.Throws<InvalidOperationException>(() => game.Saves.SetGenerator(DimensionId.Default, made));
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
    public void TheBlocksOfAModuleThatIsRemovedComeBackWithIt()
    {
        const int AnvilCount = 40;
        ulong target;
        using (SaveGame game = Start(create: true, blocks: SaveGame.Anvil + SaveGame.Lamp))
        {
            Chunk chunk = game.Load(Origin);
            uint anvil = game.Blocks.Get("block:example.save.anvil").FirstState;
            for (int i = 0; i < AnvilCount; i++) chunk.SetState(i, anvil + (uint)(i % 10));
            game.SetLamp(chunk, 100, 7);
            chunk.SetBlockData(Label, 13, 1234);
            chunk.SetBlockData(Label, 14, 5678);
            IBlockTicks ticks = game.Context.Resolve<IBlockTicks>();
            Assert.True(ticks.Schedule(game.Terrain, new BlockCoordinate(15, 0, 0), 3));
            Assert.True(ticks.Schedule(game.Terrain, new BlockCoordinate(14, 0, 0), 4));
            Assert.True(ticks.Schedule(game.Terrain, new BlockCoordinate(4, 0, 3), 1000));
            target = game.Time.GetClock(DimensionId.Default) + 3;
            Assert.True(game.Save().Succeeded);
        }

        using (SaveGame game = Start(create: false))
        {
            using ChunkTicket ticket = game.Context.Resolve<IChunkLoading>().AddTicket(game.Context, game.Terrain, Origin, TicketLevel.Active);
            Chunk chunk = game.Load(Origin);
            game.Tick(20);
            uint placeholder = game.Blocks.Placeholder.DefaultState;
            for (int i = 0; i < AnvilCount; i++) Assert.Equal(placeholder, chunk.GetState(i));
            Assert.Equal(game.LampState(7), chunk.GetState(100));
            Core.Logging.LogEntry warning = Assert.Single(game.Harness.Log.Entries, e => e.Level == Core.Logging.LogLevel.Warning && e.Message.Contains("block:example.save.anvil", StringComparison.Ordinal));
            Assert.Contains($"{AnvilCount} cells", warning.Message);

            // The game waits for no tick of a block that is not there.
            Assert.Equal(1, game.Context.Resolve<IBlockTicks>().CountScheduled(game.Terrain, Origin));

            // One is broken, and another replaced: those are gone for good, whatever they held.
            game.Break(new BlockCoordinate(14, 0, 0), new BlockCoordinate(16, 0, 0));
            game.Place(new BlockCoordinate(16, 0, 0), 2);
            Assert.True(game.Save().Succeeded);
            game.EndSession();
            Assert.Contains(game.Harness.Log.Entries, e => e.Message.Contains($"'block:example.save.anvil' in {AnvilCount} cells", StringComparison.Ordinal));
        }

        using (var saved = new SavedWorldReader(Backend, WorldName))
        {
            Assert.DoesNotContain("block:nobara.placeholder", saved.Chunk(Origin)!.BlockStates);
        }

        using SaveGame last = Start(create: false, blocks: SaveGame.Anvil + SaveGame.Lamp);
        Chunk back = last.Load(Origin);
        for (int i = 0; i < AnvilCount; i++)
        {
            string expected = i switch
            {
                14 => "block:nobara.air",
                16 => "block:example.save.lamp[level=2]",
                _ => $"block:example.save.anvil[wear={i % 10}]",
            };
            Assert.Equal(expected, last.Blocks.Describe(back.GetState(i)));
        }

        Assert.False(back.HasOriginalStates);
        Assert.Equal(1234, back.GetBlockData(Label, 13));
        Assert.False(back.TryGetBlockDataValue(Label, 14, out _));
        Assert.DoesNotContain(last.Harness.Log.Entries, e => e.Message.Contains("block:example.save.anvil", StringComparison.Ordinal));

        // The tick due while the module was away is still due; that of the broken block is not.
        Assert.Equal(2, last.Context.Resolve<IBlockTicks>().CountScheduled(last.Terrain, Origin));
        using var final = new SavedWorldReader(last);
        Assert.Contains(new ChunkContent.ScheduledTickValue(15, target), last.Read(final.Chunk(Origin)!).TickList);
    }

    [Fact]
    public void AStateThatABlockLostIsShownAsTheClosestOneAndComesBack()
    {
        const string Old = """
            <Block><Name>Lamp</Name><Content><Shape>shape:nobara.cube</Shape><States><Int name="level" min="0" max="15"/><Bool name="dusty"/></States></Content></Block>
            """;
        using (SaveGame game = Start(create: true, blocks: Old))
        {
            Chunk chunk = game.Load(Origin);
            for (int i = 0; i < 32; i++)
            {
                Assert.True(game.Blocks.TryParseState($"block:example.save.lamp[level={i / 2},dusty={(i % 2 == 0 ? "true" : "false")}]", out uint state));
                chunk.SetState(i, state);
            }

            Assert.True(game.Save().Succeeded);
        }

        using (SaveGame game = Start(create: false))
        {
            Chunk chunk = game.Load(Origin);
            for (int i = 0; i < 32; i++) Assert.Equal(game.LampState(i / 2), chunk.GetState(i));
            Assert.Single(game.Harness.Log.Entries, e => e.Level == Core.Logging.LogLevel.Warning && e.Message.Contains("'block:example.save.lamp' no longer has", StringComparison.Ordinal));

            // A cell whose state the game changes takes the new one, whole.
            game.Break(new BlockCoordinate(4, 0, 0));
            game.Place(new BlockCoordinate(4, 0, 0), 9);
            Assert.True(game.Save().Succeeded);
        }

        using SaveGame last = Start(create: false, blocks: Old);
        Chunk back = last.Load(Origin);
        for (int i = 0; i < 32; i++)
        {
            string expected = i == 4 ? "level=9,dusty=false" : $"level={i / 2},dusty={(i % 2 == 0 ? "true" : "false")}";
            Assert.True(last.Blocks.TryParseState($"block:example.save.lamp[{expected}]", out uint state));
            Assert.Equal(state, back.GetState(i));
        }
    }

    [Fact]
    public void AComponentThatCannotBeReadStaysInTheSaveUntilTheGameChangesIt()
    {
        using (SaveGame game = Start(create: true))
        {
            game.Load(Origin);
            game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 3);
            game.SpawnPig(WorldPosition.FromBlocks(2, 1, 1), 4);
            game.SpawnPig(WorldPosition.FromBlocks(3, 1, 1), 5);
            Assert.True(game.Save().Succeeded);
        }

        ComponentRecord[] before = Health();
        using (SaveGame game = Start(create: false, configure: g => (g.FailHealth, g.Harness.ErrorPolicy) = (true, Formats.Policy.Log)))
        {
            game.Load(Origin);
            game.Tick();

            // Each pig has the health of its definition meanwhile.
            Assert.Equal([(1UL, 10), (2UL, 10), (3UL, 10)], game.LivingPigs());

            // All three are written again: one moved, one was hurt, one lost its health.
            game.Move(game.Find(1), WorldPosition.FromBlocks(4, 1, 1));
            game.World.Set(game.Find(2), game.Health, new Health { Value = 6, Maximum = 10 });
            game.World.Remove(game.Find(3), game.Health);
            Assert.True(game.Save().Succeeded);

            // The same through the cache, and once more.
            game.UnloadAll();
            game.Load(Origin);
            game.Tick();
            game.Move(game.Find(1), WorldPosition.FromBlocks(5, 1, 1));
            Assert.True(game.Save().Succeeded);
        }

        // The third pig held nothing else that made it persistent.
        ComponentRecord[] after = Health();
        Assert.Equal(2, after.Length);
        Assert.Equal(before[0], after[0]);
        using SaveGame last = Start(create: false);
        last.Load(Origin);
        last.Tick();
        Assert.Equal([(1UL, 3), (2UL, 6)], last.LivingPigs());

        ComponentRecord[] Health()
        {
            using var saved = new SavedWorldReader(Backend, WorldName);
            return [.. saved.Chunk(Origin)!.Entities.SelectMany(e => e.Components).Where(c => c.Type == "example.save.health")];
        }
    }

    [Fact]
    public void AChunkThatThisContextCannotReadFailsWithItsReasonAndStaysInTheSave()
    {
        const string Malformed = "example.save.anvil[wear=3]";
        using (SaveGame game = Start(create: true, blocks: SaveGame.Anvil + SaveGame.Lamp))
        {
            game.Load(Origin).SetState(0, game.Blocks.Get("block:example.save.anvil").FirstState + 3);
            game.Load(Next);
            game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 3);
            Assert.True(game.Save().Succeeded);
        }

        using (var world = new SavedWorldReader(Backend, WorldName))
        {
            ChunkRecord chunk = world.Chunk(Origin)!;
            chunk.BlockStates[chunk.BlockStates.IndexOf("block:example.save.anvil[wear=3]")] = Malformed;
            world.Overwrite(SaveKeys.TerrainChunk(DimensionId.Default, Origin), chunk);
        }

        using (SaveGame game = Start(create: false))
        {
            using ChunkTicket ticket = game.Context.Resolve<IChunkLoading>().AddTicket(game.Context, game.Terrain, Origin, TicketLevel.Loaded);
            game.Harness.TickUntil(game.Engine, () => game.Context.Resolve<IChunkLoading>().GetStatus(game.Terrain, Origin).State == ChunkLoadState.Failed);
            Assert.Contains(game.Harness.Log.Entries, e => e.ToString().Contains($"'{Malformed}'", StringComparison.Ordinal));
            Assert.True(game.Save().Succeeded);
        }

        using var saved = new SavedWorldReader(Backend, WorldName);
        Assert.Contains(Malformed, saved.Chunk(Origin)!.BlockStates);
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

    private static Action<SaveGame> WithGenerator(Generator generator, SavedGenerator? recorded = null) => game => OnInitialize(game, context =>
    {
        context.Resolve<IChunkLoading>().AddProvider(context, generator);
        IWorldSaves saves = context.Resolve<IWorldSaves>();
        if (recorded is { } made) saves.SubscribeOpened(context, _ => saves.SetGenerator(DimensionId.Default, made));
    });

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

        public void Reset() => Volatile.Write(ref _produced, 0);

        public bool Accepts(in ChunkRequest request) => request.IsTerrain;

        [HotPath]
        public void Produce(in ChunkRequest request, Span<uint> states)
        {
            states.Fill(State);
            Interlocked.Increment(ref _produced);
        }
    }
}
