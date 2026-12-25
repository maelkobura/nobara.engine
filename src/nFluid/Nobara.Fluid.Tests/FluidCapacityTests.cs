// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Blocks;
using Nobara.Voxel;

namespace Nobara.Fluid.Tests;

/// <summary>What each shape leaves to fluids: an amount, and openings on its faces.</summary>
public sealed class FluidCapacityTests
{
    private static readonly BlockCoordinate Cell = new(1, 2, 3);

    private static readonly BlockFace[] Sides = [BlockFace.North, BlockFace.East, BlockFace.South, BlockFace.West];

    [Theory]
    [InlineData("stone", 0)]
    [InlineData("torch", 255)]
    [InlineData("sponge", 0)]
    [InlineData("slab", 128)]
    [InlineData("stairs", 64)]
    public void TheCapacityIsWhatTheBoxesLeave(string block, int amount)
    {
        using FluidHarness harness = FluidHarness.Start();
        Grid grid = harness.CreateGrid();
        harness.Place(grid, Cell, harness.State(block));

        FluidCapacity capacity = harness.Layer.GetCapacity(grid, Cell);

        Assert.Equal(amount, capacity.Amount);
        Assert.Equal(block == "torch", capacity.IsDestroyedByFluids);
        Assert.Equal(255, harness.Layer.GetCapacity(grid, new BlockCoordinate(0, 0, 0)).Amount);
        Assert.Equal(0, harness.Layer.GetCapacity(grid, new BlockCoordinate(100, 0, 0)).Amount);
    }

    [Fact]
    public void ASlabIsOpenAboveItsHalf()
    {
        using FluidHarness harness = FluidHarness.Start();
        Grid grid = harness.CreateGrid();
        harness.Place(grid, Cell, harness.State("slab"));
        FluidCapacity slab = harness.Layer.GetCapacity(grid, Cell);

        Assert.All(Sides, side => Assert.Equal(0xFF00, slab.GetOpenings(side)));
        Assert.Equal((0xFFFF, 0), (slab.GetOpenings(BlockFace.Up), slab.GetOpenings(BlockFace.Down)));
        Assert.True(slab.IsOpenTo(BlockFace.Up, FluidCapacity.Air));
        Assert.False(slab.IsOpenTo(BlockFace.Down, FluidCapacity.Air));
        Assert.False(FluidCapacity.Air.IsOpenTo(BlockFace.Up, slab));
        Assert.All(Sides, side => Assert.True(slab.IsOpenTo(side, slab)));
        Assert.False(FluidCapacity.Air.IsOpenTo(BlockFace.North, default));
    }

    [Fact]
    public void TheOpeningsTurnWithTheBlock()
    {
        using FluidHarness harness = FluidHarness.Start();
        Grid grid = harness.CreateGrid();
        IBlockRegistry blocks = harness.Context.Resolve<IBlockRegistry>();
        BlockType stairs = blocks.Get("block:example.game.stairs");
        StateProperty orientation = stairs.GetProperty("orientation");
        var closed = new HashSet<BlockFace>();
        foreach (string name in new[] { "north", "east", "south", "west" })
        {
            harness.Place(grid, Cell, 0);
            harness.Place(grid, Cell, blocks.With(stairs.DefaultState, orientation, orientation.IndexOf(name)));
            FluidCapacity capacity = harness.Layer.GetCapacity(grid, Cell);

            // One side is the high one, and the opposite one is open above the step.
            Assert.Equal(64, capacity.Amount);
            BlockFace high = Assert.Single(Sides, side => capacity.GetOpenings(side) == 0);
            closed.Add(high);
            Assert.Equal(0xFF00, capacity.GetOpenings((BlockFace)(((int)high + 2) % 4)));
            Assert.Equal(8, BitOperations.PopCount(capacity.GetOpenings(BlockFace.Up)));

            // The same stairs side by side join over their steps; a pair turned away from each other does not.
            foreach (BlockFace side in Sides.Where(s => s != high && ((int)s + 2) % 4 != (int)high)) Assert.True(capacity.IsOpenTo(side, capacity));
            Assert.False(capacity.IsOpenTo(high, FluidCapacity.Air));
        }

        Assert.Equal(4, closed.Count);
    }

    [Fact]
    public void OpeningsAreComparedAtTheSamePlaceOfTheTwoCells()
    {
        // A wall on the half of the cell toward the south: seen from the west and from the east, the same half is closed.
        FluidCapacity south = Capacity(new CollisionBox(new Vector3(0, 0, 0.5f), Vector3.One));
        FluidCapacity north = Capacity(new CollisionBox(Vector3.Zero, new Vector3(1, 1, 0.5f)));
        foreach (BlockFace face in new[] { BlockFace.East, BlockFace.West, BlockFace.Up, BlockFace.Down })
        {
            Assert.True(south.IsOpenTo(face, south));
            Assert.False(south.IsOpenTo(face, north));
            Assert.False(north.IsOpenTo(face, south));
        }

        FluidCapacity low = Capacity(new CollisionBox(Vector3.Zero, new Vector3(1, 0.5f, 1)));
        FluidCapacity high = Capacity(new CollisionBox(new Vector3(0, 0.5f, 0), Vector3.One));
        Assert.All(Sides, side => Assert.False(low.IsOpenTo(side, high)));
    }

    [Fact]
    public void BoxesThatOverlapCountOnce()
    {
        var shape = new CollisionShape([
            new CollisionBox(Vector3.Zero, new Vector3(1, 0.5f, 1)),
            new CollisionBox(new Vector3(0, 0.25f, 0), new Vector3(0.5f, 1, 1)),
            new CollisionBox(new Vector3(0, 0, 0.25f), new Vector3(1, 0.5f, 0.5f)),
        ]);

        Assert.Equal(0.75f, CapacityTable.Volume(shape), 5);
        Assert.Equal(0, CapacityTable.Volume(CollisionShape.Empty));
        Assert.Equal(1, CapacityTable.Volume(CollisionShape.FullBlock));
    }

    [Fact]
    public void AShapeThatDependsOnItsDataGivesTheCapacityOfEachBlock()
    {
        using FluidHarness harness = FluidHarness.Start();
        Grid grid = harness.CreateGrid();
        harness.Place(grid, Cell, harness.State("tank"));
        harness.Place(grid, new BlockCoordinate(2, 2, 3), harness.State("tank"));
        Assert.Equal(0, harness.Layer.GetCapacity(grid, Cell).Amount);

        harness.Batches.WriteMetadata(grid, default, BlockCause.Command, [CellMetadataWrite.SetData(Cell, FluidHarness.Room, 0.4f)]);
        harness.Tick();

        Assert.Equal(102, harness.Layer.GetCapacity(grid, Cell).Amount);
        Assert.Equal(0, harness.Layer.GetCapacity(grid, new BlockCoordinate(2, 2, 3)).Amount);

        // The tank shrinks: what no longer fits leaves.
        Fluid oil = harness.Fluid("oil");
        Assert.Equal(102, harness.Layer.Fill(grid, Cell, oil, 200));
        harness.Batches.WriteMetadata(grid, default, BlockCause.Command, [CellMetadataWrite.SetData(Cell, FluidHarness.Room, 0.2f)]);
        harness.Tick();
        Assert.Equal(new FluidCell(oil, 51), harness.Layer.Get(grid, Cell));
    }

    private static FluidCapacity Capacity(params CollisionBox[] boxes) =>
        CapacityTable.Compute(new ShapeEvaluation(new CollisionShape(boxes), FaceMask.Empty, ContactMasks.Empty), isDestroyed: false);
}
