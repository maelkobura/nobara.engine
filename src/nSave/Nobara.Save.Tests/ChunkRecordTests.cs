// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using Google.Protobuf;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Game;
using Nobara.Save.Records;
using Nobara.Save.Tests.Support;
using Nobara.Voxel;

namespace Nobara.Save.Tests;

/// <summary>
/// The records of chunks: stable identities of block states, metadata,
/// scheduled ticks, heights, and the channels and block data of a module
/// absent when the world is read again.
/// </summary>
public sealed class ChunkRecordTests : IDisposable
{
    private const string Lamp = """
        <Block><Name>Lamp</Name><Content><Shape>shape:nobara.cube</Shape><States><Int name="level" min="0" max="15"/></States></Content></Block>
        """;

    // Sorted before the lamp: every state of the lamp has another index in a context that has it.
    private const string Anvil = """
        <Block><Name>Anvil</Name><Content><Shape>shape:nobara.cube</Shape><States><Int name="wear" min="0" max="9"/></States></Content></Block>
        """;

    private static readonly DenseChannelDefinition Wetness = new("example.save.wetness", DenseChannelBits.Eight, 4);

    private static readonly BlockDataType<int> Label = new(
        "example.save.label",
        static (value, writer) =>
        {
            BinaryPrimitives.WriteInt32LittleEndian(writer.GetSpan(sizeof(int)), value);
            writer.Advance(sizeof(int));
        },
        static source => BinaryPrimitives.ReadInt32LittleEndian(source));

    private readonly List<SaveHarness> _harnesses = [];

    public void Dispose()
    {
        foreach (SaveHarness harness in _harnesses) harness.Dispose();
    }

    [Fact]
    public void AChunkReadWhereStateIndicesDifferHoldsTheSameBlocksAndMetadata()
    {
        byte[] bytes;
        string[] expected = new string[64];
        uint version;
        ulong clock;
        int[] heights = Enumerable.Range(0, ChunkRecords.ColumnHeightCount).Select(i => i % 7 == 0 ? int.MinValue : i - 100).ToArray();
        uint lampInFirst;
        using (Engine first = Start(Lamp, withModule: true))
        {
            ModuleContext context = Context;
            IBlockRegistry blocks = context.Resolve<IBlockRegistry>();
            lampInFirst = blocks.Get("block:example.save.lamp").FirstState;
            (Grid terrain, Chunk chunk, ChunkTicket ticket) = LoadChunk(first);
            using (ticket)
            {
                for (int i = 0; i < 64; i++) chunk.SetState(i, lampInFirst + (uint)(i % 16));
                chunk.SetChannel(Wetness, 3, 200);
                chunk.SetBlockData(Label, 5, 1234);
                IBlockTicks ticks = context.Resolve<IBlockTicks>();
                Assert.True(ticks.Schedule(terrain, new BlockCoordinate(1, 0, 0), 5));
                Assert.True(ticks.Schedule(terrain, new BlockCoordinate(2, 0, 0), 9));
                clock = context.Resolve<IGameTime>().GetClock(DimensionId.Default);
                for (int i = 0; i < expected.Length; i++) expected[i] = blocks.Describe(chunk.GetState(i));
                version = chunk.Version;

                ChunkRecord record = Records(context).Write(terrain, chunk, ChunkSections.All);
                Assert.Equal(16, record.BlockStates.Count(id => id.StartsWith("block:example.save.lamp", StringComparison.Ordinal)));
                bytes = record.ToByteArray();
            }
        }

        using Engine second = Start(Anvil + Lamp, withModule: true);
        IBlockRegistry secondBlocks = Context.Resolve<IBlockRegistry>();
        Assert.NotEqual(lampInFirst, secondBlocks.Get("block:example.save.lamp").FirstState);
        var content = new ChunkContent();

        Assert.True(Records(Context).TryRead(ChunkRecord.Parser.ParseFrom(bytes), content, out string? error), error);

        Assert.Equal(expected, Enumerable.Range(0, 64).Select(i => secondBlocks.Describe(content.States[i])));
        Assert.Equal(0u, content.States[64]);
        Assert.Equal(version, content.Version);
        ChunkContent.ChannelValues wetness = Assert.Single(content.ChannelList);
        Assert.Equal("example.save.wetness", wetness.Definition.Name);
        Assert.False(wetness.Definition.IsUnknown);
        Assert.Equal(200UL, (wetness.Words[0] >> 24) & 0xFF);
        ChunkContent.BlockDataValue label = Assert.Single(content.BlockDataList);
        Assert.Equal((5, 1234), (label.LocalIndex, (int)label.Value));
        Assert.Equal(new ChunkContent.ScheduledTickValue[] { new(1, clock + 5), new(2, clock + 9) }, content.TickList);

        Assert.True(ChunkRecords.TryReadHeights(ColumnRecord.Parser.ParseFrom(new ColumnRecord { FormatVersion = 1, Heights = { heights } }.ToByteArray()), content));
        Assert.Equal(heights, content.ColumnHeights.ToArray());
        Assert.True(content.RestoredColumnHeights.IsEmpty);
        int[] generated = [.. heights.Select(h => h - 1)];
        Assert.True(ChunkRecords.TryReadHeights(new ColumnRecord { FormatVersion = 1, Heights = { heights }, GeneratedHeights = { generated } }, content));
        Assert.Equal(generated, content.RestoredColumnHeights.ToArray());
        Assert.False(ChunkRecords.TryReadHeights(new ColumnRecord { FormatVersion = 1, Heights = { 1, 2, 3 } }, content));
        Assert.False(ChunkRecords.TryReadHeights(new ColumnRecord { FormatVersion = 1, Heights = { heights }, GeneratedHeights = { 1, 2, 3 } }, content));
    }

    [Fact]
    public void TheChannelAndBlockDataOfAnAbsentModuleAreWrittenAgainByteForByte()
    {
        ChunkRecord written;
        using (Engine first = Start(Lamp, withModule: true))
        {
            uint lamp = Context.Resolve<IBlockRegistry>().Get("block:example.save.lamp").FirstState;
            using var chunk = new Chunk(new ChunkCoordinate(0, 0, 0));
            for (int i = 0; i < 100; i++) chunk.SetState(i, lamp + (uint)(i % 3));
            chunk.SetChannel(Wetness, 10, 7);
            chunk.SetChannel(Wetness, 11, 250);
            chunk.SetBlockData(Label, 12, -5);
            written = Records(Context).Write(Terrain, chunk, ChunkSections.Natural | ChunkSections.Channels | ChunkSections.BlockData);
        }

        using Engine second = Start(Lamp, withModule: false);
        var content = new ChunkContent();
        Assert.True(Records(Context).TryRead(written, content, out string? error), error);
        DenseChannelDefinition unknown = Assert.Single(content.ChannelList).Definition;
        Assert.True(unknown.IsUnknown);
        Assert.Equal(4u, unknown.DefaultValue);

        using var kept = new Chunk(new ChunkCoordinate(0, 0, 0));
        kept.Fill(content.States, null);
        kept.ReplaceMetadata(content);
        kept.SetVersion(content.Version!.Value);
        ChunkRecord again = Records(Context).Write(Terrain, kept, ChunkSections.Natural | ChunkSections.Channels | ChunkSections.BlockData);

        Assert.Equal(written.ToByteArray(), again.ToByteArray());

        // The network reads strictly: it refuses what it does not know.
        var states = new StableStateMap(Context.Resolve<IBlockRegistry>(), Context.Resolve<IOriginalStates>());
        Assert.True(states.TryLoad(written.BlockStates, out _));
        Assert.False(Context.Resolve<IChunkSerialization>().TryRead(written.Voxel.Span, new ChunkContent(), new ChunkReadOptions(States: states), out string? strict));
        Assert.Contains("example.save.wetness", strict);
    }

    [Fact]
    public void TheBlocksOfAnAbsentModuleAreWrittenAgainByteForByte()
    {
        ChunkRecord written;
        using (Engine first = Start(Anvil + Lamp, withModule: true))
        {
            IBlockRegistry blocks = Context.Resolve<IBlockRegistry>();
            uint anvil = blocks.Get("block:example.save.anvil").FirstState;
            uint lamp = blocks.Get("block:example.save.lamp").FirstState;
            using var chunk = new Chunk(new ChunkCoordinate(0, 0, 0));
            for (int i = 0; i < 100; i++) chunk.SetState(i, i % 3 == 0 ? anvil + (uint)(i % 7) : lamp + (uint)(i % 3));
            chunk.SetBlockData(Label, 3, 77);
            chunk.SetBlockData(Label, 4, 78);
            written = Records(Context).Write(Terrain, chunk, ChunkSections.Natural | ChunkSections.Channels | ChunkSections.BlockData);
        }

        using Engine second = Start(Lamp, withModule: false);
        var content = new ChunkContent();
        Assert.True(Records(Context).TryRead(written, content, out string? error), error);
        Assert.Equal(Context.Resolve<IBlockRegistry>().Placeholder.DefaultState, content.States[3]);
        Assert.Equal("block:example.save.anvil[wear=3]", Context.Resolve<IOriginalStates>().GetIdentifier(content.GetOriginalState(3)));
        Assert.Equal(0u, content.GetOriginalState(4));

        using var kept = new Chunk(new ChunkCoordinate(0, 0, 0));
        kept.Fill(content.States, null);
        kept.ReplaceMetadata(content);
        kept.SetVersion(content.Version!.Value);

        Assert.Equal(written.ToByteArray(), Records(Context).Write(Terrain, kept, ChunkSections.Natural | ChunkSections.Channels | ChunkSections.BlockData).ToByteArray());
    }

    [Fact]
    public void ARecordIsRefusedWhenItNamesNoBlockOrHasANewerFormat()
    {
        ChunkRecord record;
        using (Engine first = Start(Anvil + Lamp, withModule: false))
        {
            using var chunk = new Chunk(new ChunkCoordinate(0, 0, 0));
            chunk.SetState(0, Context.Resolve<IBlockRegistry>().Get("block:example.save.anvil").FirstState + 3);
            record = Records(Context).Write(Terrain, chunk, ChunkSections.Blocks);
        }

        using Engine second = Start(Lamp, withModule: false);
        ChunkRecords records = Records(Context);

        foreach (string malformed in new[] { "block:", "anvil", "item:example.save.anvil", "block:example.save.anvil[wear=3", "block:[wear=3]" })
        {
            var broken = new ChunkRecord(record);
            broken.BlockStates[1] = malformed;
            Assert.False(records.TryRead(broken, new ChunkContent(), out string? unknown));
            Assert.Contains($"'{malformed}'", unknown);
        }

        Assert.False(records.TryRead(new ChunkRecord(record) { FormatVersion = SaveFormat.Version + 1 }, new ChunkContent(), out string? newer));
        Assert.Contains("format version", newer);
        Assert.False(records.TryRead(new ChunkRecord { FormatVersion = SaveFormat.Version, Voxel = ByteString.CopyFrom(2) }, new ChunkContent(), out string? truncated));
        Assert.Contains("truncated", truncated);
    }

    private ModuleContext Context => _harnesses[^1].Context;

    private Grid Terrain
    {
        get
        {
            Assert.True(Context.Resolve<IVoxelWorlds>().TryGetTerrain(DimensionId.Default, out Grid? terrain));
            return terrain!;
        }
    }

    private Engine Start(string blocks, bool withModule)
    {
        var harness = new SaveHarness { WithSession = true, Resources = SaveHarness.Compile(blocks) };
        harness.Backends.Add(new Support.MemoryStorageBackend());
        if (withModule)
        {
            harness.OnInitialize = context =>
            {
                IChunkSerialization serialization = context.Resolve<IChunkSerialization>();
                serialization.Declare(context, Wetness);
                serialization.Declare(context, Label);
            };
        }

        _harnesses.Add(harness);
        return harness.Start();
    }

    private static ChunkRecords Records(ModuleContext context) =>
        new(context.Resolve<IChunkSerialization>(), context.Resolve<IBlockRegistry>(), context.Resolve<IOriginalStates>());

    private (Grid Terrain, Chunk Chunk, ChunkTicket Ticket) LoadChunk(Engine engine)
    {
        Grid terrain = Terrain;
        ChunkTicket ticket = Context.Resolve<IChunkLoading>().AddTicket(Context, terrain, new ChunkCoordinate(0, 0, 0), TicketLevel.Loaded);
        Chunk? chunk = null;
        for (int i = 0; i < 100 && !terrain.Storage.TryGetChunk(new ChunkCoordinate(0, 0, 0), out chunk); i++) _harnesses[^1].Tick(engine);
        Assert.NotNull(chunk);
        return (terrain, chunk!, ticket);
    }
}
