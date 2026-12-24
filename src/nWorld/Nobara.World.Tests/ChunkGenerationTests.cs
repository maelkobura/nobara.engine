// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Lighting;
using Nobara.Voxel;
using Nobara.World.Tests.Support;
using F = Nobara.Formats;

namespace Nobara.World.Tests;

/// <summary>The chunks that a generator makes: the same whatever the order, the threads, and the chunks around.</summary>
public sealed class ChunkGenerationTests
{
    private static readonly ChunkCoordinate[] Region = GeneratedWorld.Box(2, -2, 2);

    [Fact]
    public void TheChunksDoNotDependOnTheOrderNorOnTheNumberOfWorkers()
    {
        Dictionary<ChunkCoordinate, string>? expected = null;
        foreach ((int workers, int shuffle) in new[] { (1, 0), (2, 1), (12, 2), (12, 3) })
        {
            using var world = new GeneratedWorld(w => w.Harness.WorkerCount = workers);
            ChunkCoordinate[] order = [.. Region];
            if (shuffle > 0) new Random(shuffle).Shuffle(order);
            foreach (ChunkCoordinate[] wave in order.Chunk(17))
            {
                foreach (ChunkCoordinate chunk in wave) world.Hold(chunk);
                world.Tick(shuffle);
            }

            world.RunUntil(() => world.Loading.PendingChunks == 0);
            Dictionary<ChunkCoordinate, string> actual = Region.ToDictionary(c => c, world.Fingerprint);
            if (expected is null)
            {
                expected = actual;
                AssertHasEverything(world);
                continue;
            }

            foreach (ChunkCoordinate chunk in Region) Assert.True(expected[chunk] == actual[chunk], $"{chunk} differs with {workers} workers, order {shuffle}.");
        }
    }

    [Fact]
    public void AChunkAloneIsTheSameAsInAnArea()
    {
        using var area = new GeneratedWorld();
        Dictionary<ChunkCoordinate, string> expected = area.Load(Region);
        foreach (ChunkCoordinate chunk in new ChunkCoordinate[] { new(0, 0, 0), new(1, -2, -1), new(-2, 1, 2), new(0, 2, 0) })
        {
            using var alone = new GeneratedWorld();
            Assert.Equal(expected[chunk], alone.Load(chunk)[chunk]);
        }
    }

    [Fact]
    public void ABillionBlocksAwayTheChunksAreCompleteAndRepeatable()
    {
        const int Far = 1_000_000_000 / 32;
        foreach ((int x, int z) in new[] { (Far, -Far), (-Far, Far) })
        {
            ChunkCoordinate[] chunks = GeneratedWorld.Box(1, -1, 1, x, z);
            using var first = new GeneratedWorld();
            Dictionary<ChunkCoordinate, string> expected = first.Load(chunks);
            Assert.Contains(chunks, c => first.States(c).Contains(first.Block("grass")));
            using var second = new GeneratedWorld();
            Array.Reverse(chunks);
            Assert.Equal(expected, second.Load(chunks));
        }
    }

    [Fact]
    public void TheLastChunksWithCoordinatesAreGenerated()
    {
        using var world = new GeneratedWorld();
        ChunkCoordinate last = new(int.MaxValue / 32, 0, int.MinValue / 32);
        world.Load(last, new ChunkCoordinate(int.MaxValue / 32, -1, int.MinValue / 32));
        Assert.Contains(world.States(last), s => s != 0);
    }

    [Fact]
    public void ChunksThatNobodyWantsAnyLongerAreGivenUpAndMadeAgainTheSame()
    {
        using var world = new GeneratedWorld();
        foreach (ChunkCoordinate chunk in Region) world.Hold(chunk);
        world.Tick(2);
        Assert.True(world.Statistics.ProtoChunks > 0);

        world.LetGo();
        world.RunUntil(() => world.Statistics.IsEmpty);
        Assert.Equal(0, world.Loading.PendingChunks);

        using var other = new GeneratedWorld();
        Assert.Equal(other.Load(Region), world.Load(Region));
    }

    [Fact]
    public void ALimitSmallerThanTheChunksThatWaitBlocksNothing()
    {
        using var reference = new GeneratedWorld();
        using var world = new GeneratedWorld(w =>
        {
            w.Harness.Defaults[WorldSettings.ProtoChunkLimit] = "64";
            w.Harness.Defaults[WorldSettings.JobsPerWorker] = "1";
        });
        int most = 0;
        foreach (ChunkCoordinate chunk in Region) world.Hold(chunk);
        world.RunUntil(() =>
        {
            most = Math.Max(most, world.Statistics.ProtoChunks);
            return world.Loading.PendingChunks == 0;
        });

        // One chunk alone may need 45 others: 5 chunks up and down in the band, 3 in each direction.
        Assert.InRange(most, 1, 64 + 45);
        Assert.Equal(reference.Load(Region), Region.ToDictionary(c => c, world.Fingerprint));
    }

    [Fact]
    public void TheBlocksStayInTheBandAndTheFillIsUnderIt()
    {
        using var world = new GeneratedWorld(w => w.Options = new DimensionGeneratorOptions { MinY = -40, MaxY = 20 });
        world.Load([.. GeneratedWorld.Box(0, -4, 3)]);
        uint bedrock = world.Block("bedrock");
        Assert.All(world.States(new ChunkCoordinate(0, -4, 0)), s => Assert.Equal(bedrock, s));
        uint[] bottom = world.States(new ChunkCoordinate(0, -2, 0));
        Assert.All(bottom[..(24 * 1024)], s => Assert.Equal(bedrock, s));
        Assert.All(bottom[(24 * 1024)..], s => Assert.NotEqual(bedrock, s));
        Assert.Contains(world.States(new ChunkCoordinate(0, 0, 0))[..(21 * 1024)], s => s != 0);
        Assert.All(world.States(new ChunkCoordinate(0, 0, 0))[(21 * 1024)..], s => Assert.Equal(0u, s));
        Assert.All(world.States(new ChunkCoordinate(0, 1, 0)), s => Assert.Equal(0u, s));
        Assert.True(world.Generation.TryGet(DimensionId.Default, out DimensionGeneration? generation));
        Assert.Equal((-40, 20), (generation.MinY, generation.MaxY));
    }

    [Fact]
    public void AboveTheBandNothingIsGenerated()
    {
        using var world = new GeneratedWorld();
        world.Load(new ChunkCoordinate(0, 3, 0), new ChunkCoordinate(0, 50, 0));
        Assert.Equal(0, world.Statistics.StagesScheduled);
        Assert.False(world.Heights.TryGetHeight(world.Terrain, 0, 0, out _));
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(-9)]
    [InlineData(2)]
    public void AChunkAloneBringsTheHeightsOfItsWholeColumn(int y)
    {
        using var whole = new GeneratedWorld();
        ChunkCoordinate[] column = GeneratedWorld.Box(0, -3, 2);
        whole.Load(column);
        int[] expected = new int[1024];
        Array.Fill(expected, int.MinValue);
        foreach (ChunkCoordinate chunk in column)
        {
            uint[] states = whole.States(chunk);
            for (int i = 0; i < states.Length; i++)
            {
                if (whole.Heights.IsOpaque(states[i])) expected[i & 1023] = (chunk.Y * 32) + (i >> 10);
            }
        }

        using var alone = new GeneratedWorld();
        alone.Load(new ChunkCoordinate(0, y, 0));
        int[] actual = new int[1024];
        Assert.True(alone.Heights.CopyColumn(alone.Terrain, 0, 0, actual));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void WithNothingUnderTheBandAnEmptyColumnHasNoHeight()
    {
        using var world = new GeneratedWorld(w =>
        {
            w.Band = "<Band min=\"0\" max=\"31\"/>";
            w.Declare = stages => stages.Add("example.terrain.nothing", new StageOptions { Writes = [GenerationData.Blocks] }, _ => new ActionStage(static (in StageChunk _) => { }));
        });
        world.Load(new ChunkCoordinate(0, 0, 0), new ChunkCoordinate(0, -1, 0));
        Assert.All(world.States(new ChunkCoordinate(0, -1, 0)), s => Assert.Equal(0u, s));
        Assert.False(world.Heights.TryGetHeight(world.Terrain, 3, 3, out _));
    }

    [Fact]
    public void ACaveIsDarkWhenTheChunksAboveItAreNotLoaded()
    {
        using var world = new GeneratedWorld(w => w.Harness.WithLighting = true);
        var cave = new ChunkCoordinate(0, -2, 0);
        world.Load(cave);
        world.Tick(10);
        ILighting light = world.Harness.Context.Resolve<ILighting>();
        uint[] states = world.States(cave);
        int open = 0;
        for (int i = 0; i < states.Length; i++)
        {
            if (states[i] != 0) continue;
            open++;
            var block = new BlockCoordinate(i & 31, -64 + (i >> 10), (i >> 5) & 31);
            Assert.True(light.TryGetBrightness(world.Terrain, block, out Brightness level));
            Assert.Equal(0, level.Sky);
        }

        Assert.True(open > 100, "The chunk has no cave.");
    }

    [Fact]
    public void AStageOfAnotherModuleGoesWhereItAsks()
    {
        using var world = new GeneratedWorld(w => InsertOres(w));
        Assert.Equal(
            [HillsStages.Shape, HillsStages.Caves, HillsStages.Surface, "example.play.ores", HillsStages.Trees],
            world.Generation.TryGet(DimensionId.Default, out DimensionGeneration? generation) ? generation.Generator.Stages.Select(s => s.Name) : []);
        world.Load(Region);
        Assert.Contains(Region, c => world.States(c).Contains(world.Block("ore")));
        Assert.Contains(Region, c => world.States(c).Contains(world.Block("log")));
    }

    [Fact]
    public void AStageThatCannotBeCreatedLeavesTheDimensionWithoutChunks()
    {
        using var world = new GeneratedWorld(w =>
        {
            w.Harness.TerrainPolicy = F.Policy.Log;
            w.Declare = stages => stages.Add("example.terrain.broken", new StageOptions { Writes = [GenerationData.Blocks] }, _ => throw new InvalidOperationException("No noise."));
        });
        world.Hold(new ChunkCoordinate(0, 0, 0));
        world.RunUntil(() => world.Loading.GetStatus(world.Terrain, new ChunkCoordinate(0, 0, 0)).State == ChunkLoadState.Failed);
        Assert.Equal(0, world.Statistics.ProtoChunks);
    }

    [Fact]
    public void AnInsertedStageThatCannotBeCreatedIsLeftOutWithItsModule()
    {
        using var world = new GeneratedWorld(w =>
        {
            w.Harness.PlayPolicy = F.Policy.Disable;
            w.Harness.OnPlayInitialize = context => context.Resolve<IGeneratorRegistry>().InsertStages(context, stages =>
                stages.InsertAfter(InsertionPoints.Ground, "example.play.ores", new StageOptions { Writes = [GenerationData.Blocks] }, _ => throw new InvalidOperationException("No ore.")));
        });
        Assert.False(world.Harness.Context.IsModuleActive(WorldHarness.PlayId));
        using var without = new GeneratedWorld();
        ChunkCoordinate[] area = GeneratedWorld.Box(1, 0, 1);
        Assert.Equal(without.Load(area), world.Load(area));
    }

    [Fact]
    public void NoStageRunsOnceItsModuleIsReleased()
    {
        int released = 0, late = 0, runs = 0;
        using var world = new GeneratedWorld(w =>
        {
            w.Harness.PlayPolicy = F.Policy.Disable;
            w.Harness.OnPlayRelease = () => Volatile.Write(ref released, 1);
            InsertOres(w, (in StageChunk chunk) =>
            {
                Thread.Sleep(1);
                if (Volatile.Read(ref released) == 1) Interlocked.Increment(ref late);
                if (Interlocked.Increment(ref runs) == 20) throw new InvalidOperationException("No more ore.");
            });
        });
        foreach (ChunkCoordinate chunk in Region) world.Hold(chunk);
        world.RunUntil(() => world.Loading.PendingChunks == 0);
        Assert.Equal(1, released);
        Assert.Equal(0, late);
    }

    [Fact]
    public void ADimensionThatNobodyDeclaredIsReported()
    {
        using var world = new GeneratedWorld(w =>
        {
            Action<ModuleContext> enter = w.Harness.OnEnter!;
            w.Harness.OnEnter = context =>
            {
                context.Resolve<IWorldGeneration>().SetGenerator(context, new DimensionId(7), context.Resolve<IGeneratorRegistry>().Get(GeneratedWorld.GeneratorId));
                enter(context);
            };
        });
        Assert.False(world.Generation.TryGet(new DimensionId(7), out _));
        Assert.Contains(world.Harness.Log.Entries, e => e.Level == LogLevel.Warning && e.ToString().Contains("dimension 7", StringComparison.Ordinal));
    }

    [Fact]
    public void AFailureIsThatOfTheModuleOfTheStageAndOnlyItsChunksFail()
    {
        bool fails = true;
        using var world = new GeneratedWorld(w =>
        {
            w.Harness.PlayPolicy = F.Policy.Log;
            InsertOres(w, (in StageChunk chunk) =>
            {
                if (Volatile.Read(ref fails) && chunk.Coordinate == new ChunkCoordinate(0, 0, 0)) throw new InvalidOperationException("No more ore.");
            });
        });
        ChunkCoordinate failing = new(0, 0, 0), beside = new(1, 0, 0), far = new(5, 0, 5);
        foreach (ChunkCoordinate chunk in new[] { failing, beside, far }) world.Hold(chunk);
        world.RunUntil(() => world.Loading.PendingChunks == 0);

        Assert.Equal(ChunkLoadState.Failed, world.Loading.GetStatus(world.Terrain, failing).State);

        // Its trees read the chunk that failed.
        Assert.Equal(ChunkLoadState.Failed, world.Loading.GetStatus(world.Terrain, beside).State);
        Assert.True(world.Loading.GetStatus(world.Terrain, far).IsLoaded);
        LogEntry[] errors = [.. world.Harness.Log.Entries.Where(e => e.Level == LogLevel.Error && e.ToString().Contains("example.play.ores", StringComparison.Ordinal))];
        Assert.Contains(errors, e => e.ToString().Contains("example.play", StringComparison.Ordinal) && e.ToString().Contains("No more ore.", StringComparison.Ordinal));

        // A new ticket asks again.
        world.LetGo();
        Volatile.Write(ref fails, false);
        world.Load(failing, beside);
    }

    [Fact]
    public void WhenTheModuleOfAStageGoesOffTheWorldGoesOnWithoutIt()
    {
        using var world = new GeneratedWorld(w =>
        {
            w.Harness.PlayPolicy = F.Policy.Disable;
            InsertOres(w);
        });
        ChunkCoordinate[] before = GeneratedWorld.Box(1, 0, 0), after = GeneratedWorld.Box(2, -2, 2, 20);
        world.Load(before);
        Assert.Contains(before, c => world.States(c).Contains(world.Block("ore")));
        foreach (ChunkCoordinate chunk in after) world.Hold(chunk);
        world.Tick(2);
        Assert.False(world.Statistics.IsEmpty);

        world.Context.ReportFault(new InvalidOperationException("The ores are out of order."));
        Assert.False(world.Harness.Context.IsModuleActive(WorldHarness.PlayId));
        world.RunUntil(() => world.Loading.PendingChunks == 0);
        using var without = new GeneratedWorld();
        ChunkCoordinate[] elsewhere = GeneratedWorld.Box(2, -2, 2, 40);
        Assert.Equal(without.Load(elsewhere), world.Load(elsewhere));
    }

    [Fact]
    public void ASessionThatEndsInTheMiddleLeavesNothingAndTheNextOneStartsAfresh()
    {
        using var world = new GeneratedWorld();
        foreach (ChunkCoordinate chunk in Region) world.Hold(chunk);
        world.Tick(3);
        Assert.False(world.Statistics.IsEmpty);

        world.LetGo();
        world.Sessions.End();
        world.RunUntil(() => world.Sessions.State == SessionState.None);
        Assert.True(world.Statistics.IsEmpty);
        Assert.Null(world.Generation.WorldSeed);
        Assert.False(world.Generation.TryGet(DimensionId.Default, out _));

        // The counters of nContext would have stopped the engine.
        world.Generation.SetWorldSeed(GeneratedWorld.Seed);
        world.Sessions.Start();
        world.RunUntil(() => world.Sessions.State == SessionState.Active);
        using var other = new GeneratedWorld();
        Assert.Equal(other.Load(Region), world.Load(Region));
    }

    [Fact]
    public void TheSeedOfTheWorldIsDrawnUnlessItIsGiven()
    {
        using var given = new GeneratedWorld();
        Assert.Equal(GeneratedWorld.Seed, given.Generation.WorldSeed);
        Assert.True(given.Generation.TryGet(DimensionId.Default, out DimensionGeneration? derived));
        Assert.NotEqual(GeneratedWorld.Seed, derived.Seed);

        using var first = new GeneratedWorld(w => w.WorldSeed = null);
        using var second = new GeneratedWorld(w => w.WorldSeed = null);
        Assert.NotNull(first.Generation.WorldSeed);
        Assert.NotEqual(first.Generation.WorldSeed, second.Generation.WorldSeed);

        using var own = new GeneratedWorld(w => w.Options = new DimensionGeneratorOptions { Seed = new GenerationSeed(5) });
        Assert.True(own.Generation.TryGet(DimensionId.Default, out DimensionGeneration? chosen));
        Assert.Equal(new GenerationSeed(5), chosen.Seed);
    }

    [Fact]
    public void TheGeneratorOfADimensionIsChosenOnceBeforeTheSession()
    {
        GeneratedWorld? built = null;
        using var world = new GeneratedWorld(w =>
        {
            built = w;
            Action<ModuleContext> enter = w.Harness.OnEnter!;
            w.Harness.OnEnter = context =>
            {
                IWorldGeneration generation = context.Resolve<IWorldGeneration>();
                Generator hills = context.Resolve<IGeneratorRegistry>().Get(GeneratedWorld.GeneratorId);
                Assert.Throws<ArgumentException>(() => generation.SetGenerator(context, DimensionId.Default, hills, new DimensionGeneratorOptions { MinY = 200 }));
                DimensionGeneratorHandle handle = generation.SetGenerator(context, DimensionId.Default, hills);
                Assert.Throws<ArgumentException>(() => generation.SetGenerator(context, DimensionId.Default, hills));
                handle.Dispose();
                enter(context);
            };
        });
        Assert.Throws<InvalidOperationException>(() => world.Generation.SetWorldSeed(default));
        Assert.Throws<InvalidOperationException>(() => world.Generation.SetGenerator(world.Context, new DimensionId(3), world.Context.Resolve<IGeneratorRegistry>().Get(GeneratedWorld.GeneratorId)));
    }

    [Fact]
    public void AStageThatTouchesWhatItDidNotDeclareFails()
    {
        foreach ((ChunkAction action, string message) in new (ChunkAction, string)[]
        {
            (static (in StageChunk c) => c.Write(HillsStages.Density)[0] = 1, "StageOptions.Writes"),
            (static (in StageChunk c) => _ = c.Read(HillsStages.Density)[0], "StageOptions.Reads"),
            (static (in StageChunk c) => _ = c.Read(GenerationData.Blocks, 1, 0, 0)[0], "farther than the radii"),
            (static (in StageChunk c) => _ = c.GetBlock(new BlockCoordinate(c.Origin.X, c.Origin.Y - 1, c.Origin.Z)), "farther than the radii"),
        })
        {
            using var world = new GeneratedWorld(w =>
            {
                w.Harness.TerrainPolicy = F.Policy.Log;
                w.Declare = stages => stages.Add("example.terrain.wrong", new StageOptions { Reads = [GenerationData.Blocks], Writes = [GenerationData.Blocks] }, _ => new ActionStage(action));
            });
            world.Hold(new ChunkCoordinate(0, 0, 0));
            world.RunUntil(() => world.Loading.GetStatus(world.Terrain, new ChunkCoordinate(0, 0, 0)).State == ChunkLoadState.Failed);
            Assert.Contains(world.Harness.Log.Entries, e => e.Level == LogLevel.Error && e.ToString().Contains(message, StringComparison.Ordinal));
        }
    }

    private static void AssertHasEverything(GeneratedWorld world)
    {
        foreach (string block in new[] { "stone", "grass", "log", "leaves" }) Assert.Contains(Region, c => world.States(c).Contains(world.Block(block)));
    }

    private static void InsertOres(GeneratedWorld world, ChunkAction? action = null) => world.Harness.OnPlayInitialize = context =>
        context.Resolve<IGeneratorRegistry>().InsertStages(context, stages =>
        {
            if (!stages.Contains(InsertionPoints.Ground)) return;
            uint stone = world.Block("stone"), ore = world.Block("ore");
            stages.InsertAfter(InsertionPoints.Ground, "example.play.ores", new StageOptions { Writes = [GenerationData.Blocks] }, stage => new ActionStage((in StageChunk chunk) =>
            {
                action?.Invoke(chunk);
                DerivedRandom random = stage.StageSeed.Derive(chunk.Coordinate).CreateRandom();
                for (int i = 0; i < 40; i++)
                {
                    ref uint block = ref chunk.Blocks[random.NextInt32(0, Chunk.Volume)];
                    if (block == stone) block = ore;
                }
            }));
        });
}
