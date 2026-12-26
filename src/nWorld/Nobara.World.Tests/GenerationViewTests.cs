// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Reflection;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Nobara.Context;
using Nobara.Core;
using Nobara.Game;
using Nobara.Network;
using Nobara.Network.Voxel.Tests.Support;
using Nobara.ResourceCompiler.Nof;
using Nobara.Voxel;
using Nobara.World.Schemas;
using Nobara.World.Tests.Support;

namespace Nobara.World.Tests;

/// <summary>What the generation window of a client learns from the server, without the window itself.</summary>
public sealed class GenerationViewTests(StructureFiles files) : IClassFixture<StructureFiles>
{
    private const int Size = 96;

    [Fact]
    public void TheClientSeesTheBiomesTheAxesAndTheStages()
    {
        using var view = new View(BiomeWorlds.Start(Link), BiomeWorlds.Default);
        view.Server.Context.Profiler.Enabled = true;
        view.Watch(new GenerationViewWatch { Step = 4 });
        view.Run(() => view.Status is { ProtoChunks: 0, PendingChunks: 0 } && view.Picture is not null, watches: true);

        // Where the player is, as the generator chooses.
        BiomeSampler sampler = view.Server.Sampler();
        GenerationViewStatus status = view.Status!;
        Assert.Empty(status.Problem);
        Assert.Equal(GeneratedWorld.GeneratorId, status.Generator);
        var player = new BlockCoordinate(status.Player.X, status.Player.Y, status.Player.Z);
        Assert.Equal(new BlockCoordinate(16, 16, 16), player);
        Assert.Equal(sampler.Generator.Biomes[sampler.Select(player)].Biome.ObjectId, status.Biome);
        Assert.Equal(sampler.Axes.Select(a => a.Name), status.Axes.Select(a => a.Name));
        Assert.Equal(2, status.Axes.Count);
        for (int axis = 0; axis < 2; axis++) Assert.Equal(sampler.GetValue(axis, player), status.Axes[axis].Value);

        // The chunks around the player are in memory, with their stages behind them.
        Assert.Equal(33 * 33, status.Chunks.Length);
        Assert.Equal(255, status.Chunks[(16 * 33) + 16]);
        Assert.Equal(0, status.Chunks[0]);
        Assert.Equal((0, 0, 0), (status.Middle.X, status.Middle.Y, status.Middle.Z));
        Assert.True(status.IsProfiled);
        Assert.Equal("nobara.world.biomes", status.Stages[0].Name);
        Assert.Contains(HillsStages.Caves, status.Stages.Select(s => s.Name));
        Assert.All(status.Stages, s => Assert.True(s.Runs > 0 && s.TotalMilliseconds > 0, s.Name));

        // The map is what the selector gives, point by point.
        AssertBiomes(view.Picture!, sampler);
        int depth = status.Axes.ToList().FindIndex(a => a.Name == "depth");
        uint layer = (uint)depth + 1;
        view.Watch(new GenerationViewWatch { Step = 2, Vertical = true, Layer = layer, Middle = new GenerationViewBlock { X = -1000, Y = 0, Z = 77 } });
        view.Run(() => view.Picture!.Layer == layer, watches: true);
        GenerationViewPicture cut = view.Picture!;
        Assert.Equal((-1000 - 96 - 8, 96, 76), (cut.Corner.X, cut.Corner.Y, cut.Corner.Z));
        Assert.Equal((0, 254), (cut.Points[0], cut.Points[Size * (Size - 1)]));
        Assert.Equal(sampler.GetValue(depth, new BlockCoordinate(0, 96, 0)), cut.Min);
        Assert.Equal(sampler.GetValue(depth, new BlockCoordinate(0, 96 - (95 * 2), 0)), cut.Max);
        view.Run(() => view.Status!.Vertical, watches: true);
        Assert.Equal(-32, view.Status!.Middle.X);

        // The same picture is not sent twice.
        view.Picture = null;
        view.RunTicks(60, watches: true);
        Assert.Null(view.Picture);
    }

    [Fact]
    public void AClosedWindowIsForgotten()
    {
        using var view = new View(BiomeWorlds.Start(Link), BiomeWorlds.Default);
        view.RunTicks(60, watches: false);
        Assert.Null(view.Status);

        view.Watch(new GenerationViewWatch { Step = 1 });
        view.Run(() => view.Status is not null, watches: true);

        // Kept through several leases while the window is open.
        view.RunTicks(150, watches: true);
        view.Status = null;
        view.Run(() => view.Status is not null, watches: true);
        view.RunTicks(120, watches: false);
        view.Status = null;
        view.RunTicks(60, watches: false);
        Assert.Null(view.Status);

        // Its last picture may still be drawn: the job ends first.
        view.Run(() => !view.Viewers.Cast<object>().Any(), watches: false);

        // It opens again.
        view.Run(() => view.Status is not null, watches: true);
    }

    [Fact]
    public void OnlyAServerInDevelopmentModeAnswers()
    {
        using var view = new View(
            BiomeWorlds.Start(world =>
            {
                Link(world);
                world.Harness.DevelopmentMode = false;
            }),
            BiomeWorlds.Default);
        view.Watch(new GenerationViewWatch { Step = 4 });
        view.RunTicks(60, watches: true);
        view.Send(new GenerationViewRequest { Regenerate = new GenerationViewChunk() }.ToByteArray());
        view.RunTicks(60, watches: true);
        Assert.Null(view.Status);
        Assert.Null(view.Picture);
        Assert.Null(view.Regeneration);
        Assert.Empty(view.Viewers);
    }

    [Fact]
    public void BytesThatAreNoRequestAreDropped()
    {
        using var view = new View(BiomeWorlds.Start(Link), BiomeWorlds.Default);
        foreach (byte[] garbage in new byte[][]
        {
            [0xFF],
            [0x0A, 0x7F, 1],
            [],
            new GenerationViewRequest { Watch = new GenerationViewWatch() }.ToByteArray(),
            new GenerationViewRequest { Watch = new GenerationViewWatch { Step = 257 } }.ToByteArray(),
            new GenerationViewRequest { Watch = new GenerationViewWatch { Step = 1, Layer = uint.MaxValue } }.ToByteArray(),

            // A chunk without a window open.
            new GenerationViewRequest { Regenerate = new GenerationViewChunk() }.ToByteArray(),
        })
        {
            view.Send(garbage);
            view.RunTicks(10, watches: false);
        }

        Assert.Empty(view.Viewers);
        Assert.Null(view.Status);

        // The ends of the coordinates, and an axis that is not there, are pictures like others.
        foreach (int end in new[] { int.MinValue, int.MaxValue })
        {
            foreach (bool vertical in new[] { false, true })
            {
                view.Picture = null;
                view.Watch(new GenerationViewWatch { Step = 256, Vertical = vertical, Layer = 1, Middle = new GenerationViewBlock { X = end, Y = end, Z = end } });
                view.Run(() => view.Picture is not null, watches: true);
                Assert.Equal(Size * Size, view.Picture!.Points.Length);
                if (end > 0) Assert.Contains((byte)255, view.Picture.Points);
            }
        }

        view.Watch(new GenerationViewWatch { Step = 1, Layer = 9 });
        view.Run(() => view.Picture is { Layer: 9 }, watches: true);
        Assert.Contains("no such axis", view.Picture!.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void TheStructuresAreInThePicture()
    {
        using var view = new View(
            StructureWorlds.Start(StructureWorlds.Village, files.House, Link),
            StructureWorlds.Compiled(StructureWorlds.Village, files.House.Keys),
            client =>
            {
                client.Files["house.nbst"] = files.House["house.nbst"];
                client.OnPlayInitialize = context => context.Resolve<IChunkSerialization>().Declare(context, StructureWorlds.Notes);
            });
        StructureLocation village = view.Server.FindAll(DimensionId.Default, 0, 0, 1500).First();
        BlockCoordinate middle = village.Pieces[0].Min;
        view.Watch(new GenerationViewWatch { Step = 8, Middle = new GenerationViewBlock { X = middle.X, Y = middle.Y, Z = middle.Z } });
        view.Run(() => view.Picture is not null, watches: true);
        GenerationViewPicture picture = view.Picture!;
        Assert.Contains("no biome selector", picture.Problem, StringComparison.Ordinal);
        string name = Assert.Single(picture.Structures);
        Assert.Equal(village.Structure.ObjectId, name);
        Assert.Contains(picture.Boxes, b => !b.IsPiece);
        foreach (StructurePieceLocation piece in village.Pieces)
        {
            Assert.Contains(picture.Boxes, b => b.IsPiece && b.MinX == piece.Min.X && b.MaxX == piece.Max.X && b.MinV == piece.Min.Z && b.MaxV == piece.Max.Z);
        }

        // In a cut, the height of the pieces; from too far, no plan.
        view.Watch(new GenerationViewWatch { Step = 2, Vertical = true, Middle = new GenerationViewBlock { X = middle.X, Y = middle.Y, Z = middle.Z + 4 } });
        view.Run(() => view.Picture!.Vertical, watches: true);
        Assert.Contains(view.Picture!.Boxes, b => b.IsPiece && b.MinV == village.Pieces[0].Min.Y && b.MaxV == village.Pieces[0].Max.Y);
        view.Watch(new GenerationViewWatch { Step = 64 });
        view.Run(() => view.Picture!.Step == 64, watches: true);
        Assert.Empty(view.Picture!.Boxes);
    }

    [Fact]
    public void AChunkIsGeneratedAgainFromTheClient()
    {
        using var view = new View(BiomeWorlds.Start(Link), BiomeWorlds.Default);
        view.Watch(new GenerationViewWatch { Step = 4 });
        view.Run(() => view.Status is { ProtoChunks: 0, PendingChunks: 0 }, watches: true);

        view.Regenerate(new ChunkCoordinate(0, 0, 0));
        view.Run(() => view.Regeneration is not null, watches: true);
        GenerationViewRegeneration result = view.Regeneration!;
        Assert.True(result.IsIdentical && result.IsLoaded, result.ToString());

        // Out of the band.
        view.Regenerate(new ChunkCoordinate(7, 50, -7));
        view.Run(() => view.Regeneration is not null, watches: true);
        Assert.Equal((7, 50, -7), (view.Regeneration!.Chunk.X, view.Regeneration.Chunk.Y, view.Regeneration.Chunk.Z));
        Assert.Contains("band", view.Regeneration.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void TheMessagesHaveNoPlaceForTheSeed()
    {
        // A seed would let a player find every structure and every ore.
        IEnumerable<string> names = GenerationViewReflection.Descriptor.MessageTypes.SelectMany(m => m.Fields.InDeclarationOrder()).Select(f => f.Name);
        Assert.DoesNotContain(names, n => n.Contains("seed", StringComparison.OrdinalIgnoreCase));

        using var view = new View(BiomeWorlds.Start(Link), BiomeWorlds.Default);
        view.Watch(new GenerationViewWatch { Step = 4 });
        view.Run(() => view.Status is not null && view.Picture is not null, watches: true);
        byte[] seed = [.. GeneratedWorld.Seed.ToString()!.Where(char.IsAsciiDigit).Select(c => (byte)c)];
        Assert.True(seed.Length > 0);
        Assert.Equal(-1, view.Status!.ToByteArray().AsSpan().IndexOf(seed));
        Assert.Equal(-1, view.Picture!.ToByteArray().AsSpan().IndexOf(seed));
    }

    private static void AssertBiomes(GenerationViewPicture picture, BiomeSampler sampler)
    {
        Assert.Equal(Size * Size, picture.Points.Length);
        Assert.Empty(picture.Problem);
        for (int i = 0; i < picture.Points.Length; i++)
        {
            var block = new BlockCoordinate(picture.Corner.X + (i % Size * 4), picture.Corner.Y, picture.Corner.Z + (i / Size * 4));
            Assert.Equal(sampler.Generator.Biomes[sampler.Select(block)].Biome.ObjectId, picture.Biomes[picture.Points[i]]);
        }

        Assert.InRange(picture.Corner.X, 16 - (Size * 2) - 32, 16 - (Size * 2));
        Assert.True(picture.Biomes.Count > 1);
    }

    private static void Link(GeneratedWorld world) => Link(world.Harness, new LinkHub());

    private static void Link(WorldHarness harness, LinkHub hub)
    {
        harness.Hub = hub;
        harness.Defaults[NetworkSettings.Encryption] = "false";
        harness.Defaults[NetworkSettings.PlayerName] = "Alice";
        harness.Defaults[VoxelSettings.ViewRadius] = "2";
        harness.Defaults[VoxelSettings.ViewHeight] = "1";
        harness.Defaults[VoxelSettings.SimulationRadius] = "1";
        harness.Defaults[VoxelSettings.SimulationHeight] = "1";
    }

    /// <summary>A server, and a client whose player is in its world.</summary>
    private sealed class View : IDisposable
    {
        private readonly WorldHarness _client = new();
        private readonly Engine _engine;
        private readonly INetwork _network;
        private readonly object _link;
        private readonly object _serverLink;
        private GenerationViewWatch? _watch;

        public View(GeneratedWorld server, CompiledModule module, Action<WorldHarness>? configure = null)
        {
            Server = server;
            INetwork network = server.Context.Resolve<INetwork>();
            network.Listen("link", "server");
            Link(_client, server.Harness.Hub!);
            _client.With(GeneratedWorld.Worlds(server.Band), module);
            configure?.Invoke(_client);
            _engine = _client.Start(Side.Client);
            _network = _client.PlayContext.Resolve<INetwork>();
            _network.Connect("server", "link");
            _client.PlayContext.Resolve<IWorldSessions>().Start();
            Run(() => _network.Connections is [{ State: ConnectionState.Connected }], watches: false);
            Run(() => network.Connections.Count > 0 && network.Areas.TryGet(network.Connections[0], out _), watches: false);
            (_link, _serverLink) = (Field(_client.World!, "_view")!, Field(server.Harness.World!, "_view")!);
        }

        public GeneratedWorld Server { get; }

        public GenerationViewStatus? Status
        {
            get => (GenerationViewStatus?)Property().GetValue(_link);
            set => Property().SetValue(_link, value);
        }

        public GenerationViewPicture? Picture
        {
            get => (GenerationViewPicture?)Property().GetValue(_link);
            set => Property().SetValue(_link, value);
        }

        public GenerationViewRegeneration? Regeneration => (GenerationViewRegeneration?)Property().GetValue(_link);

        public System.Collections.IEnumerable Viewers => (System.Collections.IEnumerable)Field(_serverLink, "_viewers")!;

        public void Watch(GenerationViewWatch watch) => _watch = watch;

        public void Regenerate(ChunkCoordinate chunk) => Assert.True((bool)_link.GetType().GetMethod("Regenerate")!.Invoke(_link, [chunk])!);

        public void Send(byte[] payload) => Assert.True(_network.Send(_network.Connections[0], (ByteMessageType)Field(_link, "_ask")!, payload));

        /// <summary>Runs both sides; the client calls its link at each frame while its window is open.</summary>
        public void Run(Func<bool> condition, bool watches) => Server.RunUntil(() =>
        {
            if (watches) Assert.True((bool)_link.GetType().GetMethod("Watch")!.Invoke(_link, [_watch, 1 / 30.0])!);
            _client.Tick(_engine);
            return condition();
        });

        public void RunTicks(int count, bool watches)
        {
            int ticks = 0;
            Run(() => ++ticks > count, watches);
        }

        public void Dispose()
        {
            _client.Dispose();
            _engine.Dispose();
            Server.Dispose();
        }

        private static object? Field(object owner, string name) => owner.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(owner);

        private PropertyInfo Property([System.Runtime.CompilerServices.CallerMemberName] string name = "") => _link.GetType().GetProperty(name)!;
    }
}
