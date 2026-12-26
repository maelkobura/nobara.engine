// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Renderer;
using Nobara.ResourceCompiler.Nof;
using Nobara.Voxel;
using Nobara.Voxel.Renderer;
using Nobara.World;
using Nobara.World.Tests.Support;

namespace Nobara.Fluid.Renderer.Tests;

/// <summary>The colors of the biomes on the fluids that a server sends to a client.</summary>
public sealed class FluidBiomeTests
{
    private const string Resources = """
        <Nobara version="1.0.0" namespace="Example/Tints">
        <Block><Name>Stone</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block>
        <Fluid><Name>Water</Name><Content><Mode>Volume</Mode><Appearance color="#101010"/></Content><Properties><RenderBiomeTint>water</RenderBiomeTint></Properties></Fluid>
        <Fluid><Name>Ink</Name><Content><Mode>Volume</Mode><Appearance color="#202020"/></Content></Fluid>
        <Biome><Name>Meadow</Name><Content><Tints water="#0000FF"/></Content></Biome>
        <Biome><Name>Dune</Name><Content><Tints grass="#004000"/></Content></Biome>
        </Nobara>
        """;

    [Fact]
    public void WaterHasTheColorOfEachBiomeAndItsOwnWhereABiomeGivesNone()
    {
        using BiomePair pair = Start(Resources);
        ChunkVertex[] vertices = [];
        ((ChunkRemesher)pair.Client.PlayContext.Resolve<IVoxelMeshing>()).Applied = (_, chunk, output) =>
        {
            if (chunk == default) vertices = output.Vertices.ToArray();
        };
        Paint(pair, "biome:example.tints.meadow", 0, 11);
        Paint(pair, "biome:example.tints.dune", 12, 31);

        // Two troughs along X, so that the fluids stay where they are.
        uint stone = pair.Server.Harness.Context.Resolve<IBlockRegistry>().Get("block:example.tints.stone").DefaultState;
        pair.Server.Context.Resolve<IVoxelBatches>().Place(pair.Server.Terrain, BlockActor.OfCommand("test"), BlockCause.Hand,
        [
            .. from x in Enumerable.Range(-1, 34)
               from z in Enumerable.Range(4, 7)
               from y in new[] { -1, 0 }
               where y < 0 || x is -1 or 32 || z is not (5 or 9)
               select new BlockPlacement(new BlockCoordinate(x, y, z), stone),
        ]);
        pair.RunUntil(() => pair.Server.Terrain.Storage.TryGetChunk(default, out Chunk? chunk) && chunk!.GetState(VoxelCoordinates.ToIndex(new BlockCoordinate(0, 0, 4))) == stone);
        IFluidLayer layer = pair.Server.Context.Resolve<IFluidLayer>();
        IFluidRegistry fluids = pair.Server.Context.Resolve<IFluidRegistry>();
        for (int x = 0; x < 32; x++)
        {
            Assert.True(layer.Set(pair.Server.Terrain, new BlockCoordinate(x, 0, 5), new FluidCell(fluids.Get("fluid:example.tints.water"), 255)));
            Assert.True(layer.Set(pair.Server.Terrain, new BlockCoordinate(x, 0, 9), new FluidCell(fluids.Get("fluid:example.tints.ink"), 255)));
        }

        pair.RunUntil(() => Colors(4) is [("#0000FF", 0, 12), ("#101010", 12, 32)] && Colors(8) is [("#202020", 0, 32)]);

        // A change of the biome alone meshes the chunk again.
        Paint(pair, "biome:example.tints.meadow", 12, 31);
        pair.RunUntil(() => Colors(4) is [("#0000FF", 0, 32)]);

        // The surfaces of a row, and what each color covers along X.
        List<(string Color, int From, int To)> Colors(int z) =>
        [
            .. vertices
                .Where(v => v.Normal == ChunkNormal.PositiveY && v.Position.Z >= z && v.Position.Z <= z + 2)
                .GroupBy(v => Name(pair.Client.PlayContext.Resolve<IRenderer>().Chunks.Tints[v.Tint]))
                .Select(g => (g.Key, (int)g.Min(v => v.Position.X), (int)g.Max(v => v.Position.X)))
                .OrderBy(c => c.Key, StringComparer.Ordinal),
        ];
    }

    [Fact]
    public void AFluidThatAsksForAnUnknownColorStopsTheClient()
    {
        Exception? error = Assert.ThrowsAny<Exception>(() => Start(Resources.Replace(">water<", ">snow<", StringComparison.Ordinal)).Dispose());
        while (error is not null and not BlockVisualException) error = error.InnerException;
        Assert.Contains("<RenderBiomeTint> is 'snow'", Assert.Single(Assert.IsType<BlockVisualException>(error).Problems), StringComparison.Ordinal);
    }

    private static BiomePair Start(string resources)
    {
        CompiledModule module = WorldHarness.Module("example.tints", resources, CompiledModule.FromAssembly(typeof(FluidModule).Assembly.Location)!);
        return new BiomePair(
            world =>
            {
                world.HasGenerator = false;
                world.Harness.Modules.Add((FluidModule.ModuleId, typeof(FluidModule), () => new FluidModule()));
                world.Mods.Add(module);
            },
            client =>
            {
                client.WithRenderer = true;
                client.Modules.Add((FluidModule.ModuleId, typeof(FluidModule), () => new FluidModule()));
                client.Modules.Add((FluidRendererModule.ModuleId, typeof(FluidRendererModule), () => new FluidRendererModule()));
                client.With(module);
            });
    }

    private static void Paint(BiomePair pair, string biome, int fromX, int toX) =>
        Assert.True(pair.Server.Maps.SetBiome(DimensionId.Default, new BlockCoordinate(fromX, 0, 0), new BlockCoordinate(toX, 31, 31), pair.Server.Biomes.Get(biome)));

    private static string Name(System.Numerics.Vector3 linear) => new BiomeColor(Channel(linear.X), Channel(linear.Y), Channel(linear.Z)).ToString();

    private static byte Channel(float linear) => (byte)MathF.Round(255 * (linear <= 0.0031308f ? 12.92f * linear : (1.055f * MathF.Pow(linear, 1 / 2.4f)) - 0.055f));
}
