// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Network.Voxel.Tests.Support;
using Nobara.Voxel;

namespace Nobara.Network.Voxel.Tests;

/// <summary>What modules send with the chunks: the scent of each chunk, a number, on a server and on its clients.</summary>
public sealed class ChunkAttachmentTests
{
    private readonly Dictionary<World, Scents> _scents = [];

    [Fact]
    public void AClientReceivesTheAttachmentsWithTheChunksThenTheChangesAlone()
    {
        using StreamPair pair = Start();
        StreamEngine client = Connect(pair);
        Scents server = _scents[pair.Server.World];
        Scents held = _scents[client.World];
        Assert.NotEmpty(client.World.Received.Held);
        Assert.All(client.World.Received.Held, chunk => Assert.Equal(ScentOf(chunk), held.Values[chunk]));

        // Each attachment loads before nVoxel announces its chunk.
        Assert.Empty(held.LoadedLate);

        ChunkCoordinate changed = Near(pair);
        var above = new ChunkCoordinate(changed.X, changed.Y + 1, changed.Z);
        long records = client.World.Received.Records.Count;
        server.Attachment.Set(pair.Server.World.Terrain, changed, "changed");
        pair.RunUntil(() => held.Values[changed] == "changed", "the change");
        Assert.Equal(records, client.World.Received.Records.Count);
        ChunkStreamStatistics sent = pair.Statistics(client);
        Assert.Equal(1, sent.AttachmentsSent);
        Assert.True(sent.AttachmentBytes < 32, $"{sent.AttachmentBytes} bytes");
        Assert.True(client.World.Chunks.TryGetReceiveStatistics(out ChunkReceiveStatistics received));
        Assert.Equal((1L, 0L), (received.AttachmentsReceived, received.AttachmentsRejected));

        // A client that comes later has the change, though the chunk was in the cache; and nothing where there is nothing any more.
        server.Attachment.Set(pair.Server.World.Terrain, above, null);
        StreamEngine late = Connect(pair, "Bob");
        Assert.Equal("changed", _scents[late.World].Values[changed]);
        Assert.Null(_scents[late.World].Values[above]);
        Assert.Null(held.Values[above]);
    }

    [Fact]
    public void AChunkSentWholeForItsBlocksCarriesItsAttachmentToo()
    {
        using StreamPair pair = Start();
        StreamEngine client = Connect(pair);
        World server = pair.Server.World;
        Scents held = _scents[client.World];
        ChunkCoordinate chunk = Near(pair);

        // So many cells that the chunk goes whole, with the attachment of the same tick.
        uint stone = server.Blocks.Get(StreamEngine.StoneId).DefaultState;
        var batch = new BlockBatch { Cause = BlockCause.Command };
        for (int i = 0; i < Chunk.Volume; i++)
        {
            batch.Add(new BlockChange(new BlockPosition(server.Terrain.Identifier, (chunk.X * 32) + (i & 31), (chunk.Y * 32) + (i >> 10), (chunk.Z * 32) + ((i >> 5) & 31)), 0, i % 3 == 0 ? stone : 0));
        }

        server.Batches.SubmitTechnical(batch);
        _scents[server].Attachment.Set(server.Terrain, chunk, "both");
        pair.RunUntil(() => pair.Statistics(client).Diffs.FullDiffs == 1 && held.Values[chunk] == "both", "the whole chunk");
        pair.RunUntil(() => client.World.Loading.PendingChunks == 0, "the chunk applied");
        Assert.Equal("both", held.Values[chunk]);

        // Between the record and its landing, a change waits for the record.
        long loads = held.Loads;
        server.Loading.Reload(server.Terrain, chunk);
        batch = new BlockBatch { Cause = BlockCause.Command };
        for (int i = 0; i < Chunk.Volume; i++)
        {
            batch.Add(new BlockChange(new BlockPosition(server.Terrain.Identifier, (chunk.X * 32) + (i & 31), (chunk.Y * 32) + (i >> 10), (chunk.Z * 32) + ((i >> 5) & 31)), 0, i % 5 == 0 ? stone : 0));
        }

        server.Batches.SubmitTechnical(batch);
        pair.RunUntil(() => pair.Statistics(client).Diffs.FullDiffs == 2, "the second whole chunk");
        _scents[server].Attachment.Set(server.Terrain, chunk, "after");
        pair.RunUntil(() => held.Values[chunk] == "after" && held.Loads >= loads + 2, "the change after the record");
        for (int i = 0; i < 10; i++) pair.Frame();
        Assert.Equal("after", held.Values[chunk]);
    }

    [Fact]
    public void AnAttachmentThatDoesNotReadIsLeftOutAndTheChunkStays()
    {
        using StreamPair pair = Start();
        StreamEngine client = Connect(pair);
        Scents held = _scents[client.World];
        ChunkCoordinate chunk = Near(pair);
        World server = pair.Server.World;
        NetworkConnection connection = pair.ServerConnection(client);
        Assert.True(client.World.Chunks.TryGetReceiveStatistics(out ChunkReceiveStatistics before));

        // Alone: the content that the handler refuses, then one that makes it throw, headers that are not ones, an attachment of nobody.
        _scents[server].Attachment.Set(server.Terrain, chunk, "refuse");
        _scents[server].Attachment.Set(server.Terrain, new ChunkCoordinate(chunk.X + 1, chunk.Y, chunk.Z), "throw");
        ByteMessageType type = pair.Server.Extension.Wire!.Attachment;
        Assert.True(server.Network.Send(connection, type, [0x80]));
        Assert.True(server.Network.Send(connection, type, [0, 0, 0, 9, 1]));
        Assert.True(server.Network.Send(connection, type, [0, 0, 0, 0, 2]));
        Assert.True(server.Network.Send(connection, type, [0xFE, 0xFF, 0xFF, 0xFF, 0x0F, 0, 0, 0, 1, 1, (byte)'x']));
        pair.RunUntil(() => Rejected() == 5, "the attachments refused alone");
        Assert.Equal(ScentOf(chunk), held.Values[chunk]);

        // With a record: the chunk loads without the attachment.
        StreamEngine late = Connect(pair, "Bob");
        Assert.True(late.World.Chunks.TryGetReceiveStatistics(out ChunkReceiveStatistics received));
        Assert.Equal((0L, 2L), (received.RejectedRecords, received.AttachmentsRejected));
        Assert.Null(_scents[late.World].Values[chunk]);
        Assert.Contains(late.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("left out", StringComparison.Ordinal));

        // Attachments that are not a list of attachments: the record is refused.
        client.World.Received.Strict = false;
        var buffer = new ChunkBuffer();
        Assert.True(server.Terrain.Storage.TryGetChunk(chunk, out Chunk? source));
        server.Context.Resolve<IChunkSerialization>().Write(server.Terrain, source!, buffer, new ChunkWriteOptions(ChunkSections.Channels | ChunkSections.BlockData, ReplicatedOnly: true));
        foreach (byte[] tail in new byte[][] { [1], [0, 0, 5, 0, 1], [7, 0, 0, 0] })
        {
            long refused = Records();
            using var writer = new ChunkRecordWriter();
            Assert.True(writer.TryWrite(chunk, 7u, [.. buffer.WrittenSpan, .. tail], default, out _, tail.Length));
            for (int i = 0; i < writer.FragmentCount; i++) Assert.True(server.Network.Send(connection, pair.Server.Extension.Wire!.Chunk, writer.GetFragment(i)));
            pair.RunUntil(() => Records() == refused + 1, "the refused record");
        }

        Assert.Equal(ConnectionState.Connected, connection.State);

        long Rejected() => client.World.Chunks.TryGetReceiveStatistics(out ChunkReceiveStatistics now) ? now.AttachmentsRejected - before.AttachmentsRejected : -1;
        long Records() => client.World.Chunks.TryGetReceiveStatistics(out ChunkReceiveStatistics now) ? now.RejectedRecords : -1;
    }

    [Fact]
    public void AClientWithoutTheAttachmentIsRefused()
    {
        using StreamPair pair = Start(onClient: false);
        StreamEngine client = pair.Connect(wait: false);
        pair.RunUntil(() => client.Log.Entries.Any(e => e.Message.Contains(ChunkAttachmentRegistry.TableName, StringComparison.Ordinal)), "the refusal");
        Assert.DoesNotContain(client.Network.Connections, c => c.State == ConnectionState.Connected);
    }

    [Fact]
    public void AttachmentsAreAddedOnceWhileModulesInitialize()
    {
        using StreamPair pair = Start();
        World server = pair.Server.World;
        Scents scents = _scents[server];
        Assert.Equal(StreamEngine.GameId + "/scent", scents.Attachment.Name);
        Assert.Throws<InvalidOperationException>(() => server.Chunks.AddAttachment(server.Context, "late", scents));
        var registry = new ChunkAttachmentRegistry();
        registry.Add(server.Context, "scent", scents);
        Assert.Throws<ArgumentException>(() => registry.Add(server.Context, "scent", scents));
        Assert.ThrowsAny<ArgumentException>(() => registry.Add(server.Context, " ", scents));
    }

    [Fact]
    public void AAttachmentThatIsTooLongIsAFaultOfItsModuleAndTheChunkGoesWithoutIt()
    {
        using StreamPair pair = Start();
        World server = pair.Server.World;
        pair.RunUntil(() => server.Sessions.Current is not null, "the session");
        var registry = new ChunkAttachmentRegistry();
        ChunkAttachment<string> attachment = registry.Add(server.Context, "long", _scents[server]);
        attachment.Changed = (_, _, _) => { };
        attachment.Set(server.Terrain, default, new string('x', INetworkChunks.MaxAttachmentSize + 1));
        var buffer = new ChunkBuffer();
        List<(ChunkAttachment Attachment, Exception Exception)> faults = [];
        Assert.Equal(0, registry.Write(server.Terrain, default, buffer, faults));
        Assert.Contains("longer than", Assert.Single(faults).Exception.Message);
    }

    private static string ScentOf(ChunkCoordinate chunk) => $"scent of {chunk.X} {chunk.Y} {chunk.Z}";

    private static ChunkCoordinate Near(StreamPair pair) => new(pair.Area.Center.X, pair.Area.Center.Y - 1, pair.Area.Center.Z);

    private static StreamEngine Connect(StreamPair pair, string name = "Alice")
    {
        StreamEngine client = pair.Connect(name);
        pair.Settle();
        pair.RunUntil(() => client.World.Received.Held.All(c => client.World.Loading.GetStatus(client.World.Terrain, c).IsLoaded), "the chunks of the client");
        return client;
    }

    private StreamPair Start(bool onClient = true) => new(server: Add, client: onClient ? Add : null);

    private void Add(World world) => _scents[world] = new Scents(world);

    /// <summary>On a server, gives a scent to each chunk as it loads; on a client, keeps those it receives.</summary>
    private sealed class Scents : IChunkAttachmentHandler<string>
    {
        public Scents(World world)
        {
            Attachment = world.Chunks.AddAttachment(world.Context, "scent", this);
            world.Loading.SubscribeResidency(world.Context, change =>
            {
                if (change.Kind != ChunkResidencyKind.Loaded) return;
                if (world.Context.Side == Side.Server) Attachment.Set(change.Grid, change.Chunk, ScentOf(change.Chunk));
                else if (!Values.ContainsKey(change.Chunk)) LoadedLate.Add(change.Chunk);
            });
        }

        public ChunkAttachment<string> Attachment { get; }

        public Dictionary<ChunkCoordinate, string?> Values { get; } = [];

        public List<ChunkCoordinate> LoadedLate { get; } = [];

        public long Loads { get; private set; }

        public void Write(string content, ref BitWriter writer)
        {
            foreach (char letter in content) writer.WriteByte((byte)letter);
        }

        public string? Read(ref BitReader reader)
        {
            string text = "";
            while (reader.RemainingBits >= 8) text += (char)reader.ReadByte();
            return text switch
            {
                "refuse" => null,
                "throw" => throw new InvalidOperationException("No scent."),
                _ => text,
            };
        }

        public void Load(NetworkConnection server, Grid terrain, ChunkCoordinate chunk, string? content)
        {
            Assert.Equal(ConnectionState.Connected, server.State);
            Loads++;
            Values[chunk] = content;
        }
    }
}
