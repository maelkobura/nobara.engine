// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Voxel;
using Nobara.World.Tests.Support;

namespace Nobara.World.Tests;

/// <summary>The biomes of the chunks in memory: where they come from and what the game reads and changes.</summary>
public sealed class BiomeMapTests
{
    private const int Far = 1_000_000_000 / 32;
    private static readonly ChunkCoordinate Origin = new(0, 0, 0);

    [Fact]
    public void EveryBlockInMemoryHasTheBiomeThatTheGeneratorChooses()
    {
        using GeneratedWorld world = BiomeWorlds.Start();
        BiomeSampler sampler = world.Sampler();

        // On both sides of the edges of the band too, where no stage runs.
        ChunkCoordinate[] chunks = [Origin, new(1, 0, 0), new(0, 1, 0), new(-2, -1, 3), new(0, -5, 0), new(0, 9, 0), new(Far, 0, -Far), new(-Far, 1, Far), new(Far, 40, Far)];
        Assert.False(world.Maps.TryGetBiome(DimensionId.Default, default, out _));
        world.Load(chunks);

        var seen = new HashSet<string>();
        foreach (ChunkCoordinate chunk in chunks)
        {
            Assert.True(world.Map(chunk).IsKnown);
            for (int i = 0; i < 400; i++)
            {
                BlockCoordinate block = VoxelCoordinates.ToBlock(chunk, new LocalBlockCoordinate(i % 32, i * 7 % 32, i * 13 % 32));
                Assert.True(world.Maps.TryGetBiome(DimensionId.Default, block, out Biome? biome));
                Assert.Same(sampler.Generator.Biomes[sampler.Select(block)].Biome, biome);
                Assert.Same(biome, world.Map(chunk).GetBiome(BiomeMap.ToCell(block)));
                seen.Add(biome.ObjectId);
            }
        }

        // The depth 30 is at the height 10: caves are under the surface of the same column.
        Assert.Equal([BiomeWorlds.Caves, BiomeWorlds.Desert, BiomeWorlds.Plains], seen.Order());
        Assert.True(world.Maps.TryGetBiome(DimensionId.Default, new BlockCoordinate(4, 4, 4), out Biome? below));
        Assert.True(world.Maps.TryGetBiome(DimensionId.Default, new BlockCoordinate(4, 20, 4), out Biome? surface));
        Assert.Equal(BiomeWorlds.Caves, below.ObjectId);
        Assert.NotEqual(BiomeWorlds.Caves, surface.ObjectId);
        Assert.True(world.Map(new(0, -5, 0)).IsUniform);

        Assert.False(world.Maps.TryGetBiome(DimensionId.Default, new BlockCoordinate(500, 0, 0), out _));
        Assert.False(world.Maps.TryGetBiome(new DimensionId(7), default, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => world.Map(Origin).GetBiome(512));
        world.LetGo();
        world.RunUntil(() => !world.Maps.TryGetMap(DimensionId.Default, Origin, out _));
    }

    [Fact]
    public void TheOrderOfTheChunksAndTheNumberOfWorkersChangeNothing()
    {
        ChunkCoordinate[] chunks = [.. GeneratedWorld.Box(1, -1, 1), .. GeneratedWorld.Box(0, 0, 1, Far, -Far)];
        Dictionary<ChunkCoordinate, string[]> Make(int workers, IEnumerable<ChunkCoordinate> order)
        {
            using GeneratedWorld world = BiomeWorlds.Start(w => w.Harness.WorkerCount = workers);
            foreach (ChunkCoordinate chunk in order) world.Load(chunk);
            return chunks.ToDictionary(c => c, world.BiomeIds);
        }

        Dictionary<ChunkCoordinate, string[]> one = Make(1, chunks);
        Assert.Equal(one, Make(4, chunks.Reverse()));
    }

    [Fact]
    public void AStageReadsTheBiomesAndWritesItsOwn()
    {
        ushort read = 0;
        using GeneratedWorld world = BiomeWorlds.Start(w => w.Declare = stages => stages.Add(
            "example.terrain.carve",
            new StageOptions { Writes = [GenerationData.Blocks, GenerationData.Biomes] },
            context =>
            {
                Assert.NotNull(context.Dimension.Biomes);
                return new Carve(value => read = value);
            }));
        world.Load(Origin);

        BiomeSampler sampler = world.Sampler();
        Assert.Equal(sampler.Select(new BlockCoordinate(4, 0, 0)), read);
        string[] ids = world.BiomeIds(Origin);
        Assert.Equal((BiomeWorlds.Desert, BiomeWorlds.Placeholder, BiomeWorlds.Caves), (ids[0], ids[1], ids[2]));
    }

    [Fact]
    public void TheGameChangesABoxOfCells()
    {
        using GeneratedWorld world = BiomeWorlds.Start();
        ChunkCoordinate east = new(1, 0, 0);
        world.Load(Origin, east);
        var changes = new List<BiomeMapChange>();
        BiomeChangeSubscription subscription = world.Maps.SubscribeChanged(world.Context, changes.Add);
        Biome desert = world.Biomes.Get(BiomeWorlds.Desert);
        string[] before = world.BiomeIds(Origin);
        BiomeMap old = world.Map(Origin);

        // From the last cell of a chunk to the first of the next one, corners in any order.
        Assert.True(world.Maps.SetBiome(DimensionId.Default, new BlockCoordinate(33, 1, 5), new BlockCoordinate(30, 0, 3), desert));
        for (int cell = 0; cell < BiomeMap.CellCount; cell++)
        {
            bool inside = cell is 7 or 15;
            Assert.Equal(inside ? BiomeWorlds.Desert : before[cell], world.Map(Origin).GetObjectId(cell));
        }

        Assert.Same(desert, world.Map(east).GetBiome(0));
        Assert.Equal([Origin, east], changes.Select(c => c.Chunk).Order(Comparer<ChunkCoordinate>.Create((a, b) => a.X.CompareTo(b.X))));
        Assert.Same(world.Map(east), changes.Last(c => c.Chunk == east).Map);
        Assert.Equal(before, Enumerable.Range(0, BiomeMap.CellCount).Select(old.GetObjectId));

        // The same again changes nothing; a part that is not in memory is told.
        Assert.True(world.Maps.SetBiome(DimensionId.Default, new BlockCoordinate(30, 0, 3), new BlockCoordinate(33, 1, 5), desert));
        Assert.Equal(2, changes.Count);
        Assert.False(world.Maps.SetBiome(DimensionId.Default, new BlockCoordinate(-1, 0, 0), new BlockCoordinate(31, 31, 31), desert));
        Assert.True(world.Map(Origin).IsUniform);
        subscription.Dispose();
        Assert.True(world.Maps.SetBiome(DimensionId.Default, default, default, world.Biomes.Placeholder));
        Assert.Equal(3, changes.Count);
        Assert.Throws<ArgumentNullException>(() => world.Maps.SetBiome(DimensionId.Default, default, default, null!));
    }

    [Fact]
    public void ReadingBiomesAllocatesNothing()
    {
        using GeneratedWorld world = BiomeWorlds.Start();
        world.Load(Origin);
        IBiomeMaps maps = world.Maps;
        BiomeSampler sampler = world.Sampler();
        int found = 0;
        for (int round = 0; ; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
            {
                if (maps.TryGetBiome(DimensionId.Default, new BlockCoordinate(i & 31, (i >> 5) & 31, 9), out _)) found++;
                if (maps.TryGetMap(DimensionId.Default, Origin, out BiomeMap? map)) found += map.GetBiome(i & 511).Index & 1;
                found += sampler.Select(new BlockCoordinate(i, 0, 0)) & 1;
            }

            if (GC.GetAllocatedBytesForCurrentThread() == before) break;
            Assert.True(round < 10);
        }

        Assert.True(found > 0);
    }

    [Fact]
    public void ADimensionWithoutBiomesShowsThePlaceholder()
    {
        using var world = new GeneratedWorld(w => w.HasGenerator = false);
        world.Load(Origin);

        Assert.True(world.Maps.TryGetBiome(DimensionId.Default, default, out Biome? biome));
        Assert.Same(world.Biomes.Placeholder, biome);
        Assert.False(world.Map(Origin).IsKnown);
    }

    // Another biome in the first cell, and an index that the generator does not have in the second.
    private sealed class Carve(Action<ushort> read) : IGenerationStage
    {
        [HotPath]
        public void Run(in StageChunk chunk)
        {
            Span<ushort> biomes = chunk.Write(GenerationData.Biomes);
            if (chunk.Coordinate == Origin) Tell(biomes[1]);
            biomes[0] = 1;
            biomes[1] = 60_000;
        }

        [AllocatingWork("Only in this test.")]
        private void Tell(ushort value) => read(value);
    }
}
