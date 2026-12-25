// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.World.Tests.Samples;

// The code of the guide "Write a generator".
public static class Dunes
{
    public static GeneratorType CreateType(IBlockRegistry blocks) => new GeneratorType("example.terrain.dunes")
        .WithStages(stages => stages
            .Add("example.terrain.shape", new StageOptions { Writes = [GenerationData.Blocks] }, context => new DuneShape(context, blocks))
            .AddInsertionPoint(InsertionPoints.Terrain)
            .Add("example.terrain.cover", new StageOptions { VerticalRadius = 1, Reads = [GenerationData.Blocks], Writes = [GenerationData.Blocks] }, _ => new DuneCover(blocks))
            .AddInsertionPoint(InsertionPoints.Ground)
            .Add("example.terrain.boulders", new StageOptions { HorizontalRadius = 1, VerticalRadius = 1, Reads = [GenerationData.Blocks], Writes = [GenerationData.Blocks] }, context => new Boulders(context, blocks))
            .AddInsertionPoint(InsertionPoints.Decoration));
}

public sealed class DuneShape(StageContext context, IBlockRegistry blocks) : IGenerationStage
{
    private readonly Noise _relief = new(new NoiseSettings { Frequency = 0.01, Octaves = 3, Amplitude = 20 }, context.StageSeed);
    private readonly uint _stone = blocks.Get("block:example.worlds.stone").DefaultState;

    [HotPath]
    public void Run(in StageChunk chunk)
    {
        Span<uint> states = chunk.Blocks;
        BlockCoordinate origin = chunk.Origin;
        for (int z = 0; z < 32; z++)
        {
            for (int x = 0; x < 32; x++)
            {
                double height = 40 + _relief.Evaluate(origin.X + x, origin.Z + z);
                for (int y = 0; y < 32 && origin.Y + y <= height; y++)
                {
                    states[VoxelCoordinates.ToIndex(new LocalBlockCoordinate(x, y, z))] = _stone;
                }
            }
        }
    }
}

public sealed class DuneCover(IBlockRegistry blocks) : IGenerationStage
{
    private readonly uint _stone = blocks.Get("block:example.worlds.stone").DefaultState;
    private readonly uint _grass = blocks.Get("block:example.worlds.grass").DefaultState;

    [HotPath]
    public void Run(in StageChunk chunk)
    {
        Span<uint> states = chunk.Blocks;
        ReadOnlySpan<uint> above = chunk.Read(GenerationData.Blocks, 0, 1, 0);
        const int Layer = 32 * 32;
        for (int i = 0; i < states.Length; i++)
        {
            uint over = i + Layer < states.Length ? states[i + Layer] : above[i + Layer - states.Length];
            if (states[i] == _stone && over == 0) states[i] = _grass;
        }
    }
}

public sealed class Boulders(StageContext context, IBlockRegistry blocks) : IGenerationStage
{
    private const int Radius = 3;

    private readonly uint _stone = blocks.Get("block:example.worlds.stone").DefaultState;
    private readonly uint _grass = blocks.Get("block:example.worlds.grass").DefaultState;

    [HotPath]
    public void Run(in StageChunk chunk)
    {
        ChunkCoordinate center = chunk.Coordinate;
        for (int y = -1; y <= 1; y++)
        {
            for (int z = -1; z <= 1; z++)
            {
                for (int x = -1; x <= 1; x++)
                {
                    PlaceBoulderOf(new ChunkCoordinate(center.X + x, center.Y + y, center.Z + z), chunk);
                }
            }
        }
    }

    // The draw belongs to the chunk where the boulder starts: the chunks that it crosses all find the same one.
    [HotPath]
    private void PlaceBoulderOf(ChunkCoordinate source, in StageChunk chunk)
    {
        DerivedRandom random = context.StageSeed.Derive(source).CreateRandom();
        BlockCoordinate corner = VoxelCoordinates.ToBlock(source, default);
        var ground = new BlockCoordinate(corner.X + random.NextInt32(32), corner.Y + random.NextInt32(32), corner.Z + random.NextInt32(32));
        if (chunk.GetBlock(ground) != _grass) return;
        for (int y = -Radius; y <= Radius; y++)
        {
            for (int z = -Radius; z <= Radius; z++)
            {
                for (int x = -Radius; x <= Radius; x++)
                {
                    if ((x * x) + (y * y) + (z * z) > Radius * Radius) continue;
                    chunk.TrySetBlock(new BlockCoordinate(ground.X + x, ground.Y + y, ground.Z + z), _stone);
                }
            }
        }
    }
}

public sealed class Ores(StageContext context, IBlockRegistry blocks) : IGenerationStage
{
    private readonly uint _stone = blocks.Get("block:example.worlds.stone").DefaultState;
    private readonly uint _ore = blocks.Get("block:example.worlds.ore").DefaultState;

    public static void Insert(ModuleContext context, IBlockRegistry blocks) =>
        context.Resolve<IGeneratorRegistry>().InsertStages(context, stages =>
        {
            if (stages.Contains(InsertionPoints.Ground))
            {
                stages.InsertAfter(InsertionPoints.Ground, "example.play.ores", new StageOptions { Writes = [GenerationData.Blocks] }, stage => new Ores(stage, blocks));
            }
        });

    [HotPath]
    public void Run(in StageChunk chunk)
    {
        Span<uint> states = chunk.Blocks;
        DerivedRandom random = context.StageSeed.Derive(chunk.Coordinate).CreateRandom();
        for (int i = 0; i < 64; i++)
        {
            ref uint state = ref states[random.NextInt32(states.Length)];
            if (state == _stone) state = _ore;
        }
    }
}

public static class DuneWorld
{
    public static void Start(ModuleContext context, IWorldSessions sessions, GenerationSeed? typedSeed)
    {
        IWorldGeneration generation = context.Resolve<IWorldGeneration>();
        Generator generator = context.Resolve<IGeneratorRegistry>().Get("generator:example.worlds.hills");
        generation.SetGenerator(context, DimensionId.Default, generator);
        if (typedSeed is { } seed) generation.SetWorldSeed(seed);
        sessions.Start();
    }

    public static void Warn(ModuleContext context) =>
        context.Resolve<IWorldGeneration>().SubscribeSettingsChanged(context, change =>
            context.Logger.Warning($"The {change.Dimension} is no longer generated as before. Changed: {string.Join(", ", change.Resources.Concat(change.Stages))}."));
}
