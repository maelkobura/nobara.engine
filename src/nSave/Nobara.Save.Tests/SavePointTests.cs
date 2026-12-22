// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Save.Records;
using Nobara.Save.Tests.Schemas;
using Nobara.Save.Tests.Support;
using Nobara.Voxel;

namespace Nobara.Save.Tests;

/// <summary>Worlds and save points on the memory backend, with what does not depend on the backend.</summary>
public sealed class SavePointTests : SavePointSuite
{
    private readonly MemoryStorageBackend _backend = new();

    protected override IStorageBackend Backend => _backend;

    [Fact]
    public void AMediumWithoutRoomRefusesThePointAndTheNextOneIsComplete()
    {
        using SaveGame game = SaveGame.Start(_backend, "Alpha", create: true);
        game.Load(new ChunkCoordinate(0, 0, 0)).SetState(0, game.LampState(4));
        _backend.AvailableSpace = 40;

        SavePointResult refused = game.Save();

        Assert.Equal((false, StorageFailure.OutOfSpace), (refused.Succeeded, refused.Failure));
        using (var reader = new SavedWorldReader(game)) Assert.Null(reader.Chunk(new ChunkCoordinate(0, 0, 0)));

        _backend.AvailableSpace = null;
        SavePointResult complete = game.Save();
        Assert.Equal((true, 1, 2), (complete.Succeeded, complete.Chunks, complete.Sections));
        using (var reader = new SavedWorldReader(game)) Assert.Equal("block:example.save.lamp[level=4]", reader.FirstBlock(game, new ChunkCoordinate(0, 0, 0)));
    }

    [Fact]
    public void WhatAModulePutsOffIsInThePointAndInTheChunkThatLeaves()
    {
        EntityId pig = default;
        int health = 4;
        using SaveGame game = SaveGame.Start(_backend, "Alpha", create: true, configure: g =>
        {
            Action<ModuleContext>? before = g.Harness.OnInitialize;
            g.Harness.OnInitialize = context =>
            {
                before?.Invoke(context);
                context.Resolve<ISaveParticipants>().AddSettling(context, () =>
                {
                    if (!pig.IsNull && g.World.IsAlive(pig) && g.World.Read(pig, g.Health).Value != health) g.World.Set(pig, g.Health, new Health { Value = health, Maximum = 10 });
                });
            };
        });
        var origin = new ChunkCoordinate(0, 0, 0);
        game.Load(origin);
        pig = game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 4);
        game.Save();

        health = 7;
        game.Save();
        using (var reader = new SavedWorldReader(game)) Assert.Equal(7, reader.Pigs(origin).Single().Health);

        // The handler of an entity that loaded runs between the start of the frame and the point.
        IEntityReferences references = game.Context.Resolve<IEntityReferences>();
        Task<SavePointResult>? point = null;
        references.WhenLoaded(game.Context, game.World, references.Of(game.World, pig), _ =>
        {
            health = 8;
            point = game.Saves.RequestPoint();
        });
        game.Harness.TickUntil(game.Engine, () => point is { IsCompleted: true });
        using (var reader = new SavedWorldReader(game)) Assert.Equal(8, reader.Pigs(origin).Single().Health);

        health = 9;
        game.UnloadAll();
        game.Load(origin);
        game.Tick();
        Assert.Equal(9, game.LivingPigs().Single().Health);
    }

    [Fact]
    public void WithoutAPointTheTickAllocatesNothing()
    {
        using SaveGame game = SaveGame.Start(_backend, "Alpha", create: true);
        Chunk chunk = game.Load(new ChunkCoordinate(0, 0, 0));
        game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 4);
        Assert.True(game.Save().Succeeded);
        var saves = (WorldSaves)game.Saves;

        // The runtime may allocate once in a while on its own: a round without allocation is enough, out of ten.
        long allocated = -1;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            chunk.SetState(0, game.LampState(round));
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
            {
                saves.AtFrameStart();
                game.Participants[SaveDomainKind.World].MarkChanged();
            }

            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);
    }

    [Fact]
    public void AChunkThatLoadsAllocatesNothingInTheTickBeyondWhatItsJobMade()
    {
        using SaveGame game = SaveGame.Start(_backend, "Alpha", create: true);
        ChunkCoordinate[] coordinates = [.. Enumerable.Range(0, 64).Select(i => new ChunkCoordinate(i, 0, 0))];
        foreach (Chunk chunk in game.Load(coordinates)) chunk.SetState(0, game.LampState(chunk.Coordinate.X % 16));
        Assert.True(game.Save().Succeeded);
        var saves = (WorldSaves)game.Saves;
        ChunkTracker tracker = saves.Services.Chunks;
        var contents = new ChunkContent[coordinates.Length];
        Grid terrain = game.Terrain;

        // The runtime may allocate once in a while on its own: a round without allocation is enough, out of ten.
        long allocated = -1;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            for (int i = 0; i < coordinates.Length; i++)
            {
                // As the job of nVoxel does.
                saves.ReadChunk(new ChunkRequest(DimensionId.Default, terrain.Identifier, true, null, coordinates[i]), contents[i] = new ChunkContent());
                Assert.NotNull(contents[i].Applied);
                if (i > 0) Assert.True(tracker.TryRemove(terrain, coordinates[i], out _, out _));
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 1; i < coordinates.Length; i++)
            {
                contents[i].Applied!();
                tracker.OnLoaded(terrain, coordinates[i]);
            }

            saves.AtFrameStart();
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);
    }

    [Fact]
    public void AWorldIsChosenOutsideASession()
    {
        using SaveGame game = SaveGame.Start(_backend, "Alpha", create: true);

        Assert.Throws<InvalidOperationException>(() => game.Saves.OpenInNextSession("Beta"));
        Assert.Throws<InvalidOperationException>(() => game.Saves.CreateInNextSession("Beta"));
        Assert.Throws<StorageException>(() => game.Saves.CreateInNextSession("../Beta"));
        Assert.Throws<StorageException>(() => { _ = game.Saves.Duplicate("Alpha", "a/b"); });
        game.EndSession();

        // The choice held for one session: this one keeps no world.
        game.Sessions.Start();
        game.Harness.TickUntil(game.Engine, () => game.Sessions.State == SessionState.Active);
        Assert.Null(game.Saves.Current);
        Assert.Equal(0UL, game.Saves.GameTime);
    }

    [Fact]
    public void ParticipantsAreRegisteredOnceWhileModulesInitialize()
    {
        using SaveGame game = SaveGame.Start(_backend, "Alpha", create: true, configure: g =>
        {
            Action<ModuleContext>? initialize = g.Harness.OnInitialize;
            g.Harness.OnInitialize = context =>
            {
                initialize!(context);
                ISaveParticipants participants = context.Resolve<ISaveParticipants>();
                Assert.Throws<ArgumentException>(() => participants.Add(context, SaveDomainKind.World, "ledger", g.Ledger));
                Assert.Throws<ArgumentException>(() => participants.Add(context, SaveDomainKind.World, "a/b", g.Ledger));
                Assert.Throws<ArgumentException>(() => participants.Add(context, SaveDomainKind.World, "other", g.Ledger, new SaveParticipantOptions { Version = 0 }));
            };
        });

        ISaveParticipants registry = game.Context.Resolve<ISaveParticipants>();
        Assert.Equal(3, registry.Participants.Count);
        SaveParticipant world = game.Participants[SaveDomainKind.World];
        Assert.Equal((SaveHarness.TestModuleId, "ledger", SaveDomainKind.World, 3u), (world.ModuleId, world.Name, world.Kind, world.Version));
        Assert.Throws<ArgumentException>(() => world.MarkChanged(SaveDomain.Of(Guid.NewGuid())));
        Assert.Throws<InvalidOperationException>(() => registry.Add(game.Context, SaveDomainKind.World, "late", game.Ledger));
    }

    [Fact]
    public void TheContextThatStopsWhileAPointIsWrittenEndsIt()
    {
        var backend = new GatedBackend(_backend);
        Task<SavePointResult> point;
        using (SaveGame game = SaveGame.Start(backend, "Alpha", create: true))
        {
            game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 4);
            backend.Close();
            point = game.Saves.RequestPoint();
            game.Tick();
            Assert.False(point.IsCompleted);
            backend.Open();
        }

        Assert.True(point.IsCompletedSuccessfully);
        using var saved = new SavedWorldReader(_backend, "Alpha");
        Assert.Single(saved.Pigs(new ChunkCoordinate(0, 0, 0)));
    }

    [Fact]
    public void AWorldDoesNotTakeTheClockOfTheOneBefore()
    {
        using SaveGame game = SaveGame.Start(_backend, "Alpha", create: true);
        game.Time.Jump(DimensionId.Default, 50_000);
        Assert.True(game.Save().Succeeded);
        game.EndSession();

        game.Saves.CreateInNextSession("Beta");
        game.Sessions.Start();
        game.Harness.TickUntil(game.Engine, () => game.Saves.Current is not null);
        Assert.InRange(game.Time.GetClock(DimensionId.Default), 0UL, 1000UL);
        game.EndSession();

        game.Saves.OpenInNextSession("Alpha");
        game.Sessions.Start();
        game.Harness.TickUntil(game.Engine, () => game.Saves.Current is not null);
        Assert.InRange(game.Time.GetClock(DimensionId.Default), 50_000UL, 51_000UL);
    }

    [Fact]
    public void ARequestAfterTheLastPointOfASessionIsRefused()
    {
        using SaveGame game = SaveGame.Start(_backend, "Alpha", create: true);
        Exception? refused = null;
        game.Sessions.SubscribeEnded(game.Context, session => refused = Record.Exception(() => { _ = game.Saves.RequestPoint(); }));

        game.EndSession();

        Assert.IsType<InvalidOperationException>(refused);
        Assert.False(game.Saves.IsSaving);
    }

    [Fact]
    public void APointWhoseJobFailsIsNotReportedAsSaved()
    {
        var backend = new GatedBackend(_backend);
        using (SaveGame game = SaveGame.Start(backend, "Alpha", create: true))
        {
            game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 4);
            backend.ExhaustMemory = true;
            Task<SavePointResult> point = game.Saves.RequestPoint();

            // The engine stops after such an error, whatever the policy of the module.
            Record.Exception(() => game.Harness.TickUntil(game.Engine, () => point.IsCompleted));
            Assert.NotEqual(true, game.Saves.LastPoint?.Succeeded);
        }

        using var saved = new SavedWorldReader(_backend, "Alpha");
        Assert.Empty(saved.Pigs(new ChunkCoordinate(0, 0, 0)));
    }
}
