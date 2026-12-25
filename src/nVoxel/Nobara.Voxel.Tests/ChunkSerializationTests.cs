// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.Text;
using Nobara.Context;
using Nobara.Core;
using Nobara.Game;

namespace Nobara.Voxel.Tests;

public sealed class ChunkSerializationTests : IDisposable
{
    private const string Blocks = """
        <Block><Name>Level</Name><Content><Shape>shape:nobara.cube</Shape><States><Int name="level" min="0" max="999"/></States></Content></Block>
        """;

    private readonly VoxelHarness _harness = new();

    private readonly BlockDataType<int> _counter = new(
        "example.counter",
        static (value, writer) =>
        {
            BinaryPrimitives.WriteInt32LittleEndian(writer.GetSpan(sizeof(int)), value);
            writer.Advance(sizeof(int));
        },
        static source => BinaryPrimitives.ReadInt32LittleEndian(source)) { IsReplicated = true };

    private readonly BlockDataType<string> _secret = new(
        "example.secret",
        static (value, writer) => Encoding.UTF8.GetBytes(value, writer),
        static source => Encoding.UTF8.GetString(source));

    private readonly DenseChannelDefinition _light = new("example.light", DenseChannelBits.Eight, 3) { IsReplicated = true };

    private readonly DenseChannelDefinition _heat = new("example.heat", DenseChannelBits.Sixteen);

    private readonly DenseChannelDefinition _wet = new("example.wet", DenseChannelBits.One) { IsReplicated = true };

    private IChunkSerialization _serialization = null!;

    public ChunkSerializationTests()
    {
        _harness.OwnerResources = LoadingTests.Bundle(Blocks);
        _harness.ConfigureOwner = probe =>
        {
            _serialization = probe.Context.Resolve<IChunkSerialization>();
            _serialization.Declare(probe.Context, _counter);
            _serialization.Declare(probe.Context, _secret);
            _serialization.Declare(probe.Context, _light);
            _serialization.Declare(probe.Context, _heat);
            _serialization.Declare(probe.Context, _wet);
        };
    }

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void AUniformChunkRoundTripsInAFewBytes()
    {
        using Engine engine = Start();
        uint stone = Level(5);
        using var chunk = new Chunk(new ChunkCoordinate(0, 0, 0));
        uint[] states = new uint[Chunk.Volume];
        Array.Fill(states, stone);
        chunk.Fill(states, null);
        Assert.True(chunk.Palette.IsUniform);

        var buffer = new ChunkBuffer();
        _serialization.Write(Grid, chunk, buffer, new ChunkWriteOptions(ChunkSections.All));
        ChunkContent content = Read(buffer.WrittenSpan);

        Assert.True(buffer.WrittenCount < 16, $"{buffer.WrittenCount} bytes");
        Assert.Equal(chunk.Version, content.Version);
        Assert.All(content.States.ToArray(), state => Assert.Equal(stone, state));
    }

    // The same bytes as those of a chunk of a grid: one reader serves both.
    [Fact]
    public void AContentAloneIsWrittenAsTheChunkThatHoldsIt()
    {
        using Engine engine = Start();
        var content = new ChunkContent { Version = 7 };
        for (int i = 0; i < Chunk.Volume; i += 3) content.States[i] = Level((uint)(i % 5));
        content.AddBlockData(_counter, 3, 42);
        content.AddBlockData(_secret, 9, "key");
        content.SetChannel(_heat, 6, 1234);

        var buffer = new ChunkBuffer();
        _serialization.Write(content, buffer, new ChunkWriteOptions(ChunkSections.Channels | ChunkSections.BlockData));
        ChunkContent read = Read(buffer.WrittenSpan);

        Assert.Equal(7u, read.Version);
        Assert.True(content.States.SequenceEqual(read.States));
        Assert.Equal(
            [new CellBlockData(3, _counter, 42), new CellBlockData(9, _secret, "key")],
            Enumerable.Range(0, read.BlockDataCount).Select(read.GetBlockData).OrderBy(d => d.LocalIndex));

        using var chunk = new Chunk(default);
        chunk.ReplaceMetadata(read);
        Assert.Equal(1234u, chunk.GetChannel(_heat, 6));
        var values = new List<CellBlockData>();
        chunk.GetBlockData(values);
        Assert.Equal(new CellBlockData(9, _secret, "key"), values.Single(v => v.LocalIndex == 9));
    }

    [Fact]
    public void AContentAloneHasNoScheduledTicks()
    {
        using Engine engine = Start();
        Assert.Throws<ArgumentException>(() => _serialization.Write(new ChunkContent(), new ChunkBuffer(), new ChunkWriteOptions(ChunkSections.All)));
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(3, 2)]
    [InlineData(10, 4)]
    [InlineData(200, 8)]
    [InlineData(600, 16)]
    public void APaletteOfEachWidthRoundTrips(int distinct, int bits)
    {
        using Engine engine = Start();
        using var chunk = new Chunk(new ChunkCoordinate(0, 0, 0));
        for (int i = 0; i < Chunk.Volume; i++) chunk.SetState(i, Level((uint)((i * 7) % distinct)));
        chunk.CompactPalette();
        Assert.Equal(distinct, chunk.Palette.Count);
        Assert.Equal(bits, chunk.Palette.BitsPerIndex);

        var buffer = new ChunkBuffer();
        _serialization.Write(Grid, chunk, buffer, new ChunkWriteOptions(ChunkSections.Blocks));
        ChunkContent content = Read(buffer.WrittenSpan);

        Assert.Equal(chunk.Version, content.Version);
        for (int i = 0; i < Chunk.Volume; i++) Assert.Equal(chunk.GetState(i), content.States[i]);
    }

    [Fact]
    public void TheMetadataAndTheScheduledTicksRoundTrip()
    {
        using Engine engine = Start();
        Probe probe = _harness.Owner;
        Assert.True(probe.Worlds.TryGetTerrain(DimensionId.Default, out Grid? terrain));
        using ChunkTicket ticket = probe.Loading.AddTicket(probe.Context, terrain!, new ChunkCoordinate(0, 0, 0), TicketLevel.Loaded);
        Chunk? chunk = null;
        for (int i = 0; i < 50 && !terrain!.Storage.TryGetChunk(new ChunkCoordinate(0, 0, 0), out chunk); i++) _harness.Tick(engine);
        Assert.NotNull(chunk);
        chunk!.SetState(1, Level(1));
        chunk.SetState(2, Level(2), natural: true);
        chunk.SetChannel(_light, 5, 200);
        chunk.SetChannel(_heat, 6, 40_000);
        chunk.SetChannel(_wet, 7, 1);
        chunk.SetBlockData(_counter, 8, 42);
        chunk.SetBlockData(_secret, 8, "hidden");
        chunk.SetBlockData(_secret, 9, "also hidden");
        Assert.True(probe.Ticks.Schedule(terrain!, new BlockCoordinate(1, 0, 0), 5));
        Assert.True(probe.Ticks.Schedule(terrain!, new BlockCoordinate(2, 0, 0), 3));
        Assert.True(probe.Ticks.Schedule(terrain!, new BlockCoordinate(3, 0, 0), 5));

        var buffer = new ChunkBuffer();
        _serialization.Write(terrain!, chunk, buffer, new ChunkWriteOptions(ChunkSections.All));
        ChunkContent content = Read(buffer.WrittenSpan);

        Assert.Equal(chunk.Version, content.Version);
        Assert.Equal(Level(1), content.States[1]);
        ReadOnlySpan<ulong> natural = content.NaturalSpan;
        Assert.Equal(0UL, natural[0] & 0b10);
        Assert.Equal(0b100UL, natural[0] & 0b100);
        Assert.Equal(3, content.ChannelList.Count);
        AssertChannel(content, _light, chunk);
        AssertChannel(content, _heat, chunk);
        AssertChannel(content, _wet, chunk);
        Assert.Equal(3, content.BlockDataCount);
        Assert.Contains(new ChunkContent.BlockDataValue(_counter, 8, 42), content.BlockDataList);
        Assert.Contains(new ChunkContent.BlockDataValue(_secret, 8, "hidden"), content.BlockDataList);
        Assert.Contains(new ChunkContent.BlockDataValue(_secret, 9, "also hidden"), content.BlockDataList);
        ulong clock = probe.Time.GetClock(DimensionId.Default);
        ChunkContent.ScheduledTickValue[] expected =
        [
            new(VoxelCoordinates.ToIndex(new LocalBlockCoordinate(2, 0, 0)), clock + 3),
            new(VoxelCoordinates.ToIndex(new LocalBlockCoordinate(1, 0, 0)), clock + 5),
            new(VoxelCoordinates.ToIndex(new LocalBlockCoordinate(3, 0, 0)), clock + 5),
        ];
        Assert.Equal(expected, content.TickList);
    }

    [Fact]
    public void ReplicatedOnlyLeavesOutWhatStaysOnTheServer()
    {
        using Engine engine = Start();
        using Chunk chunk = MetadataChunk();

        var buffer = new ChunkBuffer();
        _serialization.Write(Grid, chunk, buffer, new ChunkWriteOptions(ChunkSections.All, ReplicatedOnly: true));
        ChunkContent content = Read(buffer.WrittenSpan, new ChunkReadOptions(ReplicatedOnly: true));

        Assert.Equal((byte)(ChunkSections.Channels | ChunkSections.BlockData | ChunkSections.ScheduledTicks), buffer.WrittenSpan[1]);
        Assert.Null(content.Natural);
        Assert.Equal([_light], content.ChannelList.Select(channel => channel.Definition));
        Assert.Equal([new ChunkContent.BlockDataValue(_counter, 8, 42)], content.BlockDataList);
    }

    [Fact]
    public void AReplicatedReadRefusesWhatStaysOnTheServer()
    {
        using Engine engine = Start();
        using Chunk chunk = MetadataChunk();
        var buffer = new ChunkBuffer();

        _serialization.Write(Grid, chunk, buffer, new ChunkWriteOptions(ChunkSections.Natural));
        Assert.False(_serialization.TryRead(buffer.WrittenSpan, new ChunkContent(), new ChunkReadOptions(ReplicatedOnly: true), out string? natural));

        buffer.Clear();
        _serialization.Write(Grid, chunk, buffer, new ChunkWriteOptions(ChunkSections.Channels));
        Assert.False(_serialization.TryRead(buffer.WrittenSpan, new ChunkContent(), new ChunkReadOptions(ReplicatedOnly: true), out string? channel));

        buffer.Clear();
        _serialization.Write(Grid, chunk, buffer, new ChunkWriteOptions(ChunkSections.BlockData));
        Assert.False(_serialization.TryRead(buffer.WrittenSpan, new ChunkContent(), new ChunkReadOptions(ReplicatedOnly: true), out string? data));

        Assert.Contains("natural", natural);
        Assert.Contains("example.heat", channel);
        Assert.Contains("example.secret", data);
    }

    [Fact]
    public void AStateMapAppliesBothWays()
    {
        using Engine engine = Start();
        using var chunk = new Chunk(new ChunkCoordinate(0, 0, 0));
        chunk.SetState(0, Level(1));
        chunk.SetState(1, Level(2));
        var map = new OffsetMap(100_000);
        var buffer = new ChunkBuffer();

        _serialization.Write(Grid, chunk, buffer, new ChunkWriteOptions(ChunkSections.Blocks, States: map));
        ChunkContent content = Read(buffer.WrittenSpan, new ChunkReadOptions(States: map));

        Assert.Equal(Level(1), content.States[0]);
        Assert.Equal(Level(2), content.States[1]);
        Assert.Equal(0u, content.States[2]);
        Assert.False(_serialization.TryRead(buffer.WrittenSpan, new ChunkContent(), default, out string? unmapped));
        Assert.Contains("not in the registry", unmapped);
        Assert.False(_serialization.TryRead(buffer.WrittenSpan, new ChunkContent(), new ChunkReadOptions(States: new OffsetMap(200_000)), out string? refused));
        Assert.Contains("stands for no block state", refused);
    }

    [Theory]
    [InlineData("empty", "truncated")]
    [InlineData("format", "format")]
    [InlineData("sections", "unknown sections")]
    [InlineData("overlong", "too long")]
    [InlineData("no entry", "out of range")]
    [InlineData("too many entries", "out of range")]
    [InlineData("state", "not in the registry")]
    [InlineData("bits", "bits per index")]
    [InlineData("index", "palette index")]
    [InlineData("indices truncated", "truncated")]
    [InlineData("natural flag", "neither 0 nor 1")]
    [InlineData("unknown channel", "not declared")]
    [InlineData("channel bits", "bits per value")]
    [InlineData("unknown data", "not declared")]
    [InlineData("data cell", "outside the chunk")]
    [InlineData("data name", "beyond")]
    [InlineData("data value", "cannot be read")]
    [InlineData("tick cell", "outside the chunk")]
    [InlineData("trailing", "follow")]
    public void AMalformedInputIsRefused(string kind, string reason)
    {
        using Engine engine = Start();
        byte[] bytes = Malformed(kind);

        Assert.False(_serialization.TryRead(bytes, new ChunkContent(), default, out string? error));
        Assert.Contains(reason, error);
    }

    [Fact]
    public void EveryTruncationOfAChunkIsRefused()
    {
        using Engine engine = Start();
        using Chunk chunk = MetadataChunk();
        var buffer = new ChunkBuffer();
        _serialization.Write(Grid, chunk, buffer, new ChunkWriteOptions(ChunkSections.All));
        byte[] bytes = buffer.WrittenSpan.ToArray();
        Assert.True(_serialization.TryRead(bytes, new ChunkContent(), default, out _));

        var content = new ChunkContent();
        for (int length = 0; length < bytes.Length; length += length < 64 || length > bytes.Length - 64 ? 1 : 101)
        {
            content.Clear();
            Assert.False(_serialization.TryRead(bytes.AsSpan(0, length), content, default, out string? error), $"{length} bytes");
            Assert.NotNull(error);
        }
    }

    [Fact]
    public void AReadThatKeepsUnknownTypesWritesThemAgainByteForByte()
    {
        using Engine engine = Start();
        byte[] written = UnknownChunk();
        Assert.False(_serialization.TryRead(written, new ChunkContent(), default, out string? strict));
        Assert.Contains("example.gone.wetness", strict);

        ChunkContent content = Read(written, new ChunkReadOptions(KeepUnknown: true));
        using Chunk chunk = Apply(content);
        var buffer = new ChunkBuffer();
        _serialization.Write(Grid, chunk, buffer, new ChunkWriteOptions(ChunkSections.Channels | ChunkSections.BlockData));

        Assert.Equal(written, buffer.WrittenSpan.ToArray());
        DenseChannelDefinition wetness = Assert.Single(content.ChannelList).Definition;
        Assert.True(wetness.IsUnknown);
        Assert.Equal(7u, wetness.DefaultValue);
        Assert.Equal(200u, chunk.GetChannel(wetness, 5));
        Assert.Equal(7u, chunk.GetChannel(wetness, 6));
        Assert.False(_light.IsUnknown);
    }

    [Fact]
    public void UnknownTypesAreSharedByTheChunksOfAContext()
    {
        using Engine engine = Start();
        ChunkContent first = Read(UnknownChunk(), new ChunkReadOptions(KeepUnknown: true));
        ChunkContent second = Read(UnknownChunk(), new ChunkReadOptions(KeepUnknown: true));

        Assert.Same(first.ChannelList[0].Definition, second.ChannelList[0].Definition);
        Assert.Same(first.BlockDataList[0].Type, second.BlockDataList[0].Type);
        Assert.False(_serialization.TryGetChannel("example.gone.wetness", out _));
    }

    [Fact]
    public void AReplacedBlockResetsTheUnknownValuesOfItsCell()
    {
        using Engine engine = Start();
        using Chunk chunk = Apply(Read(UnknownChunk(), new ChunkReadOptions(KeepUnknown: true)));
        DenseChannelDefinition wetness = chunk.Channels.Single().Definition;

        Assert.True(chunk.SetState(5, Level(3)));
        Assert.True(chunk.SetState(8, Level(3)));

        Assert.Equal(7u, chunk.GetChannel(wetness, 5));
        Assert.Empty(chunk.BlockDataTable);
    }

    [Fact]
    public void UnknownTypesStayOnTheServer()
    {
        using Engine engine = Start();
        using Chunk chunk = Apply(Read(UnknownChunk(), new ChunkReadOptions(KeepUnknown: true)));
        var buffer = new ChunkBuffer();

        _serialization.Write(Grid, chunk, buffer, new ChunkWriteOptions(ChunkSections.Channels | ChunkSections.BlockData, ReplicatedOnly: true));
        ChunkContent content = Read(buffer.WrittenSpan, new ChunkReadOptions(ReplicatedOnly: true));

        Assert.Empty(content.ChannelList);
        Assert.Empty(content.BlockDataList);
        Assert.Throws<ArgumentException>(() => _serialization.TryRead(buffer.WrittenSpan, new ChunkContent(), new ChunkReadOptions(ReplicatedOnly: true, KeepUnknown: true), out _));
    }

    [Theory]
    [InlineData("bits", "which no channel has")]
    [InlineData("default", "does not fit")]
    [InlineData("width", "bits per value")]
    [InlineData("natural", "not declared")]
    public void AnUnknownChannelIsCheckedWhenKept(string kind, string reason)
    {
        using Engine engine = Start();
        var bytes = new Bytes();
        bytes.Byte(2).Byte((byte)ChunkSections.Channels).UInt32(0).Varint(1).Varint(0).Varint(1);
        byte[] input = kind switch
        {
            "bits" => bytes.Name("example.gone").Byte(4).Varint(0).Words(2048, 0).ToArray(),
            "default" => bytes.Name("example.gone").Byte(8).Varint(256).Words(4096, 0).ToArray(),
            "width" => bytes.Name("example.light").Byte(16).Varint(3).Words(8192, 0).ToArray(),
            _ => bytes.Name(Chunk.NaturalChannelName).Byte(1).Varint(1).Words(512, 0).ToArray(),
        };

        Assert.False(_serialization.TryRead(input, new ChunkContent(), new ChunkReadOptions(KeepUnknown: true), out string? error));
        Assert.Contains(reason, error);
    }

    [Fact]
    public void WriteAddsToTheBuffer()
    {
        using Engine engine = Start();
        using var chunk = new Chunk(new ChunkCoordinate(0, 0, 0));
        var buffer = new ChunkBuffer();
        buffer.GetSpan(3)[..3].Fill(0xAB);
        buffer.Advance(3);

        _serialization.Write(Grid, chunk, buffer, new ChunkWriteOptions(ChunkSections.Blocks));

        Assert.Equal([0xAB, 0xAB, 0xAB], buffer.WrittenSpan[..3].ToArray());
        Assert.True(_serialization.TryRead(buffer.WrittenSpan[3..], new ChunkContent(), default, out _));
    }

    [Fact]
    public void DeclarationsAreCheckedAndCloseWhenVoxelStarts()
    {
        _harness.ConfigureOwner += probe =>
        {
            Assert.Throws<ArgumentException>(() => _serialization.Declare(probe.Context, new DenseChannelDefinition("example.light", DenseChannelBits.One)));
            Assert.Throws<ArgumentException>(() => _serialization.Declare(probe.Context, new DenseChannelDefinition(Chunk.NaturalChannelName, DenseChannelBits.One)));
            Assert.Throws<ArgumentException>(() => _serialization.Declare(probe.Context, new BlockDataType<int>("example.counter", static (_, _) => { }, static _ => 0)));
        };
        using Engine engine = Start();
        Probe probe = _harness.Owner;

        Assert.Throws<InvalidOperationException>(() => _serialization.Declare(probe.Context, new DenseChannelDefinition("example.late", DenseChannelBits.One)));
        Assert.True(_serialization.TryGetChannel("example.light", out DenseChannelDefinition? light));
        Assert.Same(_light, light);
        Assert.True(_serialization.TryGetBlockDataType("example.counter", out IBlockDataType? counter));
        Assert.Same(_counter, counter);
        Assert.False(_serialization.TryGetChannel(Chunk.NaturalChannelName, out _));
    }

    [Fact]
    public void AnUndeclaredChannelOrBlockDataTypeCannotBeWritten()
    {
        using Engine engine = Start();
        using var withChannel = new Chunk(new ChunkCoordinate(0, 0, 0));
        withChannel.SetChannel(new DenseChannelDefinition("example.undeclared", DenseChannelBits.Eight), 0, 1);
        using var withData = new Chunk(new ChunkCoordinate(0, 0, 0));
        withData.SetBlockData(new BlockDataType<int>("example.undeclared", static (_, _) => { }, static _ => 0), 0, 1);
        var buffer = new ChunkBuffer();

        Assert.Throws<InvalidOperationException>(() => _serialization.Write(Grid, withChannel, buffer, new ChunkWriteOptions(ChunkSections.Channels)));
        Assert.Throws<InvalidOperationException>(() => _serialization.Write(Grid, withData, buffer, new ChunkWriteOptions(ChunkSections.BlockData)));
    }

    [Fact]
    public void WritingAllocatesNothingOnceTheBufferHasGrown()
    {
        using Engine engine = Start();
        using Chunk chunk = MetadataChunk();
        var buffer = new ChunkBuffer();
        var options = new ChunkWriteOptions(ChunkSections.All);
        _serialization.Write(Grid, chunk, buffer, options);

        // The runtime may allocate now and then on this thread, such as while it compiles methods again: a round without allocation must come.
        long allocated = -1;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++)
            {
                buffer.Clear();
                _serialization.Write(Grid, chunk, buffer, options);
            }

            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);
    }

    private Grid Grid => _harness.Owner.CreatedGrids[0];

    private Engine Start()
    {
        Engine engine = _harness.Start();
        _harness.Tick(engine, 2);
        return engine;
    }

    private uint Level(uint level) => _harness.Owner.Blocks.Get("block:example.loading.level").FirstState + level;

    private Chunk MetadataChunk()
    {
        var chunk = new Chunk(new ChunkCoordinate(0, 0, 0));
        for (int i = 0; i < 64; i++) chunk.SetState(i, Level((uint)(i % 10)));
        chunk.SetChannel(_light, 5, 200);
        chunk.SetChannel(_heat, 6, 40_000);
        chunk.SetBlockData(_counter, 8, 42);
        chunk.SetBlockData(_secret, 8, "hidden");
        return chunk;
    }

    // A chunk of air that holds a channel and block data of a module this context does not have, as a save keeps them.
    private static byte[] UnknownChunk()
    {
        var bytes = new Bytes();
        bytes.Byte(3).Byte((byte)(ChunkSections.Channels | ChunkSections.BlockData)).UInt32(0).Varint(1).Varint(0);
        bytes.Varint(1).Name("example.gone.wetness").Byte(8).Varint(7).Byte(0);
        for (int w = 0; w < 4096; w++) bytes.Word(w == 0 ? 0x0707_C807_0707_0707UL : 0x0707_0707_0707_0707UL);
        return bytes.Varint(1).Name("example.gone.label").Varint(1).Varint(8).Varint(0).UInt32(3).Byte(1).Byte(2).Byte(3).ToArray();
    }

    private static Chunk Apply(ChunkContent content)
    {
        var chunk = new Chunk(new ChunkCoordinate(0, 0, 0));
        chunk.Fill(content.States, null);
        chunk.ReplaceMetadata(content);
        chunk.SetVersion(content.Version ?? 0);
        return chunk;
    }

    private ChunkContent Read(ReadOnlySpan<byte> bytes, ChunkReadOptions options = default)
    {
        var content = new ChunkContent();
        Assert.True(_serialization.TryRead(bytes, content, options, out string? error), error);
        Assert.Null(error);
        return content;
    }

    private static void AssertChannel(ChunkContent content, DenseChannelDefinition definition, Chunk chunk)
    {
        ChunkContent.ChannelValues values = Assert.Single(content.ChannelList, channel => channel.Definition == definition);
        Assert.Equal(chunk.Channels.Single(channel => channel.Definition == definition).Words.ToArray(), values.Words);
    }

    private byte[] Malformed(string kind)
    {
        var bytes = new Bytes();
        ChunkSections sections = kind switch
        {
            "natural flag" => ChunkSections.Natural,
            "unknown channel" or "channel bits" => ChunkSections.Channels,
            "unknown data" or "data cell" or "data name" or "data value" => ChunkSections.BlockData,
            "tick cell" => ChunkSections.ScheduledTicks,
            _ => ChunkSections.Blocks,
        };
        if (kind == "empty") return [];
        bytes.Byte(kind == "format" ? (byte)1 : (byte)2).Byte(kind == "sections" ? (byte)0x10 : (byte)sections).UInt32(7);
        switch (kind)
        {
            case "overlong":
                for (int i = 0; i < 10; i++) bytes.Byte(0x80);
                return bytes.Byte(1).ToArray();
            case "no entry":
                return bytes.Varint(0).ToArray();
            case "too many entries":
                return bytes.Varint(65_537).ToArray();
            case "state":
                return bytes.Varint(1).Varint(100_000).ToArray();
            case "bits":
                return bytes.Varint(3).Varint(0).Varint(Level(1)).Varint(Level(2)).Byte(1).Words(512, 0).ToArray();
            case "index":
                return bytes.Varint(3).Varint(0).Varint(Level(1)).Varint(Level(2)).Byte(2).Words(1, 3).Words(1023, 0).ToArray();
            case "indices truncated":
                return bytes.Varint(2).Varint(0).Varint(Level(1)).Byte(1).Words(10, 0).ToArray();
        }

        bytes.Varint(1).Varint(0);
        return kind switch
        {
            "natural flag" => bytes.Byte(2).ToArray(),
            "unknown channel" => bytes.Varint(1).Name("example.unknown").Byte(8).Varint(0).Words(4096, 0).ToArray(),
            "channel bits" => bytes.Varint(1).Name("example.light").Byte(16).Varint(3).Words(8192, 0).ToArray(),
            "unknown data" => bytes.Varint(1).Name("example.unknown").Varint(0).ToArray(),
            "data cell" => bytes.Varint(1).Name("example.counter").Varint(1).Varint(Chunk.Volume).Varint(0).UInt32(4).UInt32(1).ToArray(),
            "data name" => bytes.Varint(1).Name("example.counter").Varint(1).Varint(0).Varint(1).UInt32(4).UInt32(1).ToArray(),
            "data value" => bytes.Varint(1).Name("example.counter").Varint(1).Varint(0).Varint(0).UInt32(3).Byte(1).Byte(2).Byte(3).ToArray(),
            "tick cell" => bytes.Varint(1).Varint(40_000).Varint(5).ToArray(),
            "format" or "sections" => bytes.ToArray(),
            "trailing" => bytes.Byte(0).ToArray(),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
    }

    private sealed class OffsetMap(uint offset) : IChunkStateMap
    {
        public uint ToStored(uint state) => state + offset;

        public bool TryToLocal(uint stored, out uint state)
        {
            state = stored - offset;
            return stored >= offset;
        }
    }

    private sealed class Bytes
    {
        private readonly List<byte> _bytes = [];

        public Bytes Byte(byte value)
        {
            _bytes.Add(value);
            return this;
        }

        public Bytes UInt32(uint value)
        {
            for (int i = 0; i < 4; i++) _bytes.Add((byte)(value >> (i * 8)));
            return this;
        }

        public Bytes Varint(ulong value)
        {
            while (value >= 0x80)
            {
                _bytes.Add((byte)(value | 0x80));
                value >>= 7;
            }

            _bytes.Add((byte)value);
            return this;
        }

        public Bytes Name(string name)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(name);
            Varint((ulong)utf8.Length);
            _bytes.AddRange(utf8);
            return this;
        }

        public Bytes Words(int count, ulong value)
        {
            for (int w = 0; w < count; w++)
            {
                for (int i = 0; i < 8; i++) _bytes.Add((byte)(value >> (i * 8)));
            }

            return this;
        }

        public Bytes Word(ulong value) => Words(1, value);

        public byte[] ToArray() => [.. _bytes];
    }
}
