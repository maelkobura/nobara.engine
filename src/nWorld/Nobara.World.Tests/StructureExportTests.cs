// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Reflection;
using Google.Protobuf;
using Nobara.Blocks;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Network;
using Nobara.Network.Voxel.Tests.Support;
using Nobara.Save.Tests.Support;
using Nobara.Voxel;
using Nobara.World.Schemas;
using Nobara.World.Tests.Support;
using static Nobara.World.Tests.Support.StructureWorlds;

namespace Nobara.World.Tests;

/// <summary>The templates made of the blocks of a world.</summary>
public sealed class StructureExportTests(StructureFiles files) : IClassFixture<StructureFiles>
{
    [Fact]
    public void AnExportedBoxIsPlacedTheSameInTheFourDirections()
    {
        byte[] exported;
        string?[] states = new string?[40 * 12 * 21];
        using (GeneratedWorld source = Start(Village, files.House))
        {
            StructurePieceLocation house = LoadHouse(source);
            exported = AssertExported(source.Structures().Export(DimensionId.Default, house.Max, house.Min));
            IBlockRegistry blocks = source.Harness.Context.Resolve<IBlockRegistry>();
            for (int i = 0; i < states.Length; i++) states[i] = blocks.Describe(StateAt(source, new BlockCoordinate(house.Min.X + (i % 40), house.Min.Y + (i / 840), house.Min.Z + (i / 40 % 21))));
            Assert.Equal(exported, source.Structures().Export(DimensionId.Default, house.Min, house.Max).File);
        }

        const string Copies = """
            <Structure><Name>Copy</Name><Content>
              <Placement spacing="160" separation="82"/><Surface offset="3"/>
              <Piece x="-20" z="-10"><Template file="copy.nbst"/></Piece>
              <Generator>generator:example.worlds.hills</Generator>
            </Content></Structure>
            """;
        using GeneratedWorld world = Start(Copies, new Dictionary<string, byte[]> { ["copy.nbst"] = exported });
        TestTemplate expected = House with { Cell = (x, y, z) => states[x + (40 * (z + (21 * y)))] };
        StructureLocation[] copies = world.FindAll(DimensionId.Default, 0, 0, 1500);
        for (int turns = 0; turns < 4; turns++)
        {
            StructureLocation copy = copies.First(c => c.Turns == turns);
            StructureWorlds.Load(world, copy);
            AssertPlaced(world, expected, copy.Min, turns);
        }
    }

    [Fact]
    public void ABlockMayLeaveTheWorldAsItIs()
    {
        using GeneratedWorld world = Start(Village, files.House);
        StructurePieceLocation house = LoadHouse(world);
        StructureTemplateFile all = StructureTemplateFile.Parser.ParseFrom(AssertExported(world.Structures().Export(DimensionId.Default, house.Min, house.Max)));
        StructureTemplateFile some = StructureTemplateFile.Parser.ParseFrom(AssertExported(world.Structures().Export(DimensionId.Default, house.Min, house.Max, Air)));

        Assert.All(all.Parts, p => Assert.Empty(p.Unchanged));
        int air = 0;
        for (int y = house.Min.Y; y <= house.Max.Y; y++)
        {
            for (int z = house.Min.Z; z <= house.Max.Z; z++)
            {
                for (int x = house.Min.X; x <= house.Max.X; x++) air += StateAt(world, new BlockCoordinate(x, y, z)) == 0 ? 1 : 0;
            }
        }

        Assert.True(air > 100);
        Assert.Equal(air, some.Parts.Sum(p => p.Unchanged.Sum(b => int.PopCount(b))));
    }

    [Fact]
    public void WhatCannotBeExportedIsNamed()
    {
        using GeneratedWorld world = Start(Village, files.House);
        StructurePieceLocation house = LoadHouse(world);
        BlockCoordinate min = house.Min;

        AssertProblem(world, min, new BlockCoordinate(min.X + 256, min.Y, min.Z), "257 × 1 × 1");
        AssertProblem(world, new BlockCoordinate(int.MinValue, 0, 0), new BlockCoordinate(int.MaxValue, 0, 0), "4294967296 × 1 × 1");
        AssertProblem(world, new BlockCoordinate(1_000_000, 0, 0), new BlockCoordinate(1_000_001, 0, 0), "The chunk 31250, 0, 0 is not in memory");
        AssertProblem(world, min, min, "No block is 'block:example.none'", unchanged: "block:example.none");

        // One cell of the gate, which is at 10, 3, 10 of the house.
        var gate = new BlockCoordinate(min.X + 10, min.Y + 3, min.Z + 10);
        AssertProblem(world, gate, gate, "'block:example.buildings.gate' at 0, 0, 0 without all its cells");
        Assert.Throws<ArgumentException>(() => world.Structures().Export(new DimensionId(9), min, min));
    }

    [Fact]
    public void TheBlocksAndTheDataOfAModuleThatIsGoneAreNamed()
    {
        var backend = new MemoryStorageBackend();
        StructurePieceLocation house;
        using (GeneratedWorld world = Start(Village, files.House, Keep))
        {
            house = LoadHouse(world);
            world.Save();
        }

        using GeneratedWorld without = FeatureWorlds.Start(string.Empty, Keep);
        without.Load(ChunksOf(house));
        StructureExport export = without.Structures().Export(DimensionId.Default, house.Min, house.Max);
        Assert.Null(export.File);
        Assert.Contains(export.Problems, p => p.Contains("'block:example.buildings.stairs[orientation=", StringComparison.Ordinal));
        Assert.Contains(export.Problems, p => p.Contains("other blocks", StringComparison.Ordinal));
        Assert.Single(export.Problems, p => p.Contains("'example.note'", StringComparison.Ordinal));
        Assert.InRange(export.Problems.Length, 3, 10);

        void Keep(GeneratedWorld world) => (world.Harness.Backend, world.World) = (backend, "Alpha");
    }

    [Fact]
    public void TheChannelsThatAreLeftOutAreNamed()
    {
        var channel = new DenseChannelDefinition("example.heat", DenseChannelBits.Eight);
        DenseChannelWriter? writer = null;
        using GeneratedWorld world = Start(Village, files.House, w => w.Harness.OnPlayInitialize = context =>
        {
            IChunkSerialization serialization = context.Resolve<IChunkSerialization>();
            serialization.Declare(context, channel);
            writer = serialization.ClaimWriter(context, channel);
        });
        StructurePieceLocation house = LoadHouse(world);
        Assert.Empty(world.Structures().Export(DimensionId.Default, house.Min, house.Max).Warnings);

        Assert.True(world.Terrain.Storage.TryGetChunk(VoxelCoordinates.ToChunk(house.Min), out Chunk? chunk));
        writer!.Set(chunk!, VoxelCoordinates.ToIndex(house.Min), 7);
        StructureExport export = world.Structures().Export(DimensionId.Default, house.Min, house.Max);
        Assert.NotNull(export.File);
        Assert.Contains("'example.heat'", Assert.Single(export.Warnings), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AClientExportsOnAServerInDevelopmentModeOnly(bool developmentMode)
    {
        var hub = new LinkHub();
        using GeneratedWorld server = Start(Village, files.House, w =>
        {
            Link(w.Harness);
            w.Harness.DevelopmentMode = developmentMode;
        });
        server.Context.Resolve<INetwork>().Listen("link", "server");
        StructurePieceLocation house = LoadHouse(server);

        using var client = new WorldHarness();
        Link(client);
        client.With(GeneratedWorld.Worlds("<Band min=\"-64\" max=\"63\"/>"), Compiled(Village, files.House.Keys));
        client.Files["house.nbst"] = files.House["house.nbst"];
        client.OnPlayInitialize = context => context.Resolve<IChunkSerialization>().Declare(context, Notes);
        using Engine engine = client.Start(Side.Client);
        INetwork network = client.PlayContext.Resolve<INetwork>();
        network.Connect("server", "link");
        client.PlayContext.Resolve<IWorldSessions>().Start();
        Run(() => network.Connections is [{ State: ConnectionState.Connected }]);
        INetwork serverNetwork = server.Context.Resolve<INetwork>();
        Run(() => serverNetwork.Connections.Count > 0 && serverNetwork.Areas.TryGet(serverNetwork.Connections[0], out _));

        object link = Field(client.World!, "_export")!;
        var type = (ByteMessageType)Field(link, "_ask")!;
        string folder = Path.Combine(server.Harness.Root, "exports", "structures");
        var request = new TemplateExportRequest
        {
            FirstX = house.Min.X,
            FirstY = house.Min.Y,
            FirstZ = house.Min.Z,
            SecondX = house.Max.X,
            SecondY = house.Max.Y,
            SecondZ = house.Max.Z,
            Name = "house_copy-2",
        };
        TemplateExportReply? reply = Ask(request);
        if (!developmentMode)
        {
            Assert.Null(reply);
            Assert.False(Directory.Exists(folder));
            return;
        }

        Assert.Empty(reply!.Problems);
        Assert.Equal(Path.Combine(folder, "house_copy-2.nbst"), reply.Path);
        Assert.Equal(server.Structures().Export(DimensionId.Default, house.Min, house.Max).File, File.ReadAllBytes(reply.Path));

        // No name leaves the folder.
        foreach (string name in new[] { string.Empty, "../house", "a/b", "a\\b", "C:house", "a.b", new string('a', 65) })
        {
            TemplateExportRequest wrong = request.Clone();
            wrong.Name = name;
            reply = Ask(wrong);
            Assert.Empty(reply!.Path);
            Assert.Contains("name", Assert.Single(reply.Problems), StringComparison.Ordinal);
        }

        // What the export refuses is told, and writes nothing.
        TemplateExportRequest far = request.Clone();
        (far.FirstX, far.SecondX) = (int.MinValue, int.MaxValue);
        Assert.Empty(Ask(far)!.Path);
        Assert.NotEmpty(Ask(far)!.Problems);
        TemplateExportRequest unknown = request.Clone();
        unknown.Unchanged = "block:example.buildings.nothing";
        Assert.Empty(Ask(unknown)!.Path);
        Assert.NotEmpty(Ask(unknown)!.Problems);

        // Bytes that are no request are dropped, and the server goes on.
        foreach (byte[] garbage in new byte[][] { [0xFF], [0x3A, 0x7F, 1], [0x08], [.. request.ToByteArray().AsSpan()[..^3]] }) Assert.Null(Send(garbage));
        Assert.Single(Directory.GetFiles(folder));
        Assert.Empty(Ask(request)!.Problems);

        void Link(WorldHarness harness)
        {
            harness.Hub = hub;
            harness.Defaults[NetworkSettings.Encryption] = "false";
            harness.Defaults[NetworkSettings.PlayerName] = "Alice";
            harness.Defaults[VoxelSettings.ViewRadius] = "2";
            harness.Defaults[VoxelSettings.ViewHeight] = "1";
            harness.Defaults[VoxelSettings.SimulationRadius] = "1";
            harness.Defaults[VoxelSettings.SimulationHeight] = "1";
        }

        void Run(Func<bool> condition) => server.RunUntil(() =>
        {
            client.Tick(engine);
            return condition();
        });

        TemplateExportReply? Ask(TemplateExportRequest message)
        {
            Assert.True((bool)link.GetType().GetMethod("Ask")!.Invoke(link, [message])!);
            return Answer();
        }

        TemplateExportReply? Send(byte[] payload)
        {
            link.GetType().GetProperty("Last")!.SetValue(link, null);
            Assert.True(network.Send(network.Connections[0], type, payload));
            return Answer();
        }

        // Thirty ticks: a second, so that the rate that the server accepts is never exceeded.
        TemplateExportReply? Answer()
        {
            int ticks = 0;
            Run(() => ++ticks > 30);
            return (TemplateExportReply?)link.GetType().GetProperty("Last")!.GetValue(link);
        }

        static object? Field(object owner, string name) => owner.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(owner);
    }

    private static StructurePieceLocation LoadHouse(GeneratedWorld world)
    {
        StructureLocation village = world.FindAll(DimensionId.Default, 0, 0, 1500).First(v => v.Turns == 0);
        world.Load(ChunksOf(village.Pieces[0]));
        return village.Pieces[0];
    }

    private static ChunkCoordinate[] ChunksOf(StructurePieceLocation piece)
    {
        (ChunkCoordinate min, ChunkCoordinate max) = (VoxelCoordinates.ToChunk(piece.Min), VoxelCoordinates.ToChunk(piece.Max));
        return [.. from y in Enumerable.Range(min.Y, max.Y - min.Y + 1)
                   from z in Enumerable.Range(min.Z, max.Z - min.Z + 1)
                   from x in Enumerable.Range(min.X, max.X - min.X + 1)
                   select new ChunkCoordinate(x, y, z)];
    }

    private static uint StateAt(GeneratedWorld world, BlockCoordinate block)
    {
        Assert.True(world.Terrain.Storage.TryGetChunk(VoxelCoordinates.ToChunk(block), out Chunk? chunk));
        return chunk!.GetState(VoxelCoordinates.ToIndex(block));
    }

    private static byte[] AssertExported(StructureExport export)
    {
        Assert.Empty(export.Problems);
        Assert.NotNull(export.File);
        return export.File;
    }

    private static void AssertProblem(GeneratedWorld world, BlockCoordinate first, BlockCoordinate second, string message, string? unchanged = null)
    {
        StructureExport export = world.Structures().Export(DimensionId.Default, first, second, unchanged);
        Assert.Null(export.File);
        Assert.Contains(message, Assert.Single(export.Problems), StringComparison.Ordinal);
    }
}
