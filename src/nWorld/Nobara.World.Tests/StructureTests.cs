// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Save.Tests.Support;
using Nobara.Voxel;
using Nobara.World.Tests.Support;
using static Nobara.World.Tests.Support.StructureWorlds;

namespace Nobara.World.Tests;

/// <summary>The files that the tests of the structures share.</summary>
public sealed class StructureFiles
{
    internal Dictionary<string, byte[]> House { get; } = new() { ["house.nbst"] = Write(StructureWorlds.House) };
}

/// <summary>Where the structures are, and what each chunk places of them.</summary>
public sealed class StructureTests(StructureFiles files) : IClassFixture<StructureFiles>
{
    private const string VillageId = "structure:example.buildings.village";

    // A tower of 3 × 8 × 3 blocks around its origin.
    private static readonly TestTemplate s_tower = new(3, 8, 3, (_, _, _) => Log);

    private static string Tower(string name, string placement, string height, string place = ToHills, string extra = "") => $"""
        <Structure><Name>{name}</Name><Content>
          <Placement {placement}/>{height}
          <Piece x="-1" y="0" z="-1"><Template file="{name.ToLowerInvariant()}.nbst">{extra}</Template></Piece>
          {place}
        </Content></Structure>
        """;

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1_000_000_000, -1_000_000_000)]
    [InlineData(-1_000_000_000, 1_000_000_000)]
    public void AStructureIsWholeWhateverTheOrderOfItsChunks(int x, int z)
    {
        using GeneratedWorld one = Start(Village, files.House, w => w.Harness.WorkerCount = 1);
        using GeneratedWorld many = Start(Village, files.House, w => w.Harness.WorkerCount = 6);
        // Nine columns of chunks at least.
        StructureLocation[] villages = [.. one.FindAll(DimensionId.Default, x, z, 2000).Where(v => Columns(v) >= 9).Take(3)];
        Assert.Equal(3, villages.Length);
        int corner = 0;
        foreach (StructureLocation village in villages)
        {
            // From one corner in the first world, in a random order from the opposite one in the second.
            Load(one, village);
            many.Load(VoxelCoordinates.ToChunk(village.Max));
            (ChunkCoordinate min, ChunkCoordinate max) = (VoxelCoordinates.ToChunk(village.Min), VoxelCoordinates.ToChunk(village.Max));
            int size = Math.Max(max.X - min.X, max.Z - min.Z) + 1;
            Assert.True(one.LoadArea(min.X, min.Z, size, shuffle: null).States.SequenceEqual(many.LoadArea(min.X, min.Z, size, shuffle: ++corner).States));
            AssertVillage(one, village);
            AssertVillage(many, village);
        }

        static int Columns(StructureLocation village)
        {
            (ChunkCoordinate min, ChunkCoordinate max) = (VoxelCoordinates.ToChunk(village.Min), VoxelCoordinates.ToChunk(village.Max));
            return (max.X - min.X + 1) * (max.Z - min.Z + 1);
        }
    }

    [Fact]
    public void AStructureIsPlacedInTheFourDirections()
    {
        using GeneratedWorld world = Start(Village, files.House);
        StructureLocation[] villages = world.FindAll(DimensionId.Default, 0, 0, 1500);
        for (int turns = 0; turns < 4; turns++)
        {
            StructureLocation village = villages.First(v => v.Turns == turns);
            Load(world, village);
            AssertVillage(world, village);
        }
    }

    [Fact]
    public void TheVariantsAreDrawnByTheirWeights()
    {
        const string Nof = $"""
            <Structure><Name>Camp</Name><Content>
              <Placement spacing="16" separation="4"/><Surface/>
              <Piece x="-2" y="0" z="-2"><Template file="a.nbst" weight="3"/><Template file="b.nbst"/></Piece>
              <Piece x="1" y="0" z="1"><Template file="a.nbst"/><Template file="b.nbst"/></Piece>
              {ToHills}
            </Content></Structure>
            """;
        var templates = new Dictionary<string, byte[]> { ["a.nbst"] = Write(new TestTemplate(2, 1, 2, (_, _, _) => Log)), ["b.nbst"] = Write(new TestTemplate(1, 2, 1, (_, _, _) => Stone)) };
        using GeneratedWorld world = Start(Nof, templates);
        string[] drawn = [.. world.FindAll(DimensionId.Default, -1000, -1000, 2000).Select(c => string.Concat(c.Pieces.Select(p => p.Template[0])))];

        Assert.InRange(drawn.Length, 15_000, 16_500);
        Assert.InRange(drawn.Count(d => d[0] == 'a') / (double)drawn.Length, 0.73, 0.77);
        Assert.InRange(drawn.Count(d => d[1] == 'a') / (double)drawn.Length, 0.48, 0.52);
        Assert.InRange(drawn.Count(d => d == "bb") / (double)drawn.Length, 0.105, 0.145);
    }

    [Fact]
    public void TwoDimensionsMayPlaceTheirStructuresAtTheSameCoordinates()
    {
        var other = new DimensionId(3);
        string nof = Tower("Twin", "spacing=\"64\" separation=\"8\" seed=\"example.buildings.gates\"", "<Surface/>")
            + Tower("Deep", "spacing=\"64\" separation=\"8\" seed=\"example.buildings.gates\" chance=\"0.5\"", "<Fixed y=\"-40\"/>")
            + Tower("Own", "spacing=\"64\" separation=\"8\"", "<Fixed y=\"-60\"/>");
        byte[] tower = Write(s_tower);
        using GeneratedWorld world = Start(nof, new Dictionary<string, byte[]> { ["twin.nbst"] = tower, ["deep.nbst"] = tower, ["own.nbst"] = tower }, w =>
        {
            Action<ModuleContext> enter = w.Harness.OnEnter!;
            w.Harness.OnEnter = context =>
            {
                context.Resolve<IVoxelWorlds>().AddDimension(other);
                context.Resolve<IWorldGeneration>().SetGenerator(context, other, context.Resolve<IGeneratorRegistry>().Get(GeneratedWorld.GeneratorId));
                enter(context);
            };
        });

        (int X, int Z, int Turns)[] Of(DimensionId dimension, string name) =>
            [.. world.FindAll(dimension, -1000, -1000, 2000).Where(s => s.Structure.ObjectId.EndsWith(name, StringComparison.Ordinal)).Select(s => (s.Origin.X, s.Origin.Z, s.Turns)).Order()];

        Assert.True(Of(DimensionId.Default, "twin").Length > 800);
        Assert.Equal(Of(DimensionId.Default, "twin"), Of(other, "twin"));
        Assert.InRange(Of(DimensionId.Default, "deep").Length, 400, 600);
        Assert.Equal(Of(DimensionId.Default, "deep"), Of(other, "deep"));
        Assert.Subset(Of(DimensionId.Default, "twin").ToHashSet(), Of(DimensionId.Default, "deep").ToHashSet());
        Assert.NotEqual(Of(DimensionId.Default, "own"), Of(other, "own"));
    }

    [Fact]
    public void TheNearestStructureIsThatOfAnExhaustiveSearch()
    {
        string nof = Tower("Tower", "spacing=\"80\" separation=\"8\" chance=\"0.2\"", "<Surface/>");
        using GeneratedWorld world = Start(nof, new Dictionary<string, byte[]> { ["tower.nbst"] = Write(s_tower) });
        const string Id = "structure:example.buildings.tower";
        var random = new Random(4);
        foreach (int middle in new[] { 0, 1_000_000_000, -1_000_000_000 })
        {
            StructureLocation[] all = world.FindAll(DimensionId.Default, middle - 1200, -middle - 1200, 2400);
            for (int i = 0; i < 40; i++)
            {
                var from = new BlockCoordinate(middle + random.Next(-400, 400), random.Next(-60, 60), -middle + random.Next(-400, 400));
                int radius = random.Next(20, 700);
                StructureLocation? expected = all
                    .Where(s => Distance(s, from) <= radius)
                    .OrderBy(s => Distance(s, from)).ThenBy(s => s.Origin.Z).ThenBy(s => s.Origin.X)
                    .FirstOrDefault();
                Assert.Equal(expected?.Origin, Find(world, Id, from, radius)?.Origin);
            }
        }

        Assert.Equal(0, world.Statistics.StagesScheduled);
        Assert.Throws<ArgumentException>(() => { _ = world.Structures().FindNearestAsync(DimensionId.Default, "structure:example.none", default, 10); });
        Task<StructureLocation?> nowhere = world.Structures().FindNearestAsync(new DimensionId(9), Id, default, 10);
        Assert.True(nowhere.IsCompletedSuccessfully);
        Assert.Throws<ArgumentOutOfRangeException>(() => { _ = world.Structures().FindNearestAsync(DimensionId.Default, Id, default, (80 * 128) + 1); });
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Task<StructureLocation?> canceled = world.Structures().FindNearestAsync(DimensionId.Default, Id, default, 1000, stop.Token);
        world.RunUntil(() => canceled.IsCompleted);
        Assert.True(canceled.IsCanceled);

        static double Distance(StructureLocation structure, BlockCoordinate from) => Math.Sqrt(Math.Pow((double)structure.Origin.X - from.X, 2) + Math.Pow((double)structure.Origin.Z - from.Z, 2));
    }

    [Fact]
    public void TheStructureAtABlockIsTheOneWithAPieceThere()
    {
        using GeneratedWorld world = Start(Village, files.House);
        StructureLocation village = world.FindAll(DimensionId.Default, 0, 0, 1000)[0];
        StructurePieceLocation piece = village.Pieces[1];

        Assert.True(world.Structures().TryGetAt(DimensionId.Default, piece.Min, out StructureLocation? found));
        Assert.Equal((VillageId, village.Origin, village.Turns), (found!.Structure.ObjectId, found.Origin, found.Turns));
        Assert.False(world.Structures().TryGetAt(DimensionId.Default, new BlockCoordinate(piece.Min.X, piece.Min.Y - 1, piece.Min.Z), out _));
        Assert.Equal(0, world.Statistics.StagesScheduled);
    }

    [Fact]
    public void AStructureFollowsTheGroundItsDepthOrAFixedHeight()
    {
        string nof = Tower("High", "spacing=\"64\" separation=\"8\"", "<Surface offset=\"2\"/>")
            + Tower("Deep", "spacing=\"64\" separation=\"8\"", "<Buried minDepth=\"20\" maxDepth=\"23\"/>")
            + Tower("Fixed", "spacing=\"64\" separation=\"8\"", "<Fixed y=\"-50\"/>")
            + Tower("Low", "spacing=\"64\" separation=\"8\" max=\"28\"", "<Surface offset=\"1\"/>")
            + Tower("Over", "spacing=\"64\" separation=\"8\"", "<Fixed y=\"57\"/>");
        byte[] tower = Write(s_tower);
        using GeneratedWorld world = Start(nof, new[] { "high", "deep", "fixed", "low", "over" }.ToDictionary(n => n + ".nbst", _ => tower));
        ILookup<string, BlockCoordinate> origins = world.FindAll(DimensionId.Default, -1000, -1000, 2000).ToLookup(s => s.Structure.Resource.Name.ToString(), s => s.Origin);

        Assert.All(origins["High"], o => Assert.Equal(Ground(o) + 3, o.Y));
        Assert.Equal([20, 21, 22, 23], origins["Deep"].Select(o => Ground(o) - o.Y).Distinct().Order());
        Assert.All(origins["Fixed"], o => Assert.Equal(-50, o.Y));
        Assert.NotEmpty(origins["Low"]);
        Assert.All(origins["Low"], o => Assert.Equal((28, FeatureWorlds.Ground - 1), (o.Y, Ground(o))));

        // It would go out of the band: rather nothing than a part.
        Assert.Empty(origins["Over"]);

        static int Ground(BlockCoordinate origin) => FeatureWorlds.Ground - ((origin.X & 4) == 0 ? 0 : 1);
    }

    [Fact]
    public void AGeneratorWithoutAGroundPlacesOnlyWhatHasAFixedHeight()
    {
        string nof = Tower("High", "spacing=\"64\" separation=\"8\"", "<Surface/>") + Tower("Fixed", "spacing=\"64\" separation=\"8\"", "<Fixed y=\"-50\"/>");
        byte[] tower = Write(s_tower);
        using GeneratedWorld world = Start(nof, new Dictionary<string, byte[]> { ["high.nbst"] = tower, ["fixed.nbst"] = tower }, hasGround: false);

        Assert.All(world.FindAll(DimensionId.Default, 0, 0, 500), s => Assert.Equal(-50, s.Origin.Y));
        Assert.Contains(world.Harness.Log.Entries, e => e.Level == LogLevel.Warning && e.ToString().Contains("structure:example.buildings.high", StringComparison.Ordinal));
    }

    [Fact]
    public void WhereTwoStructuresMeetTheFirstOneStands()
    {
        string nof = Tower("First", "spacing=\"40\" separation=\"8\"", "<Surface/>", extra: string.Empty) + Tower("Second", "spacing=\"24\" separation=\"8\"", "<Surface/>");
        byte[] tower = Write(s_tower);
        var templates = new Dictionary<string, byte[]> { ["first.nbst"] = tower, ["second.nbst"] = tower };
        using GeneratedWorld both = Start(nof, templates);
        StructureLocation[] all = both.FindAll(DimensionId.Default, -600, -600, 1200);

        foreach (StructureLocation structure in all) Assert.DoesNotContain(all, o => !ReferenceEquals(o, structure) && o.Meets(structure));
        int second = all.Count(s => s.Structure.ObjectId.EndsWith("second", StringComparison.Ordinal));
        Assert.InRange(all.Length - second, 900, 1000);
        Assert.InRange(second, 1000, 2490);

        // With a higher priority, the second one always stands.
        using GeneratedWorld reversed = Start(nof.Replace("<Name>Second</Name><Content>", "<Name>Second</Name><Content><Priority>1</Priority>", StringComparison.Ordinal), templates);
        Assert.True(reversed.FindAll(DimensionId.Default, -600, -600, 1200).Count(s => s.Structure.ObjectId.EndsWith("second", StringComparison.Ordinal)) >= 2500);
    }

    [Fact]
    public void NoFeatureGrowsInAStructure()
    {
        const string Boulders = $"""
            <Feature><Name>Rocks</Name><Content>
              <Boulder block="block:example.worlds.ore" minRadius="1" maxRadius="3"/>
              <Placement count="40"><Replace block="block:nobara.air"/></Placement>{ToHills}
            </Content></Feature>
            """;
        string nof = Tower("Hall", "spacing=\"64\" separation=\"40\"", "<Surface/>").Replace("x=\"-1\" y=\"0\" z=\"-1\"", "x=\"-10\" y=\"0\" z=\"-10\"", StringComparison.Ordinal);
        using GeneratedWorld world = Start(Boulders + nof, new Dictionary<string, byte[]> { ["hall.nbst"] = Write(new TestTemplate(20, 6, 20, (_, _, _) => Air)) });
        uint rock = world.Block("ore");
        StructureLocation[] halls = [.. world.FindAll(DimensionId.Default, 0, 0, 160).Take(4)];
        Assert.Equal(4, halls.Length);
        foreach (StructureLocation hall in halls)
        {
            Load(world, hall);
            for (int y = 0; y < 6; y++)
            {
                for (int z = 0; z < 20; z++)
                {
                    for (int x = 0; x < 20; x++)
                    {
                        var block = new BlockCoordinate(hall.Min.X + x, hall.Min.Y + y, hall.Min.Z + z);
                        Assert.True(world.Terrain.Storage.TryGetChunk(VoxelCoordinates.ToChunk(block), out Chunk? chunk));
                        Assert.Equal(0u, chunk!.GetState(VoxelCoordinates.ToIndex(block)));
                    }
                }
            }
        }

        Assert.True(world.LoadArea(0, 0, 5, minY: 0).Count(rock) > 1000);
    }

    [Fact]
    public void AStructureThatWasStartedGoesOnAsItWasDecided()
    {
        var backend = new MemoryStorageBackend();
        StructureLocation village;
        using (GeneratedWorld world = Open(Village))
        {
            village = world.FindAll(DimensionId.Default, 0, 0, 1000).First(v => v.Turns == 1);
            world.Load(VoxelCoordinates.ToChunk(village.Pieces[0].Min));
            world.Save();
        }

        // Another spacing, another separation, one piece less, and another draw.
        string changed = Village
            .Replace("spacing=\"192\" separation=\"100\"", "spacing=\"224\" separation=\"101\" seed=\"example.buildings.other\"", StringComparison.Ordinal)
            .Replace("<Piece x=\"-45\" y=\"0\" z=\"-12\"><Template file=\"house.nbst\"/></Piece>", string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("-45", changed, StringComparison.Ordinal);
        for (int round = 0; round < 2; round++)
        {
            using GeneratedWorld world = Open(changed);
            Assert.True(world.Structures().TryGetAt(DimensionId.Default, village.Pieces[0].Min, out StructureLocation? found));
            Assert.Equal((village.Origin, village.Turns, village.Seed), (found!.Origin, found.Turns, found.Seed));
            Load(world, village);
            AssertVillage(world, village);

            // The others follow the new settings, and stay away from it.
            StructureLocation[] others = [.. world.FindAll(DimensionId.Default, -1000, -1000, 2000).Where(o => o.Origin != village.Origin)];
            Assert.NotEmpty(others);
            Assert.All(others, o => Assert.Single(o.Pieces));
            Assert.All(others, o => Assert.False(o.Meets(village)));
            Assert.Equal(village.Origin, Find(world, VillageId, village.Origin, 10)!.Origin);
            world.Save();
        }

        // Without the structure at all, the rest of the world goes on.
        using GeneratedWorld last = Open(string.Empty);
        Assert.Contains(last.Harness.Log.Entries, e => e.Level == LogLevel.Warning && e.ToString().Contains(VillageId, StringComparison.Ordinal));
        last.Load(new ChunkCoordinate(100, 0, 100));

        GeneratedWorld Open(string nof) => Start(nof, files.House, w =>
        {
            w.Harness.Backend = backend;
            w.World = "Alpha";
        });
    }

    [Fact]
    public void AMarkerIsHandledOnceInTheLifeOfAWorld()
    {
        var backend = new MemoryStorageBackend();
        var handled = new List<StructureMarker>();
        const string Marker = "<Marker name=\"example.buildings.chest\" x=\"0\" y=\"1\" z=\"2\"/><Marker name=\"example.buildings.none\"/>";
        string nof = Tower("Tower", "spacing=\"64\" separation=\"8\"", "<Surface/>", extra: Marker);
        var templates = new Dictionary<string, byte[]> { ["tower.nbst"] = Write(s_tower with { Cell = (x, y, z) => (x, y, z) == (0, 1, 2) ? Stone : Log }) };
        GenerationSeed seed;
        BlockCoordinate block;
        StructureLocation tower;
        using (GeneratedWorld world = Open())
        {
            tower = world.FindAll(DimensionId.Default, 0, 0, 1000).First(t => t.Turns == 3);
            Load(world, tower);
            StructureMarker marker = Assert.Single(handled);
            (seed, block) = (marker.Seed, marker.Block);

            // From the corner 0, 2 before the turns: a tower of 3 × 3 turned three times has it at 2, 2.
            Assert.Equal(new BlockCoordinate(tower.Min.X + 2, tower.Min.Y + 1, tower.Min.Z + 2), block);
            Assert.Equal((world.Block("stone"), 3, tower.Origin), (marker.State, marker.Turns, marker.Structure.Origin));
            Assert.Contains(world.Harness.Log.Entries, e => e.Level == LogLevel.Warning && e.ToString().Contains("example.buildings.none", StringComparison.Ordinal));

            // What the handler attached is there, and so it is after the world is read again.
            Assert.Equal(7, NoteAt(world));
            world.Save();
        }

        using (GeneratedWorld world = Open())
        {
            Load(world, tower);
            Assert.Single(handled);
            Assert.Equal(7, NoteAt(world));
        }

        // The same world made again has the same marker.
        backend = new MemoryStorageBackend();
        using GeneratedWorld again = Open();
        Load(again, tower);
        Assert.Equal((2, seed, block), (handled.Count, handled[1].Seed, handled[1].Block));

        int NoteAt(GeneratedWorld world)
        {
            Assert.True(world.Terrain.Storage.TryGetChunk(VoxelCoordinates.ToChunk(block), out Chunk? chunk));
            return chunk!.GetBlockData(Notes, VoxelCoordinates.ToIndex(block)).Number;
        }

        GeneratedWorld Open() => Start(nof, templates, w =>
        {
            w.Harness.Backend = backend;
            w.World = "Alpha";
            w.Harness.OnPlayInitialize = context => context.Resolve<IStructures>().SubscribeMarker(context, "example.buildings.chest", marker =>
            {
                Assert.True(marker.Terrain.Storage.TryGetChunk(VoxelCoordinates.ToChunk(marker.Block), out Chunk? chunk));
                Assert.True(chunk!.AttachBlockData(Notes, VoxelCoordinates.ToIndex(marker.Block), new Note(0, 7)));
                handled.Add(marker);
            });
        });
    }

    // The same file in both pieces, and in both variants of the second one: only the last has a marker.
    [Fact]
    public void TheMarkersOfAStartedStructureAreThoseThatWereDrawn()
    {
        const string Pair = """
            <Structure><Name>Pair</Name><Content>
              <Placement spacing="160" separation="100"/><Surface/>
              <Piece x="-40"><Template file="tower.nbst"/></Piece>
              <Piece x="38"><Template file="tower.nbst"/><Template file="tower.nbst"><Marker name="example.buildings.chest"/></Template></Piece>
              <Generator>generator:example.worlds.hills</Generator>
            </Content></Structure>
            """;
        var templates = new Dictionary<string, byte[]> { ["tower.nbst"] = Write(s_tower) };
        var handled = new List<BlockCoordinate>();
        StructureLocation[] pairs;
        using (GeneratedWorld whole = Open(new MemoryStorageBackend()))
        {
            pairs = [.. whole.FindAll(DimensionId.Default, 0, 0, 800).Take(12)];
            foreach (StructureLocation pair in pairs) Load(whole, pair);
        }

        BlockCoordinate[] expected = [.. handled];
        Assert.InRange(expected.Length, 1, pairs.Length - 1);
        handled.Clear();
        var backend = new MemoryStorageBackend();
        using (GeneratedWorld world = Open(backend))
        {
            foreach (StructureLocation pair in pairs) world.Load(VoxelCoordinates.ToChunk(pair.Pieces[0].Min));
            world.Save();
        }

        Assert.Empty(handled);
        using GeneratedWorld again = Open(backend);
        foreach (StructureLocation pair in pairs) Load(again, pair);
        Assert.Equal(expected.ToHashSet(), handled.ToHashSet());
        Assert.Equal(expected.Length, handled.Count);

        GeneratedWorld Open(MemoryStorageBackend storage) => Start(Pair, templates, w =>
        {
            w.Harness.Backend = storage;
            w.World = "Alpha";
            w.Harness.OnPlayInitialize = context => context.Resolve<IStructures>().SubscribeMarker(context, "example.buildings.chest", marker => handled.Add(marker.Block));
        });
    }

    [Fact]
    public void ABlockOfSeveralCellsThatDoesNotTurnIsRefusedInAStructureThatTurns()
    {
        string turned = Tower("Tower", "spacing=\"64\" separation=\"8\"", "<Surface/>");
        string still = turned.Replace("separation=\"8\"", "separation=\"8\" rotate=\"false\"", StringComparison.Ordinal);
        Dictionary<string, byte[]> wide = Of((x, _, _) => $"block:example.buildings.wide[part={x}]", 2, 1);
        AssertRefused(turned, wide, "'block:example.buildings.wide' at 0, 0, 0 without all its cells: a block of several cells without <Orientations> does not turn");
        AssertRefused(still.Replace("z=\"-1\">", "z=\"-1\" turns=\"1\">", StringComparison.Ordinal), wide, "does not turn");
        Start(still, wide).Dispose();

        // Its cells are one over the other: a turn changes nothing.
        Start(turned, Of((_, y, _) => $"block:example.buildings.tall[part={y}]", 1, 2)).Dispose();

        static Dictionary<string, byte[]> Of(Func<int, int, int, string?> cell, int x, int y) => new() { ["tower.nbst"] = Write(new TestTemplate(x, y, 1, cell)) };
    }

    [Fact]
    public void ATemplateIsPartOfTheSettingsOfTheGeneration()
    {
        string nof = Tower("Tower", "spacing=\"64\" separation=\"8\"", "<Surface/>");
        string log = Fingerprint(s_tower);
        Assert.Equal(log, Fingerprint(s_tower));
        Assert.NotEqual(log, Fingerprint(s_tower with { Cell = (_, _, _) => Stone }));

        string Fingerprint(TestTemplate template)
        {
            using GeneratedWorld world = Start(nof, new Dictionary<string, byte[]> { ["tower.nbst"] = Write(template) });
            Assert.True(world.Generation.TryGet(DimensionId.Default, out DimensionGeneration? generation));
            return generation.Fingerprint;
        }
    }

    [Theory]
    [InlineData("spacing=\"64\" separation=\"1\"", "", "separation")]
    [InlineData("spacing=\"64\" separation=\"8\"", "<Marker name=\"example.buildings.chest\" x=\"3\"/>", "is out of the template")]
    public void WhatTheTemplatesDecideIsCheckedWhenTheGameLoads(string placement, string marker, string message)
    {
        string nof = Tower("Tower", placement, "<Surface/>", extra: marker);
        AssertRefused(nof, new Dictionary<string, byte[]> { ["tower.nbst"] = Write(s_tower) }, message);
    }

    [Fact]
    public void PiecesThatOverlapAreRefused() =>
        AssertRefused(Village.Replace("x=\"3\"", "x=\"-6\"", StringComparison.Ordinal), files.House, "pieces 1 and 2 overlap");

    [Fact]
    public void AFileThatIsNotATemplateOfThisGameIsRefused()
    {
        string nof = Tower("Tower", "spacing=\"64\" separation=\"8\"", "<Surface/>");
        byte[] tower = Write(s_tower);
        Refuse([], "has the format 0");
        Refuse([1, 2, 3], "is not a template");
        Refuse(tower[..^40], "is not a template");
        Refuse(Change(f => f.Format = 2), "has the format 2");
        Refuse(Change(f => f.SizeX = 257), "has a size of 257");
        Refuse(Change(f => f.SizeX = 33), "has 1 parts instead of 2");
        Refuse(Change(f => f.BlockStates[0] = "block:example.gone.lamp"), "'block:example.gone.lamp', which does not exist");
        Refuse(Change(f => f.BlockStates.Clear()), "has a part that cannot be read");
        Refuse(Change(f => f.Parts[0].Unchanged = Google.Protobuf.ByteString.CopyFrom(1, 2)), "2 bytes of unchanged cells");
        Refuse(Write(new TestTemplate(1, 1, 1, (_, _, _) => "block:example.buildings.gate[orientation=north,part=0]")), "without all its cells");

        void Refuse(byte[] file, string message) => AssertRefused(nof, new Dictionary<string, byte[]> { ["tower.nbst"] = file }, message);

        byte[] Change(Action<World.Schemas.StructureTemplateFile> change)
        {
            World.Schemas.StructureTemplateFile file = World.Schemas.StructureTemplateFile.Parser.ParseFrom(tower);
            change(file);
            return Google.Protobuf.MessageExtensions.ToByteArray(file);
        }
    }

    private static void AssertRefused(string nof, IReadOnlyDictionary<string, byte[]> files, string message)
    {
        Exception? exception = Record.Exception(() => Start(nof, files).Dispose());
        Assert.NotNull(exception);
        Assert.Contains(message, exception.ToString(), StringComparison.Ordinal);
    }

    private static StructureLocation? Find(GeneratedWorld world, string id, BlockCoordinate from, int radius)
    {
        Task<StructureLocation?> search = world.Structures().FindNearestAsync(DimensionId.Default, id, from, radius);
        world.RunUntil(() => search.IsCompleted);
        return search.Result;
    }

    private static void AssertVillage(GeneratedWorld world, StructureLocation village)
    {
        // The origin turns the lowest corner of each piece into another one.
        (int X, int Z, int Turns, int SizeX, int SizeZ)[] pieces = [(-45, -12, 0, 40, 21), (3, -9, 1, 21, 40)];
        foreach ((int x, int z, int turns, int sizeX, int sizeZ) in pieces)
        {
            (int X, int Z) first = (x, z), last = (x + sizeX - 1, z + sizeZ - 1);
            for (int i = 0; i < village.Turns; i++) (first, last) = ((-first.Z, first.X), (-last.Z, last.X));
            var corner = new BlockCoordinate(village.Origin.X + Math.Min(first.X, last.X), village.Origin.Y, village.Origin.Z + Math.Min(first.Z, last.Z));
            AssertPlaced(world, StructureWorlds.House, corner, (turns + village.Turns) % 4);
        }
    }
}
