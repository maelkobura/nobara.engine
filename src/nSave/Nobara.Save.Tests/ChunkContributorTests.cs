// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Save.Tests.Schemas;
using Nobara.Save.Tests.Support;
using Nobara.Voxel;
using F = Nobara.Formats;

namespace Nobara.Save.Tests;

/// <summary>What modules save with each chunk.</summary>
public sealed class ChunkContributorTests
{
    private static readonly ChunkCoordinate Origin = new(0, 0, 0);

    private readonly MemoryStorageBackend _backend = new();

    [Fact]
    public void ASectionFollowsItsChunkThroughTheCacheAndTheSave()
    {
        using (SaveGame game = Start(create: true, out Scents scents))
        {
            game.SetLamp(game.Load(Origin), 0, 1);
            scents.Values[Origin] = 5;
            game.UnloadAll();
            Assert.Empty(scents.Loaded);

            // From the cache, before the chunk is announced.
            game.Load(Origin);
            Assert.Equal([(Origin, 5, 2u)], scents.Loaded);

            // The data alone does not make a chunk written: the point commits what the cache holds.
            scents.Values[Origin] = 6;
            Assert.Equal(1, game.Save().Chunks);
            Assert.Equal(0, game.Save().Chunks);
        }

        using (SaveGame game = Start(create: false, out Scents scents))
        {
            Chunk chunk = game.Load(Origin);
            Assert.Equal([(Origin, 5, 2u)], scents.Loaded);

            // No section any more: the one of the save goes.
            scents.Values.Clear();
            game.SetLamp(chunk, 0, 2);
            Assert.True(game.Save().Succeeded);
            using var reader = new SavedWorldReader(game);
            Assert.Empty(reader.Chunk(Origin)!.Sections);
        }
    }

    [Fact]
    public void AChunkWhoseSectionChangedIsWrittenOnceLikeOneWhoseBlocksDid()
    {
        using (SaveGame game = Start(create: true, out Scents scents))
        {
            Chunk chunk = game.Load(Origin);
            game.SetLamp(chunk, 0, 1);
            Assert.Equal(1, game.Save().Chunks);
            uint version = chunk.Version;

            scents.Set(Origin, 5);
            Assert.Equal(1, game.Save().Chunks);
            Assert.Equal(0, game.Save().Chunks);
            Assert.Equal(version, chunk.Version);

            // Through the cache, when the chunk leaves memory first; one that left it is not there to change.
            scents.Set(Origin, 6);
            game.UnloadAll();
            scents.Set(Origin, 7);
            game.Load(Origin);
            Assert.Equal([(Origin, 6, 2u)], scents.Loaded);
            Assert.Equal(1, game.Save().Chunks);
            Assert.Equal(0, game.Save().Chunks);
        }

        using SaveGame again = Start(create: false, out Scents back);
        Assert.Equal(again.LampState(1), again.Load(Origin).GetState(0));
        Assert.Equal([(Origin, 6, 2u)], back.Loaded);
    }

    [Fact]
    public void TheSectionOfAnAbsentModuleStaysAsItWas()
    {
        using (SaveGame game = Start(create: true, out Scents scents))
        {
            game.SetLamp(game.Load(Origin), 0, 1);
            scents.Values[Origin] = 5;
            Assert.True(game.Save().Succeeded);
        }

        using (SaveGame game = SaveGame.Start(_backend, "Alpha", create: false))
        {
            game.SetLamp(game.Load(Origin), 0, 2);
            Assert.True(game.Save().Succeeded);
        }

        using SaveGame again = Start(create: false, out Scents back);
        again.Load(Origin);
        Assert.Equal([(Origin, 5, 2u)], back.Loaded);
    }

    [Fact]
    public void AContributorThatThrowsIsChargedToItsModuleAndLosesOnlyItsSection()
    {
        using (SaveGame game = Start(create: true, out Scents scents))
        {
            game.SetLamp(game.Load(Origin), 0, 1);
            scents.Values[Origin] = 5;
            Assert.True(game.Save().Succeeded);
        }

        foreach (string step in new[] { "read", "load", "save" })
        {
            using SaveGame game = Start(create: false, out Scents scents, step);
            Chunk chunk = game.Load(Origin);
            game.Tick(2);
            Assert.Equal(game.LampState(1), chunk.GetState(0));
            if (step == "save")
            {
                game.SetLamp(chunk, 1, 3);
                Assert.True(game.Save().Succeeded);
                using var reader = new SavedWorldReader(game);
                Assert.Empty(reader.Chunk(Origin)!.Sections);
            }

            Assert.Single(game.Harness.Log.Entries, e => e.ToString().Contains($"failed to {step} the", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void ContributorsAreRegisteredOnceWhileModulesInitialize()
    {
        using SaveGame game = Start(create: true, out Scents scents);
        ISaveParticipants participants = game.Context.Resolve<ISaveParticipants>();
        Assert.Throws<InvalidOperationException>(() => participants.AddToChunks(game.Context, "late", scents));
        Assert.Throws<ArgumentException>(() => participants.AddToChunks(game.Context, "late", scents, new ChunkContributorOptions { Version = 0 }));

        var registry = new SaveParticipantRegistry();
        registry.AddToChunks(game.Context, "scent", scents);
        Assert.Throws<ArgumentException>(() => registry.AddToChunks(game.Context, "scent", scents));
        Assert.ThrowsAny<ArgumentException>(() => registry.AddToChunks(game.Context, "a/b", scents));
    }

    private SaveGame Start(bool create, out Scents scents, string? fail = null)
    {
        Scents added = scents = new Scents { Fail = fail };
        return SaveGame.Start(_backend, "Alpha", create, configure: game =>
        {
            game.Harness.ErrorPolicy = F.Policy.Log;
            Action<ModuleContext> initialize = game.Harness.OnInitialize!;
            game.Harness.OnInitialize = context =>
            {
                initialize(context);
                added.Terrain = () => game.Terrain;
                added.Contribution = context.Resolve<ISaveParticipants>().AddToChunks(context, "scent", added, new ChunkContributorOptions { Version = 2 });
            };
        });
    }

    /// <summary>A number per chunk.</summary>
    private sealed class Scents : IChunkContributor<HealthRecord, HealthRecord>
    {
        public Dictionary<ChunkCoordinate, int> Values { get; } = [];

        /// <summary>Gets what was loaded: the chunk, its value, and the version that wrote it.</summary>
        public List<(ChunkCoordinate Chunk, int Value, uint Version)> Loaded { get; } = [];

        public Func<Grid> Terrain { get; set; } = null!;

        public ChunkContribution Contribution { get; set; } = null!;

        public string? Fail { get; init; }

        public void Set(ChunkCoordinate chunk, int value)
        {
            Values[chunk] = value;
            Contribution.MarkChanged(Terrain(), chunk);
        }

        public HealthRecord? Capture(Grid terrain, Chunk chunk)
        {
            if (Fail == "save") throw new InvalidOperationException("No scent.");
            return Values.TryGetValue(chunk.Coordinate, out int value) ? new HealthRecord { Value = value } : null;
        }

        public HealthRecord? Read(HealthRecord message, uint version, ChunkContent content)
        {
            if (Fail == "read") throw new InvalidOperationException("No scent.");
            return new HealthRecord { Value = message.Value, Maximum = (int)version };
        }

        public void Load(Grid terrain, ChunkCoordinate chunk, HealthRecord content)
        {
            if (Fail == "load") throw new InvalidOperationException("No scent.");
            Assert.Same(Terrain(), terrain);
            Loaded.Add((chunk, content.Value, (uint)content.Maximum));
        }
    }
}
