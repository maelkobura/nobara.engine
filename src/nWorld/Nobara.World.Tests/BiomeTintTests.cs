// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Google.Protobuf;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Renderer;
using Nobara.ResourceCompiler.Nof;
using Nobara.Voxel;
using Nobara.Voxel.Renderer;
using Nobara.World.Tests.Support;

namespace Nobara.World.Tests;

/// <summary>The colors of the biomes on the blocks that a client draws.</summary>
public sealed class BiomeTintTests
{
    private const string MeadowId = "biome:example.tints.meadow";
    private const string DuneId = "biome:example.tints.dune";

    private const string Resources = """
        <Nobara version="1.0.0" namespace="Example/Tints">
        <Block><Name>Turf</Name><Content><Shape>shape:nobara.cube</Shape></Content><Properties>
          <RenderTexture>texture://Nobara/Voxel/Placeholder</RenderTexture><RenderTint>#101010</RenderTint><RenderBiomeTint>grass</RenderBiomeTint>
        </Properties></Block>
        <Block><Name>Fern</Name><Content><Shape>shape:nobara.cube</Shape></Content><Properties>
          <RenderTexture>texture://Nobara/Voxel/Placeholder</RenderTexture><RenderTint>#202020</RenderTint><RenderBiomeTint>foliage</RenderBiomeTint>
        </Properties></Block>
        <Block><Name>Brick</Name><Content><Shape>shape:nobara.cube</Shape></Content><Properties>
          <RenderTexture>texture://Nobara/Voxel/Placeholder</RenderTexture><RenderTint>#303030</RenderTint>
        </Properties></Block>
        <Block><Name>Pond</Name><Content><Shape>shape:nobara.cube</Shape></Content><Properties>
          <RenderTexture>texture://Nobara/Voxel/Placeholder</RenderTexture><RenderBiomeTint>water</RenderBiomeTint>
        </Properties></Block>
        <Biome><Name>Meadow</Name><Content>
          <Tints grass="#400000" foliage="#500000" water="#0000FF"><Block block="block:example.tints.fern" color="#600000"/></Tints>
        </Content></Biome>
        <Biome><Name>Dune</Name><Content><Tints grass="#004000"/></Content></Biome>
        </Nobara>
        """;

    private static readonly ChunkCoordinate Chunk = new(0, 0, 0);

    [Fact]
    public void TheSameBlockHasTheColorOfEachBiomeWithABorderBetweenTheCells()
    {
        using BiomePair pair = Start(Resources);
        View view = new(pair);
        Paint(pair, MeadowId, 0, 11);
        Paint(pair, DuneId, 12, 31);
        Place(pair, "turf", 0);
        Place(pair, "fern", 4);
        Place(pair, "brick", 8);
        Place(pair, "pond", 12);

        view.WaitFor(() => view.Colors(8).Count == 1 && view.Colors(12).Count == 2 && view.Colors(0).Count == 2 && view.Colors(4).Count == 2);

        // The border is the one of the cells; the color of the block comes before the one that it asks for,
        // and a block keeps its own color where the biome gives none.
        Assert.Equal([("#004000", 12, 32), ("#400000", 0, 12)], view.Colors(0));
        Assert.Equal([("#202020", 12, 32), ("#600000", 0, 12)], view.Colors(4));
        Assert.Equal([("#303030", 0, 32)], view.Colors(8));
        Assert.Equal([("#0000FF", 0, 12), ("#FFFFFF", 12, 32)], view.Colors(12));

        // Out of the world, the block has its own color.
        IVoxelMeshing meshing = pair.Client.PlayContext.Resolve<IVoxelMeshing>();
        BlockGeometryPart part = Assert.Single(meshing.MeshBlock(view.State("turf")));
        Assert.Equal("#101010", View.Name(part.Tint));

        // No block shows the foliage of the meadow, whose fern has its own color: it takes no place in the palette.
        Assert.DoesNotContain("#500000", view.Palette());
    }

    [Fact]
    public void AWorldWithoutBiomesHasTheColorsOfItsBlocksUntilTheGameGivesItSome()
    {
        using BiomePair pair = Start(Resources);
        View view = new(pair);
        Place(pair, "turf", 0);
        view.WaitFor(() => view.Colors(0).Count == 1);
        Assert.Equal([("#101010", 0, 32)], view.Colors(0));

        view.Forget();
        Paint(pair, DuneId, 0, 3);
        view.WaitFor(() => view.Colors(0).Count == 2);
        Assert.Equal([("#004000", 0, 4), ("#101010", 4, 32)], view.Colors(0));
        Assert.Equal([Chunk], view.Meshed);
    }

    [Fact]
    public void AReloadedBiomeChangesTheColorsAtOnceAndTheOthersStay()
    {
        using BiomePair pair = Start(Resources);
        View view = new(pair);
        Paint(pair, MeadowId, 0, 11);
        Paint(pair, DuneId, 12, 31);
        Place(pair, "turf", 0);
        view.WaitFor(() => view.Colors(0).Count == 2);
        string[] before = view.Palette();

        view.Reload(Resources.Replace("#400000", "#410000", StringComparison.Ordinal));
        view.WaitFor(() => view.Colors(0).Any(c => c.Color == "#410000"));

        Assert.Equal([("#004000", 12, 32), ("#410000", 0, 12)], view.Colors(0));
        Assert.Equal("#410000", pair.Client.PlayContext.Resolve<IBiomeRegistry>().Get(MeadowId).GrassColor.ToString());

        // The chunks that waited for their remesh had the right colors: no index changed its meaning.
        Assert.Equal(before, view.Palette()[..before.Length]);
        Assert.DoesNotContain(pair.Client.Log.Entries, e => e.Level >= LogLevel.Warning && e.Message.Contains(MeadowId, StringComparison.Ordinal));
    }

    [Fact]
    public void AReloadThatChangesNoColorMeshesNothingAgain()
    {
        using BiomePair pair = Start(Resources);
        View view = new(pair);

        view.Reload(Resources.Replace("<Tints grass=\"#004000\"/>", "<Tints grass=\"#004000\"/><Climate temperature=\"0.9\"/>", StringComparison.Ordinal));
        pair.Client.Tick(pair.ClientEngine, 2);

        Assert.Equal(0, pair.Client.PlayContext.Resolve<IVoxelMeshing>().VisualVersion);
        Assert.Contains(pair.Client.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains(DuneId, StringComparison.Ordinal));
    }

    [Fact]
    public void FreezingAndReadingTheTintsOfAChunkAllocateNothing()
    {
        using BiomePair pair = Start(Resources);
        View view = new(pair);
        Paint(pair, MeadowId, 0, 31);
        Place(pair, "turf", 0);
        view.WaitFor(() => view.Colors(0) is [("#400000", 0, 32)]);
        IBlockTintSource source = view.Source;
        ChunkTints tints = source.CreateChunkTints();
        Assert.True(pair.Client.PlayContext.Resolve<IVoxelWorlds>().TryGetTerrain(DimensionId.Default, out Grid? terrain));
        uint turf = view.State("turf");

        // The runtime may allocate in the first rounds, while it compiles the code.
        long allocated = long.MaxValue;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
            {
                source.TryFreeze(terrain!, Chunk, tints);
                tints.GetTint(turf, new LocalBlockCoordinate(i % 32, 0, 0));
            }

            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);
    }

    [Fact]
    public void AReloadedBlockThatAsksForAnUnknownColorKeepsItsLook()
    {
        using BiomePair pair = Start(Resources);
        View view = new(pair);

        view.Reload(Resources.Replace(">grass<", ">snow<", StringComparison.Ordinal));
        pair.Client.Tick(pair.ClientEngine, 2);

        Assert.Equal(0, pair.Client.PlayContext.Resolve<IVoxelMeshing>().VisualVersion);
        Assert.Contains(pair.Client.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("<RenderBiomeTint> is 'snow'", StringComparison.Ordinal));
    }

    [Fact]
    public void ABlockThatAsksForAnUnknownColorStopsTheClient()
    {
        string problem = Failure(Resources.Replace(">grass<", ">snow<", StringComparison.Ordinal));

        Assert.Contains("<RenderBiomeTint> is 'snow'", problem, StringComparison.Ordinal);
        Assert.Contains("world.nof", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void TooManyColorsStopTheClientAndNameTheBiomes()
    {
        string many = string.Concat(Enumerable.Range(0, 128).Select(i => $"<Biome><Name>B{i}</Name><Content><Tints grass=\"#0001{i:X2}\"/></Content></Biome>"));

        string problem = Failure(Resources.Replace("</Nobara>", many + "</Nobara>", StringComparison.Ordinal));

        Assert.Contains("nobara.world asks for 132", problem, StringComparison.Ordinal);
        Assert.Contains("biome:example.tints.b127", problem, StringComparison.Ordinal);
        Assert.Contains("nobara.voxel.renderer asks for 3, for block:example.tints.brick", problem, StringComparison.Ordinal);
    }

    private static CompiledModule Module(string resources) => WorldHarness.Module("example.tints", resources);

    // A dimension without a generator: air, and no biome until the game gives one.
    private static BiomePair Start(string resources) => new(
        world =>
        {
            world.HasGenerator = false;
            world.Mods.Add(Module(resources));
        },
        client => client.With(Module(resources)).WithRenderer = true);

    private static string Failure(string resources)
    {
        using WorldHarness client = new WorldHarness { WithRenderer = true }.With(GeneratedWorld.Worlds(BiomeWorlds.Band()), Module(resources));
        Exception? error = Assert.ThrowsAny<Exception>(() => client.Start(Side.Client).Dispose());
        while (error is not null and not BlockVisualException) error = error.InnerException;
        return Assert.Single(Assert.IsType<BlockVisualException>(error).Problems);
    }

    private static void Paint(BiomePair pair, string biome, int fromX, int toX) =>
        Assert.True(pair.Server.Maps.SetBiome(DimensionId.Default, new BlockCoordinate(fromX, 0, 0), new BlockCoordinate(toX, 31, 31), pair.Server.Biomes.Get(biome)));

    // A row of blocks along X, away from the others.
    private static void Place(BiomePair pair, string block, int z)
    {
        uint state = pair.Server.Harness.Context.Resolve<IBlockRegistry>().Get("block:example.tints." + block).DefaultState;
        pair.Server.Context.Resolve<IVoxelBatches>().Place(pair.Server.Terrain, BlockActor.OfCommand("test"), BlockCause.Hand, [.. Enumerable.Range(0, 32).Select(x => new BlockPlacement(new BlockCoordinate(x, 10, z), state))]);
    }

    /// <summary>What the client draws in <see cref="Chunk"/>.</summary>
    private sealed class View
    {
        private readonly BiomePair _pair;
        private readonly ChunkRemesher _remesher;
        private ChunkVertex[] _vertices = [];

        public View(BiomePair pair)
        {
            _pair = pair;
            _remesher = (ChunkRemesher)pair.Client.PlayContext.Resolve<IVoxelMeshing>();
            _remesher.Applied = (_, chunk, output) =>
            {
                Meshed.Add(chunk);
                if (chunk == Chunk) _vertices = output.Vertices.ToArray();
            };
        }

        public IBlockTintSource Source => _remesher.Tints.Source!;

        public HashSet<ChunkCoordinate> Meshed { get; } = [];

        public uint State(string block) => _pair.Client.Context.Resolve<IBlockRegistry>().Get("block:example.tints." + block).DefaultState;

        public void Forget() => Meshed.Clear();

        public void WaitFor(Func<bool> condition) => _pair.RunUntil(condition);

        public void Reload(string resources) => _pair.ClientEngine.ReloadResources("example.tints", Module(resources).Resources.ToByteArray());

        /// <summary>Gets the colors of the top of a row of blocks, each with where it starts and ends along X.</summary>
        public List<(string Color, int From, int To)> Colors(int z) =>
        [
            .. _vertices
                .Where(v => v.Normal == ChunkNormal.PositiveY && v.Position.Z >= z && v.Position.Z <= z + 1)
                .GroupBy(v => Name(Tints[v.Tint]))
                .Select(g => (g.Key, (int)g.Min(v => v.Position.X), (int)g.Max(v => v.Position.X)))
                .OrderBy(c => c.Key, StringComparer.Ordinal),
        ];

        public string[] Palette() => [.. Tints.Select(Name).Reverse().SkipWhile(c => c == "#FFFFFF").Reverse()];

        public static string Name(Vector3 linear) => new BiomeColor(Channel(linear.X), Channel(linear.Y), Channel(linear.Z)).ToString();

        private Vector3[] Tints => _pair.Client.PlayContext.Resolve<IRenderer>().Chunks.Tints.ToArray();

        private static byte Channel(float linear) => (byte)MathF.Round(255 * (linear <= 0.0031308f ? 12.92f * linear : (1.055f * MathF.Pow(linear, 1 / 2.4f)) - 0.055f));
    }
}
