// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Save.Records;
using Nobara.Save.Tests.Support;
using Nobara.Voxel;

namespace Nobara.Save.Disk.Tests;

/// <summary>Grids on the disk backend, and a crash at every step of the point that moves one out of the pack.</summary>
public sealed class DiskGridTests : GridSuite, IDisposable
{
    private static readonly ChunkCoordinate Origin = new(0, 0, 0);

    private static readonly ChunkCoordinate Tail = new(8, 0, 0);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "nobara-grid-tests", Guid.NewGuid().ToString("N"));
    private DiskStorageBackend? _backend;

    protected override IStorageBackend Backend => _backend ??= new DiskStorageBackend(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void ACrashWhileAGridLeavesThePackNeverLeavesItHalfMoved()
    {
        (int steps, int written, int flushed) = Grow("Steps", crashAt: -1);
        Assert.True(written > 0 && flushed > written && steps > flushed);
        for (int crash = 0; crash < steps; crash++)
        {
            string name = $"Crash {crash}";
            Grow(name, crash);

            var fleet = new Fleet();
            using SaveGame again = Start(Backend, name, create: false, fleet);
            GridRecord record;
            using (var saved = new SavedWorldReader(again))
            {
                record = saved.Grid(1)!;
                bool moved = record.Storage == GridStorageMode.Regions;
                Assert.True(crash < written ? !moved : crash < flushed || moved, $"After a crash at step {crash}, the grid is in {record.Storage}.");
                Assert.Equal(!moved, saved.GridChunk(SaveKeys.PackedGridChunk(DimensionId.Default, 1, Origin)) is not null);
                Assert.Equal(moved, saved.GridChunk(SaveKeys.GridRegionChunk(DimensionId.Default, 1, Origin)) is not null);
                Assert.Equal(moved, saved.GridChunk(SaveKeys.GridRegionChunk(DimensionId.Default, 1, Tail)) is not null);
            }

            again.Load(Origin);
            again.Harness.TickUntil(again.Engine, () => fleet.Grids.Count == 1);
            Assert.Equal(record.Chunks.Count / 3, fleet.Grids[0].Storage.ChunkCount);
            Assert.Equal(again.LampState(record.Storage == GridStorageMode.Regions ? 2 : 1), fleet.Grids[0].GetBlock(default));
        }
    }

    /// <summary>Saves a grid in the pack, makes it too long for it, and saves again, with a crash at a step of the second commit.</summary>
    private (int Steps, int Written, int Flushed) Grow(string name, int crashAt)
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
        using (SaveGame game = Start(backend, name, create: true, new Fleet()))
        {
            game.Load(Origin);
            Grid grid = game.Context.Resolve<IVoxelWorlds>().CreateGrid(game.Context, DimensionId.Default, new GridOptions { Transform = SaveGame.At(WorldPosition.FromBlocks(1, 1, 1)) });
            game.SetLamp(grid.Storage.GetOrCreateChunk(Origin), 0, 1);
            Assert.True(game.Save().Succeeded);
            game.SetLamp(grid.Storage.GetOrCreateChunk(Origin), 0, 2);
            game.SetLamp(grid.Storage.GetOrCreateChunk(Tail), 0, 2);
            armed = true;
            Assert.Equal(crashAt < 0, game.Save().Succeeded);
            armed = false;
        }

        return (steps.Count, steps.IndexOf(CommitStep.JournalWritten), steps.IndexOf(CommitStep.JournalFlushed));
    }

    private static SaveGame Start(IStorageBackend backend, string name, bool create, Fleet fleet) =>
        SaveGame.Start(backend, name, create, configure: game => OnInitialize(game, context => Register(context, fleet)));
}
