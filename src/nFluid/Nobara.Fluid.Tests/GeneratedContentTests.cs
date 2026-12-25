// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Voxel;

namespace Nobara.Fluid.Tests;

/// <summary>The fluid that a provider gives to a chunk before it enters the world.</summary>
public sealed class GeneratedContentTests
{
    private static readonly ChunkCoordinate Made = new(0, 4, 0);

    private static int Index(int x, int y, int z) => VoxelCoordinates.ToIndex(new LocalBlockCoordinate(x, y, z));

    private static FluidWorld Load(Action<FluidHarness, uint[], FluidCell[]> fill)
    {
        var world = new FluidWorld();
        uint[] states = new uint[Chunk.Volume];
        var cells = new FluidCell[Chunk.Volume];
        fill(world.Harness, states, cells);
        world.Loading.AddProvider(world.Harness.Context, new Provider(world.Harness.Layer, states, cells), priority: 10);
        world.Hold(TicketLevel.Active, Made);
        return world;
    }

    [Fact]
    public void AMassAtRestSleepsAndTheRestIsCutToTheBlocks()
    {
        using FluidWorld world = Load((harness, states, cells) =>
        {
            Array.Fill(states, harness.State("stone"));
            var water = new FluidCell(harness.Fluid("water"), FluidCell.Full, isSource: true);
            (states[Index(5, 5, 5)], states[Index(6, 5, 5)]) = (0, harness.State("slab"));
            cells[Index(5, 5, 5)] = cells[Index(6, 5, 5)] = cells[Index(20, 5, 5)] = water;
        });
        Assert.Equal((255, true), (world.Get(5, 133, 5).Amount, world.Get(5, 133, 5).IsSource));
        Assert.Equal(world.Harness.Layer.GetCapacity(world.Harness.State("slab")).Amount, world.Get(6, 133, 5).Amount);
        Assert.InRange(world.Get(6, 133, 5).Amount, 1, 254);
        Assert.True(world.Get(20, 133, 5).IsEmpty);
        world.Harness.Tick(3);
        Assert.Equal(0, world.Simulation.Activity.ActiveCells);
    }

    [Fact]
    public void AMassClosedByTheBlocksOfAnotherChunkSleepsFromTheStart()
    {
        // The two chunks are the same: stone is on the other side of each border.
        using FluidWorld world = Load((harness, states, cells) =>
        {
            Array.Fill(states, harness.State("stone"));
            foreach (int index in new[] { Index(31, 5, 5), Index(12, 0, 12) })
            {
                states[index] = 0;
                cells[index] = new FluidCell(harness.Fluid("water"), FluidCell.Full, isSource: true);
            }
        });
        foreach (ChunkCoordinate beside in new ChunkCoordinate[] { new(1, 4, 0), new(0, 3, 0) }) world.Hold(TicketLevel.Active, beside);
        for (int i = 0; i < 10; i++)
        {
            Assert.Equal(0, world.Simulation.Activity.ActiveCells);
            world.Harness.Tick();
        }

        Assert.False(world.Get(31, 133, 5).IsEmpty);
    }

    [Fact]
    public void AnUnstableCellRuns()
    {
        using FluidWorld world = Load((harness, _, cells) => cells[Index(5, 5, 5)] = new FluidCell(harness.Fluid("water"), FluidCell.Full, isSource: true));
        world.Harness.Tick(30);
        Assert.False(world.Get(5, 132, 5).IsEmpty);
    }

    [Fact]
    public void ACapacityIsKnownFromAState()
    {
        using var world = new FluidWorld();
        IFluidLayer layer = world.Harness.Layer;
        Assert.Equal(0, layer.GetCapacity(world.Harness.State("stone")).Amount);
        Assert.Equal(255, layer.GetCapacity(0).Amount);
        Assert.True(layer.GetCapacity(world.Harness.State("torch")).IsDestroyedByFluids);
        Assert.Throws<ArgumentOutOfRangeException>(() => layer.GetCapacity(uint.MaxValue));
    }

    private sealed class Provider(IFluidLayer layer, uint[] states, FluidCell[] cells) : IChunkContentProvider
    {
        public ChunkOffer Offer(in ChunkRequest request) => request.IsTerrain && request.Chunk is { X: 0 or 1, Y: 3 or 4, Z: 0 } ? ChunkOffer.Accepted : ChunkOffer.Declined;

        [HotPath]
        public void Produce(in ChunkRequest request, ChunkContent content)
        {
            states.CopyTo(content.States);
            layer.SetContent(content, cells);
        }
    }
}
