// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Save.Tests.Support;
using Nobara.Voxel;

namespace Nobara.Save.Disk.Tests;

/// <summary>Worlds and save points on the disk backend, and a crash at every step of the commit of a point.</summary>
public sealed class DiskSavePointTests : SavePointSuite, IDisposable
{
    private static readonly ChunkCoordinate Origin = new(0, 0, 0);

    private static readonly ChunkCoordinate Cached = new(0, 3, 0);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "nobara-save-point-tests", Guid.NewGuid().ToString("N"));
    private DiskStorageBackend? _backend;

    protected override IStorageBackend Backend => _backend ??= new DiskStorageBackend(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void ACrashAtAnyStepLeavesThePreviousPointOrTheNewOneNeverAMix()
    {
        int steps = SaveTwice("Steps", crashAt: -1, out int journalWritten, out int journalFlushed);
        Assert.True(journalWritten > 0 && journalFlushed > journalWritten && steps > journalFlushed);

        for (int crash = 0; crash < steps; crash++)
        {
            string name = $"Crash {crash}";
            SaveTwice(name, crash, out _, out _);

            using SaveGame again = SaveGame.Start(Backend, name, create: false);
            using var saved = new SavedWorldReader(again);
            int ledger = saved.Ledger(SaveDomain.World)!.Value;
            Assert.True(crash < journalWritten ? ledger == 1 : crash < journalFlushed ? ledger is 1 or 2 : ledger == 2, $"After a crash at step {crash}, the world is the one of point {ledger}.");
            Assert.Equal($"block:example.save.lamp[level={ledger}]", saved.FirstBlock(again, Origin));
            Assert.Equal($"block:example.save.lamp[level={ledger}]", saved.FirstBlock(again, Cached));
            Assert.Equal([(1UL, ledger)], saved.Pigs(new ChunkCoordinate(ledger, 0, 0)));
            Assert.Empty(saved.Pigs(new ChunkCoordinate(3 - ledger, 0, 0)));

            // The world goes on from there.
            again.SpawnPig(WorldPosition.FromBlocks(100, 1, 1), 7);
            Assert.True(again.Save().Succeeded);
        }
    }

    /// <summary>Saves a world at 1, changes everything to 2 and saves again, with a crash at a step of the second commit.</summary>
    private int SaveTwice(string name, int crashAt, out int journalWritten, out int journalFlushed)
    {
        var steps = new List<CommitStep>();
        bool armed = false;
        var backend = new DiskStorageBackend(_root, new DiskStorageOptions
        {
            AfterStep = step =>
            {
                if (!armed) return;
                steps.Add(step);
                if (steps.Count - 1 == crashAt) throw new InvalidOperationException("A crash simulated by a test.");
            },
        });
        using (SaveGame game = SaveGame.Start(backend, name, create: true))
        {
            Chunk chunk = game.Load(Origin);
            game.SetLamp(chunk, 0, 1);
            EntityId pig = game.SpawnPig(WorldPosition.FromBlocks(33, 1, 1), 1);
            game.Ledger.Values[SaveDomain.World] = 1;
            game.SetLamp(game.Load(Cached), 0, 1);
            Assert.True(game.Save().Succeeded);

            // Written in the cache before the point, in the batch that the point commits.
            game.UnloadAll();
            game.SetLamp(game.Load(Cached), 0, 2);
            game.UnloadAll();
            game.Load([Origin, new ChunkCoordinate(1, 0, 0)]);
            game.Tick();
            chunk = game.Load(Origin);
            pig = game.Find(1);
            game.SetLamp(chunk, 0, 2);
            game.Move(pig, WorldPosition.FromBlocks(65, 1, 1));
            game.World.Set(pig, game.Health, new Health { Value = 2 });
            game.Ledger.Values[SaveDomain.World] = 2;
            game.Participants[SaveDomainKind.World].MarkChanged();
            armed = true;
            Assert.Equal(crashAt < 0, game.Save().Succeeded);
            armed = false;
        }

        journalWritten = steps.IndexOf(CommitStep.JournalWritten);
        journalFlushed = steps.IndexOf(CommitStep.JournalFlushed);
        return steps.Count;
    }
}
