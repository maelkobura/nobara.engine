// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.World.Tests.Support;

/// <summary>
/// The stages of the generator of the tests: hills, caves, grass where a block
/// sees the air of the chunk above, and trees whose leaves cross the borders
/// of the chunks. The blocks are those of <see cref="GeneratedWorld"/>, or
/// air when a test does not define them.
/// </summary>
internal static class HillsStages
{
    public const string Shape = "example.terrain.shape";
    public const string Caves = "example.terrain.caves";
    public const string Surface = "example.terrain.surface";
    public const string Trees = "example.terrain.trees";

    /// <summary>The density around the caves: what one stage leaves to another.</summary>
    public static readonly GenerationData<double> Density = new("example.terrain.density", Chunk.Volume);

    public static void Declare(StageList stages) => Declare(stages, static _ => null);

    /// <summary>Declares the stages with the blocks that a test looks up.</summary>
    public static void Declare(StageList stages, Func<string, BlockType?> find)
    {
        uint State(string name) => find(name)?.DefaultState ?? 0;
        stages
            .Add(Shape, new StageOptions { Writes = [GenerationData.Blocks, Density] }, c => new ShapeStage(c, State("stone")))
            .AddInsertionPoint(InsertionPoints.Terrain)
            .Add(Caves, new StageOptions { Reads = [Density], Writes = [GenerationData.Blocks] }, _ => new CaveStage())
            .Add(Surface, new StageOptions { VerticalRadius = 1, Reads = [GenerationData.Blocks], Writes = [GenerationData.Blocks] }, _ => new SurfaceStage(State("stone"), State("grass")))
            .AddInsertionPoint(InsertionPoints.Ground)
            .Add(Trees, new StageOptions { HorizontalRadius = 1, VerticalRadius = 1, Reads = [GenerationData.Blocks], Writes = [GenerationData.Blocks] }, c => new TreeStage(c, State("grass"), State("log"), State("leaves")))
            .AddInsertionPoint(InsertionPoints.Decoration);
    }

    private sealed class ShapeStage(StageContext context, uint stone) : IGenerationStage
    {
        private readonly Noise _relief = new(new NoiseSettings { Frequency = 0.02, Octaves = 2, Amplitude = 20 }, context.StageSeed.Derive("relief"));
        private readonly Noise _caves = new(new NoiseSettings { Frequency = 0.05, Amplitude = 1 }, context.StageSeed.Derive("caves"));

        [HotPath]
        public void Run(in StageChunk chunk)
        {
            Span<uint> blocks = chunk.Blocks;
            BlockCoordinate origin = chunk.Origin;
            _caves.FillChunk(chunk.Write(Density), chunk.Coordinate);
            for (int z = 0; z < 32; z++)
            {
                for (int x = 0; x < 32; x++)
                {
                    int height = (int)Math.Floor(_relief.Evaluate(origin.X + x, origin.Z + z)) + 24;
                    for (int y = 0; y < 32 && origin.Y + y <= height; y++) blocks[x + (32 * (z + (32 * y)))] = stone;
                }
            }
        }
    }

    private sealed class CaveStage : IGenerationStage
    {
        [HotPath]
        public void Run(in StageChunk chunk)
        {
            Span<uint> blocks = chunk.Blocks;
            ReadOnlySpan<double> density = chunk.Read(Density);
            for (int i = 0; i < blocks.Length; i++)
            {
                if (density[i] > 0.35) blocks[i] = 0;
            }
        }
    }

    private sealed class SurfaceStage(uint stone, uint grass) : IGenerationStage
    {
        [HotPath]
        public void Run(in StageChunk chunk)
        {
            Span<uint> blocks = chunk.Blocks;
            ReadOnlySpan<uint> before = chunk.Read(GenerationData.Blocks, 0, 0, 0);
            ReadOnlySpan<uint> above = chunk.Read(GenerationData.Blocks, 0, 1, 0);
            for (int i = 0; i < blocks.Length; i++)
            {
                uint over = i + 1024 < before.Length ? before[i + 1024] : above[i + 1024 - before.Length];
                if (before[i] == stone && over == 0) blocks[i] = grass;
            }
        }
    }

    private sealed class TreeStage(StageContext context, uint grass, uint log, uint leaves) : IGenerationStage
    {
        [HotPath]
        public void Run(in StageChunk chunk)
        {
            // Always from the lowest neighbor: every chunk that a tree crosses places the trees in the same order.
            for (int y = -1; y <= 1; y++)
            {
                for (int z = -1; z <= 1; z++)
                {
                    for (int x = -1; x <= 1; x++) Plant(chunk, x, y, z);
                }
            }
        }

        [HotPath]
        private void Plant(in StageChunk chunk, int cx, int cy, int cz)
        {
            var from = new ChunkCoordinate(chunk.Coordinate.X + cx, chunk.Coordinate.Y + cy, chunk.Coordinate.Z + cz);
            ReadOnlySpan<uint> ground = chunk.Read(GenerationData.Blocks, cx, cy, cz);
            DerivedRandom random = context.StageSeed.Derive(from).CreateRandom();
            for (int tree = 0; tree < 3; tree++)
            {
                int x = random.NextInt32(0, 32);
                int z = random.NextInt32(0, 32);
                for (int y = 31; y >= 0; y--)
                {
                    if (ground[x + (32 * (z + (32 * y)))] != grass) continue;
                    long bx = (from.X * 32L) + x, by = (from.Y * 32L) + y, bz = (from.Z * 32L) + z;
                    for (int up = 1; up <= 6; up++)
                    {
                        for (int dz = -2; dz <= 2; dz++)
                        {
                            for (int dx = -2; dx <= 2; dx++)
                            {
                                bool trunk = dx == 0 && dz == 0 && up < 6;
                                if (!trunk && up < 4) continue;
                                chunk.TrySetBlock(new BlockCoordinate((int)(bx + dx), (int)(by + up), (int)(bz + dz)), trunk ? log : leaves);
                            }
                        }
                    }

                    break;
                }
            }
        }
    }
}
