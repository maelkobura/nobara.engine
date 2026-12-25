// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Blocks;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Save.Records;
using Nobara.Save.Tests.Schemas;
using Nobara.Voxel;

namespace Nobara.Save.Tests.Support;

/// <summary>A module that owns the grids of the test game, and attaches a number to each.</summary>
internal sealed class Fleet : IGridOwner, IGridContributor<HealthRecord>
{
    /// <summary>Gets the fuel of each grid, saved with it.</summary>
    public Dictionary<Grid, int> Fuel { get; } = [];

    /// <summary>Gets the grids that the module owns.</summary>
    public List<Grid> Grids { get; } = [];

    /// <summary>Gets or sets whether every call fails.</summary>
    public bool Fails { get; set; }

    /// <summary>Gets or sets what the module does with a grid that leaves.</summary>
    public Action<Grid>? Leaving { get; set; }

    public int Loaded { get; private set; }

    public int Unloaded { get; private set; }

    public void OnLoaded(Grid grid)
    {
        Loaded++;
        Grids.Add(grid);
        if (Fails) throw new InvalidOperationException("The fleet refuses the grid.");
    }

    public void OnUnloading(Grid grid)
    {
        Unloaded++;
        Grids.Remove(grid);
        Leaving?.Invoke(grid);
    }

    public HealthRecord? Capture(Grid grid) =>
        Fails ? throw new InvalidOperationException("The fleet cannot be captured.") : Fuel.TryGetValue(grid, out int fuel) ? new HealthRecord { Value = fuel } : null;

    public void Load(Grid grid, HealthRecord message, uint version) =>
        Fuel[grid] = Fails ? throw new InvalidOperationException("The fleet refuses the fuel.") : message.Value;
}

/// <summary>
/// What a game gets back of its grids other than the terrains, on any
/// backend: each returns where it was, with its blocks, once the loaded
/// terrain reaches it, and the references between entities survive those that
/// are not in memory. The tests of each backend run this suite.
/// </summary>
public abstract class GridSuite
{
    private const string WorldName = "Fleet";

    private static readonly ChunkCoordinate Origin = new(0, 0, 0);
    private static readonly ChunkCoordinate Far = new(40, 0, 0);

    private readonly Fleet _fleet = new();

    /// <summary>Gets the backend of the test: the same for every engine of a test.</summary>
    protected abstract IStorageBackend Backend { get; }

    [Fact]
    public void BlockDataChangedInPlaceIsSavedWithItsGrid()
    {
        using (SaveGame game = Start(create: true))
        {
            game.Load(Origin);
            Grid grid = Create(game, WorldTransform.At(WorldPosition.FromBlocks(10, 3, 4)), (Origin, 3));
            Assert.True(game.Save().Succeeded);

            int[] box = [1];
            Chunk chunk = grid.Storage.GetOrCreateChunk(Origin);
            Assert.True(chunk.AttachBlockData(SaveGame.Box, 0, box));
            Assert.True(game.Save().Succeeded);
            box[0] = 2;
            chunk.MarkBlockDataChanged();
            Assert.True(game.Save().Succeeded);
        }

        using SaveGame second = Start(create: false);
        second.Load(Origin);
        second.Harness.TickUntil(second.Engine, () => _fleet.Grids.Count == 1);
        Assert.Equal([2], _fleet.Grids[0].Storage.GetOrCreateChunk(Origin).GetBlockData(SaveGame.Box, 0));
    }

    [Fact]
    public void AChannelWrittenInPlaceIsSavedWithItsGrid()
    {
        using (SaveGame game = Start(create: true))
        {
            game.Load(Origin);
            Grid grid = Create(game, WorldTransform.At(WorldPosition.FromBlocks(10, 3, 4)), (Origin, 3));
            Assert.True(game.Save().Succeeded);

            game.DampWriter.Set(grid.Storage.GetOrCreateChunk(Origin), 7, 9);
            Assert.True(game.Save().Succeeded);
        }

        using SaveGame second = Start(create: false);
        second.Load(Origin);
        second.Harness.TickUntil(second.Engine, () => _fleet.Grids.Count == 1);
        Assert.Equal(9u, _fleet.Grids[0].Storage.GetOrCreateChunk(Origin).GetChannel(SaveGame.Damp, 7));
    }

    [Fact]
    public void TheBlocksOfAModuleThatIsRemovedComeBackWithItInAGrid()
    {
        ulong id;
        ChunkRecord before;
        using (SaveGame game = Start(create: true, blocks: SaveGame.Anvil + SaveGame.Lamp))
        {
            game.Load(Origin);
            Grid grid = Create(game, WorldTransform.At(WorldPosition.FromBlocks(10, 3, 4)), (Origin, 3));
            grid.Storage.GetOrCreateChunk(Origin).SetState(1, game.Blocks.Get("block:example.save.anvil").FirstState + 6);
            Assert.True(game.Context.Resolve<IBlockTicks>().Schedule(grid, new BlockCoordinate(1, 0, 0), 500));
            Assert.True(game.Save().Succeeded);
            id = IdOf(game, grid);
            before = Saved(game);
        }

        using (SaveGame game = Start(create: false))
        {
            game.Load(Origin);
            game.Harness.TickUntil(game.Engine, () => _fleet.Grids.Count == 1);
            Chunk chunk = _fleet.Grids[0].Storage.GetOrCreateChunk(Origin);
            Assert.Equal(game.Blocks.Placeholder.DefaultState, chunk.GetState(1));
            Assert.Equal(0, game.Context.Resolve<IBlockTicks>().CountScheduled(_fleet.Grids[0], Origin));
            Assert.Single(game.Harness.Log.Entries, e => e.Level == Core.Logging.LogLevel.Warning && e.Message.Contains("block:example.save.anvil", StringComparison.Ordinal));

            // The chunk is written again, with another lamp.
            chunk.SetState(0, game.LampState(5));
            Assert.True(game.Save().Succeeded);
            ChunkRecord after = Saved(game);
            Assert.NotEqual(before.Voxel, after.Voxel);
            Assert.Contains("block:example.save.anvil[wear=6]", after.BlockStates);
            _fleet.Grids.Clear();
        }

        using SaveGame last = Start(create: false, blocks: SaveGame.Anvil + SaveGame.Lamp);
        last.Load(Origin);
        last.Harness.TickUntil(last.Engine, () => _fleet.Grids.Count == 1);
        Chunk back = _fleet.Grids[0].Storage.GetOrCreateChunk(Origin);
        Assert.Equal(last.Blocks.Get("block:example.save.anvil").FirstState + 6, back.GetState(1));
        Assert.Equal(last.LampState(5), back.GetState(0));
        Assert.Equal(1, last.Context.Resolve<IBlockTicks>().CountScheduled(_fleet.Grids[0], Origin));

        ChunkRecord Saved(SaveGame game)
        {
            using var saved = new SavedWorldReader(game);
            return saved.GridChunk(SaveKeys.PackedGridChunk(DimensionId.Default, id, Origin))!;
        }
    }

    [Fact]
    public void ASmallGridReturnsFromThePackWhenTheTerrainReachesIt()
    {
        var transform = new WorldTransform(WorldPosition.FromBlocks(10.25, 3.5, 4), Quaternion.CreateFromYawPitchRoll(0.5f, 0.25f, 0), Vector3.One);
        ulong id;
        using (SaveGame game = Start(create: true))
        {
            game.Load(Origin);
            Grid grid = Create(game, transform, (new ChunkCoordinate(0, 0, 0), 3), (new ChunkCoordinate(-1, 0, 0), 4));
            _fleet.Fuel[grid] = 12;
            game.World.Add(grid.Entity, game.Health, new Health { Value = 8, Maximum = 9 });
            SavePointResult point = game.Save();
            Assert.Equal((true, 1, 2), (point.Succeeded, point.Grids, point.Chunks));
            id = IdOf(game, grid);
            using (var saved = new SavedWorldReader(game))
            {
                GridRecord record = saved.Grid(id)!;
                Assert.Equal(GridStorageMode.Pack, record.Storage);
                Assert.Equal([-1, 0, 0, 0, 0, 0], record.Chunks);
                Assert.Equal(SaveHarness.TestModuleId, record.Owner);
                Assert.NotNull(saved.GridChunk(SaveKeys.PackedGridChunk(DimensionId.Default, id, new ChunkCoordinate(-1, 0, 0))));
            }

            // Nothing changed: nothing is written.
            Assert.Equal((0, 0), (game.Save().Grids, game.Saves.LastPoint!.Chunks));

            // It changes, leaves memory with the terrain, and returns as it left.
            grid.Storage.GetOrCreateChunk(Origin).SetState(5, game.LampState(6));
            _fleet.Fuel[grid] = 13;
            LetGridsLeave(game, 0);
            Assert.Equal((1, 0), (_fleet.Unloaded, _fleet.Grids.Count));
            game.Load(Origin);
            Verify(game, 6);
            Assert.True(game.Save().Succeeded);
            Assert.Equal((0, 0), (game.Save().Grids, game.Saves.LastPoint!.Chunks));
            game.EndSession();
        }

        // Every state of the lamp has another index here, and a terrain loaded elsewhere does not reach the grid.
        _fleet.Fuel.Clear();
        using SaveGame second = Start(create: false, blocks: SaveGame.Anvil + SaveGame.Lamp);
        second.Load(Far);
        second.Tick(70);
        Assert.Empty(_fleet.Grids);
        Assert.Equal((true, 0), (second.Save().Succeeded, second.Saves.LastPoint!.Grids));
        second.Load(Origin);
        Verify(second, 6);
        Assert.Equal((0, 0), (second.Save().Grids, second.Saves.LastPoint!.Chunks));

        void Verify(SaveGame game, int added)
        {
            game.Harness.TickUntil(game.Engine, () => _fleet.Grids.Count == 1);
            Grid grid = _fleet.Grids[0];
            Assert.Equal((id, SaveHarness.TestModuleId, 2, 13), (IdOf(game, grid), grid.OwnerModuleId, grid.Storage.ChunkCount, _fleet.Fuel[grid]));
            Assert.Equal(transform, grid.Transform);
            Assert.Equal(new Health { Value = 8, Maximum = 9 }, game.World.Read(grid.Entity, game.Health));
            Assert.Equal([game.LampState(3), game.LampState(4), game.LampState(added)], [Lamp(grid, new(0, 0, 0)), Lamp(grid, new(-1, 0, 0)), Lamp(grid, new(0, 0, 0), 5)]);
        }
    }

    [Fact]
    public void AGridThatCrossesTheSizeOfARegionMovesAsAWhole()
    {
        ulong id;
        var tail = new ChunkCoordinate(8, 0, 0);
        using (SaveGame game = Start(create: true))
        {
            game.Load(Origin);
            Grid grid = Create(game, SaveGame.At(WorldPosition.FromBlocks(1, 1, 1)), (Origin, 1), (new ChunkCoordinate(7, 0, 0), 2));
            game.Save();
            id = IdOf(game, grid);
            AssertStored(game, GridStorageMode.Pack, [Origin, new(7, 0, 0)]);

            // One chunk too long: regions from the next point on, and nothing left in the pack.
            Put(game, grid, tail, 3);
            Assert.Equal((true, 3), (game.Save().Succeeded, game.Saves.LastPoint!.Chunks));
            AssertStored(game, GridStorageMode.Regions, [Origin, new(7, 0, 0), tail]);

            // It shrinks a little and stays there, so that one near the limit does not move at each point.
            Clear(grid, tail);
            Assert.Equal((true, 0), (game.Save().Succeeded, game.Saves.LastPoint!.Chunks));
            AssertStored(game, GridStorageMode.Regions, [Origin, new(7, 0, 0)]);

            Clear(grid, new(7, 0, 0));
            Put(game, grid, new(3, 0, 0), 4);
            Assert.Equal((true, 2), (game.Save().Succeeded, game.Saves.LastPoint!.Chunks));
            AssertStored(game, GridStorageMode.Pack, [Origin, new(3, 0, 0)]);

            Put(game, grid, new(-9, 2, 17), 5);
            game.Save();
            AssertStored(game, GridStorageMode.Regions, [new(-9, 2, 17), Origin, new(3, 0, 0)]);
            game.EndSession();
        }

        using SaveGame second = Start(create: false);
        second.Load(Origin);
        second.Harness.TickUntil(second.Engine, () => _fleet.Grids.Count == 1);
        Assert.Equal([second.LampState(1), second.LampState(4), second.LampState(5)], [Lamp(_fleet.Grids[0], Origin), Lamp(_fleet.Grids[0], new(3, 0, 0)), Lamp(_fleet.Grids[0], new(-9, 2, 17))]);

        void AssertStored(SaveGame game, GridStorageMode storage, ChunkCoordinate[] chunks)
        {
            using var saved = new SavedWorldReader(game);
            GridRecord record = saved.Grid(id)!;
            Assert.Equal(storage, record.Storage);
            Assert.Equal(chunks, GridRecords.ChunksOf(record));
            ChunkCoordinate[] all = [Origin, new(3, 0, 0), new(7, 0, 0), tail, new(-9, 2, 17)];
            foreach (ChunkCoordinate chunk in all)
            {
                bool kept = chunks.Contains(chunk);
                Assert.Equal(kept && storage == GridStorageMode.Pack, saved.GridChunk(SaveKeys.PackedGridChunk(DimensionId.Default, id, chunk)) is not null);
                Assert.Equal(kept && storage == GridStorageMode.Regions, saved.GridChunk(SaveKeys.GridRegionChunk(DimensionId.Default, id, chunk)) is not null);
            }
        }
    }

    [Fact]
    public void ASplitAMergeAndADestructionReachTheSaveAtTheNextPoint()
    {
        using (SaveGame game = Start(create: true))
        {
            game.Load(Origin);
            Grid ship = Create(game, SaveGame.At(WorldPosition.FromBlocks(1, 1, 1)), (Origin, 1));
            Put(game, ship, Origin, 2, 5);
            Grid doomed = Create(game, SaveGame.At(WorldPosition.FromBlocks(9, 1, 1)), (Origin, 7));
            game.Save();
            (ulong shipId, ulong doomedId) = (IdOf(game, ship), IdOf(game, doomed));

            IVoxelWorlds voxels = game.Context.Resolve<IVoxelWorlds>();
            Grid part = voxels.Split(game.Context, ship, [new BlockCoordinate(5, 0, 0)]);
            _fleet.Grids.Add(part);
            Destroy(game, doomed);
            game.Harness.TickUntil(game.Engine, () => part.GetBlock(new BlockCoordinate(5, 0, 0)) != 0);

            // The record of the ship is the same: only its chunk changed.
            Assert.Equal((1, 2), (game.Save().Grids, game.Saves.LastPoint!.Chunks));
            ulong partId = IdOf(game, part);
            using (var saved = new SavedWorldReader(game))
            {
                Assert.Equal((true, true, true), (saved.Grid(shipId) is not null, saved.Grid(partId) is not null, saved.Grid(doomedId) is null));
                Assert.Null(saved.GridChunk(SaveKeys.PackedGridChunk(DimensionId.Default, doomedId, Origin)));
            }

            game.EndSession();
        }

        using (SaveGame game = Start(create: false))
        {
            game.Load(Origin);
            game.Harness.TickUntil(game.Engine, () => _fleet.Grids.Count == 2);
            Grid ship = _fleet.Grids.Single(g => g.GetBlock(default) != 0);
            Grid part = _fleet.Grids.Single(g => g != ship);
            Assert.Equal((game.LampState(1), 0U), (ship.GetBlock(default), ship.GetBlock(new BlockCoordinate(5, 0, 0))));
            Assert.Equal((0U, game.LampState(2)), (part.GetBlock(default), part.GetBlock(new BlockCoordinate(5, 0, 0))));

            _fleet.Grids.Remove(part);
            game.Context.Resolve<IVoxelWorlds>().Merge(game.Context, ship, part, 0, new BlockCoordinate(1, 0, 0));
            game.Harness.TickUntil(game.Engine, () => part.IsDestroyed && ship.GetBlock(new BlockCoordinate(6, 0, 0)) != 0);
            game.Save();
            game.EndSession();
        }

        using SaveGame last = Start(create: false);
        last.Load(Origin);
        last.Harness.TickUntil(last.Engine, () => _fleet.Grids.Count == 1);
        last.Tick(5);
        Assert.Equal(last.LampState(2), Assert.Single(_fleet.Grids).GetBlock(new BlockCoordinate(6, 0, 0)));
    }

    [Fact]
    public void AGridReturnsToItsPlaceABillionBlocksAway()
    {
        WorldPosition[] places =
        [
            new(31_250_000, 1, -31_250_000, new Vector3(0.125f, 31.75f, 5.5f)),
            new(-31_250_000, -2, 31_250_000, new Vector3(31.875f, 0.25f, 0.0625f)),
        ];
        ChunkCoordinate[] chunks = [.. places.Select(p => new ChunkCoordinate(p.ChunkX, p.ChunkY, p.ChunkZ))];
        using (SaveGame game = Start(create: true))
        {
            game.Load(chunks);
            foreach (WorldPosition place in places) Create(game, SaveGame.At(place), (Origin, 1));
            game.Save();
            game.EndSession();
        }

        using SaveGame second = Start(create: false);
        second.Load(Origin);
        second.Tick(5);
        Assert.Empty(_fleet.Grids);
        second.Load(chunks);
        second.Harness.TickUntil(second.Engine, () => _fleet.Grids.Count == 2);
        Assert.Equal(places.OrderBy(p => p.ChunkX), _fleet.Grids.Select(g => g.Transform.Position).OrderBy(p => p.ChunkX));
    }

    [Fact]
    public void FiveHundredGridsComeBack()
    {
        using (SaveGame game = Start(create: true))
        {
            game.Load(Origin);
            for (int i = 0; i < 500; i++) _fleet.Fuel[Create(game, SaveGame.At(WorldPosition.FromBlocks(i % 30, i / 30, 1)), (Origin, i % 16))] = i;
            Assert.Equal((true, 500), (game.Save().Succeeded, game.Saves.LastPoint!.Grids));
            game.EndSession();
        }

        _fleet.Fuel.Clear();
        using SaveGame second = Start(create: false, blocks: SaveGame.Anvil + SaveGame.Lamp);
        second.Load(Origin);
        second.Harness.TickUntil(second.Engine, () => _fleet.Grids.Count == 500);
        Assert.Equal(Enumerable.Range(0, 500), _fleet.Fuel.Values.Order());
        Assert.All(_fleet.Fuel, pair => Assert.Equal(second.LampState(pair.Value % 16), Lamp(pair.Key, Origin)));
        Assert.Equal(0, second.Save().Grids);
    }

    [Fact]
    public void AnExcludedGridIsNotSavedAndAnEmptyOneNeither()
    {
        using SaveGame game = Start(create: true);
        game.Load(Origin);
        ISavedGrids grids = game.Context.Resolve<ISavedGrids>();
        Grid brief = Create(game, SaveGame.At(WorldPosition.FromBlocks(1, 1, 1)), (Origin, 1));
        grids.Exclude(brief);
        Create(game, SaveGame.At(WorldPosition.FromBlocks(2, 1, 1)));
        Grid saved = Create(game, SaveGame.At(WorldPosition.FromBlocks(3, 1, 1)), (Origin, 1));
        Assert.Equal(1, game.Save().Grids);
        ulong id = IdOf(game, saved);

        grids.Exclude(saved);
        Assert.Equal((true, 0), (game.Save().Succeeded, game.Saves.LastPoint!.Grids));
        using (var reader = new SavedWorldReader(game)) Assert.Null(reader.Grid(id));

        // nSave leaves it alone from then on.
        game.UnloadAll();
        game.Tick(70);
        Assert.False(brief.IsDestroyed || saved.IsDestroyed);
        Assert.Throws<InvalidOperationException>(() => grids.AddOwner(game.Context, _fleet));
    }

    [Fact]
    public void AGridCreatedAwayFromTheLoadedTerrainStaysUntilItWasReached()
    {
        using SaveGame game = Start(create: true);
        Grid grid = Create(game, SaveGame.At(WorldPosition.FromBlocks(1, 1, 1)), (Origin, 1));
        game.Tick(70);
        Assert.False(grid.IsDestroyed);
        game.Load(Origin);
        game.Tick(35);
        LetGridsLeave(game, 0);
        Assert.True(grid.IsDestroyed);
        Assert.True(game.Save().Succeeded);
        Assert.Equal(1, game.Saves.LastPoint!.Grids);
    }

    [Fact]
    public void AGridThatTheTerrainLeavesRightAfterItsCreationLeavesToo()
    {
        using SaveGame game = Start(create: true, configure: g => g.Harness.Setting("voxel.unloadDelay", "0"));

        // nSave looks at the grids every 30 ticks: some of these come and go between two looks.
        for (int i = 0; i < 10; i++)
        {
            game.Load(Origin);
            game.Tick(i * 3);
            Create(game, SaveGame.At(WorldPosition.FromBlocks(1, 1, 1)), (Origin, 1));
            LetGridsLeave(game, 0);
        }
    }

    [Fact]
    public void AGridWhoseOwnerDoesNotTakeItBackIsHeldAndKeepsWhatItHad()
    {
        ulong id;
        using (SaveGame game = Start(create: true))
        {
            game.Load(Origin);
            Grid grid = Create(game, SaveGame.At(WorldPosition.FromBlocks(1, 1, 1)), (Origin, 1));
            _fleet.Fuel[grid] = 21;
            game.Save();
            id = IdOf(game, grid);
            game.EndSession();
        }

        // Neither the owner nor the contributor is registered.
        using (SaveGame game = SaveGame.Start(Backend, WorldName, create: false))
        {
            game.Load(Origin);
            IVoxelWorlds voxels = game.Context.Resolve<IVoxelWorlds>();
            game.Harness.TickUntil(game.Engine, () => voxels.Grids.Count == 2);
            Grid grid = voxels.Grids.Single(g => !g.IsTerrain);
            Assert.Equal(SaveModule.ModuleId, grid.OwnerModuleId);
            Assert.Contains(game.Harness.Log.Entries, e => e.ToString().Contains("does not take them back", StringComparison.Ordinal));
            grid.Storage.GetOrCreateChunk(Origin).SetState(0, game.LampState(2));
            Assert.Equal(0, game.Save().Grids);
            LetGridsLeave(game, 0);
            game.Load(Origin);
            game.Harness.TickUntil(game.Engine, () => voxels.Grids.Count == 2);
            game.EndSession();
            Assert.DoesNotContain(voxels.Grids, g => !g.IsTerrain);
        }

        using SaveGame last = Start(create: false);
        last.Load(Origin);
        last.Harness.TickUntil(last.Engine, () => _fleet.Grids.Count == 1);
        Grid back = _fleet.Grids[0];
        Assert.Equal((id, 21, last.LampState(2)), (IdOf(last, back), _fleet.Fuel[back], Lamp(back, Origin)));
    }

    [Fact]
    public void AModuleThatThrowsDoesNotCostItsGrids()
    {
        Action<SaveGame> disable = game => game.Harness.ErrorPolicy = Formats.Policy.Log;
        using (SaveGame game = Start(create: true, configure: disable))
        {
            game.Load(Origin);
            _fleet.Fuel[Create(game, SaveGame.At(WorldPosition.FromBlocks(1, 1, 1)), (Origin, 1))] = 5;
            game.Save();
            _fleet.Fails = true;

            // The save keeps the section that it had.
            Assert.Equal((true, 0), (game.Save().Succeeded, game.Saves.LastPoint!.Grids));
            Assert.Contains(game.Harness.Log.Entries, e => e.ToString().Contains("fuel", StringComparison.Ordinal) && e.Exception is not null);
            game.EndSession();
        }

        _fleet.Fuel.Clear();
        using (SaveGame second = Start(create: false, configure: disable))
        {
            second.Load(Origin);
            second.Harness.TickUntil(second.Engine, () => _fleet.Grids.Count == 1);
            Assert.Equal(second.LampState(1), Lamp(_fleet.Grids[0], Origin));
            second.Tick(3);
            Assert.Contains(second.Harness.Log.Entries, e => e.Exception?.ToString().Contains("refuses the grid", StringComparison.Ordinal) == true);

            // The section that the module did not take stays in the save, until it makes another.
            _fleet.Fails = false;
            Put(second, _fleet.Grids[0], Origin, 2);
            Assert.True(second.Save().Succeeded);
            second.EndSession();
        }

        using SaveGame third = Start(create: false);
        third.Load(Origin);
        third.Harness.TickUntil(third.Engine, () => _fleet.Grids.Count == 1);
        Assert.Equal(5, _fleet.Fuel[_fleet.Grids[0]]);
    }

    [Fact]
    public void ABatchThatWaitsAppliesBeforeItsGridLeaves()
    {
        using SaveGame game = Start(create: true);
        IVoxelBatches batches = game.Context.Resolve<IVoxelBatches>();
        game.Load(Origin);
        Grid ship = Create(game, SaveGame.At(WorldPosition.FromBlocks(1, 1, 1)), (Origin, 1));
        game.Tick(35);
        _fleet.Leaving = grid =>
        {
            batches.Place(grid, BlockActor.OfCommand("test"), BlockCause.Command, [new BlockPlacement(new BlockCoordinate(3 + _fleet.Unloaded, 0, 0), game.LampState(3))]);
            Assert.True(batches.HasPending(grid));
        };
        LetGridsLeave(game, 0);
        Assert.True(ship.IsDestroyed);
        Assert.Equal(1, _fleet.Unloaded);
        game.Load(Origin);
        game.Harness.TickUntil(game.Engine, () => _fleet.Grids.Count == 1);
        Assert.Equal(game.LampState(3), Lamp(_fleet.Grids[0], Origin, 4));

        // The session ends while the grid, which its module forgot, waits for the batch.
        game.UnloadAll();
        game.Harness.TickUntil(game.Engine, () => _fleet.Unloaded == 2);
        game.EndSession();
        Assert.DoesNotContain(game.Context.Resolve<IVoxelWorlds>().Grids, g => !g.IsTerrain);
    }

    [Fact]
    public void ASplitOrAMergeUnderWayEndsBeforeItsGridsLeave()
    {
        using SaveGame game = Start(create: true);
        IVoxelWorlds voxels = game.Context.Resolve<IVoxelWorlds>();
        game.Load(Origin);
        Grid ship = Create(game, SaveGame.At(WorldPosition.FromBlocks(1, 1, 1)), (Origin, 1));
        Put(game, ship, Origin, 2, 5);
        game.Tick(35);

        // The block of the split is in one grid only.
        Grid? part = null;
        _fleet.Leaving = grid => part = voxels.Split(game.Context, grid, [new BlockCoordinate(5, 0, 0)]);
        Grid whole = ship;
        game.UnloadAll();
        game.Harness.TickUntil(game.Engine, () => whole.IsDestroyed);
        _fleet.Grids.Add(part!);
        _fleet.Leaving = null;
        game.Load(Origin);
        game.Harness.TickUntil(game.Engine, () => _fleet.Grids.Count == 2);
        ship = _fleet.Grids.Single(g => g != part);
        Assert.Equal((game.LampState(1), 0U), (Lamp(ship, Origin), Lamp(ship, Origin, 5)));
        Assert.Equal((0U, game.LampState(2)), (Lamp(part!, Origin), Lamp(part!, Origin, 5)));
        game.Tick(35);

        // Merged as both leave, they come back as one.
        bool isMerged = false;
        _fleet.Leaving = _ =>
        {
            if (!isMerged) voxels.Merge(game.Context, ship, part!, 0, new BlockCoordinate(1, 0, 0));
            isMerged = true;
        };
        LetGridsLeave(game, 0);
        Assert.True(game.Save().Succeeded);
        game.Load(Origin);
        game.Harness.TickUntil(game.Engine, () => _fleet.Grids.Count == 1);
        game.Tick(5);
        ship = Assert.Single(_fleet.Grids);
        Assert.Equal((game.LampState(1), game.LampState(2)), (Lamp(ship, Origin), Lamp(ship, Origin, 6)));
    }

    [Fact]
    public void AGridDestroyedAsAnotherOneLeavesIsGoneFromTheSave()
    {
        using SaveGame game = Start(create: true);
        game.Load(Origin);
        Grid[] grids = [Create(game, SaveGame.At(WorldPosition.FromBlocks(1, 1, 1)), (Origin, 1)), Create(game, SaveGame.At(WorldPosition.FromBlocks(9, 1, 1)), (Origin, 2))];
        game.Save();
        ulong[] ids = [.. grids.Select(g => IdOf(game, g))];
        game.Tick(35);
        _fleet.Leaving = grid =>
        {
            foreach (Grid other in grids.Where(g => g != grid && !g.IsDestroyed)) Destroy(game, other);
        };
        LetGridsLeave(game, 0);
        Assert.Equal(1, _fleet.Unloaded);
        Assert.True(game.Save().Succeeded);
        using var saved = new SavedWorldReader(game);
        Assert.Single(ids, id => saved.Grid(id) is not null);
    }

    [Fact]
    public void AGridThatDoesNotLeaveAfterAllIsGivenBack()
    {
        using SaveGame game = Start(create: true);
        game.Load(Origin);
        Grid grid = Create(game, SaveGame.At(WorldPosition.FromBlocks(1, 1, 1)), (Origin, 1));
        game.Tick(35);
        _fleet.Leaving = game.Context.Resolve<ISavedGrids>().Exclude;
        game.UnloadAll();
        game.Harness.TickUntil(game.Engine, () => _fleet.Loaded == 1);
        game.Tick(70);
        Assert.Equal((1, false), (_fleet.Unloaded, grid.IsDestroyed));
        Assert.Same(grid, Assert.Single(_fleet.Grids));
    }

    [Fact]
    public void AMoveBetweenTheStoragesThatTheMediumRefusesIsWrittenByTheNextPoint()
    {
        var gated = new GatedBackend(Backend);
        ulong id;
        using (SaveGame game = Start(create: true, backend: gated))
        {
            game.Load(Origin);
            Grid grid = Create(game, SaveGame.At(WorldPosition.FromBlocks(1, 1, 1)), (Origin, 1));
            Assert.True(game.Save().Succeeded);
            id = IdOf(game, grid);
            Put(game, grid, new ChunkCoordinate(8, 0, 0), 2);
            gated.FailWrites = StorageFailure.OutOfSpace;
            Assert.False(game.Save().Succeeded);
            gated.FailWrites = StorageFailure.None;
            Assert.True(game.Save().Succeeded);
            using (var saved = new SavedWorldReader(game))
            {
                Assert.Equal(GridStorageMode.Regions, saved.Grid(id)!.Storage);
                Assert.Null(saved.GridChunk(SaveKeys.PackedGridChunk(DimensionId.Default, id, Origin)));
                Assert.NotNull(saved.GridChunk(SaveKeys.GridRegionChunk(DimensionId.Default, id, Origin)));
            }

            game.EndSession();
        }

        using SaveGame second = Start(create: false);
        second.Load(Origin);
        second.Harness.TickUntil(second.Engine, () => _fleet.Grids.Count == 1);
        Assert.Equal((second.LampState(1), second.LampState(2)), (Lamp(_fleet.Grids[0], Origin), Lamp(_fleet.Grids[0], new ChunkCoordinate(8, 0, 0))));
    }

    [Fact]
    public void AGridWithADamagedRecordIsLeftOutAndStaysInTheSave()
    {
        ulong[] ids;
        using (SaveGame game = Start(create: true))
        {
            game.Load(Origin);
            Grid[] grids = [.. Enumerable.Range(1, 3).Select(i => Create(game, SaveGame.At(WorldPosition.FromBlocks(i * 4, 1, 1)), (Origin, i)))];
            game.Save();
            ids = [.. grids.Select(g => IdOf(game, g))];
            game.EndSession();
        }

        // One cannot be read, and one lists no chunk.
        byte[] damaged = [1, 2, 3, 4];
        using (var world = new SavedWorldReader(Backend, WorldName))
        {
            GridRecord empty = world.Grid(ids[1])!;
            empty.Chunks.Clear();
            world.Overwrite(SaveKeys.Grid(DimensionId.Default, ids[0]), damaged);
            world.Overwrite(SaveKeys.Grid(DimensionId.Default, ids[1]), empty);
        }

        using (SaveGame game = Start(create: false))
        {
            game.Load(Origin);
            game.Harness.TickUntil(game.Engine, () => _fleet.Grids.Count == 1);
            game.Tick(5);
            Assert.Equal(ids[2], IdOf(game, Assert.Single(_fleet.Grids)));
            Assert.Equal(2, game.Harness.Log.Entries.Count(e => e.ToString().Contains("is left out, and stays in the save", StringComparison.Ordinal)));
            Assert.DoesNotContain(IdOf(game, Create(game, SaveGame.At(WorldPosition.FromBlocks(20, 1, 1)), (Origin, 9))), ids);
            Assert.True(game.Save().Succeeded);
            game.EndSession();
        }

        using var saved = new SavedWorldReader(Backend, WorldName);
        Assert.Throws<StorageException>(() => saved.Grid(ids[0]));
        Assert.Empty(saved.Grid(ids[1])!.Chunks);
        Assert.NotNull(saved.GridChunk(SaveKeys.PackedGridChunk(DimensionId.Default, ids[0], Origin)));
    }

    [Fact]
    public void AGridThatLoadsThroughTicketsIsReportedOnceAndNotSaved()
    {
        using SaveGame game = Start(create: true);
        for (int i = 0; i < 2; i++)
        {
            _fleet.Grids.Add(game.Context.Resolve<IVoxelWorlds>().CreateGrid(game.Context, DimensionId.Default, new GridOptions { Transform = SaveGame.At(WorldPosition.FromBlocks(1, 1, 1)), Residency = GridResidency.Tickets }));
        }

        Assert.Equal(0, game.Save().Grids);
        Assert.Single(game.Harness.Log.Entries, e => e.ToString().Contains("loads its chunks through tickets", StringComparison.Ordinal));
    }

    [Fact]
    public void AGridWithADamagedChunkStaysInTheSaveAsItIs()
    {
        StorageKey key;
        using (SaveGame game = Start(create: true))
        {
            game.Load(Origin);
            Grid grid = Create(game, SaveGame.At(WorldPosition.FromBlocks(1, 1, 1)), (Origin, 1), (new ChunkCoordinate(1, 0, 0), 2));
            game.Save();
            key = SaveKeys.PackedGridChunk(DimensionId.Default, IdOf(game, grid), Origin);
            game.EndSession();
        }

        using (var world = new SavedWorldReader(Backend, WorldName)) world.Overwrite(key, [1, 2, 3, 4]);
        using (SaveGame game = Start(create: false))
        {
            game.Load(Origin);
            game.Harness.TickUntil(game.Engine, () => game.Harness.Log.Entries.Any(e => e.ToString().Contains("stays in the save as it is", StringComparison.Ordinal)));
            Assert.Empty(_fleet.Grids);
            Assert.True(game.Save().Succeeded);
            game.EndSession();
        }

        using var saved = new SavedWorldReader(Backend, WorldName);
        Assert.Throws<StorageException>(() => saved.GridChunk(key));
        Assert.NotNull(saved.Grid(1));
    }

    [Fact]
    public void AReferenceFollowsAnEntityThatLeavesAndReturns()
    {
        EntityReference reference;
        using (SaveGame game = Start(create: true))
        {
            IEntityReferences references = game.Context.Resolve<IEntityReferences>();
            game.Load([Origin, Far]);
            EntityId near = game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 1);
            EntityId away = game.SpawnPig(new WorldPosition(Far.X, Far.Y, Far.Z, Vector3.One), 2);
            reference = references.Of(game.World, away);
            Assert.NotEqual(EntityReference.None, reference);
            Assert.Equal((EntityReferenceState.Loaded, away), (references.Resolve(game.World, reference, out EntityId found), found));
            Assert.Equal(EntityReferenceState.None, references.Resolve(game.World, references.Of(game.World, EntityId.Null), out _));
            game.World.Add(near, Guard(game), new Guarded { Target = reference });
            game.Save();
            game.EndSession();
        }

        using (SaveGame game = Start(create: false))
        {
            IEntityReferences references = game.Context.Resolve<IEntityReferences>();
            game.Load(Origin);
            game.Tick();
            EntityId near = game.Find(Assert.Single(game.LivingPigs()).Id);
            Assert.Equal(reference, game.World.Read(near, Guard(game)).Target);
            Assert.Equal((EntityReferenceState.NotLoaded, EntityId.Null), (references.Resolve(game.World, reference, out EntityId found), found));

            // The reference is written again as it was while its target is away.
            game.World.Set(near, game.Health, new Health { Value = 5 });
            game.Save();

            int calls = 0;
            EntityId arrived = default;
            references.WhenLoaded(game.Context, game.World, reference, entity => (arrived, calls) = (entity, calls + 1));
            references.WhenLoaded(game.Context, game.World, reference, _ => calls += 100).Dispose();
            game.Tick(3);
            Assert.Equal(0, calls);
            game.Load(Far);
            game.Tick(3);
            Assert.Equal(1, calls);
            Assert.Equal((EntityReferenceState.Loaded, arrived), (references.Resolve(game.World, reference, out found), found));
            Assert.Equal(2, game.World.Read(found, game.Health).Value);

            // Destroyed, not away: the reference tells it at once, and is saved as none.
            game.World.Destroy(found);
            Assert.Equal(EntityReferenceState.Destroyed, references.Resolve(game.World, reference, out _));
            game.Save();
            Assert.Equal(EntityReferenceState.Destroyed, references.Resolve(game.World, reference, out _));
            game.World.Set(near, game.Health, new Health { Value = 6 });
            game.Save();
            game.EndSession();
        }

        using SaveGame last = Start(create: false);
        last.Load(Origin);
        last.Tick();
        Assert.Equal(EntityReference.None, last.World.Read(last.Find(Assert.Single(last.LivingPigs()).Id), Guard(last)).Target);
    }

    [Fact]
    public void AnEntityAttachedToAGridFindsItsPlaceAgain()
    {
        ulong pigId;
        var seat = new LocalTransform(new Vector3(2, 1, 3), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f), Vector3.One);
        using (SaveGame game = Start(create: true))
        {
            game.Load(Origin);
            Grid grid = Create(game, SaveGame.At(WorldPosition.FromBlocks(4, 4, 4)), (Origin, 1));
            EntityId pig = game.SpawnPig(WorldPosition.FromBlocks(1, 1, 1), 3);
            game.World.Add(pig, Local(game), seat);
            game.World.SetParent(pig, grid.Entity, keepWorldTransform: false);
            game.Tick();
            game.Save();
            pigId = game.LivingPigs().Single().Id;
            Verify(game);

            // Both leave and return, the pig with its chunk, before its grid.
            LetGridsLeave(game, 0);
            game.Load(Origin);
            Verify(game);
            game.EndSession();
        }

        using SaveGame second = Start(create: false);
        second.Load(Origin);
        Verify(second);

        void Verify(SaveGame game)
        {
            game.Harness.TickUntil(game.Engine, () => _fleet.Grids.Count == 1 && game.LivingPigs().Length == 1 && !game.World.GetParent(game.Find(pigId)).IsNull);
            EntityId pig = game.Find(pigId);
            Assert.Equal(_fleet.Grids[0].Entity, game.World.GetParent(pig));
            LocalTransform local = game.World.Read(pig, Local(game));
            Assert.Equal(seat.Position, local.Position);
            Assert.True(MathF.Abs(Quaternion.Dot(seat.Rotation, local.Rotation)) > 0.9999f);
        }
    }

    [Fact]
    public void ReferencesWorkInASessionThatKeepsNoWorld()
    {
        using var harness = new SaveHarness { WithSession = true, Resources = SaveHarness.Compile(SaveGame.Lamp) };
        harness.Backends.Add(Backend);
        ComponentType<Guarded> guarded = default;
        harness.OnInitialize = context =>
        {
            guarded = context.Resolve<IEntityWorlds>().RegisterComponent<Guarded>(context, "example.save.guarded");
            context.Resolve<IPersistentComponents>().Mark(context, guarded, new GuardedConverter());
        };
        using Engine engine = harness.Start();
        IEntityReferences references = harness.Context.Resolve<IEntityReferences>();
        Assert.True(harness.Context.Resolve<IEntityWorlds>().TryGet(DimensionId.Default, out EntityWorld? world));
        EntityId entity = world.Create(world.GetArchetype(guarded));
        EntityReference reference = references.Of(world, entity);
        Assert.Equal(EntityReferenceState.Loaded, references.Resolve(world, reference, out _));
        Assert.Equal(EntityReference.None, references.Of(world, world.Create()));
        world.Destroy(entity);
        Assert.Equal(EntityReferenceState.Destroyed, references.Resolve(world, reference, out _));
    }

    private SaveGame Start(bool create, string blocks = SaveGame.Lamp, Action<SaveGame>? configure = null, IStorageBackend? backend = null)
    {
        _fleet.Grids.Clear();
        return SaveGame.Start(backend ?? Backend, WorldName, create, blocks, game =>
        {
            OnInitialize(game, context => Register(context, _fleet));
            configure?.Invoke(game);
        });
    }

    /// <summary>Registers a fleet, and the component that holds a reference.</summary>
    internal static void Register(ModuleContext context, Fleet fleet)
    {
        context.Resolve<ISavedGrids>().AddOwner(context, fleet);
        context.Resolve<ISaveParticipants>().AddToGrids(context, "fuel", fleet);
        ComponentType<Guarded> guarded = context.Resolve<IEntityWorlds>().RegisterComponent<Guarded>(context, "example.save.guarded");
        context.Resolve<IPersistentComponents>().Mark(context, guarded, new GuardedConverter());
        context.Resolve<IWorldSessions>().SubscribeEnded(context, _ =>
        {
            foreach (Grid grid in fleet.Grids) context.Resolve<IVoxelWorlds>().Destroy(context, grid);
            fleet.Grids.Clear();
        });
    }

    internal static void OnInitialize(SaveGame game, Action<ModuleContext> then)
    {
        Action<ModuleContext>? initialize = game.Harness.OnInitialize;
        game.Harness.OnInitialize = context =>
        {
            initialize?.Invoke(context);
            then(context);
        };
    }

    // Creates a grid with a lamp in the first cell of some chunks.
    private Grid Create(SaveGame game, WorldTransform transform, params (ChunkCoordinate Chunk, int Level)[] lamps)
    {
        Grid grid = game.Context.Resolve<IVoxelWorlds>().CreateGrid(game.Context, DimensionId.Default, new GridOptions { Transform = transform });
        foreach ((ChunkCoordinate chunk, int level) in lamps) Put(game, grid, chunk, level);
        _fleet.Grids.Add(grid);
        return grid;
    }

    private void Destroy(SaveGame game, Grid grid)
    {
        _fleet.Grids.Remove(grid);
        game.Context.Resolve<IVoxelWorlds>().Destroy(game.Context, grid);
    }

    private static void Put(SaveGame game, Grid grid, ChunkCoordinate chunk, int level, int cell = 0) =>
        grid.Storage.GetOrCreateChunk(chunk).SetState(cell, game.LampState(level));

    private static void Clear(Grid grid, ChunkCoordinate chunk) => grid.Storage.GetOrCreateChunk(chunk).SetState(0, 0);

    private static uint Lamp(Grid grid, ChunkCoordinate chunk, int cell = 0) => grid.Storage.TryGetChunk(chunk, out Chunk? found) ? found!.GetState(cell) : 0;

    private static ulong IdOf(SaveGame game, Grid grid) => game.Context.Resolve<IEntityReferences>().Of(game.World, grid.Entity).Id;

    private static ComponentType<Guarded> Guard(SaveGame game) =>
        game.Context.Resolve<IEntityWorlds>().TryGetComponent(out ComponentType<Guarded> guarded) ? guarded : throw new InvalidOperationException("No such component.");

    private static ComponentType<LocalTransform> Local(SaveGame game) => game.Context.Resolve<IEntityWorlds>().LocalTransform;

    // Unloads the terrain, and waits for the grids to follow.
    private static void LetGridsLeave(SaveGame game, int left)
    {
        game.UnloadAll();
        game.Harness.TickUntil(game.Engine, () => game.Context.Resolve<IVoxelWorlds>().Grids.Count(g => !g.IsTerrain) == left);
    }

    /// <summary>An entity that watches another one.</summary>
    internal struct Guarded
    {
        public EntityReference Target;
    }

    private sealed class GuardedConverter : IComponentConverter<Guarded, LeashRecord>
    {
        public LeashRecord Write(in Guarded value, PersistentReferences references) => new() { Target = references.GetId(value.Target) };

        public Guarded Read(LeashRecord message, in Guarded current, uint version, PersistentReferences references) => new() { Target = new EntityReference(message.Target) };
    }
}
