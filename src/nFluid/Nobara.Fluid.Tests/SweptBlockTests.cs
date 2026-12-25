// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Voxel;

namespace Nobara.Fluid.Tests;

/// <summary>The blocks that a fluid destroys, which go through the hooks of the game before the fluid enters.</summary>
public sealed class SweptBlockTests
{
    private const string Oil = "<Fluid><Name>Oil</Name><Content><Mode>Volume</Mode></Content></Fluid>";

    private static IBlockHooks Hooks(FluidWorld world) => world.Harness.Context.Resolve<IBlockHooks>();

    private sealed class Handler(Handler.Body body) : IBlockBatchHandler
    {
        public delegate void Body(BlockBatchView view);

        public void Handle(BlockBatchView view) => body(view);
    }

    private static BlockType Torch(FluidWorld world) => world.Harness.Context.Resolve<IBlockRegistry>().Get("block:example.game.torch");

    private static void Pour(FluidWorld world, string fluid, int x, int y, int z)
    {
        if (world.Harness.Fluid(fluid).Mode == FluidMode.Levels) world.Pour(fluid, x, y, z);
        else Assert.Equal(255, world.Harness.Layer.Fill(world.Terrain, world.At(x, y, z), world.Harness.Fluid(fluid), 255));
    }

    [Theory]
    [InlineData("water", 2, 0)]
    [InlineData("oil", 1, 0)]
    [InlineData("water", 0, -3)]
    [InlineData("oil", 0, -3)]
    public void AFluidBreaksATorchThroughTheHooksOfTheGameThenEnters(string fluid, int x, int y)
    {
        // Beside the fluid, or under it.
        using var world = new FluidWorld(FluidHarness.Water + Oil);
        world.Set("torch", (x, 3 + y, 0));
        var heard = new List<(string Hook, string Cause, BlockActorKind Actor, BlockPosition At, uint Old, uint New, bool IsEmpty)>();
        IBlockHooks hooks = Hooks(world);
        foreach (BlockBatchHook hook in new[] { hooks.Breaking, hooks.Broken })
        {
            hooks.Subscribe(world.Harness.Context, hook, Torch(world), new Handler(view =>
            {
                BlockChange change = view[0];
                Assert.Equal(1, view.Count);
                heard.Add((view.Hook.Name, view.Cause.Name, view.Actor.Kind, change.Position, change.OldState, change.NewState, world.Get(x, 3 + y, 0).IsEmpty));
            }));
        }

        if (y == 0) world.Set("stone", [.. from sx in Enumerable.Range(-9, 19) from sz in Enumerable.Range(-9, 19) select (sx, 2, sz)]);
        Pour(world, fluid, 0, 3, 0);
        world.Until(() => heard.Count == 2);
        Assert.Equal(0u, world.Terrain.GetBlock(world.At(x, 3 + y, 0)));

        BlockCoordinate at = world.At(x, 3 + y, 0);
        var position = new BlockPosition(world.Terrain.Identifier, at.X, at.Y, at.Z);
        uint torch = Torch(world).DefaultState;
        Assert.Equal([(hooks.Breaking.Name, "fluid", BlockActorKind.None, position, torch, 0u, true), (hooks.Broken.Name, "fluid", BlockActorKind.None, position, torch, 0u, true)], heard);
        world.Until(() => !world.Get(x, 3 + y, 0).IsEmpty);
        world.Settle();
        Assert.Equal(2, heard.Count);
    }

    [Theory]
    [InlineData("water")]
    [InlineData("oil")]
    public void ABlockThatAHookKeepsHoldsTheFluidOut(string fluid)
    {
        using var world = new FluidWorld(FluidHarness.Water + Oil);
        world.Set("torch", (1, 0, 0));
        int asked = 0;
        bool isProtected = true;
        IBlockHooks hooks = Hooks(world);
        hooks.Subscribe(world.Harness.Context, hooks.Breaking, Torch(world), new Handler(view =>
        {
            asked++;
            if (isProtected) view.Cancel();
        }));

        Pour(world, fluid, 0, 0, 0);
        world.Settle();
        Assert.True(asked > 0);
        Assert.Equal(Torch(world).DefaultState, world.Terrain.GetBlock(world.At(1, 0, 0)));
        Assert.True(world.Get(1, 0, 0).IsEmpty);
        Assert.False(world.Get(-1, 0, 0).IsEmpty);

        // At rest, nothing asks again. A change beside it does.
        int before = asked;
        world.Harness.Tick(50);
        Assert.Equal(before, asked);
        isProtected = false;
        world.Set("stone", (0, 0, 1));
        world.Settle();
        Assert.Equal(before + 1, asked);
        Assert.False(world.Get(1, 0, 0).IsEmpty);
    }

    [Theory]
    [InlineData("water")]
    [InlineData("oil")]
    public void AFallSpreadsOnABlockThatAHookKeeps(string fluid)
    {
        // A kept torch in a hole is a floor: the fluid runs on, on every side.
        using var world = new FluidWorld(FluidHarness.Water + Oil);
        world.Set("stone", [.. from x in Enumerable.Range(-3, 7) from z in Enumerable.Range(-3, 7) where (x, z) != (0, 0) select (x, 0, z)]);
        world.Set("stone", (1, 4, 0), (-1, 4, 0), (0, 4, 1), (0, 4, -1));
        world.Set("torch", (0, 0, 0));
        bool isProtected = true;
        IBlockHooks hooks = Hooks(world);
        hooks.Subscribe(world.Harness.Context, hooks.Breaking, Torch(world), new Handler(view =>
        {
            if (isProtected) view.Cancel();
        }));

        Pour(world, fluid, 0, 4, 0);
        world.Settle();
        Assert.True(world.Get(0, 0, 0).IsEmpty);
        Assert.False(world.Get(1, 1, 0).IsEmpty);
        Assert.False(world.Get(0, 1, -1).IsEmpty);

        // Once it may break, the hole takes the fall again.
        isProtected = false;
        world.Set(null, (1, 0, 0));
        world.Settle();
        Assert.False(world.Get(0, 0, 0).IsEmpty);
        if (fluid == "water") Assert.True(world.Get(0, 1, -1).IsEmpty);
    }

    [Fact]
    public void AVolumeThatABlockPushesOutDoesNotEnterABlockToDestroy()
    {
        using var world = new FluidWorld(FluidHarness.Water + Oil);
        world.Set("stone", (0, 0, 1), (0, 0, -1), (-1, 0, 0), (0, 1, 0));
        world.Set("torch", (1, 0, 0));
        IBlockHooks hooks = Hooks(world);
        hooks.Subscribe(world.Harness.Context, hooks.Breaking, Torch(world), new Handler(view => view.Cancel()));
        Pour(world, "oil", 0, 0, 0);
        world.Settle();
        int amount = world.Get(0, 0, 0).Amount;

        // The kept torch closes the pocket: the oil is lost, as between stones.
        world.Set("stone", (0, 0, 0));
        world.Settle();

        Assert.True(world.Get(1, 0, 0).IsEmpty);
        Assert.Equal(Torch(world).DefaultState, world.Terrain.GetBlock(world.At(1, 0, 0)));
        Assert.Equal(amount, world.Simulation.Balance.Lost);
    }

    [Theory]
    [InlineData("water")]
    [InlineData("oil")]
    public void ATorchPlacedInAFluidIsBrokenAndTheFluidStays(string fluid)
    {
        using var world = new FluidWorld(FluidHarness.Water + Oil);
        (int, int, int)[] walls = [(1, 0, 0), (-1, 0, 0), (0, 0, 1), (0, 0, -1)];
        world.Set("stone", walls);
        Pour(world, fluid, 0, 0, 0);
        world.Settle();
        FluidCell before = world.Get(0, 0, 0);

        world.Set("torch", (0, 0, 0));
        Assert.Equal(Torch(world).DefaultState, world.Terrain.GetBlock(world.At(0, 0, 0)));
        world.Settle();

        Assert.Equal(0u, world.Terrain.GetBlock(world.At(0, 0, 0)));
        Assert.Equal(before, world.Get(0, 0, 0));
        Assert.Equal(default, world.Simulation.Balance);
    }

    [Fact]
    public void AVolumeThatFallsOnAKeptTorchComesToRest()
    {
        // The torch stands in a hole: were it a drop, the last film would go back and forth above it.
        using var world = new FluidWorld(Oil);
        world.Set(null, (0, -1, 0));
        world.Set("torch", (0, -1, 0));
        IBlockHooks hooks = Hooks(world);
        hooks.Subscribe(world.Harness.Context, hooks.Breaking, Torch(world), new Handler(view => view.Cancel()));
        world.Harness.Tick();
        Pour(world, "oil", 1, 0, 0);

        world.Settle(2000);

        Assert.True(world.Get(0, -1, 0).IsEmpty);
        Assert.Equal(255, world.Dump().Values.Sum(c => c.Amount) + world.Simulation.Balance.Residue);
    }

    [Theory]
    [InlineData("water")]
    [InlineData("oil")]
    public void ABlockOfSeveralCellsBreaksWhole(string fluid)
    {
        const string Reed = "<Block><Name>Reed</Name><Content><Shape>shape:nobara.model</Shape><Collision>none</Collision><Footprint><Cell y=\"1\"/></Footprint></Content><Properties><DestroyedByFluids>true</DestroyedByFluids></Properties></Block>";
        using var world = new FluidWorld(FluidHarness.Water + Oil + Reed);
        world.Harness.Batches.Place(world.Terrain, default, BlockCause.Hand, [new BlockPlacement(world.At(1, 0, 0), world.Harness.State("reed"))]);
        world.Harness.Tick();
        Assert.NotEqual(0u, world.Terrain.GetBlock(world.At(1, 1, 0)));
        IBlockHooks hooks = Hooks(world);
        var counts = new List<int>();
        hooks.SubscribeAll(world.Harness.Context, hooks.Breaking, new Handler(view => counts.Add(view.Count)));

        Pour(world, fluid, 0, 0, 0);
        world.Settle();

        Assert.Equal([2], counts);
        Assert.Equal((0u, 0u), (world.Terrain.GetBlock(world.At(1, 0, 0)), world.Terrain.GetBlock(world.At(1, 1, 0))));
        Assert.False(world.Get(1, 0, 0).IsEmpty);
    }
}
