// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Save.Records;
using Nobara.Voxel;
using F = Nobara.Formats;

namespace Nobara.Save.Tests.Support;

/// <summary>
/// What worlds and save points guarantee to the game, on any backend: a point
/// is the world at one tick, it writes only what changed, and a failure or a
/// damaged record loses nothing that was saved. The tests of each backend run
/// this suite.
/// </summary>
public abstract class SavePointSuite
{
    private const string WorldName = "Alpha";

    private static readonly ChunkCoordinate Origin = new(0, 0, 0);
    private static readonly Guid Alice = new("7d2c4f9e-2b1a-4c3d-9e8f-0a1b2c3d4e5f");

    /// <summary>Gets the backend of the test: the same for every engine of a test.</summary>
    protected abstract IStorageBackend Backend { get; }

    [Fact]
    public void AWorldReopenedInAnotherContextIsTheOneOfThePoint()
    {
        // Chunks at a billion blocks from the origin, on both sides.
        var far = new ChunkCoordinate(31_250_000, 2, -31_250_000);
        var overworld = SaveDomain.Of(DimensionId.Default);
        var player = SaveDomain.Of(Alice);
        Guid id;
        uint lamp;
        ulong gameTime;
        string[] expected;
        using (SaveGame game = SaveGame.Start(Backend, WorldName, create: true))
        {
            id = game.Saves.Current!.Id;
            lamp = game.LampState(0);
            foreach (ChunkCoordinate coordinate in new[] { Origin, far })
            {
                Chunk chunk = game.Load(coordinate);
                for (int i = 0; i < 64; i++) chunk.SetState(i, game.LampState(i % 16));
            }

            expected = Enumerable.Range(0, 64).Select(i => game.Blocks.Describe(game.LampState(i % 16))).ToArray();
            game.SpawnPig(new WorldPosition(far.X, far.Y, far.Z, new(31.75f, 0.5f, 0.25f)), 4);
            game.Players.List.Add(new SavedPlayer(Alice, "Alice", DimensionId.Default, game.SpawnPig(WorldPosition.FromBlocks(1, 2, 3), 9)));
            game.Ledger.Values[SaveDomain.World] = 11;
            game.Ledger.Values[overworld] = 22;
            game.Ledger.Values[player] = 33;
            game.Time.Jump(DimensionId.Default, 5000);

            SavePointResult point = game.Save();

            Assert.True(point.Succeeded, point.Message);
            Assert.Equal((2, 2, 1, 3), (point.Chunks, point.Entities, point.Players, point.Sections));
            Assert.True(point.BytesWritten > 0 && point.Duration >= point.FreezeDuration && point.FreezeDuration > TimeSpan.Zero);
            Assert.Same(point, game.Saves.LastPoint);
            Assert.Equal(point.BytesWritten, game.Saves.BytesWritten);
            gameTime = game.Saves.GameTime;
            game.EndSession();
            Assert.Null(game.Saves.Current);
        }

        // Every state of the lamp has another index here.
        using (SaveGame second = SaveGame.Start(Backend, WorldName, create: false, SaveGame.Anvil + SaveGame.Lamp))
        {
            Assert.NotEqual(lamp, second.LampState(0));
            Assert.Equal(new SavedWorld(WorldName, id), second.Saves.Current);
            Assert.InRange(second.Saves.GameTime, 1UL, gameTime + 100);
            Assert.InRange(second.Time.GetClock(DimensionId.Default), 5000UL, 5000UL + gameTime + 100);
            Assert.Equal([(SaveDomain.World, 3u), (overworld, 3u)], second.Ledger.Loaded);
            Assert.Equal((11, 22), (second.Ledger.Values[SaveDomain.World], second.Ledger.Values[overworld]));
            second.EndSession();

            using var saved = new SavedWorldReader(Backend, WorldName);
            Assert.Equal(expected, second.Describe(saved.Chunk(Origin)!).Take(64));
            Assert.Equal(expected, second.Describe(saved.Chunk(far)!).Take(64));
            EntityRecord pig = Assert.Single(saved.Chunk(far)!.Entities);
            Assert.Equal((SaveGame.Pig, 4), (pig.Definition, SavedWorldReader.HealthOf(pig)));
            TransformRecord transform = TransformRecord.Parser.ParseFrom(pig.Components.Single(c => c.Type == "nobara.entity.transform").Data);
            Assert.Equal((far.X, far.Y, far.Z, 31.75f), (transform.ChunkX, transform.ChunkY, transform.ChunkZ, transform.X));

            // The entity of a player is saved with them, not with the chunk.
            Assert.Empty(saved.Chunk(Origin)!.Entities);
            PlayerRecord alice = saved.Player(Alice)!;
            Assert.Equal(("Alice", 9), (alice.Name, SavedWorldReader.HealthOf(alice.Entity)));
            Assert.Equal(33, saved.Ledger(player));
            Assert.True(saved.Metadata.NextPersistentId >= 3);
            Assert.Contains(saved.Metadata.Modules, m => m.Id == SaveModule.ModuleId);
        }
    }

    [Fact]
    public void TheGameGoesOnWhileAPointIsWrittenAndWhatItChangesIsInTheNextOne()
    {
        var backend = new GatedBackend(Backend);
        using SaveGame game = SaveGame.Start(backend, WorldName, create: true);
        Chunk chunk = game.Load(Origin);
        chunk.SetState(0, game.LampState(1));
        var pig = game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 5);
        game.Ledger.Values[SaveDomain.World] = 1;
        backend.Close();

        Task<SavePointResult> first = game.Saves.RequestPoint();
        game.Tick();
        chunk.SetState(0, game.LampState(2));
        game.World.Set(pig, game.Health, new Health { Value = 6 });
        game.Ledger.Values[SaveDomain.World] = 2;
        game.Participants[SaveDomainKind.World].MarkChanged();
        ulong tick = game.Time.Tick;
        game.Tick(5);

        Assert.Equal(tick + 5, game.Time.Tick);
        Assert.False(first.IsCompleted);
        Assert.True(game.Saves.IsSaving);
        Assert.Equal(1, backend.Commits);

        // Two requests while the point is written: one point serves both, after it.
        Task<SavePointResult> second = game.Saves.RequestPoint();
        Task<SavePointResult> merged = game.Saves.RequestPoint();
        Assert.NotSame(first, second);
        Assert.Same(second, merged);
        backend.OpenOnce();
        Assert.True(game.Wait(first).Succeeded);
        game.Tick(2);
        using (var reader = new SavedWorldReader(game))
        {
            Assert.Equal("block:example.save.lamp[level=1]", reader.FirstBlock(game, Origin));
            Assert.Equal(5, reader.Pigs(Origin).Single().Health);
            Assert.Equal(1, reader.Ledger(SaveDomain.World));
        }

        backend.Open();
        Assert.True(game.Wait(second).Succeeded);
        game.Tick(5);
        Assert.False(game.Saves.IsSaving);
        Assert.Equal(3, backend.Commits);
        using (var reader = new SavedWorldReader(game))
        {
            Assert.Equal("block:example.save.lamp[level=2]", reader.FirstBlock(game, Origin));
            Assert.Equal(6, reader.Pigs(Origin).Single().Health);
            Assert.Equal(2, reader.Ledger(SaveDomain.World));
        }
    }

    [Fact]
    public void APointWritesOnlyWhatChangedSinceTheLastOne()
    {
        var other = new ChunkCoordinate(1, 0, 0);
        var backend = new GatedBackend(Backend);
        using SaveGame game = SaveGame.Start(backend, WorldName, create: true);
        Chunk chunk = game.Load(Origin);
        game.Load(other).SetState(3, game.LampState(3));
        game.Load(new ChunkCoordinate(2, 0, 0));
        chunk.SetState(0, game.LampState(1));
        var pig = game.SpawnPig(WorldPosition.FromBlocks(40, 1, 1), 5);

        // The third chunk came from the generator and did not change: it is never saved.
        Assert.Equal(2, game.Save().Chunks);
        Assert.DoesNotContain(SaveKeys.TerrainChunk(DimensionId.Default, new ChunkCoordinate(2, 0, 0)), backend.LastKeys);

        // Only the game time moved: without an active chunk, the clock of the dimension is frozen.
        SavePointResult idle = game.Save();
        Assert.Equal((0, 0, 0), (idle.Chunks, idle.Entities, idle.Sections));
        Assert.Equal([SaveKeys.WorldMetadata], backend.LastKeys);

        chunk.SetState(1, game.LampState(2));
        Assert.Equal(1, game.Save().Chunks);
        Assert.Contains(SaveKeys.TerrainChunk(DimensionId.Default, Origin), backend.LastKeys);

        game.World.Set(pig, game.Health, new Health { Value = 1 });
        SavePointResult entity = game.Save();
        Assert.Equal((1, 1), (entity.Chunks, entity.Entities));
        Assert.Contains(SaveKeys.TerrainChunk(DimensionId.Default, other), backend.LastKeys);

        Assert.True(game.Context.Resolve<IBlockTicks>().Schedule(game.Terrain, new BlockCoordinate(0, 0, 0), 500));
        Assert.Equal(1, game.Save().Chunks);

        game.Ledger.Values[SaveDomain.World] = 7;
        Assert.Equal(0, game.Save().Sections);
        game.Participants[SaveDomainKind.World].MarkChanged();
        game.Participants[SaveDomainKind.World].MarkChanged();
        Assert.Equal(1, game.Save().Sections);

        // While paused, no tick ends and nothing at all changes: the point succeeds and writes nothing.
        game.Time.Paused = true;
        game.Tick(2);
        Assert.True(game.Save().Succeeded);
        int commits = backend.Commits;
        SavePointResult paused = game.Save();
        Assert.True(paused.Succeeded);
        Assert.Equal((0L, commits), (paused.BytesWritten, backend.Commits));
    }

    [Fact]
    public void AnEntityThatChangesChunkIsSavedInTheNewOneAndLeavesTheOld()
    {
        var next = new ChunkCoordinate(1, 0, 0);
        using (SaveGame game = SaveGame.Start(Backend, WorldName, create: true))
        {
            var walker = game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 1);
            var dead = game.SpawnPig(WorldPosition.FromBlocks(2, 1, 1), 2);
            game.SpawnPig(WorldPosition.FromBlocks(3, 1, 1), 3);
            Assert.Equal((1, 3), (game.Save().Chunks, game.Saves.LastPoint!.Entities));

            game.Move(walker, WorldPosition.FromBlocks(33, 1, 1));
            game.World.Destroy(dead);
            SavePointResult point = game.Save();

            Assert.Equal((2, 2), (point.Chunks, point.Entities));
            game.EndSession();
        }

        using var saved = new SavedWorldReader(Backend, WorldName);
        Assert.Equal([(3UL, 3)], saved.Pigs(Origin));
        Assert.Equal([(1UL, 1)], saved.Pigs(next));
    }

    [Fact]
    public void AnEntityInAChunkThatLeftMemoryKeepsTheBlocksOfTheSave()
    {
        using SaveGame game = SaveGame.Start(Backend, WorldName, create: true);
        game.Load(Origin).SetState(0, game.LampState(9));
        Assert.True(game.Save().Succeeded);
        game.UnloadAll();

        game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 8);
        Assert.True(game.Save().Succeeded);

        using var reader = new SavedWorldReader(game);
        Assert.Equal("block:example.save.lamp[level=9]", reader.FirstBlock(game, Origin));
        Assert.Equal(8, reader.Pigs(Origin).Single().Health);
    }

    [Fact]
    public void AFailedPointLosesNothingAndTheNextOneWritesEverything()
    {
        var backend = new GatedBackend(Backend);
        using SaveGame game = SaveGame.Start(backend, WorldName, create: true);
        Chunk chunk = game.Load(Origin);
        chunk.SetState(0, game.LampState(1));
        var pig = game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 1);
        game.Ledger.Values[SaveDomain.World] = 1;
        Assert.True(game.Save().Succeeded);

        chunk.SetState(0, game.LampState(2));
        game.World.Set(pig, game.Health, new Health { Value = 2 });
        game.Ledger.Values[SaveDomain.World] = 2;
        game.Participants[SaveDomainKind.World].MarkChanged();
        backend.FailWrites = StorageFailure.OutOfSpace;
        SavePointResult failed = game.Save();

        Assert.False(failed.Succeeded);
        Assert.Equal((StorageFailure.OutOfSpace, 0L), (failed.Failure, failed.BytesWritten));
        Assert.NotNull(failed.Message);
        using (var reader = new SavedWorldReader(game))
        {
            Assert.Equal("block:example.save.lamp[level=1]", reader.FirstBlock(game, Origin));
            Assert.Equal(1, reader.Pigs(Origin).Single().Health);
            Assert.Equal(1, reader.Ledger(SaveDomain.World));
        }

        // The chunk leaves memory and comes back, and the pig changes again: the blocks that the failed point captured are not lost.
        game.UnloadAll();
        game.Load(Origin);
        game.Tick();
        pig = game.Find(1);
        game.World.Set(pig, game.Health, new Health { Value = 3 });
        Assert.False(game.Save().Succeeded);
        backend.FailWrites = StorageFailure.None;
        Assert.True(game.Save().Succeeded);

        using (var reader = new SavedWorldReader(game))
        {
            Assert.Equal("block:example.save.lamp[level=2]", reader.FirstBlock(game, Origin));
            Assert.Equal(3, reader.Pigs(Origin).Single().Health);
            Assert.Equal(2, reader.Ledger(SaveDomain.World));
        }
    }

    [Fact]
    public void ARequestToStopSavesADedicatedServerButTheEndOfASessionDoesNot()
    {
        using (SaveGame game = SaveGame.Start(Backend, WorldName, create: true))
        {
            game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 1);
            game.EndSession();
            Assert.Null(game.Saves.LastPoint);
        }

        using (SaveGame game = SaveGame.Start(Backend, WorldName, create: false, configure: g => g.Harness.Setting("save.saveOnStop", "false")))
        {
            game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 2);
            game.Engine.MainContext.RequestStop();
            game.Tick();
            Assert.Null(game.Saves.LastPoint);
        }

        using (var saved = new SavedWorldReader(Backend, WorldName)) Assert.Empty(saved.Pigs(Origin));
        using (SaveGame game = SaveGame.Start(Backend, WorldName, create: false))
        {
            game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 3);
            game.Engine.MainContext.RequestStop();
            game.Tick();
            Assert.True(game.Saves.LastPoint!.Succeeded);
        }

        using (var saved = new SavedWorldReader(Backend, WorldName)) Assert.Equal(3, saved.Pigs(Origin).Single().Health);
    }

    [Fact]
    public void APointRequestedBeforeTheSessionEndsIsCommittedFirst()
    {
        Task<SavePointResult> point;
        using (SaveGame game = SaveGame.Start(Backend, WorldName, create: true))
        {
            game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 4);
            point = game.Saves.RequestPoint();
            game.EndSession();
        }

        Assert.True(point.IsCompletedSuccessfully);
        using (var saved = new SavedWorldReader(Backend, WorldName)) Assert.Equal(4, saved.Pigs(Origin).Single().Health);

        // A game module ends before nSave: it may change the world and ask for a point then.
        using (SaveGame game = SaveGame.Start(Backend, WorldName, create: false))
        {
            game.Sessions.SubscribeEnding(game.Context, _ =>
            {
                game.SpawnPig(WorldPosition.FromBlocks(40, 1, 1), 5);
                point = game.Saves.RequestPoint();
            });
            game.EndSession();
        }

        Assert.True(point.IsCompletedSuccessfully);
        using var last = new SavedWorldReader(Backend, WorldName);
        Assert.Equal(5, last.Pigs(new ChunkCoordinate(1, 0, 0)).Single().Health);
    }

    [Fact]
    public void ADuplicateHoldsTheLastPointUnderANewUuid()
    {
        Guid id;
        using (SaveGame game = SaveGame.Start(Backend, WorldName, create: true))
        {
            id = game.Saves.Current!.Id;
            game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 4);
            game.Save();
            game.SpawnPig(WorldPosition.FromBlocks(2, 1, 1), 5);

            // The open world, then a closed one.
            Task copy = game.Saves.Duplicate(WorldName, "Beta");
            Task backup = game.Saves.Duplicate("Beta", "Gamma", new DuplicateWorldOptions { KeepId = true });
            Task missing = game.Saves.Duplicate("Nowhere", "Delta");
            Task taken = game.Saves.Duplicate(WorldName, "Beta");
            game.Harness.TickUntil(game.Engine, () => taken.IsCompleted);

            Assert.True(copy.IsCompletedSuccessfully);
            Assert.True(backup.IsCompletedSuccessfully);
            Assert.Equal(StorageFailure.WorldNotFound, Assert.IsType<StorageException>(missing.Exception!.InnerException).Reason);
            Assert.Equal(StorageFailure.WorldExists, Assert.IsType<StorageException>(taken.Exception!.InnerException).Reason);
            Assert.False(Backend.WorldExists("Delta"));
            Assert.True(game.Save().Succeeded);
        }

        using var beta = new SavedWorldReader(Backend, "Beta");
        using var gamma = new SavedWorldReader(Backend, "Gamma");
        Assert.NotEqual(id, beta.Id);
        Assert.Equal(beta.Id, gamma.Id);
        Assert.Equal([(1UL, 4)], beta.Pigs(Origin));
        Assert.Equal([(1UL, 4)], gamma.Pigs(Origin));
    }

    [Fact]
    public void AWorldThatCannotBeOpenedCancelsTheSessionWithTheReason()
    {
        using (SaveGame game = SaveGame.Start(Backend, WorldName, create: true)) game.Save();

        AssertRefused("Nowhere", create: false, StorageFailure.WorldNotFound);
        AssertRefused(WorldName, create: true, StorageFailure.WorldExists);
        using (new SavedWorldReader(Backend, WorldName)) AssertRefused(WorldName, create: false, StorageFailure.WorldLocked);

        // A world whose creation was interrupted, then a section that cannot be read.
        Backend.CreateWorld("Empty").Dispose();
        AssertRefused("Empty", create: false, StorageFailure.Corrupted);
        using (var world = new SavedWorldReader(Backend, WorldName))
        {
            world.Overwrite(StorageKey.Named(SaveKeys.World, SaveKeys.SectionSlot(SaveHarness.TestModuleId, "ledger")), [1, 2, 3]);
        }

        AssertRefused(WorldName, create: false, StorageFailure.Corrupted);

        void AssertRefused(string name, bool create, StorageFailure reason)
        {
            WorldSession? session = null;
            using SaveGame game = SaveGame.Start(Backend, name, create, configure: g =>
            {
                Action<ModuleContext>? initialize = g.Harness.OnInitialize;
                g.Harness.OnInitialize = context =>
                {
                    initialize!(context);
                    context.Resolve<IWorldSessions>().SubscribeStarting(context, s => session = s);
                };
            });
            Assert.Null(game.Saves.Current);
            Assert.Equal(reason, Assert.IsType<StorageException>(session!.Failure!.Exception).Reason);
            Assert.Throws<InvalidOperationException>(() => { _ = game.Saves.RequestPoint(); });
        }
    }

    [Fact]
    public void AParticipantThatThrowsKeepsItsSectionAndIsAskedAgain()
    {
        using (SaveGame game = SaveGame.Start(Backend, WorldName, create: true, configure: g => g.Harness.ErrorPolicy = F.Policy.Log))
        {
            SaveParticipant participant = game.Participants[SaveDomainKind.World];
            game.Ledger.Values[SaveDomain.World] = 1;
            Assert.True(game.Save().Succeeded);

            game.Ledger.Values[SaveDomain.World] = 2;
            participant.MarkChanged();
            game.Ledger.FailCapture = true;
            Assert.Equal((true, 0), (game.Save().Succeeded, game.Saves.LastPoint!.Sections));
            game.Ledger.FailCapture = false;
            game.Ledger.FailSerialize = true;
            Assert.Equal((true, 0), (game.Save().Succeeded, game.Saves.LastPoint!.Sections));
            using (var reader = new SavedWorldReader(game)) Assert.Equal(1, reader.Ledger(SaveDomain.World));

            game.Ledger.FailSerialize = false;
            Assert.Equal((true, 1), (game.Save().Succeeded, game.Saves.LastPoint!.Sections));
            using (var reader = new SavedWorldReader(game)) Assert.Equal(2, reader.Ledger(SaveDomain.World));
            Assert.Equal(2, game.Harness.Log.Entries.Count(e => e.ToString().Contains("ledger", StringComparison.Ordinal) && e.Exception is not null));
        }

        using (SaveGame refused = SaveGame.Start(Backend, WorldName, create: false, configure: g => g.Ledger.FailLoad = true)) Assert.Null(refused.Saves.Current);
        using SaveGame again = SaveGame.Start(Backend, WorldName, create: false);
        Assert.Equal(2, again.Ledger.Values[SaveDomain.World]);
    }

    [Fact]
    public void ADamagedChunkIsNotOverwrittenByTheEntitiesThatEnterIt()
    {
        byte[] damaged = [1, 2, 3, 4];
        StorageKey key = SaveKeys.TerrainChunk(DimensionId.Default, Origin);
        using (SaveGame game = SaveGame.Start(Backend, WorldName, create: true)) game.Save();
        using (var world = new SavedWorldReader(Backend, WorldName)) world.Overwrite(key, damaged);

        using (SaveGame game = SaveGame.Start(Backend, WorldName, create: false))
        {
            game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 4);
            game.SpawnPig(WorldPosition.FromBlocks(40, 1, 1), 5);
            Assert.True(game.Save().Succeeded);
            Assert.True(game.Save().Succeeded);
            Assert.Contains(game.Harness.Log.Entries, e => e.ToString().Contains("cannot be read", StringComparison.Ordinal));
        }

        using var saved = new SavedWorldReader(Backend, WorldName);
        Assert.Equal(StorageFailure.Corrupted, Assert.Throws<StorageException>(() => saved.Chunk(Origin)).Reason);
        Assert.Equal(5, saved.Pigs(new ChunkCoordinate(1, 0, 0)).Single().Health);
    }
}
