// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Numerics;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Fluid.Renderer.Tests.Support;
using Nobara.Renderer;
using Nobara.Voxel;
using Nobara.Voxel.Renderer;
using Nobara.Voxel.Renderer.Tests.Support;
using Xunit.Abstractions;

namespace Nobara.Fluid.Renderer.Tests;

/// <summary>The geometry of fluids, from the layer of a client to its chunks.</summary>
public sealed class FluidGeometryTests(ITestOutputHelper output)
{
    private const float Step = ChunkVertex.PositionStep;
    private static readonly ChunkNormal[] Sides = [ChunkNormal.NegativeX, ChunkNormal.PositiveX, ChunkNormal.NegativeZ, ChunkNormal.PositiveZ];

    [Fact]
    public void ACellAloneInTheAirShowsItsAmountAndItsSixFacesFromBothSides()
    {
        using var scene = new FluidScene();
        scene.Pour((new(5, 6, 7), new FluidCell(scene.Fluid("water"), 128)));

        Geometry drawn = scene.Drawn();
        Assert.Equal(24, drawn.Triangles.Count);
        foreach (ChunkNormal normal in Sides.Append(ChunkNormal.PositiveY).Append(ChunkNormal.NegativeY))
        {
            Assert.Equal(2, drawn.Outside(normal).Count);
            Assert.Equal(2, drawn.Inside(normal).Count);
        }

        Assert.All(drawn.Surface.SelectMany(c => c), y => Assert.Equal(6 + (128 / 255f), y, Step));
        Vector3[] corners = [.. drawn.Triangles.SelectMany(t => t.Corners)];
        Assert.Equal((5f, 6f, 7f, 6f, 8f), (corners.Min(c => c.X), corners.Min(c => c.Y), corners.Min(c => c.Z), corners.Max(c => c.X), corners.Max(c => c.Z)));

        // The texture has transparent texels; the tint is the color of the fluid.
        Assert.All(drawn.Triangles, t => Assert.Equal((ChunkCategory.Transparent, scene.Texture("texture://Example/World/Glass"), 0), (t.Category, t.A.Texture, t.A.Flow)));
        Vector3 tint = scene.Harness.Chunks.Tints[drawn.Triangles[0].A.Tint];
        Assert.True(tint.Z > tint.Y && tint.Y > tint.X, $"The tint is {tint}.");
    }

    [Fact]
    public void AFluidTakesAnOpaqueTextureInTheOpaqueCategoryAndTheOneOfAMissingBlockWithoutTexture()
    {
        using var scene = new FluidScene();
        scene.Pour((new(5, 6, 7), new FluidCell(scene.Fluid("lava"), 255)));
        Assert.All(scene.Drawn().Triangles, t => Assert.Equal((ChunkCategory.Opaque, scene.Texture("texture://Example/World/Dirt")), (t.Category, t.A.Texture)));

        scene.Pour((new(5, 6, 7), new FluidCell(scene.Fluid("plain"), 255)));
        Assert.All(scene.Drawn().Triangles, t => Assert.Equal((ChunkCategory.Opaque, scene.Texture("texture://Nobara/Voxel/Placeholder")), (t.Category, t.A.Texture)));
    }

    [Fact]
    public void AFullSheetOnTheGroundIsOneRectangleWithoutABottomNorInnerSides()
    {
        using var scene = new FluidScene();
        scene.Pour(Box(0, 0, 0, 32, 1, 32, new FluidCell(scene.Fluid("water"), 255, isSource: true)));

        Geometry drawn = scene.Drawn();
        Assert.Equal(2, drawn.Outside(ChunkNormal.PositiveY).Count);
        Assert.Equal(2, drawn.Inside(ChunkNormal.PositiveY).Count);
        Assert.Empty(drawn.Outside(ChunkNormal.NegativeY));
        Assert.All(Sides, side => Assert.Equal(32 * 2, drawn.Outside(side).Count));

        // The surfaces of the sides are those of the chunk.
        Assert.All(drawn.Outside(ChunkNormal.PositiveX).SelectMany(t => t.Corners), c => Assert.Equal(32, c.X));
        Assert.All(drawn.Surface.SelectMany(c => c), y => Assert.Equal(1, y));
    }

    [Fact]
    public void NeighborsMeetWithoutAGapAcrossChunksWhateverTheirAmounts()
    {
        using var scene = new FluidScene();
        var random = new Random(11);
        Fluid water = scene.Fluid("water");
        var cells = new List<(BlockCoordinate, FluidCell)>();
        for (int x = 20; x < 44; x++)
        {
            for (int z = 20; z < 44; z++)
            {
                cells.Add((new(x, 0, z), new FluidCell(water, random.Next(1, 256))));

                // Some cells have a second one above them, from which the water falls.
                if (random.Next(10) == 0) cells.Add((new(x, 1, z), new FluidCell(water, random.Next(1, 256))));
            }
        }

        scene.Pour([.. cells]);

        Geometry[] chunks = [scene.Drawn(0, 0, 0), scene.Drawn(1, 0, 0), scene.Drawn(0, 0, 1), scene.Drawn(1, 0, 1)];
        Assert.All(chunks, c => Assert.NotEmpty(c.Triangles));
        var heights = chunks.SelectMany(c => c.Surface).SelectMany(c => c.Select(y => (c.Key, Y: y))).Where(c => c.Y <= 1).ToLookup(c => c.Key, c => c.Y);

        // One height per corner, whichever cell or chunk draws it: the surface has no step.
        Assert.True(heights.Count > 23 * 23, $"{heights.Count} corners.");
        Assert.All(heights, corner => Assert.Single(corner.Distinct()));
        Assert.All(chunks, c => Assert.All(Sides, side => Assert.All(c.Outside(side).Where(t => t.Corners.Max(p => p.Y) <= 1).SelectMany(t => t.Corners), p => Assert.True(p.X is 20 or 44 || p.Z is 20 or 44, $"An inner side at {p}."))));
    }

    [Fact]
    public void AFallFillsTheHeightOfItsCellsAndRunsDownward()
    {
        using var scene = new FluidScene();
        Fluid water = scene.Fluid("water");
        scene.Pour([.. Box(5, 1, 5, 1, 4, 1, new FluidCell(water, 200)), .. Box(4, 0, 4, 3, 1, 3, new FluidCell(water, 100))]);

        Geometry drawn = scene.Drawn();
        foreach (ChunkNormal side in Sides)
        {
            // The four cells of the fall, one above the other: each joins the next.
            Triangle[] fall = [.. drawn.Outside(side).Where(t => t.Corners.Max(c => c.Y) > 1)];
            Assert.Equal(8, fall.Length);
            foreach (Triangle triangle in fall.Where(t => t.Corners.Max(c => c.Y) <= 4))
            {
                // V grows by 1 from the top of the cell to its bottom.
                Assert.Equal(4, triangle.A.Flow);
                ChunkVertex[] vertices = [triangle.A, triangle.B, triangle.C];
                Assert.Equal(1, vertices.Max(v => v.TextureCoordinates.Y) - vertices.Min(v => v.TextureCoordinates.Y), 1e-3);
                Assert.True(vertices.MinBy(v => v.Position.Y).TextureCoordinates.Y > vertices.MaxBy(v => v.Position.Y).TextureCoordinates.Y);
            }
        }

        // The sheet rises to the foot of the fall, which hides the surface of the cell under it.
        Assert.All(new[] { (5f, 5f), (6f, 5f), (5f, 6f), (6f, 6f) }, corner => Assert.All(drawn.Surface[corner].Where(y => y < 2), y => Assert.Equal(1, y)));
        Assert.Equal(100 / 255f, Assert.Single(drawn.Surface[(4, 4)].Distinct()), Step);
    }

    [Fact]
    public void WaterAtRestIsStillUnderWaterAndTheOneOfAVolumeToo()
    {
        using var scene = new FluidScene();
        scene.Pour(Box(5, 0, 5, 3, 3, 3, new FluidCell(scene.Fluid("water"), 255, isSource: true)));
        Assert.All(scene.Drawn().Triangles, t => Assert.Equal(0, t.A.Flow));
        Assert.Equal(3 * 3 * 4 * 2, Sides.Sum(side => scene.Drawn().Outside(side).Count));

        scene.Pour(Box(5, 0, 5, 3, 3, 3, new FluidCell(scene.Fluid("oil"), 255)));
        Assert.All(scene.Drawn().Triangles, t => Assert.Equal(0, t.A.Flow));

        // A volume that does not fill a cell under another one is on its way down.
        scene.Pour((new(5, 1, 5), new FluidCell(scene.Fluid("oil"), 90)));
        Assert.Contains(scene.Drawn().Outside(ChunkNormal.NegativeX), t => t.A.Flow > 0);
    }

    [Fact]
    public void TheTextureOfASlopeRunsTowardTheLowerCellsAtTheRateOfTheFluid()
    {
        using var scene = new FluidScene();
        foreach ((string name, int flow) in new[] { ("water", 4), ("lava", 1) })
        {
            Fluid fluid = scene.Fluid(name);
            scene.Pour([.. Enumerable.Range(0, 6).SelectMany(x => Enumerable.Range(0, 6).Select(z => (new BlockCoordinate(x + 4, 0, z + 4), new FluidCell(fluid, 240 - (x * 30)))))]);

            List<Triangle> surface = scene.Drawn().Outside(ChunkNormal.PositiveY);
            Assert.All(surface, t =>
            {
                Assert.Equal(flow, t.A.Flow);

                // V follows X, in the direction of the descent, and U is across.
                foreach ((ChunkVertex from, ChunkVertex to) in new[] { (t.A, t.B), (t.B, t.C) })
                {
                    Assert.Equal(to.Position.X - from.Position.X, to.TextureCoordinates.Y - from.TextureCoordinates.Y, 3 * Step);
                }
            });
        }
    }

    [Fact]
    public void OpaqueBlocksHideTheFacesThatTouchThemAndGlassDoesNot()
    {
        using var scene = new FluidScene();
        scene.Place("stone", new BlockCoordinate(4, 5, 5), new BlockCoordinate(5, 4, 5), new BlockCoordinate(5, 6, 5));
        scene.Place("glass", new BlockCoordinate(6, 5, 5));
        scene.Pour((new(5, 5, 5), new FluidCell(scene.Fluid("lava"), 255)));

        Triangle[] lava = [.. scene.Drawn().Triangles.Where(t => t.A.Texture == scene.Texture("texture://Example/World/Dirt"))];
        Assert.DoesNotContain(lava, t => t.Normal is ChunkNormal.PositiveY or ChunkNormal.NegativeY or ChunkNormal.NegativeX);

        // The face against the glass is a little inside the cell: neither shows through the other.
        Triangle[] glass = [.. lava.Where(t => t.Normal == ChunkNormal.PositiveX)];
        Assert.Equal(4, glass.Length);
        Assert.All(glass.SelectMany(t => t.Corners), c => Assert.InRange(c.X, 5.99f, 5.999f));

        // Lower than the ceiling, the surface shows again.
        scene.Pour((new(5, 5, 5), new FluidCell(scene.Fluid("lava"), 200)));
        Assert.Contains(scene.Drawn().Triangles, t => t.A.Texture == scene.Texture("texture://Example/World/Dirt") && t.Normal == ChunkNormal.PositiveY);
    }

    [Fact]
    public void AFluidBesideABlockThatFillsAPartOfItsCellStandsInTheRoomThatIsLeft()
    {
        using var scene = new FluidScene();
        scene.Place("slab", new BlockCoordinate(5, 5, 5));
        scene.Place("ceiling", new BlockCoordinate(15, 5, 5));
        Fluid lava = scene.Fluid("lava");

        // Each leaves a half of the cell, 128: a half of that is a quarter of the height.
        scene.Pour((new(5, 5, 5), new FluidCell(lava, 64)), (new(15, 5, 5), new FluidCell(lava, 64)));
        Assert.Equal([5.75f], LavaHeights(5));
        Assert.Equal([5.25f], LavaHeights(15));
        Assert.All(Lava(5).SelectMany(t => t.Corners), c => Assert.InRange(c.Y, 5.5f, 5.75f));

        // Full, it reaches the top of the slab's cell, and the underside of the other block, which hides it.
        scene.Pour((new(5, 5, 5), new FluidCell(lava, 128)), (new(15, 5, 5), new FluidCell(lava, 128)));
        Assert.Equal([6f], LavaHeights(5));
        Assert.Empty(LavaHeights(15));

        Triangle[] Lava(int x) => [.. scene.Drawn().Triangles.Where(t => t.A.Texture == scene.Texture("texture://Example/World/Dirt") && t.Corners.All(c => c.X >= x && c.X <= x + 1))];
        float[] LavaHeights(int x) => [.. Lava(x).Where(t => t.Normal == ChunkNormal.PositiveY).SelectMany(t => t.Corners).Select(c => c.Y).Distinct()];
    }

    [Fact]
    public void AFluidAroundAFenceJoinsTheOneBesideItAtOneHeight()
    {
        using var scene = new FluidScene();
        scene.Place("fence", new BlockCoordinate(5, 5, 5));
        Fluid lava = scene.Fluid("lava");
        int room = scene.Layer.GetCapacity(scene.Harness.State("block:example.world.fence")).Amount;
        Assert.InRange(room, 230, 254);

        // Both cells are half full: the fence leaves less room, so its half is a smaller amount.
        scene.Pour((new(5, 5, 5), new FluidCell(lava, room / 2)), (new(6, 5, 5), new FluidCell(lava, 127)));
        Triangle[] drawn = [.. scene.Drawn().Triangles.Where(t => t.A.Texture == scene.Texture("texture://Example/World/Dirt"))];
        Assert.All(drawn.Where(t => t.Normal == ChunkNormal.PositiveY).SelectMany(t => t.Corners), c => Assert.Equal(5.5f, c.Y, 0.01f));
        Assert.DoesNotContain(drawn, t => t.Normal is ChunkNormal.PositiveX or ChunkNormal.NegativeX && t.Corners.All(c => c.X == 6));
    }

    [Fact]
    public void AFluidHasTheLightOfItsCell()
    {
        using var scene = new FluidScene(lighting: true);
        Fluid water = scene.Fluid("water");
        scene.Harness.Probe.Batches.Break(scene.Harness.Terrain, BlockActor.OfCommand("test"), BlockCause.Hand, [new BlockCoordinate(5, -5, 5)]);
        scene.Harness.Frame(2);
        scene.Pour((new(5, -5, 5), new FluidCell(water, 200)), (new(12, 0, 12), new FluidCell(water, 200)));
        scene.Harness.RunUntil(() => Lit(scene.Drawn(0, -1), new ChunkLight(0, 0, 0, 0)) && Lit(scene.Drawn(), new ChunkLight(15, 0, 0, 0)));

        // The light of blocks reaches it without a change of the fluid.
        scene.Place("lantern", new BlockCoordinate(13, 0, 12));
        scene.Harness.RunUntil(() => Water(scene.Drawn()).Length > 0 && Water(scene.Drawn()).All(t => t.A.Light.Red > 0));

        bool Lit(Geometry drawn, ChunkLight light) => Water(drawn).Length > 0 && Water(drawn).All(t => t.A.Light == light);
        Triangle[] Water(Geometry drawn) => [.. drawn.Triangles.Where(t => t.A.Texture == scene.Texture("texture://Example/World/Glass"))];
    }

    [Fact]
    public void AWorldWithoutFluidIsMeshedAsWithoutTheModule()
    {
        ChunkVertex[] without = Mesh(new MeshingHarness { Blocks = FluidScene.Resources.Split("<Block><Name>Slab")[0] });
        using var scene = new FluidScene();
        scene.Place("glass", new BlockCoordinate(7, 0, 5));
        scene.Place("stone", new BlockCoordinate(5, 0, 5));
        Assert.Equal(without.Select(Look), scene.Drawn(0, -1).Vertices.Select(Look));

        // Nothing was copied for the layer: no chunk has one.
        Assert.True(scene.Harness.Terrain.Storage.TryGetChunk(new ChunkCoordinate(0, -1, 0), out Chunk? chunk));
        Assert.All(scene.Harness.Remesher.Layers, layer => Assert.False(layer.HasContent(chunk!)));

        static (Vector3, Vector2, ChunkNormal, ChunkLight) Look(ChunkVertex v) => (v.Position, v.TextureCoordinates, v.Normal, v.Light);
        static ChunkVertex[] Mesh(MeshingHarness harness)
        {
            using (harness)
            {
                ChunkVertex[] vertices = [];
                harness.Start();
                harness.Remesher.Applied = (_, at, result) => vertices = at == new ChunkCoordinate(0, -1, 0) ? result.Vertices.ToArray() : vertices;
                harness.Settle();
                harness.Place(harness.Terrain, (new BlockCoordinate(7, 0, 5), harness.State("block:example.world.glass")));
                harness.Frame(2);
                harness.Settle();
                harness.Place(harness.Terrain, (new BlockCoordinate(5, 0, 5), harness.State("block:example.world.stone")));
                harness.Frame(2);
                harness.Settle();
                return vertices;
            }
        }
    }

    [Fact]
    public void TwoFluidsThatTouchEachShowTheirSideToTheOther()
    {
        using var scene = new FluidScene();
        scene.Pour((new(5, 0, 5), new FluidCell(scene.Fluid("water"), 255)), (new(6, 0, 5), new FluidCell(scene.Fluid("lava"), 255)));

        Geometry drawn = scene.Drawn();
        Triangle[] between = [.. drawn.Triangles.Where(t => t.Corners.All(c => c.X == 6))];
        Assert.Equal(4, between.Length);
        Assert.Equal(2, between.Count(t => t.Category == ChunkCategory.Transparent && t.Front.X > 0));
        Assert.Equal(2, between.Count(t => t.Category == ChunkCategory.Opaque && t.Front.X < 0));
    }

    [Fact]
    public void TheChangesOfATickMeshTheChunkOnceAndTheNeighborsOnlyAtTheirBorder()
    {
        using var scene = new FluidScene();
        Fluid water = scene.Fluid("water");
        scene.Pour(Box(0, 0, 0, 40, 1, 10, new FluidCell(water, 200)));

        scene.Remeshes = 0;
        for (int x = 5; x < 15; x++) scene.Send((new(x, 0, 5), new FluidCell(water, 100)));
        scene.Harness.Frame();
        scene.Harness.Settle();
        Assert.Equal(1, scene.Remeshes);

        scene.Remeshes = 0;
        scene.Send((new(31, 0, 5), new FluidCell(water, 100)));
        scene.Harness.Frame();
        scene.Harness.Settle();
        Assert.Equal(2, scene.Remeshes);
    }

    [Fact]
    public void AFluidThatNoModuleDefinesHasTheTextureOfAMissingBlock()
    {
        using var scene = new FluidScene();
        IFluidRegistry registry = scene.Harness.Probe.Context.Resolve<IFluidRegistry>();
        Assert.True(((IChannelIdentities)registry).TryGetIdentity("fluid:example.gone.slime", out uint slime));
        scene.Pour((new(5, 6, 7), FluidCell.FromRaw(slime | (255u << 6))));

        Assert.Equal(24, scene.Drawn().Triangles.Count);
        Assert.All(scene.Drawn().Triangles, t => Assert.Equal(scene.Texture("texture://Nobara/Voxel/Placeholder"), t.A.Texture));
        Assert.DoesNotContain(scene.Harness.Log.Entries, e => e.Level >= LogLevel.Error);
    }

    [Fact]
    public void ARemeshAllocatesNothingAndItsTimeIsNoted()
    {
        using var scene = new FluidScene();
        Fluid water = scene.Fluid("water");
        var random = new Random(5);
        foreach ((string name, FluidCell[] cells) in new[]
        {
            ("full of water at rest", Cells((_, _, _) => new FluidCell(water, 255, isSource: true))),
            ("with a lake 16 deep whose surface moves", Cells((_, y, _) => y < 15 ? new FluidCell(water, 255, isSource: true) : y == 15 ? new FluidCell(water, random.Next(100, 256)) : default)),
            ("whose every cell holds a random amount, the worst case", Cells((_, _, _) => new FluidCell(water, random.Next(1, 256)))),
            ("without water", Cells((_, _, _) => default)),
        })
        {
            (long allocated, double time, int triangles) = Measure(scene, cells);
            output.WriteLine($"A chunk {name}: {time:F3} ms, {triangles} triangles.");
            Assert.Equal(0, allocated);
        }
    }

    [Fact]
    public void TheCopyOfTheLayerAllocatesNothingAndItsTimeIsNoted()
    {
        using var scene = new FluidScene();
        FluidCell cell = new(scene.Fluid("water"), 255, isSource: true);
        scene.Pour(Box(-1, 0, -1, 34, 32, 34, cell));
        uint[] values = new uint[LayerMeshContext.Size * LayerMeshContext.Size * LayerMeshContext.Size];
        (Grid terrain, DenseChannelDefinition channel) = (scene.Harness.Terrain, scene.Layer.Channel);
        (long allocated, double time) = Time(() => ChunkRemesher.CopyChannel(terrain, default, channel, values));
        output.WriteLine($"The copy of the layer of a chunk and of its border, on the loop thread: {time:F3} ms.");
        Assert.Equal(0, allocated);
        Assert.Equal(cell.Raw, values[LayerMeshContext.IndexOf(-1, 5, 32)]);
        Assert.Equal(0u, values[LayerMeshContext.IndexOf(5, -1, 5)]);
    }

    private static (long Allocated, double Milliseconds, int Triangles) Measure(FluidScene scene, FluidCell[] cells)
    {
        BlockVisuals visuals = scene.Harness.Remesher.Visuals;
        LayerMesherRegistration registration = scene.Harness.Remesher.Layers.Single();
        var work = new LayerWork(registration);
        for (int i = 0; i < cells.Length; i++) work.Channels[0][LayerMeshContext.IndexOf(i & 31, i >> 10, (i >> 5) & 31)] = cells[i].Raw;
        var input = new MeshInput();
        var geometry = new MeshOutput();
        var writer = new LayerMeshWriter();
        Assert.True(work.Mesher.TryFreeze(scene.Harness.Terrain, default));

        (long allocated, double time) = Time(() =>
        {
            geometry.Reset();
            writer.Begin(geometry);
            work.Mesher.Mesh(new LayerMeshContext(input, visuals, work.Channels), writer);
        });
        return (allocated, time, geometry.TriangleCount);
    }

    // The best of a few rounds, once the runtime compiled the code for good.
    private static (long Allocated, double Milliseconds) Time(Action action)
    {
        var warmup = Stopwatch.StartNew();
        while (warmup.ElapsedMilliseconds < 500) action();

        const int Runs = 20;
        double time = double.MaxValue;
        long allocated = long.MaxValue;
        for (int round = 0; round < 10; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < Runs; i++) action();
            time = Math.Min(time, Stopwatch.GetElapsedTime(start).TotalMilliseconds / Runs);
            allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        return (allocated, time);
    }

    private static FluidCell[] Cells(Func<int, int, int, FluidCell> cell) => [.. Enumerable.Range(0, Chunk.Volume).Select(i => cell(i & 31, i >> 10, (i >> 5) & 31))];

    private static (BlockCoordinate, FluidCell)[] Box(int x, int y, int z, int width, int height, int depth, FluidCell cell) =>
    [
        .. from dx in Enumerable.Range(0, width)
           from dy in Enumerable.Range(0, height)
           from dz in Enumerable.Range(0, depth)
           select (new BlockCoordinate(x + dx, y + dy, z + dz), cell),
    ];
}
