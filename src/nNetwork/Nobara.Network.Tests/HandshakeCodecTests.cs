// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Text;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;

namespace Nobara.Network.Tests;

public sealed class HandshakeCodecTests
{
    private delegate void Fill(ref BitWriter writer);

    [Fact]
    public void Reads_back_an_unencrypted_hello()
    {
        byte[] payload = Handshake.WriteHello(false, [], []);

        Assert.True(Handshake.ReadHello(payload, out byte version, out bool encrypt, out byte[] key, out byte[] random));
        Assert.Equal(Handshake.ProtocolVersion, version);
        Assert.False(encrypt);
        Assert.Empty(key);
        Assert.Empty(random);
    }

    [Fact]
    public void Reads_back_an_encrypted_hello()
    {
        byte[] key = Bytes(Handshake.EphemeralKeySize, 1);
        byte[] random = Bytes(Handshake.RandomSize, 2);
        byte[] payload = Handshake.WriteHello(true, key, random);

        Assert.True(Handshake.ReadHello(payload, out byte version, out bool encrypt, out byte[] readKey, out byte[] readRandom));
        Assert.Equal(Handshake.ProtocolVersion, version);
        Assert.True(encrypt);
        Assert.Equal(key, readKey);
        Assert.Equal(random, readRandom);
    }

    [Fact]
    public void Reads_back_an_unencrypted_server_hello()
    {
        byte[] payload = Handshake.WriteServerHello(false, [], [], [], []);

        Assert.True(Handshake.ReadServerHello(payload, out byte version, out bool encrypt, out byte[] key, out byte[] random, out byte[] identityKey, out byte[] signature));
        Assert.Equal(Handshake.ProtocolVersion, version);
        Assert.False(encrypt);
        Assert.Empty(key);
        Assert.Empty(random);
        Assert.Empty(identityKey);
        Assert.Empty(signature);
    }

    [Fact]
    public void Reads_back_an_encrypted_server_hello()
    {
        byte[] key = Bytes(Handshake.EphemeralKeySize, 1);
        byte[] random = Bytes(Handshake.RandomSize, 2);
        byte[] identity = Bytes(91, 3);
        byte[] signature = Bytes(Handshake.SignatureSize, 4);
        byte[] payload = Handshake.WriteServerHello(true, key, random, identity, signature);

        Assert.True(Handshake.ReadServerHello(payload, out _, out bool encrypt, out byte[] readKey, out byte[] readRandom, out byte[] readIdentity, out byte[] readSignature));
        Assert.True(encrypt);
        Assert.Equal(key, readKey);
        Assert.Equal(random, readRandom);
        Assert.Equal(identity, readIdentity);
        Assert.Equal(signature, readSignature);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(INetworkPlayers.MaxCredentialsSize)]
    public void Reads_back_credentials(int length)
    {
        byte[] credentials = Bytes(length, 7);
        byte[] payload = Handshake.WriteAuthenticate("Ada", credentials);

        Assert.True(Handshake.ReadAuthenticate(payload, out string name, out byte[] read));
        Assert.Equal("Ada", name);
        Assert.Equal(credentials, read);
    }

    [Fact]
    public void Refuses_a_player_name_longer_than_its_limit()
    {
        byte[] payload = Craft(Handshake.MaxNameBytes + 32, (ref BitWriter w) =>
        {
            w.WriteVarUInt32(Handshake.MaxNameBytes + 1);
            w.WriteBytes(Bytes(Handshake.MaxNameBytes + 1, 65));
            w.WriteVarUInt32(0);
        });

        Assert.False(Handshake.ReadAuthenticate(payload, out _, out _));
    }

    [Fact]
    public void Reads_back_a_manifest()
    {
        ModuleFingerprint[] modules =
        [
            new("example.core", "1.0.0", Side.Both, Bytes(32, 1)),
            new("example.hud", "2.1.0-beta", Side.Client, Bytes(32, 2)),
            new("example.storage", "0.3.0", Side.Server, Bytes(32, 3)),
        ];
        byte[] payload = Handshake.WriteManifest(modules);

        Assert.True(Handshake.ReadManifest(payload, out List<ModuleFingerprint> read));
        Assert.Equal(modules.Length, read.Count);
        for (int i = 0; i < modules.Length; i++)
        {
            Assert.Equal(modules[i].Id, read[i].Id);
            Assert.Equal(modules[i].Version, read[i].Version);
            Assert.Equal(modules[i].Side, read[i].Side);
            Assert.Equal(modules[i].Content, read[i].Content);
        }
    }

    [Fact]
    public void Reads_back_a_content_query()
    {
        byte[] payload = Handshake.WriteContentQuery("example.blocks");

        Assert.True(Handshake.ReadContentQuery(payload, out string moduleId));
        Assert.Equal("example.blocks", moduleId);
    }

    [Fact]
    public void Refuses_a_content_query_without_a_module()
    {
        byte[] payload = Handshake.WriteContentQuery(string.Empty);

        Assert.False(Handshake.ReadContentQuery(payload, out _));
    }

    [Fact]
    public void Reads_back_a_short_content_list_in_one_record()
    {
        ResourceFingerprint[] resources = [new("example:stone", 1), new("example:dirt", ulong.MaxValue)];

        List<byte[]> records = Handshake.WriteContentList("example.blocks", resources);

        byte[] record = Assert.Single(records);
        var read = new List<ResourceFingerprint>();
        Assert.True(Handshake.ReadContentList(record, out string moduleId, out bool last, read, Compatibility.MaxResources));
        Assert.Equal("example.blocks", moduleId);
        Assert.True(last);
        Assert.Equal(resources, read);
    }

    [Fact]
    public void Reads_back_an_empty_content_list()
    {
        byte[] record = Assert.Single(Handshake.WriteContentList("example.blocks", []));

        var read = new List<ResourceFingerprint>();
        Assert.True(Handshake.ReadContentList(record, out _, out bool last, read, Compatibility.MaxResources));
        Assert.True(last);
        Assert.Empty(read);
    }

    [Fact]
    public void Reads_back_a_long_content_list_from_several_records()
    {
        ResourceFingerprint[] resources = Enumerable.Range(0, 20000)
            .Select(i => new ResourceFingerprint($"example:generated_resource_number_{i:D6}", (ulong)i * 0x9E3779B97F4A7C15UL))
            .ToArray();

        List<byte[]> records = Handshake.WriteContentList("example.blocks", resources);

        Assert.True(records.Count > 1);
        var read = new List<ResourceFingerprint>();
        for (int i = 0; i < records.Count; i++)
        {
            Assert.True(records[i].Length <= Handshake.MaxChunkSize);
            Assert.True(Handshake.ReadContentList(records[i], out string moduleId, out bool last, read, Compatibility.MaxResources));
            Assert.Equal("example.blocks", moduleId);
            Assert.Equal(i == records.Count - 1, last);
        }

        Assert.Equal(resources, read);
    }

    [Fact]
    public void Refuses_a_content_list_beyond_the_limit()
    {
        ResourceFingerprint[] resources = [new("example:stone", 1), new("example:dirt", 2), new("example:sand", 3)];
        byte[] record = Assert.Single(Handshake.WriteContentList("example.blocks", resources));

        var read = new List<ResourceFingerprint> { new("example:already", 0) };
        Assert.False(Handshake.ReadContentList(record, out _, out _, read, 3));
    }

    [Fact]
    public void Reads_back_a_table_coded_by_shared_prefixes()
    {
        string[] identifiers =
        [
            "block:example.stone",
            "block:example.stone[lit=true]",
            "block:example.stairs[facing=north]",
            "block:example.stairs[facing=south]",
            "item:example.\U0001F600a",
            "item:example.\U0001F600b",
            // Shares the high surrogate of the previous emoji, but not its low surrogate.
            "item:example.\U0001F601",
            "item:example.\U0001F601\U0001F602",
            "item:example.\U0001F601\U0001F603",
            "x",
        ];

        List<byte[]> records = Handshake.WriteTable("example.blocks", identifiers);

        byte[] record = Assert.Single(records);
        var tables = new Dictionary<string, Handshake.TableReceipt>(StringComparer.Ordinal);
        Assert.True(Handshake.ReadTable(record, tables, Handshake.MaxTables));
        Handshake.TableReceipt receipt = tables["example.blocks"];
        Assert.True(receipt.IsComplete);
        Assert.Equal(identifiers, receipt.Identifiers);
    }

    [Fact]
    public void Reads_back_a_large_table_from_several_records()
    {
        string[] identifiers = LargeTable();

        List<byte[]> records = Handshake.WriteTable("example.blocks", identifiers);

        Assert.True(records.Count > 1);
        var tables = new Dictionary<string, Handshake.TableReceipt>(StringComparer.Ordinal);
        foreach (byte[] record in records)
        {
            Assert.True(record.Length <= Handshake.MaxChunkSize);
            Assert.False(tables.TryGetValue("example.blocks", out Handshake.TableReceipt? before) && before.IsComplete);
            Assert.True(Handshake.ReadTable(record, tables, Handshake.MaxTables));
        }

        Handshake.TableReceipt receipt = tables["example.blocks"];
        Assert.True(receipt.IsComplete);
        Assert.Equal(identifiers, receipt.Identifiers);
    }

    [Fact]
    public void Reads_back_an_empty_table()
    {
        byte[] record = Assert.Single(Handshake.WriteTable("example.blocks", []));

        var tables = new Dictionary<string, Handshake.TableReceipt>(StringComparer.Ordinal);
        Assert.True(Handshake.ReadTable(record, tables, Handshake.MaxTables));
        Assert.True(tables["example.blocks"].IsComplete);
    }

    [Fact]
    public void Refuses_a_table_record_that_does_not_follow_the_previous_one()
    {
        List<byte[]> records = Handshake.WriteTable("example.blocks", LargeTable());
        Assert.True(records.Count > 2);

        var tables = new Dictionary<string, Handshake.TableReceipt>(StringComparer.Ordinal);
        Assert.True(Handshake.ReadTable(records[0], tables, Handshake.MaxTables));
        Assert.False(Handshake.ReadTable(records[2], tables, Handshake.MaxTables));
    }

    [Fact]
    public void Refuses_a_table_that_starts_with_a_later_record()
    {
        List<byte[]> records = Handshake.WriteTable("example.blocks", LargeTable());

        var tables = new Dictionary<string, Handshake.TableReceipt>(StringComparer.Ordinal);
        Assert.False(Handshake.ReadTable(records[1], tables, Handshake.MaxTables));
    }

    [Fact]
    public void Refuses_a_shared_prefix_longer_than_the_previous_identifier()
    {
        byte[] record = Craft(256, (ref BitWriter w) =>
        {
            w.WriteString("example.blocks", Handshake.MaxNameBytes);
            w.WriteVarUInt32(2);
            w.WriteVarUInt32(0);
            w.WriteVarUInt32(2);
            w.WriteVarUInt32(0);
            w.WriteString("ab", ISessionTables.MaxIdentifierBytes);
            w.WriteVarUInt32(3);
            w.WriteString("c", ISessionTables.MaxIdentifierBytes);
        });

        var tables = new Dictionary<string, Handshake.TableReceipt>(StringComparer.Ordinal);
        Assert.False(Handshake.ReadTable(record, tables, Handshake.MaxTables));
    }

    [Fact]
    public void Refuses_a_shared_prefix_on_the_first_identifier_of_a_record()
    {
        byte[] record = Craft(256, (ref BitWriter w) =>
        {
            w.WriteString("example.blocks", Handshake.MaxNameBytes);
            w.WriteVarUInt32(1);
            w.WriteVarUInt32(0);
            w.WriteVarUInt32(1);
            w.WriteVarUInt32(1);
            w.WriteString("a", ISessionTables.MaxIdentifierBytes);
        });

        var tables = new Dictionary<string, Handshake.TableReceipt>(StringComparer.Ordinal);
        Assert.False(Handshake.ReadTable(record, tables, Handshake.MaxTables));
    }

    [Fact]
    public void Refuses_more_tables_than_expected()
    {
        byte[] first = Assert.Single(Handshake.WriteTable("example.blocks", ["a"]));
        byte[] second = Assert.Single(Handshake.WriteTable("example.items", ["b"]));

        var tables = new Dictionary<string, Handshake.TableReceipt>(StringComparer.Ordinal);
        Assert.True(Handshake.ReadTable(first, tables, 1));
        Assert.False(Handshake.ReadTable(second, tables, 1));
    }

    [Fact]
    public void Reads_back_the_end_of_the_tables()
    {
        byte[] payload = Handshake.WriteTablesDone(42);

        Assert.True(Handshake.ReadTablesDone(payload, out int count));
        Assert.Equal(42, count);
    }

    [Fact]
    public void Reads_back_a_world_entry_a_billion_blocks_away()
    {
        var identity = new PlayerIdentity(new Guid("f328bd23-48ec-31fe-b7cb-0e316c215033"), "Ada");
        var entry = new WorldEntry(new DimensionId(7), new WorldPosition(31_250_000, -31_250_000, 31_250_000, new Vector3(0.5f, 31.75f, 12.125f)));
        var world = new Guid("0f8fad5b-d9cb-469f-a165-70867728950e");
        byte[] payload = Handshake.WriteWorldEntry(identity, entry, world);

        Assert.True(Handshake.ReadWorldEntry(payload, out PlayerIdentity readIdentity, out WorldEntry readEntry, out Guid readWorld));
        Assert.Equal(identity, readIdentity);
        Assert.Equal(entry, readEntry);
        Assert.Equal(world, readWorld);
        Assert.Equal(31_250_000, readEntry.Position.ChunkX);
        Assert.Equal(-31_250_000, readEntry.Position.ChunkY);
    }

    [Fact]
    public void Refuses_a_world_entry_without_a_player_uuid()
    {
        byte[] payload = Handshake.WriteWorldEntry(new PlayerIdentity(Guid.Empty, "Player"), new WorldEntry(default, default), Guid.Empty);

        Assert.False(Handshake.ReadWorldEntry(payload, out _, out _, out _));
    }

    [Fact]
    public void Reads_back_a_refusal()
    {
        byte[] payload = Handshake.WriteRefused(RefusalReason.TableMismatch, "example.blocks", "The tables differ.");

        Assert.True(Handshake.ReadRefused(payload, out RefusalReason reason, out string subject, out string message));
        Assert.Equal(RefusalReason.TableMismatch, reason);
        Assert.Equal("example.blocks", subject);
        Assert.Equal("The tables differ.", message);
    }

    [Fact]
    public void Truncates_a_subject_and_a_message_that_are_too_long()
    {
        string subject = new('s', 2000);
        string message = new('m', 5000);
        byte[] payload = Handshake.WriteRefused(RefusalReason.Malformed, subject, message);

        Assert.True(Handshake.ReadRefused(payload, out _, out string readSubject, out string readMessage));
        Assert.NotEmpty(readSubject);
        Assert.NotEmpty(readMessage);
        Assert.True(Encoding.UTF8.GetByteCount(readSubject) <= Handshake.MaxSubjectBytes);
        Assert.True(Encoding.UTF8.GetByteCount(readMessage) <= Handshake.MaxMessageBytes);
        Assert.StartsWith(readSubject, subject, StringComparison.Ordinal);
        Assert.StartsWith(readMessage, message, StringComparison.Ordinal);
    }

    [Fact]
    public void Truncates_a_subject_without_splitting_a_surrogate_pair()
    {
        // The leading letter puts a high surrogate at the cut.
        string subject = "a" + string.Concat(Enumerable.Repeat("\U0001F600", 400));
        byte[] payload = Handshake.WriteRefused(RefusalReason.Malformed, subject, subject);

        Assert.True(Handshake.ReadRefused(payload, out _, out string readSubject, out string readMessage));
        Assert.True(Encoding.UTF8.GetByteCount(readSubject) <= Handshake.MaxSubjectBytes);
        Assert.False(char.IsHighSurrogate(readSubject[^1]));
        Assert.False(char.IsHighSurrogate(readMessage[^1]));
        Assert.StartsWith(readSubject, subject, StringComparison.Ordinal);
    }

    [Fact]
    public void Reads_an_unknown_refusal_reason_as_malformed()
    {
        byte[] payload = Craft(16, (ref BitWriter w) =>
        {
            w.WriteByte(200);
            w.WriteString(string.Empty, Handshake.MaxSubjectBytes);
            w.WriteString(string.Empty, Handshake.MaxMessageBytes);
        });

        Assert.True(Handshake.ReadRefused(payload, out RefusalReason reason, out _, out _));
        Assert.Equal(RefusalReason.Malformed, reason);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Refuses_a_record_with_a_byte_missing(string kind)
    {
        byte[] payload = Sample(kind);
        Assert.True(Read(kind, payload));

        Assert.False(Read(kind, payload[..^1]));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Refuses_a_record_with_a_byte_too_many(string kind)
    {
        byte[] payload = Sample(kind);

        Assert.False(Read(kind, [.. payload, 0]));
    }

    [Fact]
    public void Refuses_an_identity_key_longer_than_the_limit()
    {
        byte[] payload = Craft(1024, (ref BitWriter w) =>
        {
            w.WriteByte(Handshake.ProtocolVersion);
            w.WriteBool(true);
            w.WriteBytes(Bytes(Handshake.EphemeralKeySize, 1));
            w.WriteBytes(Bytes(Handshake.RandomSize, 2));
            w.WriteVarUInt32(Handshake.MaxIdentityKeySize + 1);
            w.WriteBytes(Bytes(Handshake.MaxIdentityKeySize + 1, 3));
            w.WriteBytes(Bytes(Handshake.SignatureSize, 4));
        });

        Assert.False(Handshake.ReadServerHello(payload, out _, out _, out _, out _, out _, out _));
    }

    [Fact]
    public void Refuses_credentials_longer_than_the_limit()
    {
        byte[] payload = Craft(INetworkPlayers.MaxCredentialsSize + 16, (ref BitWriter w) =>
        {
            w.WriteString("Ada", Handshake.MaxNameBytes);
            w.WriteVarUInt32(INetworkPlayers.MaxCredentialsSize + 1);
            w.WriteBytes(Bytes(INetworkPlayers.MaxCredentialsSize + 1, 5));
        });

        Assert.False(Handshake.ReadAuthenticate(payload, out _, out _));
    }

    [Fact]
    public void Refuses_a_manifest_with_too_many_modules()
    {
        byte[] payload = Craft(16, (ref BitWriter w) => w.WriteVarUInt32(Compatibility.MaxModules + 1));

        Assert.False(Handshake.ReadManifest(payload, out _));
    }

    [Theory]
    [InlineData(Side.None)]
    [InlineData((Side)4)]
    [InlineData((Side)255)]
    public void Refuses_a_manifest_with_an_invalid_side(Side side)
    {
        byte[] payload = Handshake.WriteManifest([new ModuleFingerprint("example.core", "1.0.0", side, Bytes(32, 1))]);

        Assert.False(Handshake.ReadManifest(payload, out _));
    }

    [Fact]
    public void Knows_the_types_of_the_handshake()
    {
        uint[] reserved =
        [
            Handshake.Hello, Handshake.ServerHello, Handshake.Authenticate, Handshake.Manifest, Handshake.ContentQuery,
            Handshake.ContentList, Handshake.TableChunk, Handshake.TablesDone, Handshake.Ready, Handshake.WorldEntry, Handshake.Refused,
        ];

        Assert.Equal(11, reserved.Distinct().Count());
        Assert.All(reserved, id => Assert.True(Handshake.IsReserved(id)));
        Assert.False(Handshake.IsReserved(MessageType.Hash("example.chat")));
    }

    public static TheoryData<string> Kinds() =>
    [
        "hello", "encryptedHello", "serverHello", "encryptedServerHello", "authenticate", "manifest",
        "contentQuery", "contentList", "table", "tablesDone", "worldEntry", "refused",
    ];

    private static byte[] Sample(string kind) => kind switch
    {
        "hello" => Handshake.WriteHello(false, [], []),
        "encryptedHello" => Handshake.WriteHello(true, Bytes(Handshake.EphemeralKeySize, 1), Bytes(Handshake.RandomSize, 2)),
        "serverHello" => Handshake.WriteServerHello(false, [], [], [], []),
        "encryptedServerHello" => Handshake.WriteServerHello(true, Bytes(Handshake.EphemeralKeySize, 1), Bytes(Handshake.RandomSize, 2), Bytes(91, 3), Bytes(Handshake.SignatureSize, 4)),
        "authenticate" => Handshake.WriteAuthenticate("Ada", "token"u8),
        "manifest" => Handshake.WriteManifest([new ModuleFingerprint("example.core", "1.0.0", Side.Both, Bytes(32, 1))]),
        "contentQuery" => Handshake.WriteContentQuery("example.blocks"),
        "contentList" => Handshake.WriteContentList("example.blocks", [new("example:stone", 1)])[0],
        "table" => Handshake.WriteTable("example.blocks", ["block:example.stone", "block:example.dirt"])[0],
        "tablesDone" => Handshake.WriteTablesDone(3),
        "worldEntry" => Handshake.WriteWorldEntry(new PlayerIdentity(OfflineIdentity.DeriveUuid("Player"), "Player"), new WorldEntry(new DimensionId(1), new WorldPosition(1, 2, 3, new Vector3(4, 5, 6))), new Guid("0f8fad5b-d9cb-469f-a165-70867728950e")),
        "refused" => Handshake.WriteRefused(RefusalReason.Timeout, "authenticate", "Too slow."),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    private static bool Read(string kind, byte[] payload) => kind switch
    {
        "hello" or "encryptedHello" => Handshake.ReadHello(payload, out _, out _, out _, out _),
        "serverHello" or "encryptedServerHello" => Handshake.ReadServerHello(payload, out _, out _, out _, out _, out _, out _),
        "authenticate" => Handshake.ReadAuthenticate(payload, out _, out _),
        "manifest" => Handshake.ReadManifest(payload, out _),
        "contentQuery" => Handshake.ReadContentQuery(payload, out _),
        "contentList" => Handshake.ReadContentList(payload, out _, out _, [], Compatibility.MaxResources),
        "table" => Handshake.ReadTable(payload, new Dictionary<string, Handshake.TableReceipt>(StringComparer.Ordinal), Handshake.MaxTables),
        "tablesDone" => Handshake.ReadTablesDone(payload, out _),
        "worldEntry" => Handshake.ReadWorldEntry(payload, out _, out _, out _),
        "refused" => Handshake.ReadRefused(payload, out _, out _, out _),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    private static string[] LargeTable() =>
        Enumerable.Range(0, 20000).Select(i => $"block:example.generated.block_number_{i:D6}[facing=north]").ToArray();

    private static byte[] Bytes(int length, byte seed)
    {
        byte[] bytes = new byte[length];
        for (int i = 0; i < bytes.Length; i++)
        {
            bytes[i] = unchecked((byte)(seed + (i * 31)));
        }

        return bytes;
    }

    private static byte[] Craft(int capacity, Fill fill)
    {
        byte[] buffer = new byte[capacity];
        var writer = new BitWriter(buffer);
        fill(ref writer);
        Assert.False(writer.HasError);
        return writer.WrittenSpan.ToArray();
    }
}
