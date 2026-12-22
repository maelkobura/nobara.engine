// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Core.Mathematics;
using Nobara.Event;
using Nobara.Game;
using Nobara.Network.Tests.Support;
using F = Nobara.Formats;

namespace Nobara.Network.Tests;

public sealed class HandshakeTests
{
    [Fact]
    public void Connects_over_encrypted_udp_and_enters_the_world()
    {
        var opened = new List<ConnectionState>();
        using Pair pair = Pair.Udp(server: p => p.Network.SubscribeConnections(p.Context, c => opened.Add(c.State)));

        NetworkConnection client = pair.ClientConnection!;
        NetworkConnection server = pair.ServerConnection;
        Assert.True(client.IsEncrypted);
        Assert.True(server.IsEncrypted);
        Assert.NotNull(client.ServerIdentity);
        Assert.Equal(pair.Server.Service.IdentityFingerprint, client.ServerIdentity!.Fingerprint);
        Assert.Equal(new PlayerIdentity(new Guid("118477d7-c9ef-39de-a68e-7a02dcdd59a3"), "Player"), server.Player!.Identity);
        Assert.Equal("Player", server.Player.Identity.Name);
        Assert.Equal(server.Player.Identity, client.Player!.Identity);
        Assert.Equal(new WorldEntry(default, default), client.Player.Entry);
        Assert.Same(server.Player, pair.Server.Network.Players.Find(new Guid("118477d7-c9ef-39de-a68e-7a02dcdd59a3")));
        Assert.Equal([ConnectionState.Connected], opened);
        Assert.Contains(pair.Server.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("no module authenticates players", StringComparison.Ordinal));
        Assert.Contains(pair.Client.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("No module verifies the identity of servers", StringComparison.Ordinal));
    }

    [Fact]
    public void Keeps_the_identity_key_of_the_server_between_starts()
    {
        string root = Path.Combine(Path.GetTempPath(), "nobara-network-tests", Guid.NewGuid().ToString("N"));
        try
        {
            string first;
            using (Pair pair = Pair.Udp(configure: h => h.Setting(NetworkSettings.IdentityKey, Path.Combine(root, "key.pem"))))
            {
                first = pair.ClientConnection!.ServerIdentity!.Fingerprint;
            }

            using Pair again = Pair.Udp(configure: h => h.Setting(NetworkSettings.IdentityKey, Path.Combine(root, "key.pem")));
            Assert.Equal(first, again.ClientConnection!.ServerIdentity!.Fingerprint);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Sends_the_session_tables_and_maps_the_indices_of_the_client()
    {
        string[] serverOrder = ["block:example.stone", "block:example.dirt", "block:example.grass"];
        string[] clientOrder = ["block:example.grass", "block:example.stone", "block:example.dirt", "block:example.sand"];
        SessionTableRegistration? atServer = null;
        SessionTableRegistration? atClient = null;
        using Pair pair = Pair.Udp(
            server: p => atServer = p.Network.SessionTables.Register(p.Context, "example.blocks", () => serverOrder),
            client: p => atClient = p.Network.SessionTables.Register(p.Context, "example.blocks", () => clientOrder));

        SessionTable server = atServer!.GetTable(pair.ServerConnection)!;
        SessionTable client = atClient!.GetTable(pair.ClientConnection!)!;
        Assert.Equal(3, server.Count);
        Assert.Equal(3, client.Count);
        Assert.Equal(4, client.LocalCount);
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(server.GetIdentifier(i), client.GetIdentifier(i));
            Assert.Equal(i, server.ToLocal(i));
            Assert.Equal(serverOrder[i], clientOrder[client.ToLocal(i)]);
            Assert.Equal(i, client.ToServer(client.ToLocal(i)));
        }

        Assert.Equal(-1, client.ToServer(3));
        Assert.Equal(-1, client.ToLocal(3));
    }

    [Fact]
    public void Sends_large_tables_in_several_records()
    {
        string[] entries = Enumerable.Range(0, 20000).Select(i => $"block:example.generated.block_number_{i:D6}[facing=north]").ToArray();
        SessionTableRegistration? atClient = null;
        using Pair pair = Pair.Udp(
            server: p => p.Network.SessionTables.Register(p.Context, "example.blocks", () => entries),
            client: p => atClient = p.Network.SessionTables.Register(p.Context, "example.blocks", () => entries.Reverse().ToArray()));

        SessionTable table = atClient!.GetTable(pair.ClientConnection!)!;
        Assert.Equal(entries.Length, table.Count);
        Assert.Equal(entries[12345], table.GetIdentifier(12345));
        Assert.Equal(entries.Length - 1 - 12345, table.ToLocal(12345));
    }

    [Fact]
    public void Authenticates_through_the_module_and_sends_its_credentials()
    {
        byte[]? received = null;
        string? declared = null;
        var account = new Guid("2c5ea4c0-4067-11e9-8bad-9b1deb4d3b7d");
        using Pair pair = Pair.Udp(
            server: p => p.Network.Players.SetAuthenticator(p.Context, new Authenticator((name, c) =>
            {
                declared = name;
                received = c;
                return AuthenticationResult.Accept(new PlayerIdentity(account, "Ada"));
            })),
            client: p => p.Network.Players.SetCredentialsProvider(p.Context, new Credentials([1, 2, 3])),
            configureClient: c => c.Setting(NetworkSettings.PlayerName, "ada_the_farmer"));

        // The identity of the module wins over the declared name, and over the UUID that name would give offline.
        Assert.Equal([1, 2, 3], received);
        Assert.Equal("ada_the_farmer", declared);
        Assert.Equal(account, pair.ServerConnection.Player!.Identity.Uuid);
        Assert.NotEqual(OfflineIdentity.DeriveUuid("ada_the_farmer"), account);
        Assert.Equal(new PlayerIdentity(account, "Ada"), pair.ClientConnection!.Player!.Identity);
        Assert.Equal("Ada", pair.ClientConnection.Player.Identity.Name);
        Assert.DoesNotContain(pair.Server.Log.Entries, e => e.Message.Contains("no module authenticates players", StringComparison.Ordinal));
    }

    [Fact]
    public void Places_the_player_where_the_module_chooses()
    {
        var entry = new WorldEntry(new DimensionId(3), new WorldPosition(31_250_000, 2, -31_250_000, new System.Numerics.Vector3(0.5f, 1, 31.75f)));
        using Pair pair = Pair.Udp(server: p => p.Network.Players.SetWorldEntryProvider(p.Context, new Entry(entry)));

        Assert.Equal(entry, pair.ClientConnection!.Player!.Entry);
        Assert.Equal(entry, pair.ServerConnection.Player!.Entry);
    }

    [Fact]
    public void Runs_the_entry_steps_in_order_and_the_first_that_knows_places_the_player()
    {
        var order = new List<string>();
        var left = new WorldEntry(new DimensionId(2), new WorldPosition(5, 6, 7, default));
        var later = new TaskCompletionSource<PlayerEntryPreparation>(TaskCreationOptions.RunContinuationsAsynchronously);
        using Pair pair = Start(server: p =>
        {
            INetworkPlayers players = p.Network.Players;
            players.AddEntryStep(p.Context, new Step(() => order.Add("removed"), PlayerEntryPreparation.Ready)).Dispose();
            players.AddEntryStep(p.Context, new Step(() => order.Add("first"), later.Task));
            players.AddEntryStep(p.Context, new Step(() => order.Add("second"), PlayerEntryPreparation.At(left)));
            players.AddEntryStep(p.Context, new Step(() => order.Add("third"), PlayerEntryPreparation.At(default)));
            players.SetWorldEntryProvider(p.Context, new Entry(new WorldEntry(new DimensionId(9), default)));
        });
        pair.PumpUntil(() => order.Count == 1);
        for (int i = 0; i < 5; i++) pair.Frame();
        Assert.Equal(["first"], order);

        later.SetResult(PlayerEntryPreparation.Ready);
        pair.PumpUntil(() => pair.ClientConnection?.State == ConnectionState.Connected);

        Assert.Equal(["first", "second", "third"], order);
        Assert.Equal(left, pair.ClientConnection!.Player!.Entry);
    }

    [Fact]
    public void Asks_the_entry_provider_when_no_step_knows_the_player()
    {
        var entry = new WorldEntry(new DimensionId(9), default);
        using Pair pair = Pair.Udp(server: p =>
        {
            p.Network.Players.AddEntryStep(p.Context, new Step(() => { }, PlayerEntryPreparation.Ready));
            p.Network.Players.SetWorldEntryProvider(p.Context, new Entry(entry));
        });

        Assert.Equal(entry, pair.ClientConnection!.Player!.Entry);
    }

    [Fact]
    public void Refuses_a_player_whose_entry_step_refuses_without_charging_the_module()
    {
        using Pair pair = Start(server: p => p.Network.Players.AddEntryStep(p.Context, new Step(() => { }, PlayerEntryPreparation.Refuse("Your data cannot be read."))));
        NetworkConnection atClient = pair.Client.Network.Connections[0];
        pair.PumpUntil(() => atClient.State == ConnectionState.Disconnected);

        Assert.Equal(RefusalReason.HookFailed, atClient.Refusal!.Reason);
        Assert.Equal("Your data cannot be read.", atClient.Refusal.Message);
        Assert.Empty(pair.Server.Network.Players.Players);
        Assert.DoesNotContain(pair.Server.Log.Entries, e => e.Level >= LogLevel.Error);
        Assert.Throws<InvalidOperationException>(() => pair.Client.Network.Players.AddEntryStep(pair.Client.Probe.Context, new Step(() => { }, PlayerEntryPreparation.Ready)));
    }

    [Fact]
    public void Tells_the_client_the_identity_of_the_world()
    {
        var world = new Guid("0f8fad5b-d9cb-469f-a165-70867728950e");
        using Pair pair = Pair.Udp(server: p => p.Network.Players.SetWorldId(p.Context, world));

        Assert.Equal(world, pair.Server.Network.Players.WorldId);
        Assert.Equal(world, pair.ServerConnection.WorldId);
        Assert.Equal(world, pair.ClientConnection!.WorldId);
        Assert.Equal(Guid.Empty, pair.Client.Network.Players.WorldId);
    }

    [Fact]
    public void Sends_the_empty_identity_of_the_world_without_a_module()
    {
        using Pair pair = Pair.Udp();

        Assert.Equal(Guid.Empty, pair.Server.Network.Players.WorldId);
        Assert.Equal(Guid.Empty, pair.ServerConnection.WorldId);
        Assert.Equal(Guid.Empty, pair.ClientConnection!.WorldId);
    }

    [Fact]
    public void Refuses_to_set_the_identity_of_the_world_on_a_client_twice_or_empty()
    {
        using Pair pair = Pair.Udp(server: p => p.Network.Players.SetWorldId(p.Context, Guid.NewGuid()));
        INetworkPlayers server = pair.Server.Network.Players;

        Assert.Throws<InvalidOperationException>(() => pair.Client.Network.Players.SetWorldId(pair.Client.Probe.Context, Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => server.SetWorldId(pair.Server.Probe.Context, Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() => server.SetWorldId(pair.Server.Probe.Context, Guid.Empty));
    }

    [Fact]
    public void Sends_the_empty_identity_of_the_world_once_its_registration_is_disposed()
    {
        var world = new Guid("0f8fad5b-d9cb-469f-a165-70867728950e");
        NetworkSubscription? registration = null;
        using Pair pair = Pair.Udp(server: p => registration = p.Network.Players.SetWorldId(p.Context, world));
        registration!.Dispose();
        using var other = new NetworkHarness(Side.Client).Setting(NetworkSettings.PlayerName, "Ada").Start();
        other.Network.Connect(pair.Address);
        pair.PumpUntil(() =>
        {
            other.Frame();
            return other.Network.Connections.Count == 1 && other.Network.Connections[0].State == ConnectionState.Connected;
        });

        Assert.Equal(Guid.Empty, pair.Server.Network.Players.WorldId);
        Assert.Equal(Guid.Empty, other.Network.Connections[0].WorldId);
        Assert.Equal(world, pair.ClientConnection!.WorldId);
        Assert.NotNull(pair.Server.Network.Players.SetWorldId(pair.Server.Probe.Context, Guid.NewGuid()));
    }

    [Fact]
    public void Waits_for_the_world_of_the_server()
    {
        using var server = new NetworkHarness(Side.Server) { OpenWorld = false }.Start();
        using var client = new NetworkHarness(Side.Client).Start();
        var pair = new Pair(server, client);
        client.Network.Connect(server.Network.Listen(INetworkTransports.UdpName, "127.0.0.1:0"));
        pair.PumpUntil(() => server.Network.Connections.Count == 1 && server.Network.Connections[0].Handshake?.Step == HandshakeStep.World);
        for (int i = 0; i < 10; i++)
        {
            pair.Frame();
        }

        Assert.Equal(ConnectionState.Handshaking, client.Network.Connections[0].State);
        server.Probe.Sessions.Start();
        pair.PumpUntil(() => client.Network.Connections[0].State == ConnectionState.Connected);
    }

    [Theory]
    [InlineData("authentication")]
    [InlineData("server identity")]
    [InlineData("encryption")]
    [InlineData("module missing on the server")]
    [InlineData("module missing on the client")]
    [InlineData("module version")]
    [InlineData("table entry")]
    [InlineData("table missing")]
    public void Names_the_reason_of_a_refusal(string fault)
    {
        (RefusalReason reason, string subject, bool byServer) = fault switch
        {
            "authentication" => (RefusalReason.AuthenticationFailed, string.Empty, true),
            "server identity" => (RefusalReason.ServerIdentityRejected, "*", false),
            "encryption" => (RefusalReason.EncryptionMismatch, string.Empty, true),
            "module missing on the server" => (RefusalReason.ModuleMissing, "example.extra", true),
            "module missing on the client" => (RefusalReason.ModuleMissing, "example.extra", true),
            "module version" => (RefusalReason.ModuleVersionMismatch, NetworkHarness.GameId, true),
            "table entry" => (RefusalReason.TableMismatch, "example.items", false),
            _ => (RefusalReason.TableMismatch, "example.items", false),
        };

        var server = new NetworkHarness(Side.Server)
        {
            Setup = p =>
            {
                if (fault == "authentication")
                {
                    p.Network.Players.SetAuthenticator(p.Context, new Authenticator((_, _) => AuthenticationResult.Refuse("The token expired.")));
                }

                if (fault.StartsWith("table", StringComparison.Ordinal))
                {
                    p.Network.SessionTables.Register(p.Context, "example.items", () => ["item:example.pick", "item:example.axe"]);
                }
            },
        };
        var client = new NetworkHarness(Side.Client)
        {
            Setup = p =>
            {
                if (fault == "server identity")
                {
                    p.Network.Players.SetServerIdentityVerifier(p.Context, new Verifier(false));
                }

                if (fault == "table entry")
                {
                    p.Network.SessionTables.Register(p.Context, "example.items", () => ["item:example.pick"]);
                }
            },
        };
        switch (fault)
        {
            case "encryption":
                client.Setting(NetworkSettings.Encryption, "false");
                break;
            case "module missing on the server":
                client.ExtraModules.Add(("example.extra", F.Side.Both));
                break;
            case "module missing on the client":
                server.ExtraModules.Add(("example.extra", F.Side.Both));
                break;
            case "module version":
                client.GameVersion = "1.1.0";
                break;
        }

        using var pair = new Pair(server.Start(), client.Start());
        client.Network.Connect(server.Network.Listen(INetworkTransports.UdpName, "127.0.0.1:0"));
        NetworkConnection atClient = client.Network.Connections[0];
        NetworkConnection? atServer = null;
        pair.PumpUntil(() =>
        {
            atServer ??= server.Network.Connections.FirstOrDefault();
            return atClient.State == ConnectionState.Disconnected && atServer?.State == ConnectionState.Disconnected;
        });

        Assert.Equal(DisconnectReason.Refused, atClient.DisconnectReason);
        Assert.Equal(DisconnectReason.Refused, atServer!.DisconnectReason);
        Assert.Equal(reason, atClient.Refusal!.Reason);
        Assert.Equal(reason, atServer.Refusal!.Reason);
        Assert.Equal(byServer, atClient.Refusal.ByPeer);
        Assert.Equal(!byServer, atServer.Refusal.ByPeer);
        if (subject != "*")
        {
            Assert.Equal(subject, atClient.Refusal.Subject);
        }

        if (fault == "authentication")
        {
            Assert.Equal("The token expired.", atClient.Refusal.Message);
        }

        Assert.Empty(server.Network.Players.Players);
        Assert.Empty(client.Network.Players.Players);
    }

    [Fact]
    public void Refuses_a_step_that_takes_too_long()
    {
        var never = new TaskCompletionSource<AuthenticationResult>();
        using Pair pair = Start(
            server: p => p.Network.Players.SetAuthenticator(p.Context, new Authenticator(never.Task)),
            configure: h => h.Setting(NetworkSettings.HandshakeTimeout, "1000"));
        NetworkConnection atClient = pair.Client.Network.Connections[0];
        pair.PumpUntil(() => atClient.State == ConnectionState.Disconnected);

        Assert.Equal(RefusalReason.Timeout, atClient.Refusal!.Reason);
        Assert.Equal(nameof(HandshakeStep.Authentication), atClient.Refusal.Subject);
    }

    [Fact]
    public void Charges_a_failing_module_and_refuses_the_connection()
    {
        using Pair pair = Start(
            server: p => p.Network.Players.SetAuthenticator(p.Context, new Authenticator((_, _) => throw new InvalidOperationException("The account service is down."))),
            configure: h => h.GamePolicy = F.Policy.Log);
        NetworkConnection atClient = pair.Client.Network.Connections[0];
        pair.PumpUntil(() => atClient.State == ConnectionState.Disconnected);

        Assert.Equal(RefusalReason.HookFailed, atClient.Refusal!.Reason);
        Assert.Equal(NetworkHarness.GameId, atClient.Refusal.Subject);
        Assert.Contains(pair.Server.Log.Entries, e => e.Level == LogLevel.Error && e.Exception?.Message == "The account service is down.");
    }

    [Fact]
    public void Authenticates_asynchronously_on_the_loop_thread()
    {
        var pending = new TaskCompletionSource<AuthenticationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        using Pair pair = Start(server: p => p.Network.Players.SetAuthenticator(p.Context, new Authenticator(pending.Task)));

        // The transport connects on a thread of its own: the state is waited for, then must not change.
        pair.PumpUntil(() => pair.Client.Network.Connections[0].State == ConnectionState.Handshaking);
        for (int i = 0; i < 10; i++)
        {
            pair.Frame();
        }

        Assert.Equal(ConnectionState.Handshaking, pair.Client.Network.Connections[0].State);
        var account = new Guid("6ba7b810-9dad-11d1-80b4-00c04fd430c8");
        pending.SetResult(AuthenticationResult.Accept(new PlayerIdentity(account, "Grace")));
        pair.PumpUntil(() => pair.Client.Network.Connections[0].State == ConnectionState.Connected);
        Assert.Equal(account, pair.ServerConnection.Player!.Identity.Uuid);
    }

    [Fact]
    public void Accepts_a_server_whose_identity_the_module_trusts()
    {
        ServerIdentity? seen = null;
        using Pair pair = Pair.Udp(client: p => p.Network.Players.SetServerIdentityVerifier(p.Context, new Verifier(true, i => seen = i)));

        Assert.Equal(pair.Server.Service.IdentityFingerprint, seen!.Fingerprint);
        Assert.DoesNotContain(pair.Client.Log.Entries, e => e.Message.Contains("No module verifies", StringComparison.Ordinal));
    }

    [Fact]
    public void Runs_without_encryption_when_the_distribution_disables_it()
    {
        using Pair pair = Pair.Udp(encrypt: false);

        Assert.False(pair.ClientConnection!.IsEncrypted);
        Assert.Null(pair.ClientConnection.ServerIdentity);
        Assert.Contains(pair.Server.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("Encryption is disabled", StringComparison.Ordinal));
    }

    [Fact]
    public void Replaces_the_previous_connection_of_the_same_player()
    {
        using Pair pair = Pair.Udp();
        NetworkConnection first = pair.ServerConnection;
        using var again = new NetworkHarness(Side.Client).Start();
        again.Network.Connect(pair.Address);
        pair.PumpUntil(() =>
        {
            again.Frame();
            return again.Network.Connections[0].State == ConnectionState.Connected && pair.ClientConnection is null;
        });

        Assert.Equal(DisconnectReason.Replaced, first.DisconnectReason);
        Assert.Single(pair.Server.Network.Players.Players);
        Assert.NotSame(first, pair.Server.Network.Players.Players[0].Connection);
    }

    [Fact]
    public void Replaces_by_uuid_whatever_the_name()
    {
        var account = new Guid("2c5ea4c0-4067-11e9-8bad-9b1deb4d3b7d");
        string name = "Ada";
        using Pair pair = Pair.Udp(server: p => p.Network.Players.SetAuthenticator(p.Context, new Authenticator((_, _) => AuthenticationResult.Accept(new PlayerIdentity(account, name)))));
        NetworkConnection first = pair.ServerConnection;

        // The account was renamed between the two connections: still the same player.
        name = "Ada Lovelace";
        using var again = new NetworkHarness(Side.Client).Start();
        again.Network.Connect(pair.Address);
        pair.PumpUntil(() =>
        {
            again.Frame();
            return again.Network.Connections[0].State == ConnectionState.Connected && pair.ClientConnection is null;
        });

        Assert.Equal(DisconnectReason.Replaced, first.DisconnectReason);
        NetworkPlayer player = Assert.Single(pair.Server.Network.Players.Players);
        Assert.Equal("Ada Lovelace", player.Identity.Name);
    }

    [Fact]
    public void Keeps_players_of_different_names_apart_offline()
    {
        using Pair pair = Pair.Udp(configureClient: c => c.Setting(NetworkSettings.PlayerName, "Ada"));
        using var other = new NetworkHarness(Side.Client).Setting(NetworkSettings.PlayerName, "ada").Start();
        other.Network.Connect(pair.Address);
        pair.PumpUntil(() =>
        {
            other.Frame();
            return pair.Server.Network.Players.Players.Count == 2;
        });

        Assert.Equal(ConnectionState.Connected, pair.ClientConnection!.State);
        Assert.Equal(
            [OfflineIdentity.DeriveUuid("Ada"), OfflineIdentity.DeriveUuid("ada")],
            pair.Server.Network.Players.Players.Select(p => p.Identity.Uuid));
    }

    [Theory]
    [InlineData(" Ada")]
    [InlineData("Ada ")]
    [InlineData("A\tda")]
    [InlineData("A\u0000da")]
    [InlineData("an-overly-long-player-name-that-goes-past-the-limit-of-64-characters")]
    public void Refuses_an_invalid_name_offline(string name)
    {
        var server = new NetworkHarness(Side.Server);
        var client = new NetworkHarness(Side.Client).Setting(NetworkSettings.PlayerName, name);
        using var pair = new Pair(server.Start(), client.Start());
        client.Network.Connect(server.Network.Listen(INetworkTransports.UdpName, "127.0.0.1:0"));
        NetworkConnection atClient = client.Network.Connections[0];
        pair.PumpUntil(() => atClient.State == ConnectionState.Disconnected);

        Assert.Equal(DisconnectReason.Refused, atClient.DisconnectReason);
        Assert.Equal(RefusalReason.AuthenticationFailed, atClient.Refusal!.Reason);
        Assert.True(atClient.Refusal.ByPeer);
        Assert.Contains("player name", atClient.Refusal.Message, StringComparison.Ordinal);
        Assert.Empty(server.Network.Players.Players);
    }

    [Fact]
    public void Rejects_a_replayed_or_altered_packet()
    {
        var hub = new LinkHub();
        var accepted = new List<int>();
        LinkTransport? link = null;
        using Pair pair = LinkPair(hub, server: p => p.Network.Subscribe(p.Context, p.Protocol.Bulk, (NetworkConnection _, in Chat m) => accepted.Add(m.Number)), onClientLink: l => link = l);

        link!.Capture = true;
        pair.Client.Network.Send(pair.ClientConnection!, pair.Client.Probe.Protocol.Bulk, new Chat { Number = 5 });
        pair.Frame();
        Assert.Equal([5], accepted);
        (NetworkChannel channel, byte[] packet) = link.Captured.Single(c => c.Channel == NetworkChannel.Messages);

        link.SendRaw(pair.ClientConnection!.Peer, channel, packet);
        byte[] altered = (byte[])packet.Clone();
        altered[0] ^= 0x80; // a counter never seen: not a replay, but the packet no longer decrypts
        link.SendRaw(pair.ClientConnection.Peer, channel, altered);
        pair.Frame();

        Assert.Equal([5], accepted);
        ChannelStatistics statistics = pair.ServerConnection.GetChannelStatistics(channel);
        Assert.Equal(1, statistics.PacketsReplayed);
        Assert.Equal(1, statistics.PacketsForged);
        Assert.Equal(1, pair.ServerConnection.RejectedMessages);
        Assert.Equal(ConnectionState.Connected, pair.ServerConnection.State);
    }

    [Fact]
    public void Rejects_messages_of_modules_before_the_end_of_the_handshake()
    {
        var hub = new LinkHub();
        var accepted = new List<int>();
        using var server = new NetworkHarness(Side.Server)
        {
            Setup = p =>
            {
                p.Context.Resolve<INetworkTransports>().Register(p.Context, new LinkTransport(hub));
                p.Network.Subscribe(p.Context, p.Protocol.Bulk, (NetworkConnection _, in Chat m) => accepted.Add(m.Number));
            },
        }.Setting(NetworkSettings.Encryption, "false").Start();
        server.Network.Listen("link", "server");
        using var raw = new RawPeer(hub, "server");
        server.Frame();

        raw.Send(NetworkChannel.Messages, MessageType.Hash("example.bulk"), [2, 0, 0]);
        server.Frame();

        Assert.Empty(accepted);
        Assert.Equal(1, server.Network.Connections[0].RejectedMessages);
        Assert.Equal(ConnectionState.Handshaking, server.Network.Connections[0].State);
    }

    [Theory]
    [InlineData("version")]
    [InlineData("garbage")]
    [InlineData("wrong step")]
    public void Refuses_a_client_that_does_not_follow_the_handshake(string fault)
    {
        var hub = new LinkHub();
        using var server = new NetworkHarness(Side.Server)
        {
            Setup = p => p.Context.Resolve<INetworkTransports>().Register(p.Context, new LinkTransport(hub)),
        }.Setting(NetworkSettings.Encryption, "false").Start();
        server.Network.Listen("link", "server");
        using var raw = new RawPeer(hub, "server");
        server.Frame();

        (uint id, byte[] payload) = fault switch
        {
            "version" => (Handshake.Hello, Patch(Handshake.WriteHello(false, [], []), 0, Handshake.ProtocolVersion + 1)),
            "garbage" => (Handshake.Hello, [0xFF]),
            _ => (Handshake.TablesDone, Handshake.WriteTablesDone(0)),
        };
        raw.Send(NetworkChannel.Messages, id, payload);
        server.Frame();
        raw.Poll();

        (uint refusedId, byte[] refusal) = raw.Records.Single();
        Assert.Equal(Handshake.Refused, refusedId);
        Assert.True(Handshake.ReadRefused(refusal, out RefusalReason reason, out _, out _));
        Assert.Equal(fault == "version" ? RefusalReason.ProtocolMismatch : RefusalReason.Malformed, reason);
    }

    [Fact]
    public void Names_the_resource_whose_content_differs()
    {
        var hub = new LinkHub();
        using var server = new NetworkHarness(Side.Server)
        {
            Setup = p => p.Context.Resolve<INetworkTransports>().Register(p.Context, new LinkTransport(hub)),
        }.Setting(NetworkSettings.Encryption, "false").Start();
        server.Network.Listen("link", "server");
        using var raw = new RawPeer(hub, "server");
        server.Frame();

        // A client whose game module defines a resource the server does not have: its fingerprint differs.
        List<ModuleFingerprint> modules = Compatibility.Describe(server.Probe.Context);
        int game = modules.FindIndex(m => m.Id == NetworkHarness.GameId);
        modules[game] = modules[game] with { Content = new byte[32] };
        raw.Send(NetworkChannel.Messages, Handshake.Hello, Handshake.WriteHello(false, [], []));
        raw.Send(NetworkChannel.Messages, Handshake.Authenticate, Handshake.WriteAuthenticate("Raw", []));
        raw.Send(NetworkChannel.Messages, Handshake.Manifest, Handshake.WriteManifest(modules));
        server.Frame();
        raw.Poll();
        Assert.Contains(raw.Records, r => r.Id == Handshake.ContentQuery);

        raw.Send(NetworkChannel.Messages, Handshake.ContentList, Handshake.WriteContentList(NetworkHarness.GameId, [new ResourceFingerprint("thing:example.extra", 1)])[0]);
        server.Frame();
        raw.Poll();

        (_, byte[] refusal) = raw.Records.Single(r => r.Id == Handshake.Refused);
        Assert.True(Handshake.ReadRefused(refusal, out RefusalReason reason, out string subject, out string message));
        Assert.Equal(RefusalReason.ContentMismatch, reason);
        Assert.Equal("thing:example.extra", subject);
        Assert.Contains("on the client but not on the server", message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_packet_larger_than_the_protocol_allows()
    {
        var hub = new LinkHub();
        using var server = new NetworkHarness(Side.Server)
        {
            Setup = p => p.Context.Resolve<INetworkTransports>().Register(p.Context, new LinkTransport(hub)),
        }.Start();
        server.Network.Listen("link", "server");
        using var raw = new RawPeer(hub, "server");
        server.Frame();

        raw.SendRaw(NetworkChannel.Messages, new byte[NetworkService.MaxReceivedPacketSize + 1]);
        server.Frame();

        Assert.Equal(1, server.Network.Connections[0].RejectedMessages);
        Assert.Equal(ConnectionState.Handshaking, server.Network.Connections[0].State);
    }

    [Fact]
    public void Starts_the_session_of_the_client_once_connected()
    {
        using Pair pair = Start();
        WorldSession session = pair.Client.Probe.Sessions.Start();
        pair.PumpUntil(() => session.State == SessionState.Active);

        Assert.Equal(ConnectionState.Connected, pair.Client.Network.Connections[0].State);
        Assert.Equal(["network.connection", "network.tables"], session.Loading.Tasks.Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.All(session.Loading.Tasks, t => Assert.Equal(LoadingTaskState.Completed, t.State));
    }

    [Fact]
    public void Fails_the_session_of_the_client_with_the_refusal()
    {
        using Pair pair = Start(server: p => p.Network.Players.SetAuthenticator(p.Context, new Authenticator((_, _) => AuthenticationResult.Refuse("Banned."))));
        WorldSession session = pair.Client.Probe.Sessions.Start();
        pair.PumpUntil(() => session.State == SessionState.Ended);

        Assert.Equal(SessionEndReason.Failed, session.EndReason);
        Assert.Contains("Banned.", session.Failure!.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Ends_the_session_of_the_client_when_the_connection_is_lost()
    {
        using Pair pair = Start();
        WorldSession session = pair.Client.Probe.Sessions.Start();
        pair.PumpUntil(() => session.State == SessionState.Active);
        NetworkConnection atClient = pair.Client.Network.Connections[0];

        pair.Server.Network.Disconnect(pair.ServerConnection);
        pair.PumpUntil(() => session.State == SessionState.Ended);
        Assert.Equal(SessionEndReason.Requested, session.EndReason);
        Assert.Equal(DisconnectReason.ClosedByPeer, atClient.DisconnectReason);
    }

    [Fact]
    public void Leaves_a_session_without_connection_alone()
    {
        using var client = new NetworkHarness(Side.Client).Start();
        WorldSession session = client.Probe.Sessions.Start();
        client.Frame();

        Assert.Equal(SessionState.Active, session.State);
        Assert.Empty(session.Loading.Tasks);
    }

    [Fact]
    public void Closes_every_connection_when_the_world_of_the_server_ends()
    {
        using Pair pair = Pair.Udp();
        NetworkConnection connection = pair.ServerConnection;
        pair.Server.Probe.Sessions.End();
        pair.PumpUntil(() => connection.State == ConnectionState.Disconnected && pair.ClientConnection is null);

        Assert.Equal(DisconnectReason.Closed, connection.DisconnectReason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Tells_the_bus_when_a_player_leaves(bool timeout)
    {
        var events = new List<PlayerDisconnected>();
        using Pair pair = Pair.Udp(
            server: p => p.Context.Resolve<IEventBus>().Subscribe(p.Context, (ref PlayerDisconnected e) => events.Add(e)),
            configure: h =>
            {
                h.WithEvents = true;
                h.Setting(NetworkSettings.Timeout, "1000");
            },
            configureClient: h =>
            {
                // Both sides run the same modules, or the handshake refuses the client.
                h.WithEvents = true;
                h.Setting(NetworkSettings.Timeout, "1000");
            });
        int id = pair.ServerConnection.Id;
        if (timeout)
        {
            ((UdpTransport)pair.Client.Service.GetTransport(INetworkTransports.UdpName)).Abort();
            pair.PumpUntil(() => events.Count == 1);
        }
        else
        {
            pair.Client.Network.Disconnect(pair.ClientConnection!);
            pair.PumpUntil(() => events.Count == 1);
        }

        Assert.Equal(new PlayerDisconnected(new PlayerIdentity(OfflineIdentity.DeriveUuid("Player"), "Player"), id, timeout ? DisconnectReason.Timeout : DisconnectReason.ClosedByPeer), events[0]);
        Assert.Empty(pair.Server.Network.Players.Players);
    }

    private static byte[] Patch(byte[] bytes, int index, byte value)
    {
        bytes[index] = value;
        return bytes;
    }

    /// <summary>Starts a server and a client over UDP, the client connecting but not yet connected.</summary>
    private static Pair Start(Action<Probe>? server = null, Action<Probe>? client = null, Action<NetworkHarness>? configure = null)
    {
        var pair = new Pair(new NetworkHarness(Side.Server) { Setup = server }, new NetworkHarness(Side.Client) { Setup = client });
        configure?.Invoke(pair.Server);
        pair.Server.Start();
        pair.Client.Start();
        pair.Client.Network.Connect(pair.Server.Network.Listen(INetworkTransports.UdpName, "127.0.0.1:0"));
        return pair;
    }

    private static Pair LinkPair(LinkHub hub, Action<Probe>? server = null, Action<LinkTransport>? onClientLink = null)
    {
        var pair = new Pair(
            new NetworkHarness(Side.Server)
            {
                Setup = p =>
                {
                    p.Context.Resolve<INetworkTransports>().Register(p.Context, new LinkTransport(hub));
                    server?.Invoke(p);
                },
            },
            new NetworkHarness(Side.Client)
            {
                Setup = p =>
                {
                    var link = new LinkTransport(hub);
                    p.Context.Resolve<INetworkTransports>().Register(p.Context, link);
                    onClientLink?.Invoke(link);
                },
            });
        pair.Server.Start();
        pair.Client.Start();
        pair.Server.Network.Listen("link", "server");
        pair.Client.Network.Connect("server", "link");
        for (int i = 0; i < 10 && pair.ClientConnection?.State != ConnectionState.Connected; i++)
        {
            pair.Frame();
        }

        Assert.Equal(ConnectionState.Connected, pair.ClientConnection!.State);
        return pair;
    }

    private sealed class Authenticator : IPlayerAuthenticator
    {
        private readonly Func<string, byte[], AuthenticationResult>? _decide;
        private readonly Task<AuthenticationResult>? _task;

        public Authenticator(Func<string, byte[], AuthenticationResult> decide) => _decide = decide;

        public Authenticator(Task<AuthenticationResult> task) => _task = task;

        public ValueTask<AuthenticationResult> AuthenticateAsync(NetworkConnection connection, string playerName, ReadOnlyMemory<byte> credentials, CancellationToken cancellation) =>
            _task is not null ? new ValueTask<AuthenticationResult>(_task) : ValueTask.FromResult(_decide!(playerName, credentials.ToArray()));
    }

    private sealed class Credentials(byte[] value) : ICredentialsProvider
    {
        public ValueTask<ReadOnlyMemory<byte>> GetCredentialsAsync(NetworkConnection connection, CancellationToken cancellation) => ValueTask.FromResult<ReadOnlyMemory<byte>>(value);
    }

    private sealed class Verifier(bool accept, Action<ServerIdentity>? seen = null) : IServerIdentityVerifier
    {
        public ValueTask<bool> VerifyAsync(NetworkConnection connection, ServerIdentity identity, CancellationToken cancellation)
        {
            seen?.Invoke(identity);
            return ValueTask.FromResult(accept);
        }
    }

    private sealed class Step(Action called, Task<PlayerEntryPreparation> answer) : IPlayerEntryStep
    {
        public Step(Action called, PlayerEntryPreparation answer)
            : this(called, Task.FromResult(answer))
        {
        }

        public ValueTask<PlayerEntryPreparation> PrepareAsync(NetworkConnection connection, PlayerIdentity player, CancellationToken cancellation)
        {
            called();
            return new ValueTask<PlayerEntryPreparation>(answer);
        }
    }

    private sealed class Entry(WorldEntry entry) : IWorldEntryProvider
    {
        public ValueTask<WorldEntry> GetEntryAsync(NetworkConnection connection, PlayerIdentity player, CancellationToken cancellation) => ValueTask.FromResult(entry);
    }

    /// <summary>A client with no engine: it sends the records a test writes, and keeps those it receives.</summary>
    private sealed class RawPeer : ITransportEvents, IDisposable
    {
        private readonly LinkTransport _transport;
        private readonly int _peer;

        public RawPeer(LinkHub hub, string address)
        {
            _transport = new LinkTransport(hub, "raw");
            _peer = _transport.Connect(address, new TransportOptions(1, TimeSpan.FromSeconds(10)));
            Poll();
        }

        public List<(uint Id, byte[] Payload)> Records { get; } = [];

        public void Send(NetworkChannel channel, uint id, byte[] payload)
        {
            byte[] packet = new byte[Outbox.RecordSize(payload.Length)];
            var outbox = new Outbox();
            outbox.Append(id, payload, packet.Length);
            _transport.SendRaw(_peer, channel, outbox.GetPacket(0).ToArray());
        }

        public void SendRaw(NetworkChannel channel, byte[] packet) => _transport.SendRaw(_peer, channel, packet);

        public void Poll() => _transport.Poll(this);

        public void OnConnected(int peer, string remoteAddress)
        {
        }

        public void OnDisconnected(int peer, DisconnectReason reason)
        {
        }

        public void OnReceived(int peer, NetworkChannel channel, ReadOnlySpan<byte> payload)
        {
            var reader = new PacketReader(payload);
            while (!reader.AtEnd && reader.TryRead(out uint id, out ReadOnlySpan<byte> record))
            {
                Records.Add((id, record.ToArray()));
            }
        }

        public void Dispose() => _transport.Dispose();
    }
}
