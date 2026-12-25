// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.World.Tests.Samples;

// The code of the guide "Read the biome of a position".
public sealed class Frost(IBiomeMaps maps, IBiomeRegistry biomes) : ITickSystem
{
    private readonly BiomeTag? _cold = biomes.TryGetTag("#example.cold", out BiomeTag? tag) ? tag : null;

    public BlockCoordinate Camp { get; set; }

    public bool IsFreezing { get; private set; }

    public static Frost Add(ModuleContext context)
    {
        IBiomeMaps maps = context.Resolve<IBiomeMaps>();
        var frost = new Frost(maps, context.Resolve<IBiomeRegistry>());
        context.Resolve<ITickSchedule>().AddSystem(context, "example.play.frost", TickStages.Late, frost, new TickSystemOptions { Reads = [maps.Access] });
        return frost;
    }

    [HotPath]
    public void Run(in TickTime time)
    {
        // The chunk of the camp may not be in memory: keep the last answer.
        if (maps.TryGetBiome(DimensionId.Default, Camp, out Biome? biome))
        {
            IsFreezing = _cold is not null ? _cold.Contains(biome) : biome.Temperature < 0.2f;
        }
    }
}

public static class BiomeReading
{
    public static int CountCells(IBiomeMaps maps, ChunkCoordinate chunk, Biome biome)
    {
        int count = 0;
        if (!maps.TryGetMap(DimensionId.Default, chunk, out BiomeMap? map)) return count;
        for (int cell = 0; cell < BiomeMap.CellCount; cell++)
        {
            if (map.GetBiome(cell) == biome) count++;
        }

        return count;
    }

    public static void Curse(IBiomeMaps maps, BlockCoordinate center, Biome cursed) =>
        maps.SetBiome(
            DimensionId.Default,
            new BlockCoordinate(center.X - 8, center.Y - 8, center.Z - 8),
            new BlockCoordinate(center.X + 8, center.Y + 8, center.Z + 8),
            cursed);

    public static BiomeChangeSubscription Watch(ModuleContext context) =>
        context.Resolve<IBiomeMaps>().SubscribeChanged(context, change =>
            context.Logger.Info($"The biomes of {change.Chunk} changed."));
}

public sealed class Lowlands(StageContext context, uint stone) : IGenerationStage
{
    private readonly BiomeBlend _blend = new(context.Dimension.Biomes!, radius: 16);

    // One height for each biome of the generator, in the order of Generator.Biomes.
    private readonly double[] _heights = [.. context.Dimension.Generator.Biomes.Select(b => 20.5 + (40 * (double)b.Biome.Humidity))];

    [HotPath]
    public void Run(in StageChunk chunk)
    {
        Span<ushort> biomes = stackalloc ushort[_blend.CellCount];
        Span<double> heights = stackalloc double[32 * 32];
        _blend.FillBiomes(biomes, chunk.Coordinate, y: 40);
        _blend.Mix(heights, biomes, _heights);

        Span<uint> states = chunk.Blocks;
        BlockCoordinate origin = chunk.Origin;
        for (int i = 0; i < states.Length; i++)
        {
            // X varies first, then Z, then Y.
            if (origin.Y + (i >> 10) <= heights[i & 1023]) states[i] = stone;
        }
    }
}
