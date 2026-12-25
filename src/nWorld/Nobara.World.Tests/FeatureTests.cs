// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Loading;
using Nobara.Core.Logging;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.ResourceCompiler.Nof;
using Nobara.Voxel;
using Nobara.World.Tests.Support;
using static Nobara.World.Tests.Support.FeatureWorlds;
using F = Nobara.Formats;

namespace Nobara.World.Tests;

/// <summary>What the features place, whatever the chunks that they cross and the order in which these are generated.</summary>
public sealed class FeatureTests
{
    // The number of chunks, 10,082, is that of a view of 40 chunks around a player.
    [Fact]
    public void NoTreeIsCutByTheBorderOfAChunk()
    {
        using GeneratedWorld world = Start(Tree);
        AssertTrees(world.LoadArea(-35, -35, 71, minY: 0));
    }

    [Theory]
    [InlineData(31_250_000, 31_250_000)]
    [InlineData(-31_250_000, 31_250_000)]
    [InlineData(-31_250_000, -31_250_000)]
    public void TheTreesAreWholeABillionBlocksAway(int x, int z)
    {
        using GeneratedWorld world = Start(Tree);
        AssertTrees(world.LoadArea(x, z, 8, minY: 0));
    }

    // The lowest and the highest coordinates of a block: a tree whose leaves would have none is not there.
    [Fact]
    public void TheFeaturesStopAtTheEndOfTheCoordinates()
    {
        using GeneratedWorld world = Start(Tree + Ore);
        const int Last = int.MaxValue / 32;
        const int First = int.MinValue / 32;
        world.Load(new ChunkCoordinate(Last, 0, Last), new ChunkCoordinate(First, 0, First), new ChunkCoordinate(First, -1, Last));
    }

    [Fact]
    public void NeitherTheOrderNorTheWorkersChangeTheFeatures()
    {
        const string All = Tree + Ore + Shrine;
        using GeneratedWorld one = Start(All, w => w.Harness.WorkerCount = 1);
        using GeneratedWorld many = Start(All, w => w.Harness.WorkerCount = 6);
        FeatureArea expected = one.LoadArea(-3, -3, 7, shuffle: null);

        Assert.True(expected.States.SequenceEqual(many.LoadArea(-3, -3, 7, shuffle: 7).States));
    }

    // Many shrines meet, and the trees come before them: every one that is there has its eight cells, and no cell is alone.
    [Fact]
    public void ABlockOfSeveralCellsIsPlacedWholeOrNotAtAll()
    {
        using GeneratedWorld world = Start(Shrine + Tree.Replace("<Placement", "<Priority>5</Priority><Placement", StringComparison.Ordinal));
        FeatureArea area = world.LoadArea(-6, -6, 13, minY: 0, maxY: 0);
        IBlockRegistry blocks = world.Harness.Context.Resolve<IBlockRegistry>();
        BlockType shrine = blocks.Get("block:example.features.shrine");
        StateProperty part = shrine.GetProperty("part");
        int[] parts = new int[8];
        int inTwoChunks = 0;
        foreach ((int x, int y, int z) in area.Find(shrine.Contains))
        {
            BlockCell cell = shrine.Footprint[blocks.GetValue(area[x, y, z], part)];
            (int ox, int oy, int oz) = (x - cell.X, y - cell.Y, z - cell.Z);
            parts[blocks.GetValue(area[x, y, z], part)]++;
            Assert.Equal(Ground + 1, oy);
            for (int i = 0; i < 8; i++)
            {
                BlockCell other = shrine.Footprint[i];
                if (area.Contains(ox + other.X, oy + other.Y, oz + other.Z)) Assert.Equal(blocks.With(shrine.DefaultState, part, i), area[ox + other.X, oy + other.Y, oz + other.Z]);
            }

            if (ox % 32 == 31 && cell.X == 1) inTwoChunks++;
        }

        Assert.True(parts[0] > 1000, $"{parts[0]} shrines");
        Assert.True(inTwoChunks > 40, $"{inTwoChunks} cells");
        Assert.True(area.Count(world.Block("log")) > 0);
    }

    [Fact]
    public void EachLowestCellOfABlockNeedsItsSupport()
    {
        using GeneratedWorld world = Start(Shrine, hasSteps: true);
        FeatureArea area = world.LoadArea(-3, -3, 6, minY: 0, maxY: 0);
        BlockType shrine = world.Harness.Context.Resolve<IBlockRegistry>().Get("block:example.features.shrine");
        uint grass = world.Block("grass");
        int cells = 0;
        foreach ((int x, int y, int z) in area.Find(shrine.Contains))
        {
            if (shrine.Contains(area[x, y - 1, z])) continue;
            Assert.Equal(grass, area[x, y - 1, z]);
            cells++;
        }

        Assert.True(cells > 400, $"{cells} cells");
    }

    // Crosses of 41 blocks: the stage reads three chunks around, and two crosses never meet.
    [Theory]
    [InlineData(0, 0)]
    [InlineData(31_250_000, -31_250_000)]
    public void WideFeaturesAreWholeAndNeverMeet(int x, int z)
    {
        FeatureArea expected = Load(null);
        FeatureArea area = Load(5);
        Assert.True(expected.States.SequenceEqual(area.States));

        uint log = area.World.Block("log"), ore = area.World.Block("ore");
        (int X, int Y, int Z)[] centers = [.. area.Find(log)];
        Assert.True(centers.Length > 5, $"{centers.Length} crosses");
        foreach ((int cx, int cy, int cz) in centers)
        {
            for (int i = -20; i <= 20; i++)
            {
                if (i == 0) continue;
                if (area.Contains(cx + i, cy, cz)) Assert.Equal(ore, area[cx + i, cy, cz]);
                if (area.Contains(cx, cy, cz + i)) Assert.Equal(ore, area[cx, cy, cz + i]);
            }

            Assert.All(centers.Where(c => c != (cx, cy, cz)), c => Assert.True(Math.Abs(c.X - cx) > 40 || Math.Abs(c.Z - cz) > 40));
        }

        FeatureArea Load(int? shuffle)
        {
            GeneratedWorld world = Start(Crystal(WorldHarness.TerrainId).Replace("count=\"3\"", "count=\"0.4\"", StringComparison.Ordinal), w => w.Harness.OnInitialize = context =>
            {
                context.Resolve<IGeneratorRegistry>().RegisterType(context, w.Harness.Type);
                context.Resolve<IGeneratorRegistry>().RegisterFeatureType(context, new FeatureType("example.terrain.crystal", c => new CrossShape(c)));
            });
            using (world) return world.LoadArea(x, z, 12, minY: 0, maxY: 0, shuffle: shuffle);
        }
    }

    [Fact]
    public void AFeatureThatNeedsRoomIsNotPlacedWithoutIt()
    {
        // The cave is 11 blocks high: a trunk of 4 is there and one of 12 is not.
        string tall = Tree.Replace("Height=\"4\"", "Height=\"12\"", StringComparison.Ordinal);
        Assert.Equal(0, Count(tall));
        Assert.True(Count(Tree) > 0);

        static int Count(string tree)
        {
            using GeneratedWorld world = Start(InCave(tree), hasCave: true);
            return world.LoadArea(-2, -2, 5).Count(world.Block("log"));
        }
    }

    // The floor is reached from the 9 places at most 8 blocks over it: 9 / 32 of the draws. The grass would hold the
    // plant as well, but what is over the ground is not underground.
    [Fact]
    public void AFeatureUndergroundFindsTheFloorOfACave()
    {
        using GeneratedWorld world = Start(InCave(Plant("log", "count=\"32\"")).Replace("<Support", "<Support block=\"block:example.worlds.grass\"/><Support", StringComparison.Ordinal), hasCave: true);
        FeatureArea area = world.LoadArea(-3, -3, 7);
        (int X, int Y, int Z)[] plants = [.. area.Find(world.Block("log"))];

        Assert.All(plants, p => Assert.Equal(CaveFloor, p.Y + area.Y));
        AssertNear(9 * 49, plants.Length, 0.1);
    }

    [Theory]
    [InlineData(0.05)]
    [InlineData(1)]
    [InlineData(2.5)]
    public void TheDensityIsThatOfTheResource(double count)
    {
        using GeneratedWorld world = Start(Plant("log", FormattableString.Invariant($"count=\"{count}\"")));
        FeatureArea area = world.LoadArea(-20, -20, 40, minY: 0, maxY: 0);

        AssertNear(1600 * count, area.Count(world.Block("log")), count < 1 ? 0.35 : 0.06);
    }

    [Fact]
    public void AVeinHasItsSizeAndStaysInItsRock()
    {
        using GeneratedWorld without = Start(string.Empty, hasCave: true);
        using GeneratedWorld world = Start(Ore, hasCave: true);
        FeatureArea before = without.LoadArea(-4, -4, 8);
        FeatureArea area = world.LoadArea(-4, -4, 8);
        uint ore = world.Block("ore");
        uint stone = world.Block("stone");
        int rock = before.Count(stone);
        for (int i = 0; i < area.States.Length; i++)
        {
            Assert.True(area.States[i] == before.States[i] || (area.States[i] == ore && before.States[i] == stone));
        }

        // 4 veins of 24 blocks in 32,768: they hardly meet.
        AssertNear(rock * (4 * 24 / 32768.0), area.Count(ore), 0.06);
    }

    [Fact]
    public void ThePlacementKeepsItsHeights()
    {
        using GeneratedWorld world = Start(Plant("ore", "place=\"Underground\" count=\"64\" min=\"-40\" max=\"-5\"").Replace("</Placement>", Rock + "</Placement>", StringComparison.Ordinal));
        FeatureArea area = world.LoadArea(-2, -2, 4);
        int[] heights = [.. area.Find(world.Block("ore")).Select(p => p.Y + area.Y)];

        Assert.Equal(-40, heights.Min());
        Assert.Equal(-5, heights.Max());
    }

    // The top of the band cuts nothing: a tree that does not fit is not there.
    [Fact]
    public void AFeatureStaysInsideTheBand()
    {
        using GeneratedWorld low = Start(Tree, w => w.Options = new DimensionGeneratorOptions { MaxY = Ground + 6 });
        using GeneratedWorld high = Start(Tree, w => w.Options = new DimensionGeneratorOptions { MaxY = Ground + 5 });

        AssertTrees(low.LoadArea(-3, -3, 6, minY: 0, maxY: 0));
        Assert.Equal(0, high.LoadArea(-3, -3, 6, minY: 0, maxY: 0).Count(high.Block("log")));
    }

    [Fact]
    public void TheHighestPriorityWinsThenTheFirstIdentifier()
    {
        // Both fill the same layer over the ground.
        string first = Plant("ore", "count=\"256\"", "Alder");
        string second = Plant("log", "count=\"256\"", "Birch");
        Assert.True(Share(first + second) > 0.5);
        Assert.True(Share(first + second.Replace("<Placement", "<Priority>1</Priority><Placement", StringComparison.Ordinal)) < 0.5);

        static double Share(string nof)
        {
            using GeneratedWorld world = Start(nof);
            FeatureArea area = world.LoadArea(-2, -2, 5, minY: 0, maxY: 0);
            double ore = area.Count(world.Block("ore"));
            return ore / (ore + area.Count(world.Block("log")));
        }
    }

    [Fact]
    public void AModuleAddsAFeatureToTheBiomeOfAnother()
    {
        using GeneratedWorld before = WithBiomes(Tree);
        using GeneratedWorld after = WithBiomes(Tree, Plant("ore", "count=\"16\"").Replace(ToHills, $"<Biome>{BiomeWorlds.Desert}</Biome>", StringComparison.Ordinal));
        FeatureArea old = before.LoadArea(-4, -4, 9, minY: 0);
        FeatureArea area = after.LoadArea(-4, -4, 9, minY: 0);
        uint ore = after.Block("ore");
        int inDesert = 0;
        foreach ((int x, int y, int z) in area.Find(ore))
        {
            Assert.True(after.Maps.TryGetBiome(DimensionId.Default, new BlockCoordinate(area.X + x, area.Y + y, area.Z + z), out Biome? biome));
            Assert.Equal(BiomeWorlds.Desert, biome.ObjectId);
            inDesert++;
        }

        // The trees of the other module are where they were.
        Assert.True(inDesert > 100, $"{inDesert} plants");
        Assert.Equal(old.Find(before.Block("log")), area.Find(after.Block("log")));

        static GeneratedWorld WithBiomes(params string[] nofs) => BiomeWorlds.Start(world =>
        {
            world.Band = "<Band min=\"-64\" max=\"63\"/>" + BiomeWorlds.Selector;
            world.Declare = stages => Declare(stages, world);
            for (int i = 0; i < nofs.Length; i++) world.Mods.Add(Module(nofs[i], $"example.mod{(char)('a' + i)}", BiomeWorlds.Default));
        });
    }

    [Fact]
    public void AFeatureNamesItsBiomesAndItsGroundByTag()
    {
        const string Tags = """
            <Tag registry="biome"><Name>Dry</Name><Content><Member>biome:example.biomes.desert</Member></Content></Tag>
            <Tag registry="block"><Name>Soil</Name><Content><Member>block:example.worlds.grass</Member></Content></Tag>
            """;
        string plant = Plant("ore", "count=\"16\"")
            .Replace(ToHills, "<BiomeTag>#example.features.dry</BiomeTag>", StringComparison.Ordinal)
            .Replace("<Support block=\"block:example.worlds.grass\"/>", "<Support tag=\"#example.features.soil\"/>", StringComparison.Ordinal);
        using GeneratedWorld world = BiomeWorlds.Start(w =>
        {
            w.Band = "<Band min=\"-64\" max=\"63\"/>" + BiomeWorlds.Selector;
            w.Declare = stages => Declare(stages, w);
            w.Mods.Add(Module(Tags + plant, dependencies: BiomeWorlds.Default));
        });

        Assert.True(world.LoadArea(-4, -4, 9, minY: 0, maxY: 0).Count(world.Block("ore")) > 100);
    }

    [Fact]
    public void AModuleProvidesATypeOfFeature()
    {
        const string Settings = "<CrystalSettings><Name>Crystal</Name><Content><Feature>feature:example.features.crystal</Feature><Block>block:example.worlds.ore</Block><Length>9</Length></Content></CrystalSettings>";
        using GeneratedWorld world = StartCrystals(Crystal(WorldHarness.TerrainId) + Settings);
        FeatureArea area = world.LoadArea(-2, -2, 5, minY: 0);
        uint ore = world.Block("ore");
        (int X, int Y, int Z)[] tops = [.. area.Find(ore).Where(p => p.Y == Ground + 9)];

        Assert.NotEmpty(tops);
        Assert.All(tops, t => Assert.True(Enumerable.Range(0, 9).All(i => area[t.X, t.Y - i, t.Z] == ore) && area[t.X, t.Y + 1, t.Z] == 0));
        Assert.Contains(area.Find(ore), p => p.Y == Ground + 1 && area[p.X, p.Y + 1, p.Z] == 0);
    }

    [Fact]
    public void AShapeThatRefusesItsSettingsStopsTheLoading() =>
        AssertStops(() => StartCrystals(Crystal(WorldHarness.TerrainId)), "a crystal needs a <CrystalSettings>");

    [Theory]
    [InlineData(12, 9, "out of the extent")]
    [InlineData(-1, 9, "broken")]
    public void AShapeThatIsNotRightFailsItsChunksAndNamesTheFeature(int length, int up, string reason)
    {
        using GeneratedWorld world = StartCrystal(length, up, F.Policy.Disable);
        world.LoadArea(-1, -1, 2, minY: 0, maxY: 0);

        LogEntry error = world.Harness.Log.Entries.First(e => e.Level >= LogLevel.Error);
        Assert.Contains("feature:example.features.crystal", error.ToString() + error.Exception, StringComparison.Ordinal);
        Assert.Contains(reason, error.ToString() + error.Exception, StringComparison.Ordinal);

        // The module of the feature is off, not the one of the generator: the chunks are there, without it.
        Assert.False(world.Harness.Context.IsModuleActive(WorldHarness.PlayId));
        Assert.True(world.Harness.Context.IsModuleActive(WorldHarness.TerrainId));
    }

    [Fact]
    public void AnExtentThatIsTooLargeStopsTheLoading()
    {
        AssertStops(() => StartCrystal(4, FeatureExtent.Max + 1, F.Policy.Stop), "extent");
    }

    [Fact]
    public void AnUnknownTypeStopsTheLoading() => AssertStops(() => Start(Crystal(WorldHarness.TerrainId)), "no active module registers the type of feature");

    [Fact]
    public void AGeneratorWithoutHeightsPlacesOnlyWhatIsUnderground()
    {
        using GeneratedWorld world = Start(Tree + Ore, w => w.Declare = stages => Declare(stages, w, hasHeights: false));
        FeatureArea area = world.LoadArea(-1, -1, 3);

        Assert.Equal(0, area.Count(world.Block("log")));
        Assert.True(area.Count(world.Block("ore")) > 0);
        Assert.Contains(world.Harness.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("feature:example.features.tree", StringComparison.Ordinal));
    }

    [Fact]
    public void TheFingerprintOfTheSettingsHoldsTheFeatures()
    {
        string expected = Fingerprint(Tree);
        Assert.Equal(expected, Fingerprint(Tree));
        Assert.NotEqual(expected, Fingerprint(Tree.Replace("count=\"2\"", "count=\"3\"", StringComparison.Ordinal)));
        Assert.NotEqual(expected, Fingerprint(Tree + Ore));

        // What no stage places changes nothing in the world.
        Assert.Equal(Fingerprint(string.Empty, hasHeights: false), Fingerprint(Tree, hasHeights: false));
        const string Tag = "<Tag registry=\"block\"><Name>Soil</Name><Content><Member>block:example.worlds.{0}</Member></Content></Tag>";
        string tagged = Tree.Replace("block=\"block:example.worlds.grass\"", "tag=\"#example.features.soil\"", StringComparison.Ordinal);
        Assert.NotEqual(
            Fingerprint(tagged + Tag.Replace("{0}", "grass", StringComparison.Ordinal)),
            Fingerprint(tagged + Tag.Replace("{0}", "stone", StringComparison.Ordinal)));

        static string Fingerprint(string nof, bool hasHeights = true)
        {
            using GeneratedWorld world = Start(nof, w => w.Declare = stages => Declare(stages, w, hasHeights: hasHeights));
            Assert.True(world.Generation.TryGet(DimensionId.Default, out DimensionGeneration? generation));
            return generation.Fingerprint;
        }
    }

    // A chunk only needs those that touch it, as long as the features are no wider than 16 blocks on each side.
    [Fact]
    public void TheRadiusOfTheStageFollowsTheExtentOfTheFeatures()
    {
        Assert.Equal((0, 0), Radius(string.Empty));
        Assert.Equal((1, 1), Radius(Tree + Ore + Shrine));

        static (int, int) Radius(string nof)
        {
            using GeneratedWorld world = Start(nof);
            StageOptions options = world.Harness.Context.Resolve<IGeneratorRegistry>().Get(GeneratedWorld.GeneratorId).Stages.Single(s => s.Name == Stage).Options;
            return (options.HorizontalRadius, options.VerticalRadius);
        }
    }

    private static string Plant(string block, string placement, string name = "Plant") => $"""
        <Feature><Name>{name}</Name><Content>
          <Plant block="block:example.worlds.{block}"/>
          <Placement {placement}>{(placement.Contains("Underground", StringComparison.Ordinal) ? string.Empty : "<Support block=\"block:example.worlds.grass\"/>")}</Placement>
          {ToHills}
        </Content></Feature>
        """;

    private static string InCave(string feature) => feature
        .Replace("<Placement", "<Placement place=\"Underground\"", StringComparison.Ordinal)
        .Replace("<Support block=\"block:example.worlds.grass\"/>", "<Support block=\"block:example.worlds.stone\"/>", StringComparison.Ordinal);

    private static string Crystal(string module) => $"""
        <Feature><Name>Crystal</Name><Content>
          <Custom type="{module}.crystal"/>
          <Placement count="3"/>
          {ToHills}
        </Content></Feature>
        """;

    private static GeneratedWorld StartCrystals(string nof) => Start(nof, w => w.Harness.OnInitialize = context =>
    {
        context.Resolve<IGeneratorRegistry>().RegisterType(context, w.Harness.Type);
        Samples.Crystals.Initialize(context);
    });

    private static GeneratedWorld StartCrystal(int length, int up, F.Policy policy) => Start(Crystal(WorldHarness.PlayId), w =>
    {
        w.Harness.PlayPolicy = policy;
        w.Harness.OnPlayInitialize = context => context.Resolve<IGeneratorRegistry>().RegisterFeatureType(context, new FeatureType("example.play.crystal", c => new CrystalShape(c, length, up)));
    });

    private static void AssertStops(Func<GeneratedWorld> start, string message)
    {
        EngineStopException stop = Assert.Throws<EngineStopException>(start);
        WorldLoadException error = Assert.IsType<WorldLoadException>(stop.InnerException);
        Assert.Contains(message, Assert.Single(error.Problems).Message, StringComparison.Ordinal);
    }

    private static void AssertNear(double expected, int actual, double tolerance) =>
        Assert.InRange(actual, expected * (1 - tolerance), expected * (1 + tolerance));

    // Rebuilds the crown of every trunk, and finds the same leaves, no more and no less.
    private static void AssertTrees(FeatureArea area)
    {
        uint log = area.World.Block("log");
        uint leaves = area.World.Block("leaves");
        var expected = new HashSet<(int, int, int)>();
        int trunks = 0;
        int onBorders = 0;
        foreach ((int x, int y, int z) in area.Find(log).Where(p => p.Y + area.Y == Ground + 1))
        {
            trunks++;
            if (x % 32 is < 2 or > 29 && z % 32 is < 2 or > 29) onBorders++;
            for (int i = 1; i < 4; i++) Assert.Equal(log, area[x, y + i, z]);
            for (int dy = -2; dy <= 2; dy++)
            {
                for (int dz = -2; dz <= 2; dz++)
                {
                    for (int dx = -2; dx <= 2; dx++)
                    {
                        if ((dx * dx) + (dy * dy) + (dz * dz) > 6 || !area.Contains(x + dx, y + 3 + dy, z + dz)) continue;
                        expected.Add((x + dx, y + 3 + dy, z + dz));
                        Assert.Contains(area[x + dx, y + 3 + dy, z + dz], new[] { log, leaves });
                    }
                }
            }
        }

        Assert.True(trunks > 0 && onBorders > 0, $"{trunks} trees, {onBorders} on corners");
        foreach ((int x, int y, int z) in area.Find(leaves))
        {
            // The trunk of the leaves at the edge of the area may be out of it.
            if (x >= 2 && z >= 2 && x < area.Size - 2 && z < area.Size - 2) Assert.Contains((x, y, z), expected);
        }
    }

    private sealed class CrossShape(FeatureShapeContext context) : IFeatureShape
    {
        private readonly uint _center = context.Blocks.Get("block:example.worlds.log").DefaultState;
        private readonly uint _arm = context.Blocks.Get("block:example.worlds.ore").DefaultState;

        public FeatureExtent Extent => new(20, 0, 0);

        public bool IsWhole => true;

        [HotPath]
        public void Build(ref FeatureCanvas canvas, ref DerivedRandom random)
        {
            canvas.Place(0, 0, 0, _center);
            for (int i = 1; i <= 20; i++)
            {
                canvas.Place(i, 0, 0, _arm);
                canvas.Place(-i, 0, 0, _arm);
                canvas.Place(0, 0, i, _arm);
                canvas.Place(0, 0, -i, _arm);
            }
        }
    }

    private sealed class CrystalShape(FeatureShapeContext context, int length, int? up = null) : IFeatureShape
    {
        private readonly uint _state = context.Blocks.Get("block:example.worlds.ore").DefaultState;

        public FeatureExtent Extent => new(0, up ?? length - 1, 0);

        [HotPath]
        public void Build(ref FeatureCanvas canvas, ref DerivedRandom random)
        {
            if (length < 0) throw new InvalidOperationException("The shape is broken.");
            for (int y = 0; y < length; y++) canvas.Place(0, y, 0, _state);
        }
    }
}
