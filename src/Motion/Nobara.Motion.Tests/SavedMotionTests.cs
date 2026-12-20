// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Motion.Tests.Support;
using Nobara.Physics;
using Nobara.Physics.Bepu;
using Nobara.Save;
using Nobara.Save.Tests.Support;
using Nobara.Voxel;

namespace Nobara.Motion.Tests;

/// <summary>The grids that Motion moves, saved by nSave and loaded again with their body.</summary>
[Collection(Serial.Name)]
public sealed class SavedMotionTests
{
    private const string Blocks = """
        <Block><Name>Stone</Name><Content><Shape>shape:nobara.cube</Shape></Content><Properties><Weight>2500</Weight></Properties></Block>
        """;

    // Grids far from each other, so that they never touch.
    private static readonly WorldPosition[] Places = [WorldPosition.FromBlocks(4, 10, 4), WorldPosition.FromBlocks(12, 10, 4), WorldPosition.FromBlocks(20, 10, 4), WorldPosition.FromBlocks(28, 10, 4)];

    private readonly MemoryStorageBackend _backend = new();

    [Fact]
    public void AGridReturnsWithItsBodyItsModeAndItsVelocity()
    {
        var thrown = new Vector3(0.5f, 0.25f, 0);
        var spin = new Vector3(0, 0.75f, 0);
        Vector3 spinOfSecond = spin;
        GridMotionState[] before;
        using (var game = new Game(_backend, create: true))
        {
            game.Load();
            Grid[] grids = [.. Places.Select(game.Create)];
            game.Motion.Add(grids[0]);
            game.Motion.SetGravityScale(grids[0], 0);
            game.Motion.SetVelocity(grids[0], thrown, spin);
            game.Motion.Add(grids[1], GridMotionMode.Kinematic);
            game.Motion.SetVelocity(grids[1], Vector3.Zero, spin);
            game.Motion.Add(grids[2]);
            game.Motion.Freeze(grids[2]);
            game.Harness.Tick(game.Engine);
            Assert.True(game.Save().Succeeded);
            before = [.. grids[..3].Select(game.Motion.GetState)];

            // They leave memory with the terrain, and return.
            game.Unload();
            Assert.Empty(game.Motion.Grids);
            game.Load();
            Verify(game);

            // The point comes before the step that applies this velocity.
            Grid first = game.Grids.Single(g => g.Transform.Position.Local.X < 8);
            game.Motion.SetVelocity(first, thrown, spin);

            // Nor does one that a freeze cleared come back once the grid is released.
            Grid turning = game.Grids.Single(g => g.Transform.Position.Local.X is > 8 and < 16);
            game.Motion.SetVelocity(turning, thrown, Vector3.Zero);
            game.Motion.Freeze(turning);
            game.Motion.Release(turning);
            Assert.True(game.Save().Succeeded);
            spinOfSecond = Vector3.Zero;
        }

        using var second = new Game(_backend, create: false);
        second.Load();
        Verify(second);

        void Verify(Game game)
        {
            game.Harness.TickUntil(game.Engine, () => game.Grids.Count == Places.Length);
            game.Harness.Tick(game.Engine);
            Grid[] grids = [.. game.Grids.OrderBy(g => g.Transform.Position.Local.X)];
            GridMotionState[] after = [.. grids[..3].Select(game.Motion.GetState)];
            Assert.Equal([GridMotionMode.Dynamic, GridMotionMode.Kinematic, GridMotionMode.Dynamic], after.Select(s => s.Mode));
            Assert.Equal([false, false, true], after.Select(s => s.IsFrozen));
            Assert.Equal(before.Select(s => (s.Mass, s.Blocks, s.CenterOfMass)), after.Select(s => (s.Mass, s.Blocks, s.CenterOfMass)));
            Assert.True(Vector3.Distance(thrown, after[0].LinearVelocity) < 1e-3f, $"{after[0]} instead of {before[0]}");
            Assert.True(Vector3.Distance(spin, after[0].AngularVelocity) < 1e-2f, $"{after[0].AngularVelocity}");
            Assert.True(Vector3.Distance(spinOfSecond, after[1].AngularVelocity) < 1e-3f, $"{after[1].AngularVelocity}");
            Assert.Equal(Vector3.Zero, after[1].LinearVelocity);
            Assert.False(game.Motion.Contains(grids[3]));

            // Without gravity, the first one goes on; the frozen one stays.
            game.Harness.Tick(game.Engine);
            game.Harness.Tick(game.Engine);
            Assert.True(game.Motion.GetState(grids[0]).LinearVelocity.Y > 0);
            Assert.Equal(before[2].Transform.Position, grids[2].Transform.Position);
        }
    }

    private sealed class Game : IDisposable, IGridOwner
    {
        private static readonly ChunkCoordinate Origin = new(0, 0, 0);
        private ChunkTicket? _ticket;

        public Game(IStorageBackend backend, bool create)
        {
            Harness = new SaveHarness { WithSession = true, Resources = SaveHarness.Compile(Blocks) };
            Harness.Backends.Add(backend);
            Harness.Modules.Add((PhysicsModule.ModuleId, typeof(PhysicsModule)));
            Harness.Modules.Add((BepuModule.ModuleId, typeof(BepuModule)));
            Harness.Modules.Add((MotionModule.ModuleId, typeof(MotionModule)));
            Harness.Setting("voxel.unloadDelay", "0");
            Harness.ChooseWorld = saves =>
            {
                if (create) saves.CreateInNextSession("Motion");
                else saves.OpenInNextSession("Motion");
            };
            Harness.OnInitialize = context => context.Resolve<ISavedGrids>().AddOwner(context, this);
            Engine = Harness.Start();
        }

        public SaveHarness Harness { get; }

        public Engine Engine { get; }

        public List<Grid> Grids { get; } = [];

        public IMotionSystem Motion => Harness.Context.Resolve<IMotionSystem>();

        private IVoxelWorlds Voxels => Harness.Context.Resolve<IVoxelWorlds>();

        private Grid Terrain => Voxels.TryGetTerrain(DimensionId.Default, out Grid? terrain) ? terrain! : throw new InvalidOperationException("No terrain.");

        public void OnLoaded(Grid grid) => Grids.Add(grid);

        public void OnUnloading(Grid grid) => Grids.Remove(grid);

        public Grid Create(WorldPosition position)
        {
            Grid grid = Voxels.CreateGrid(Harness.Context, DimensionId.Default, new GridOptions { Transform = WorldTransform.At(position) });
            uint stone = Harness.Context.Resolve<IBlockRegistry>().Get("block:example.save.stone").DefaultState;
            for (int cell = 0; cell < 2; cell++) grid.Storage.GetOrCreateChunk(Origin).Palette.Set(cell, stone);
            Grids.Add(grid);
            return grid;
        }

        public void Load()
        {
            // Active, so that the bodies there are simulated.
            _ticket = Harness.Context.Resolve<IChunkLoading>().AddTicket(Harness.Context, Terrain, Origin, TicketLevel.Active);
            Harness.TickUntil(Engine, () => Terrain.Storage.TryGetChunk(Origin, out _));
        }

        public void Unload()
        {
            _ticket?.Dispose();
            Harness.TickUntil(Engine, () => Grids.Count == 0);
            Harness.Tick(Engine);
        }

        public SavePointResult Save()
        {
            Task<SavePointResult> point = Harness.Context.Resolve<IWorldSaves>().RequestPoint();
            Harness.TickUntil(Engine, () => point.IsCompleted);
            return point.GetAwaiter().GetResult();
        }

        public void Dispose()
        {
            Engine.Dispose();
            Harness.Dispose();
        }
    }
}
