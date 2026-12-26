// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Context;
using Nobara.Core.Logging;
using Nobara.Game;
using Nobara.Lighting;
using Nobara.Save;
using Nobara.Save.Tests.Support;
using Nobara.Voxel;
using Nobara.World.Tests.Support;

namespace Nobara.World.Tests;

/// <summary>What a saved world keeps of its generation: its seed, its settings, its chunks, and the heights of its columns.</summary>
public sealed class SavedGenerationTests
{
    private const int Far = 1_000_000_000 / 32;

    // Its cave goes on in the chunk above, at the corner of the chunk among others.
    private static readonly ChunkCoordinate Cave = new(1, -2, 4);
    private static readonly ChunkCoordinate Sky = new(1, 50, 4);

    private readonly MemoryStorageBackend _backend = new();

    [Fact]
    public void ChunksStayAsTheyWereMadeWhenTheGeneratorChanges()
    {
        ChunkCoordinate[] old = [new(0, 0, 0), new(0, 1, 0), new(Far, 0, -Far), new(-Far, 0, Far)];
        ChunkCoordinate[] later = [new(9, 0, 9), new(Far, 0, Far)];
        Dictionary<ChunkCoordinate, string> made;
        string before;
        using (GeneratedWorld world = Open())
        {
            made = world.Load(old);
            before = Current(world).Fingerprint;
            Assert.Equal(64, before.Length);
            world.Save();
            Assert.Empty(world.Changes);
        }

        using var reference = new GeneratedWorld(Flatten);
        Dictionary<ChunkCoordinate, string> expected = reference.Load(later);

        // The change is told until a point records the new settings.
        for (int round = 0; round < 2; round++)
        {
            using GeneratedWorld world = Open(Flatten);
            GenerationSettingsChange change = Assert.Single(world.Changes);
            Assert.Equal((DimensionId.Default, before, Current(world).Fingerprint), (change.Dimension, change.OldFingerprint, change.NewFingerprint));
            Assert.Equal([GeneratedWorld.GeneratorId], change.Resources.AsEnumerable());
            Assert.Equal([HillsStages.Caves, "example.terrain.flat", HillsStages.Shape, HillsStages.Surface, HillsStages.Trees], change.Stages.AsEnumerable());
            Assert.Equal(made, world.Load(old));
            Assert.Equal(0, world.Statistics.StagesScheduled);
            Assert.Equal(expected, world.Load(later));
            if (round == 1) world.Save();
        }

        using GeneratedWorld last = Open(Flatten);
        Assert.Empty(last.Changes);
        Assert.Equal(made, last.Load(old));
        Assert.Equal(expected, last.Load(later));
        Assert.Equal(0, last.Statistics.StagesScheduled);
    }

    [Fact]
    public void TheColorsOfABiomeAreNotSettingsOfTheGenerationAndItsClimateIs()
    {
        string plain = FingerprintWith(string.Empty);

        Assert.Equal(plain, FingerprintWith("<Tints grass=\"#112233\"><Block block=\"block:example.worlds.bedrock\" color=\"#445566\"/></Tints>"));
        Assert.NotEqual(plain, FingerprintWith("<Climate temperature=\"0.9\"/>"));

        static string FingerprintWith(string content)
        {
            using var world = new GeneratedWorld(w =>
            {
                w.Band = BiomeWorlds.Band();
                w.Mods.Add(WorldHarness.Module(
                    "example.biomes",
                    $"""
                    <Nobara version="1.0.0" namespace="Example/Biomes">
                    <Biome><Name>Plains</Name><Content>{content}</Content></Biome>
                    <HillsBiome><Name>Plains</Name><Content>
                      <Biome>biome:example.biomes.plains</Biome><Generator>{GeneratedWorld.GeneratorId}</Generator><Target><Axis name="heat" max="0"/></Target>
                    </Content></HillsBiome>
                    </Nobara>
                    """,
                    GeneratedWorld.Worlds(BiomeWorlds.Band())));
            });
            return Current(world).Fingerprint;
        }
    }

    [Fact]
    public void AfterACrashBeforeTheFirstPointOfTheGameTheChunksAreMadeAgainTheSame()
    {
        ChunkCoordinate[] area = GeneratedWorld.Box(1, -1, 1);
        Dictionary<ChunkCoordinate, string> made;
        GenerationSeed? seed;
        using (GeneratedWorld world = Open(w => w.WorldSeed = null))
        {
            // Nobody asks for this point: it keeps the seed that was drawn.
            world.RunUntil(() => world.Saves.LastPoint is { Succeeded: true });
            made = world.Load(area);
            seed = world.Generation.WorldSeed;
        }

        // The seed that the game gives is for a new world.
        using GeneratedWorld again = Open();
        Assert.Equal(seed, again.Generation.WorldSeed);
        Assert.NotEqual(GeneratedWorld.Seed, again.Generation.WorldSeed);
        Assert.Equal(made, again.Load(area));
        Assert.True(again.Statistics.StagesScheduled > 0);
        Assert.Empty(again.Changes);
    }

    [Fact]
    public void WhatIsAboveTheBandIsNotSavedAndWhatIsUnderItIs()
    {
        using GeneratedWorld world = Open();
        world.RunUntil(() => world.Saves.LastPoint is not null);
        world.Load(new ChunkCoordinate(0, 3, 0), Sky);
        Assert.Equal(0, world.Save().Chunks);

        // A chunk of air in the band was made, and is saved. The chunks around, never finished, are not.
        world.Load(new ChunkCoordinate(0, 2, 0), new ChunkCoordinate(0, -9, 0));
        Assert.All(world.States(new ChunkCoordinate(0, 2, 0)), s => Assert.Equal(0u, s));
        Assert.Equal(2, world.Save().Chunks);
    }

    [Fact]
    public void WithoutItsGeneratorAWorldKeepsItsChunksAndItsSettings()
    {
        var made = new ChunkCoordinate(0, 0, 0);
        var missing = new ChunkCoordinate(4, 0, 0);
        string fingerprint;
        using (GeneratedWorld world = Open())
        {
            fingerprint = world.Load(made)[made];
            world.Save();
        }

        using (GeneratedWorld world = Open(w => w.HasGenerator = false))
        {
            Assert.False(world.Generation.TryGet(DimensionId.Default, out _));
            Assert.Equal(fingerprint, world.Load(made)[made]);
            world.Hold(missing);
            world.RunUntil(() => world.Loading.GetStatus(world.Terrain, missing).State == ChunkLoadState.Failed);
            Assert.Contains(world.Harness.Log.Entries, e => e.Level == LogLevel.Error && e.ToString().Contains(GeneratedWorld.GeneratorId, StringComparison.Ordinal));
            world.Save();
        }

        using var reference = new GeneratedWorld();
        using GeneratedWorld back = Open(w => w.WorldSeed = null);
        Assert.Empty(back.Changes);
        Assert.Equal(GeneratedWorld.Seed, back.Generation.WorldSeed);
        Assert.Equal(reference.Load(missing), back.Load(missing));
    }

    [Fact]
    public void ASessionThatKeepsNoWorldIsGeneratedAsWithoutSaves()
    {
        using var reference = new GeneratedWorld();
        using var world = new GeneratedWorld(w => w.Harness.Backend = _backend);
        Assert.Equal(reference.Load(Cave), world.Load(Cave));
        Assert.Empty(_backend.ListWorlds());

        // The next session of the same context opens one.
        world.LetGo();
        world.Sessions.End();
        world.RunUntil(() => world.Sessions.State == SessionState.None);
        world.Saves.CreateInNextSession("Alpha");
        world.Generation.SetWorldSeed(new GenerationSeed(7));
        world.Sessions.Start();
        world.RunUntil(() => world.Sessions.State == SessionState.Active);
        Assert.Equal(new GenerationSeed(7), world.Generation.WorldSeed);
        Assert.True(world.Saves.TryGetGenerator(DimensionId.Default, out SavedGenerator generator));
        Assert.Equal((GeneratedWorld.GeneratorId, Current(world).Seed.Value), (generator.Id, generator.Seed));
    }

    [Fact]
    public void AShaftDugThroughTheChunksInMemoryIsStillLitOnceTheWorldIsReopened()
    {
        ChunkCoordinate[] memory = GeneratedWorld.Box(0, 0, 2);
        using (GeneratedWorld world = Open(Lit))
        {
            world.Load(memory);
            Dig(world, 5, 5);
            Assert.False(world.Heights.TryGetHeight(world.Terrain, 5, 5, out _));
            world.Save();
        }

        using (GeneratedWorld world = Open(Lit))
        {
            world.Load(memory);
            world.Tick(10);
            Assert.False(world.Heights.TryGetHeight(world.Terrain, 5, 5, out _));
            Assert.Equal(15, SkyAt(world, new BlockCoordinate(5, 0, 5)));

            // A chunk of the column that was never made brings the heights of the ground again.
            world.Load(new ChunkCoordinate(0, -1, 0));
            world.Tick(10);
            Assert.Equal(15, SkyAt(world, new BlockCoordinate(5, 0, 5)));
            Assert.True(!world.Heights.TryGetHeight(world.Terrain, 5, 5, out int height) || height < 0);
        }
    }

    [Fact]
    public void ACaveIsDarkUnderWhatWasBuiltAboveTheBandBeforeItsGroundWasMade()
    {
        var roof = new BlockCoordinate(32, 1600, 128);
        using (GeneratedWorld world = Open(Lit))
        {
            world.Load(Sky);
            Place(world, new BlockPlacement(roof, world.Block("stone")));
            world.Save();
        }

        // The cave is made in the second session, and read from the save in the third.
        for (int round = 0; round < 2; round++)
        {
            using GeneratedWorld world = Open(Lit);
            world.Load(Cave);
            AssertDark(world);
            Assert.True(world.Heights.TryGetHeight(world.Terrain, 32, 128, out int height));
            Assert.Equal(1600, height);
            if (round == 0) world.Save();
        }

        // With the roof in memory first, then without the roof.
        using GeneratedWorld last = Open(Lit);
        last.Load(Sky);
        last.Load(Cave);
        AssertDark(last);
        Place(last, new BlockPlacement(roof, 0));
        last.Tick(10);
        AssertDark(last);
    }

    [Fact]
    public void ACaveIsDarkOverABlockThatWasPlacedBeforeItsGroundWasMade()
    {
        using (GeneratedWorld world = Open(Lit))
        {
            // Under the band, and without a ticket: the batch makes the chunk.
            uint stone = world.Block("stone");
            Place(world, [.. Enumerable.Range(0, 1024).Select(i => new BlockPlacement(new BlockCoordinate(32 + (i & 31), -150, 128 + (i >> 5)), stone))]);
            Assert.Equal(1, world.Save().Chunks);
        }

        using GeneratedWorld again = Open(Lit);
        again.Load(new ChunkCoordinate(1, -5, 4));
        Assert.True(again.Heights.TryGetHeight(again.Terrain, 32, 128, out int height));
        Assert.Equal(-150, height);
        again.Load(Cave);
        AssertDark(again);
    }

    private static void Lit(GeneratedWorld world) => world.Harness.WithLighting = true;

    // Another generator under the same name: flat, and lower.
    private static void Flatten(GeneratedWorld world)
    {
        world.Band = "<Band min=\"-32\" max=\"63\"/><Fill>block:example.worlds.bedrock</Fill>";
        world.Declare = stages => stages.Add("example.terrain.flat", new StageOptions { Writes = [GenerationData.Blocks] }, _ =>
        {
            uint stone = world.Block("stone");
            return new ActionStage((in StageChunk chunk) =>
            {
                if (chunk.Coordinate.Y == 0) chunk.Blocks[..(8 * 1024)].Fill(stone);
            });
        });
    }

    private static DimensionGeneration Current(GeneratedWorld world)
    {
        Assert.True(world.Generation.TryGet(DimensionId.Default, out DimensionGeneration? generation));
        return generation;
    }

    // Every block of a column of blocks, from the highest chunk in memory to the lowest.
    private static void Dig(GeneratedWorld world, int x, int z)
    {
        BlockCoordinate[] blocks = [.. Enumerable.Range(0, 96).Select(y => new BlockCoordinate(x, 95 - y, z)).Where(p => world.Terrain.GetBlock(p) != 0)];
        Assert.NotEmpty(blocks);
        Place(world, [.. blocks.Select(p => new BlockPlacement(p, 0))]);
    }

    private static void Place(GeneratedWorld world, params BlockPlacement[] placements)
    {
        IVoxelBatches batches = world.Context.Resolve<IVoxelBatches>();
        BlockActor actor = BlockActor.OfCommand("test");
        if (placements[0].State == 0) batches.Break(world.Terrain, actor, BlockCause.Command, [.. placements.Select(p => p.Position)]);
        else batches.Place(world.Terrain, actor, BlockCause.Command, placements);
        world.RunUntil(() => Array.TrueForAll(placements, p => world.Terrain.GetBlock(p.Position) == p.State));
    }

    private static int SkyAt(GeneratedWorld world, BlockCoordinate block)
    {
        Assert.True(world.Harness.Context.Resolve<ILighting>().TryGetBrightness(world.Terrain, block, out Brightness level));
        return level.Sky;
    }

    private static void AssertDark(GeneratedWorld world)
    {
        world.Tick(10);
        uint[] states = world.States(Cave);
        int open = 0;
        for (int i = 0; i < states.Length; i++)
        {
            if (states[i] != 0) continue;
            open++;
            Assert.Equal(0, SkyAt(world, new BlockCoordinate(32 + (i & 31), -64 + (i >> 10), 128 + ((i >> 5) & 31))));
        }

        Assert.True(open > 100, "The chunk has no cave.");
        Assert.True(states.AsSpan(31 * 1024).Contains(0u), "The cave is closed: it would be dark in any case.");
    }

    private GeneratedWorld Open(Action<GeneratedWorld>? configure = null) => new(w =>
    {
        w.Harness.Backend = _backend;
        w.World = "Alpha";
        configure?.Invoke(w);
    });
}
