// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Mathematics;
using Nobara.Voxel;
using Nobara.World;

namespace Nobara.Fluid.World.Tests;

/// <summary>A sea, a spring, and what a stage that writes the cells by itself gives.</summary>
public sealed class FluidFillTests
{
    private static readonly StageOptions Writes = new() { Reads = [BasinWorld.Heights], Writes = [GenerationData.Blocks, FluidGeneration.Cells] };

    /// <summary>A flat ground whose highest blocks are at a height, with a cave under it.</summary>
    private static Ground Flat(BasinWorld world, int top)
    {
        uint stone = world.State("stone");
        return (x, y, z) => y <= top && !(y is >= -20 and <= -18 && x is >= 4 and <= 8 && z is >= 4 and <= 8) ? stone : 0;
    }

    private static void Fill(BasinWorld world, StageList stages, string fluid, ChunkAction<FluidFill> action, bool isReservoir = false) =>
        stages.Add("example.game.sea", Writes, stage =>
        {
            FluidFill fill = world.Tools.CreateFill(stage.Dimension, world.Fluid(fluid), isReservoir);
            return new ActionStage((in StageChunk chunk) => action(chunk, fill));
        });

    private delegate void ChunkAction<T>(in StageChunk chunk, T value);

    [Theory]
    [InlineData("water")]
    [InlineData("oil")]
    public void ASeaFillsEveryCellUpToItsLevelAndSleeps(string fluid)
    {
        using var world = new BasinWorld(w => Flat(w, -4), (w, stages) => Fill(w, stages, fluid, (in StageChunk chunk, FluidFill fill) => fill.FillUnder(chunk, 2)));
        ChunkCoordinate[] area = BasinWorld.Area(-1, 1, -1, 1);
        world.Hold(area);
        Dictionary<BlockCoordinate, FluidCell> cells = world.Dump(area);

        // Six layers, and the cave.
        Assert.Equal((6 * 96 * 96) + (3 * 25), cells.Count);
        Assert.Equal((-20, 2), (cells.Keys.Min(c => c.Y), cells.Keys.Max(c => c.Y)));
        Assert.All(cells.Values, c => Assert.Equal((255, fluid == "water", false), (c.Amount, c.IsSource, c.IsReservoir)));
        AssertSleeps(world);
        Assert.Equal(cells, world.Dump(area));
    }

    [Fact]
    public void WithTheHeightsOfTheGroundTheCavesStayDry()
    {
        using var world = new BasinWorld(w => Flat(w, -4), (w, stages) => Fill(w, stages, "water", (in StageChunk chunk, FluidFill fill) => fill.FillUnder(chunk, 2, chunk.Read(BasinWorld.Heights)), isReservoir: true));
        ChunkCoordinate[] area = BasinWorld.Area(0, 0, 0, 0);
        world.Hold(area);
        Dictionary<BlockCoordinate, FluidCell> cells = world.Dump(area);
        Assert.Equal(6 * 1024, cells.Count);
        Assert.All(cells.Values, c => Assert.True(c.IsReservoir));
        AssertSleeps(world);
    }

    [Fact]
    public void ACellIsFilledUpToWhatItsBlockLeaves()
    {
        using var world = new BasinWorld(
            w =>
            {
                Ground flat = Flat(w, -4);
                (uint flower, uint slab, uint reed) = (w.State("flower"), w.State("slab"), w.State("reed"));
                return (x, y, z) => (x, y, z) switch { (1, -3, 1) => flower, (5, -3, 1) => slab, (20, -3, 20) => reed, _ => flat(x, y, z) };
            },
            (w, stages) => Fill(w, stages, "water", (in StageChunk chunk, FluidFill fill) => fill.FillUnder(chunk, 0)));
        world.Hold(new ChunkCoordinate(0, -1, 0));
        Assert.Equal((0u, 255), (world.Block(1, -3, 1), world.Get(1, -3, 1).Amount));
        Assert.Equal((world.State("slab"), world.Layer.GetCapacity(world.State("slab")).Amount), (world.Block(5, -3, 1), world.Get(5, -3, 1).Amount));
        Assert.Equal(world.State("reed"), world.Block(20, -3, 20));
        Assert.True(world.Get(20, -3, 20).IsEmpty);
    }

    [Fact]
    public void AFluidStaysInTheBand()
    {
        using var world = new BasinWorld(_ => (_, _, _) => 0, (w, stages) => Fill(w, stages, "water", (in StageChunk chunk, FluidFill fill) =>
        {
            fill.FillUnder(chunk, int.MaxValue);
            Assert.False(fill.TryPlace(chunk, new BlockCoordinate(3, BasinWorld.MaxY + 1, 3)));
            Assert.False(fill.TryPlace(chunk, new BlockCoordinate(3, BasinWorld.MinY - 1, 3)));
            Assert.Throws<ArgumentException>(FillWithTwoHeights(chunk, fill));
        }));
        ChunkCoordinate[] area = [.. BasinWorld.Area(0, 0, 0, 0), new(0, 2, 0), new(0, -3, 0)];
        world.Hold(area);
        Assert.Equal(128 * 1024, world.Dump(area).Count);
        AssertSleeps(world);
    }

    private static Action FillWithTwoHeights(StageChunk chunk, FluidFill fill)
    {
        Exception? thrown = null;
        try
        {
            fill.FillUnder(chunk, 0, [1, 2]);
        }
        catch (ArgumentException exception)
        {
            thrown = exception;
        }

        return () => throw thrown ?? new InvalidOperationException("Nothing was thrown.");
    }

    [Fact]
    public void ASpringRunsOnceItsChunkIsLoaded()
    {
        var spring = new BlockCoordinate(10, 5, 10);
        using var world = new BasinWorld(w => Flat(w, -4), (w, stages) => Fill(w, stages, "water", (in StageChunk chunk, FluidFill fill) =>
        {
            bool isHere = VoxelCoordinates.ToChunk(spring) == chunk.Coordinate;
            Assert.Equal(isHere, fill.TryPlace(chunk, spring));
            Assert.False(fill.TryPlace(chunk, spring));
            Assert.False(fill.TryPlace(chunk, new BlockCoordinate(10, -4, 10)));
        }));
        world.Hold(BasinWorld.Area(0, 0, 0, 0));
        Assert.True(world.Get(10, 5, 10).IsSource);
        world.Until(() => !world.Get(10, -3, 10).IsEmpty);
    }

    [Fact]
    public void ABlockPlacedLaterCutsTheFluid()
    {
        using var world = new BasinWorld(w => Flat(w, -4), (w, stages) =>
        {
            Fill(w, stages, "water", (in StageChunk chunk, FluidFill fill) => fill.FillUnder(chunk, 0));
            uint stone = w.State("stone");
            stages.Add("example.game.pillar", new StageOptions { Writes = [GenerationData.Blocks] }, _ => new ActionStage((in StageChunk chunk) => chunk.TrySetBlock(new BlockCoordinate(7, -2, 7), stone)));
        });
        world.Hold(new ChunkCoordinate(0, -1, 0));
        Assert.True(world.Get(7, -2, 7).IsEmpty);
        Assert.False(world.Get(7, -3, 7).IsEmpty);
    }

    [Fact]
    public void AFluidWithoutItsModuleIsRefused()
    {
        using var world = new BasinWorld(w => Flat(w, 0), null);
        Assert.True(world.Context.Resolve<IWorldGeneration>().TryGet(Nobara.Game.DimensionId.Default, out DimensionGeneration? dimension));
        Assert.Throws<ArgumentNullException>(() => world.Tools.CreateFill(dimension, null!));
        Assert.Throws<ArgumentNullException>(() => world.Tools.CreateFill(null!, world.Fluid("water")));
    }

    /// <summary>Runs 1,000 ticks in which no cell is ever active.</summary>
    internal static void AssertSleeps(BasinWorld world)
    {
        for (int i = 0; i < 1000; i++)
        {
            world.Tick();
            Assert.Equal(0, world.Simulation.Activity.ActiveCells);
        }
    }
}
