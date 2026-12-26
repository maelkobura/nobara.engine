// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Lighting;
using Nobara.Voxel;

namespace Nobara.Fluid.Tests;

/// <summary>The light that fluids emit and filter, through nLighting.</summary>
public sealed class FluidLightTests
{
    private const string Water = "<Fluid><Name>Water</Name><Content><Mode>Levels</Mode></Content><Properties><LightFilter>1</LightFilter></Properties></Fluid>";
    private const string Lava = "<Fluid><Name>Lava</Name><Content><Mode>Levels</Mode><Viscosity>4</Viscosity><FlowDistance>5</FlowDistance><FormsSources>false</FormsSources></Content><Properties><LightEmission>14</LightEmission></Properties></Fluid>";
    private const string Slime = "<Fluid><Name>Slime</Name><Content><Mode>Volume</Mode><Viscosity>1</Viscosity></Content><Properties><LightEmission>10</LightEmission><LightFilter>2</LightFilter></Properties></Fluid>";
    private const string Fluids = Water + Lava + Slime + FluidHarness.Oil;

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void LavaLightsItsCaveAsItAdvancesAndTheDarkComesBackBehindIt(int wait)
    {
        using var world = new FluidWorld(Fluids, lights: true);

        // A closed gallery of 24 blocks in the ground, far enough under it.
        world.Set(null, Box(0, 23, -8, -6, 4, 6));
        world.Harness.Tick(1 + wait);
        SortedDictionary<ChunkCoordinate, LightLevel[]> dark = Light(world.Harness, world.Terrain);
        Assert.Equal(0, Block(world, 10, -7, 5));

        world.Pour("lava", 2, -8, 5);
        world.Harness.Tick(2);
        Assert.Equal(14, Block(world, 2, -8, 5));
        Assert.Equal(13, Block(world, 2, -7, 5));

        // The fluid runs one tick in four: by now, it may be one block further.
        int front = world.Get(3, -8, 5).IsEmpty ? 2 : 3;
        Assert.Equal(14 - (10 - front), Block(world, 10, -8, 5));

        // Five blocks further, where the flow ends, the light goes five blocks further.
        world.Settle();
        world.Harness.Tick();
        Assert.False(world.Get(7, -8, 5).IsEmpty);
        Assert.Equal(14, Block(world, 7, -8, 5));
        Assert.Equal(11, Block(world, 10, -8, 5));
        Assert.Equal(1, Block(world, 20, -8, 5));
        Assert.Equal(0, Block(world, 21, -8, 5));

        world.Empty(2, -8, 5);
        world.Settle();
        world.Harness.Tick();
        AssertSame(dark, Light(world.Harness, world.Terrain));
    }

    [Fact]
    public void TheBottomOfALakeIsDarkerThanItsShore()
    {
        using var world = new FluidWorld(Fluids, lights: true);
        world.Set(null, Box(4, 24, -6, -1, 4, 24));
        world.Harness.Tick();
        Assert.Equal(15, Sky(world, 14, -6, 14));

        foreach ((int x, int y, int z) in Box(4, 24, -6, -1, 4, 24)) world.Pour("water", x, y, z);
        world.Settle();
        world.Harness.Tick();
        Assert.Equal(15, Sky(world, 14, 0, 14));
        Assert.Equal([13, 11, 9, 7, 5, 3], Enumerable.Range(1, 6).Select(depth => Sky(world, 14, -depth, 14)));
        Assert.Equal(15, Sky(world, 3, 0, 14));

        // Water has no part in the heights of nVoxel.
        Assert.True(world.Harness.Context.Resolve<IHeightMaps>().TryGetHeight(world.Terrain, 14, 14, out int height));
        Assert.Equal(-7, height);

        foreach ((int x, int y, int z) in Box(4, 24, -6, -1, 4, 24)) world.Empty(x, y, z);
        world.Settle();
        world.Harness.Tick();
        Assert.Equal(15, Sky(world, 14, -6, 14));
    }

    [Fact]
    public void AnAmountUnderTheThresholdDoesNothingAndAVariationAboveItStartsNothing()
    {
        using var world = new FluidWorld(Fluids, lights: true, holds: false);

        // A chunk that no ticket makes active: what is written there stays.
        world.Hold(TicketLevel.Loaded, FluidWorld.Around(1));
        world.Harness.Tick(3);
        ILighting lighting = world.Harness.Context.Resolve<ILighting>();
        Fluid lava = world.Harness.Fluid("lava");
        Write(FluidLight.Threshold - 1);
        Assert.Equal((0, 0L), (Block(world, 5, 3, 5), lighting.Backlog.LastTickOperations));

        Write(FluidLight.Threshold);
        Assert.Equal(14, Block(world, 5, 3, 5));
        foreach (int amount in new[] { 40, 255, 100, FluidLight.Threshold })
        {
            Write(amount);
            Assert.Equal((14, 0L), (Block(world, 5, 3, 5), lighting.Backlog.LastTickOperations));
        }

        Write(FluidLight.Threshold - 1);
        Assert.Equal(0, Block(world, 5, 3, 5));

        void Write(int amount)
        {
            Assert.True(world.Harness.Layer.Set(world.Terrain, world.At(5, 3, 5), new FluidCell(lava, amount)));
            world.Harness.Tick();
        }
    }

    [Fact]
    public void ABlockPlacedInLavaPutsItOut()
    {
        using var world = new FluidWorld(Fluids, lights: true);
        world.Pour("lava", 5, 0, 5);
        world.Harness.Tick();
        Assert.Equal(14, Block(world, 5, 0, 5));
        world.Set("stone", (5, 0, 5));
        world.Settle();
        world.Harness.Tick();
        Assert.Equal(0, Block(world, 5, 1, 5));
    }

    [Fact]
    public void AChunkComesBackWithTheLightOfItsFluid()
    {
        using var world = new FluidWorld(Fluids, lights: true, holds: false);
        IDisposable held = world.Hold(TicketLevel.Active, FluidWorld.Around(1));
        world.Pour("lava", 5, 0, 5);
        foreach ((int x, int y, int z) in Box(12, 20, 0, 3, 12, 20)) world.Harness.Layer.Set(world.Terrain, world.At(x, y, z), new FluidCell(world.Harness.Fluid("water"), 255, isSource: true));
        world.Settle();
        world.Harness.Tick();
        SortedDictionary<ChunkCoordinate, LightLevel[]> before = Light(world.Harness, world.Terrain);
        held.Dispose();
        world.Until(() => !world.Terrain.Storage.TryGetChunk(default, out _));

        world.Hold(1);
        world.Settle();
        world.Harness.Tick(2);
        AssertSame(before, Light(world.Harness, world.Terrain));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AClientHasTheLightOfItsServerOnceTheFluidsAreAtRest(int seed)
    {
        using var pair = new FluidPair(true, Fluids);
        FluidHarness client = pair.Connect();
        FluidWorld world = pair.Server;
        var random = new Random(seed);
        string[] fluids = ["water", "lava"];
        for (int step = 0; step < 30; step++)
        {
            (int x, int y, int z) = (random.Next(-10, 40), random.Next(0, 6), random.Next(-10, 40));
            switch (random.Next(4))
            {
                case 0:
                    if (world.Terrain.GetBlock(world.At(x, y, z)) == 0) world.Pour(fluids[random.Next(2)], x, y, z);
                    break;
                case 1:
                    world.Harness.Layer.Fill(world.Terrain, world.At(x, y, z), world.Harness.Fluid("slime"), 200);
                    break;
                case 2:
                    world.Harness.Layer.Set(world.Terrain, world.At(x, y, z), FluidCell.Empty);
                    break;
                default:
                    world.Set(random.Next(2) == 0 ? "stone" : null, Box(x, x + 4, y - 1, y - 1, z, z + 4));
                    break;
            }

            pair.Frame(random.Next(1, 12));
        }

        pair.Settle();
        Assert.True(pair.AssertSame(client) > 100);
        SortedDictionary<ChunkCoordinate, LightLevel[]> served = Light(world.Harness, world.Terrain);
        SortedDictionary<ChunkCoordinate, LightLevel[]> received = Light(client, FluidPair.TerrainOf(client));
        Assert.Contains(received.Values, light => Array.Exists(light, l => l.Block == 14));

        // The light at the edge of what the client holds may come from chunks that only the server has.
        ChunkCoordinate[] inner = [.. received.Keys.Where(c => FluidWorld.Around(1).All(d => received.ContainsKey(new ChunkCoordinate(c.X + d.X, 0, c.Z + d.Z))))];
        Assert.NotEmpty(inner);
        foreach (ChunkCoordinate chunk in inner) AssertSame(chunk, served[chunk], received[chunk]);
    }

    [Fact]
    public void FluidsThatDoNothingToLightAddNothing()
    {
        using var lit = new FluidWorld(lights: true);
        Assert.Null(lit.Harness.Module.Light);
        using var unlit = new FluidWorld(Fluids);
        Assert.Null(unlit.Harness.Module.Light);
        unlit.Pour("lava", 5, 0, 5);
        unlit.Settle();
    }

    [Fact]
    public void ALightThatCannotBeReadStopsTheStart()
    {
        const string Bright = "<Fluid><Name>Sun</Name><Content><Mode>Levels</Mode></Content><Properties><LightEmission>16</LightEmission></Properties></Fluid>";
        Exception thrown = Assert.ThrowsAny<Exception>(() => FluidHarness.Start(Bright, lights: true).Dispose());
        Assert.Contains("fluid:example.game.sun: <LightEmission> '16' is not a level from 0 to 15", thrown.ToString(), StringComparison.Ordinal);
    }

    private static (int X, int Y, int Z)[] Box(int fromX, int toX, int fromY, int toY, int fromZ, int toZ) =>
        [.. from y in Enumerable.Range(fromY, toY - fromY + 1) from z in Enumerable.Range(fromZ, toZ - fromZ + 1) from x in Enumerable.Range(fromX, toX - fromX + 1) select (x, y, z)];

    private static int Block(FluidWorld world, int x, int y, int z) => Read(world, x, y, z).Block.Red;

    private static int Sky(FluidWorld world, int x, int y, int z) => Read(world, x, y, z).Sky;

    private static Brightness Read(FluidWorld world, int x, int y, int z)
    {
        Assert.True(world.Harness.Context.Resolve<ILighting>().TryGetBrightness(world.Terrain, world.At(x, y, z), out Brightness light));
        return light;
    }

    // The light of every chunk in memory.
    private static SortedDictionary<ChunkCoordinate, LightLevel[]> Light(FluidHarness harness, Grid terrain)
    {
        ILighting lighting = harness.Context.Resolve<ILighting>();
        Assert.Equal(0, lighting.Backlog.Chunks);
        var chunks = new List<Chunk>();
        terrain.Storage.GetResidentChunks(chunks);
        var light = new SortedDictionary<ChunkCoordinate, LightLevel[]>(Comparer<ChunkCoordinate>.Create((a, b) => (a.X, a.Y, a.Z).CompareTo((b.X, b.Y, b.Z))));
        var copy = new LightSnapshot();
        foreach (Chunk chunk in chunks)
        {
            Assert.True(lighting.CopyFrozen(terrain, chunk.Coordinate, copy));
            var levels = new LightLevel[Chunk.Volume];
            for (int i = 0; i < levels.Length; i++) levels[i] = copy.Get(i & 31, i >> 10, (i >> 5) & 31);
            light.Add(chunk.Coordinate, levels);
        }

        return light;
    }

    private static void AssertSame(SortedDictionary<ChunkCoordinate, LightLevel[]> expected, SortedDictionary<ChunkCoordinate, LightLevel[]> actual)
    {
        Assert.Equal(expected.Keys, actual.Keys);
        foreach ((ChunkCoordinate chunk, LightLevel[] levels) in expected) AssertSame(chunk, levels, actual[chunk]);
    }

    private static void AssertSame(ChunkCoordinate chunk, LightLevel[] expected, LightLevel[] actual)
    {
        int at = expected.AsSpan().CommonPrefixLength(actual);
        Assert.True(at == Chunk.Volume, at == Chunk.Volume ? null : $"{chunk}, cell ({at & 31}, {at >> 10}, {(at >> 5) & 31}): {expected[at]} expected, {actual[at]} found.");
    }
}
