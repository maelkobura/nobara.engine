// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.ResourceCompiler;
using Nobara.ResourceCompiler.Nof;
using Nobara.Voxel;

namespace Nobara.World.Tests.Support;

/// <summary>
/// A flat world with features: stone, then grass at the height
/// <see cref="Ground"/>, with a cave from <see cref="CaveFloor"/> up when a test
/// asks for one.
/// </summary>
internal static class FeatureWorlds
{
    public const string Stage = "example.terrain.features";
    public const int Ground = 27;
    public const int CaveFloor = -20;
    public const int CaveTop = -10;
    public const string ToHills = "<Generator>generator:example.worlds.hills</Generator>";
    public const string Air = "<Replace block=\"block:nobara.air\"/>";
    public const string Rock = "<Replace block=\"block:example.worlds.stone\"/>";

    public const string Tree = $"""
        <Feature><Name>Tree</Name><Content>
          <Tree log="block:example.worlds.log" leaves="block:example.worlds.leaves" minHeight="4" maxHeight="4" radius="2"/>
          <Placement count="2"><Support block="block:example.worlds.grass"/></Placement>
          {ToHills}
        </Content></Feature>
        """;

    public const string Ore = $"""
        <Feature><Name>Ore</Name><Content>
          <Vein block="block:example.worlds.ore" size="24"/>
          <Placement place="Underground" count="4">{Rock}</Placement>
          {ToHills}
        </Content></Feature>
        """;

    // Two by two blocks, two high.
    public const string Shrine = $"""
        <Block><Name>Shrine</Name><Content><Shape>shape:nobara.cube</Shape><Orientations>horizontal</Orientations><Footprint>
          <Cell x="1"/><Cell z="1"/><Cell x="1" z="1"/><Cell y="1"/><Cell x="1" y="1"/><Cell y="1" z="1"/><Cell x="1" y="1" z="1"/>
        </Footprint></Content></Block>
        <Feature><Name>Shrine</Name><Content>
          <Plant block="block:example.features.shrine"/>
          <Placement count="24"><Support block="block:example.worlds.grass"/></Placement>
          {ToHills}
        </Content></Feature>
        """;

    private static readonly GenerationData<int> s_heights = new("example.terrain.heights", 1024);

    public static CompilationResult Compile(string nof, string id = "example.features", params CompiledModule[] dependencies) =>
        WorldHarness.Compile(id, Wrap(nof, id), [GeneratedWorld.Worlds("<Band min=\"-64\" max=\"63\"/>"), .. dependencies]);

    public static CompiledModule Module(string nof, string id = "example.features", params CompiledModule[] dependencies) =>
        WorldHarness.Module(id, Wrap(nof, id), [GeneratedWorld.Worlds("<Band min=\"-64\" max=\"63\"/>"), .. dependencies]);

    /// <summary>Starts a server with features.</summary>
    public static GeneratedWorld Start(string nof, Action<GeneratedWorld>? configure = null, bool hasCave = false, bool hasSteps = false) => new(world =>
    {
        world.Band = "<Band min=\"-64\" max=\"63\"/>";
        world.Declare = stages => Declare(stages, world, hasCave, hasSteps: hasSteps);
        if (nof.Length > 0) world.Mods.Add(Module(nof));
        configure?.Invoke(world);
    });

    public static void Declare(StageList stages, GeneratedWorld world, bool hasCave = false, bool hasHeights = true, bool hasSteps = false, Action<StageList>? before = null)
    {
        stages.Add("example.terrain.flat", new StageOptions { Writes = [GenerationData.Blocks, s_heights] }, _ => new FlatStage(world.Block("stone"), world.Block("grass"), hasCave, hasSteps));
        before?.Invoke(stages);
        stages.AddFeatures(Stage, hasHeights ? s_heights : null);
    }

    /// <summary>Loads a square of columns of chunks in a random order, and copies their blocks.</summary>
    public static FeatureArea LoadArea(this GeneratedWorld world, int x, int z, int size, int minY = -2, int maxY = 1, int? shuffle = 1)
    {
        ChunkCoordinate[] chunks =
            [.. from cy in Enumerable.Range(minY, maxY - minY + 1)
                from cz in Enumerable.Range(z, size)
                from cx in Enumerable.Range(x, size)
                select new ChunkCoordinate(cx, cy, cz)];
        if (shuffle is { } seed) new Random(seed).Shuffle(chunks);

        // In several parts, so that most chunks are asked for while their neighbors are not.
        foreach (ChunkCoordinate[] part in chunks.Chunk(500))
        {
            foreach (ChunkCoordinate chunk in part) world.Hold(chunk);
            world.RunUntil(() => world.Loading.PendingChunks == 0);
        }

        return new FeatureArea(world, x * 32, minY * 32, z * 32, size * 32, (maxY - minY + 1) * 32);
    }

    private static string Wrap(string nof, string id) =>
        $"<Nobara version=\"1.0.0\" namespace=\"{string.Join('/', id.Split('.').Select(p => char.ToUpperInvariant(p[0]) + p[1..]))}\">\n{nof}</Nobara>";

    private sealed class FlatStage(uint stone, uint grass, bool hasCave, bool hasSteps) : IGenerationStage
    {
        [HotPath]
        public void Run(in StageChunk chunk)
        {
            chunk.Write(s_heights).Fill(Ground);
            Span<uint> blocks = chunk.Blocks;
            for (int y = 0; y < 32; y++)
            {
                int height = chunk.Origin.Y + y;
                if (height > Ground || (hasCave && height is >= CaveFloor and <= CaveTop)) continue;
                blocks.Slice(y * 1024, 1024).Fill(height == Ground ? grass : stone);
            }

            if (!hasSteps) return;
            Span<int> heights = chunk.Write(s_heights);
            for (int column = 0; column < 1024; column++)
            {
                // Four blocks out of eight along X are one block lower.
                if ((column & 4) == 0) continue;
                heights[column] = Ground - 1;
                if (chunk.Coordinate.Y != 0) continue;
                blocks[column + (Ground * 1024)] = 0;
                blocks[column + ((Ground - 1) * 1024)] = grass;
            }
        }
    }
}

/// <summary>The blocks of a square of columns of chunks.</summary>
internal sealed class FeatureArea
{
    private readonly uint[] _states;

    public FeatureArea(GeneratedWorld world, int x, int y, int z, int size, int height)
    {
        (World, X, Y, Z, Size, Height) = (world, x, y, z, size, height);
        _states = new uint[size * size * height];
        ChunkCoordinate[] chunks =
            [.. from cy in Enumerable.Range(0, height / 32)
                from cz in Enumerable.Range(0, size / 32)
                from cx in Enumerable.Range(0, size / 32)
                select new ChunkCoordinate(cx, cy, cz)];
        Chunk[] loaded =
            [.. chunks.Select(c =>
            {
                Assert.True(world.Terrain.Storage.TryGetChunk(new ChunkCoordinate((x >> 5) + c.X, (y >> 5) + c.Y, (z >> 5) + c.Z), out Chunk? chunk));
                return chunk!;
            })];

        // A frozen copy reads much faster than the palette of the chunk.
        Parallel.For(0, chunks.Length, i =>
        {
            ChunkSnapshot states = loaded[i].CopyFrozen();
            for (int block = 0; block < Chunk.Volume; block++)
            {
                _states[Index((chunks[i].X * 32) + (block & 31), (chunks[i].Y * 32) + (block >> 10), (chunks[i].Z * 32) + ((block >> 5) & 31))] = states.GetState(block);
            }
        });
    }

    public GeneratedWorld World { get; }

    public int X { get; }

    public int Y { get; }

    public int Z { get; }

    public int Size { get; }

    public int Height { get; }

    public ReadOnlySpan<uint> States => _states;

    /// <summary>Gets a block by its offset from the lowest corner.</summary>
    public uint this[int x, int y, int z] => _states[Index(x, y, z)];

    public int Count(uint state) => _states.Count(s => s == state);

    /// <summary>Gets the offsets of the blocks of a state.</summary>
    public IEnumerable<(int X, int Y, int Z)> Find(uint state) => Find(s => s == state);

    public IEnumerable<(int X, int Y, int Z)> Find(Func<uint, bool> test)
    {
        for (int i = 0; i < _states.Length; i++)
        {
            if (test(_states[i])) yield return (i % Size, i / (Size * Size), i / Size % Size);
        }
    }

    public bool Contains(int x, int y, int z) => (uint)x < (uint)Size && (uint)y < (uint)Height && (uint)z < (uint)Size;

    private int Index(int x, int y, int z) => x + (Size * (z + (Size * y)));
}
