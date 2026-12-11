// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Network.Tests.Samples;
using Nobara.Network.Tests.Support;

namespace Nobara.Network.Tests;

public sealed class SampleTests
{
    private static HarvesterState State() => new()
    {
        Position = WorldPosition.FromBlocks(1_000_000_000.5, 70.25, -42.75),
        Heading = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.8f),
        Speed = 4.2f,
        Crop = Crop.Barley,
        Grain = 640,
        Unloading = true,
        ReelAngle = 1.5f,
    };

    [Fact]
    public void The_harvester_of_the_guide_reads_back()
    {
        HarvesterState state = State();
        HarvesterState received = HarvesterSample.WriteAndRead(new NetworkBufferPool(), state);

        Assert.Equal(state.Position, received.Position);
        Assert.InRange(MathF.Abs(received.Speed - state.Speed), 0f, 0.026f);
        Assert.Equal(Crop.Barley, received.Crop);
        Assert.Equal(640, received.Grain);
        Assert.True(received.Unloading);
        Assert.Equal(0f, received.ReelAngle);
    }

    [Fact]
    public void The_harvester_of_the_guide_sends_its_changes()
    {
        HarvesterState acknowledged = State();
        HarvesterState current = acknowledged;
        current.Grain = 700;

        HarvesterState received = HarvesterSample.SendChanges(new NetworkBufferPool(), acknowledged, current);

        Assert.Equal(700, received.Grain);
        Assert.Equal(acknowledged.Position, received.Position);
        Assert.Equal(1.5f, received.ReelAngle);
    }

    [Fact]
    public void The_market_of_the_guide_tells_every_farmer_the_new_price()
    {
        Market? atServer = null;
        Market? atClient = null;
        using Pair pair = Pair.Udp(server: p => atServer = new Market(p.Context), client: p => atClient = new Market(p.Context));

        Assert.True(atClient!.Sell(Crop.Barley, 500));
        pair.PumpUntil(() => atClient.Prices[(int)Crop.Barley] != 3f);

        Assert.Equal(2.5f, atServer!.Prices[(int)Crop.Barley], 0.001f);
        Assert.Equal(2.5f, atClient.Prices[(int)Crop.Barley], 0.006f);
    }

    [Fact]
    public void The_market_of_the_guide_turns_away_a_flood_of_requests()
    {
        Market? atClient = null;
        using Pair pair = Pair.Udp(server: p => _ = new Market(p.Context), client: p => atClient = new Market(p.Context));

        for (int i = 0; i < 10; i++)
        {
            atClient!.Sell(Crop.Wheat, 1);
        }

        pair.Frame();
        pair.PumpUntil(() => pair.ServerConnection.RejectedMessages >= 5);

        // The burst of 5 passes; the next requests find the bucket empty.
        Assert.Equal(5, pair.ServerConnection.RejectedMessages);
        Assert.Equal(5, pair.ServerConnection.GetChannelStatistics(NetworkChannel.Messages).MessagesReceived);
    }

    [Fact]
    public void The_silo_of_the_guide_shows_its_stock_and_checks_each_withdrawal()
    {
        Silo? atServer = null;
        Silo? atClient = null;
        using Pair pair = Pair.Udp(server: p => atServer = new Silo(p.Context), client: p => atClient = new Silo(p.Context));
        pair.PumpUntil(() => pair.Server.Network.Objects.Count == 1);

        atServer!.Store(Crop.Wheat, 200);
        atServer.Open(pair.ServerConnection);
        atServer.Store(Crop.Corn, 50);
        pair.PumpUntil(() => atClient!.Stock[(int)Crop.Corn] == 50);
        Assert.Equal(200, atClient!.Stock[(int)Crop.Wheat]);

        Assert.NotEqual(0u, atClient.Take(Crop.Wheat, 120));
        Assert.NotEqual(0u, atClient.Take(Crop.Wheat, 120));
        pair.PumpUntil(() => atClient.Answers.Count == 2);

        // The second withdrawal finds 80 left: refused, and the stock stays.
        Assert.Equal([true, false], atClient.Answers);
        Assert.Equal(80, atClient.Stock[(int)Crop.Wheat]);
        Assert.Equal(80, atServer.Stock[(int)Crop.Wheat]);

        atServer.Close(pair.ServerConnection);
        pair.PumpUntil(() => pair.Client.Network.Objects.Count == 0);
        Assert.Equal(0u, atClient.Take(Crop.Wheat, 1));
    }

    [Fact]
    public void A_fuller_tank_takes_the_bits_the_guide_announces()
    {
        HarvesterState acknowledged = State();
        HarvesterState current = acknowledged;
        current.Grain = 700;

        var writer = new BitWriter(stackalloc byte[64]);
        NetSerializer.WriteDelta(ref writer, acknowledged, current);

        Assert.Equal(6 + 10, writer.BitPosition);
    }

    [Fact]
    public void The_cooperative_of_the_guide_lets_an_invited_farmer_in_at_the_farm()
    {
        var known = new List<string>();
        var ada = new PlayerIdentity(new Guid("6f0d2c1e-4a7b-4c3d-9e8f-0a1b2c3d4e5f"), "Ada");
        var invitations = new Dictionary<string, PlayerIdentity> { ["oak-17"] = ada };
        using Pair pair = Pair.Udp(server: p => Cooperative.PlugServer(p.Context, invitations), client: p => Cooperative.PlugClient(p.Context, "oak-17", known));

        NetworkPlayer player = pair.ServerConnection.Player!;
        Assert.Equal(ada, player.Identity);
        Assert.Equal("Ada", player.Identity.Name);
        Assert.Equal(new WorldPosition(0, 2, 0, new Vector3(8.5f, 1f, 8.5f)), pair.ClientConnection!.Player!.Entry.Position);
        Assert.Equal([pair.ClientConnection.RemoteAddress + " " + pair.ClientConnection.ServerIdentity!.Fingerprint], known);
    }

    [Fact]
    public void The_cooperative_of_the_guide_refuses_an_unknown_invitation()
    {
        var pair = new Pair(
            new NetworkHarness(Side.Server) { Setup = p => Cooperative.PlugServer(p.Context, new Dictionary<string, PlayerIdentity>()) },
            new NetworkHarness(Side.Client) { Setup = p => Cooperative.PlugClient(p.Context, "birch-3", new List<string>()) });
        using (pair)
        {
            pair.Server.Start();
            pair.Client.Start();
            NetworkConnection connection = pair.Client.Network.Connect(pair.Server.Network.Listen(INetworkTransports.UdpName, "127.0.0.1:0"));
            pair.PumpUntil(() => connection.State == ConnectionState.Disconnected);

            Assert.Equal(RefusalReason.AuthenticationFailed, connection.Refusal!.Reason);
            Assert.Equal("This invitation is unknown to the cooperative.", connection.Refusal.Message);
        }
    }

    [Fact]
    public void The_cooperative_of_the_guide_refuses_another_key_for_a_known_server()
    {
        var known = new List<string> { "127.0.0.1:1 0000" };
        var verifier = new KnownServers(known);
        var pair = new Pair(new NetworkHarness(Side.Server), new NetworkHarness(Side.Client) { Setup = p => p.Network.Players.SetServerIdentityVerifier(p.Context, verifier) });
        using (pair)
        {
            pair.Server.Start();
            pair.Client.Start();
            string address = pair.Server.Network.Listen(INetworkTransports.UdpName, "127.0.0.1:0");
            NetworkConnection connection = pair.Client.Network.Connect(address);
            known[0] = connection.RemoteAddress + " 0000";
            pair.PumpUntil(() => connection.State == ConnectionState.Disconnected);

            Assert.Equal(RefusalReason.ServerIdentityRejected, connection.Refusal!.Reason);
        }
    }

    [Fact]
    public void The_valley_of_the_guide_plays_solo_opens_to_others_and_returns_to_the_menu()
    {
        ValleyFlow? flow = null;
        using NetworkHarness client = Valley(p => flow = ValleyStates.Register(p.Context), h => h.Setting(NetworkSettings.Address, "127.0.0.1").Setting(NetworkSettings.Port, NetworkHarness.FreeUdpPort()));
        flow!.States.Replace(ValleyStates.Menu);
        Run(client, () => flow.States.Active == ValleyStates.Menu);

        flow.States.Replace(ValleyStates.SoloLoading);
        Run(client, () => flow.States.Active is ValleyStates.Game or ValleyStates.Disconnected);
        Assert.Equal(ValleyStates.Game, flow.States.Active);

        flow.Game!.OpenToOthers();
        Run(client, () => flow.Opening!.State != NetworkOpeningState.Pending);
        Assert.Equal(NetworkOpeningState.Opened, flow.Opening!.State);

        flow.Game.ReturnToMenu();
        Run(client, () => flow.States.Active == ValleyStates.Menu && flow.Server.State == IntegratedServerState.None);

        // A second game, as from the menu again.
        flow.States.Replace(ValleyStates.SoloLoading);
        Run(client, () => flow.States.Active == ValleyStates.Game);
        flow.Game!.ReturnToMenu();
        Run(client, () => flow.Server.State == IntegratedServerState.None);
    }

    [Fact]
    public void The_valley_of_the_guide_shows_why_a_server_refused_to_be_joined()
    {
        using NetworkHarness server = new NetworkHarness(Side.Server) { WithMemoryTransport = true, WithGameTime = true, GameVersion = "2.0.0" }.Start();
        string address = server.Network.Listen(INetworkTransports.UdpName, "127.0.0.1:0");
        ValleyFlow? flow = null;
        using NetworkHarness client = Valley(p => flow = ValleyStates.Register(p.Context));

        flow!.JoinAddress = address;
        flow.States.Replace(ValleyStates.JoinLoading);
        Run(client, () => flow.States.Active == ValleyStates.Disconnected, server);

        Assert.Contains("refused", flow.LastReason, StringComparison.Ordinal);
        Assert.Equal(IntegratedServerState.None, flow.Server.State);
    }

    private static NetworkHarness Valley(Action<Probe> setupClient, Action<NetworkHarness>? configure = null)
    {
        var harness = new NetworkHarness(Side.Client)
        {
            WithMemoryTransport = true,
            WithGameTime = true,
            RealTime = true,
            Setup = p =>
            {
                if (p.Context.Side == Side.Client)
                {
                    setupClient(p);
                }
                else
                {
                    ValleyStates.RegisterServer(p.Context);
                }
            },
        };
        harness.ClientStates.AddRange(ValleyStates.All);
        harness.ServerState = ValleyStates.Server;
        configure?.Invoke(harness);
        return harness.Start();
    }

    private static void Run(NetworkHarness client, Func<bool> condition, NetworkHarness? other = null)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), "The valley did not reach the expected state.");
            client.Frame();
            other?.Frame();
            Thread.Sleep(1);
        }
    }

    [Fact]
    public void The_picker_of_the_guide_walks_its_row_back_and_forth_and_picks_at_each_end()
    {
        var script = new PickerScript(rowLength: 90);
        var even = new NetworkBot(0, "bot-0001");
        var odd = new NetworkBot(1, "bot-0002");

        Assert.Equal(1, script.Next(even, 1).WalkX);
        Assert.Equal(-1, script.Next(even, 91).WalkX);
        Assert.Equal(-1, script.Next(odd, 1).WalkX);
        Assert.True(script.Next(even, 180).Pick);
        Assert.False(script.Next(even, 181).Pick);
    }

    [Fact]
    public void The_bots_of_the_guide_start_under_their_names_and_report_as_json()
    {
        InputType<OrchardInput>? type = null;
        using NetworkHarness host = new NetworkHarness(Side.Client) { WithGameTime = true, Setup = p => type = p.Network.Inputs.Declare<OrchardInput>("example.orchard.input") }.Start();

        OrchardBots.Start(host.Network, type!, "127.0.0.1:" + NetworkHarness.FreeUdpPort());
        using var stream = new MemoryStream();
        OrchardBots.Report(host.Network, stream);

        Assert.Equal(200, host.Network.Bots.Bots.Count);
        Assert.Equal("bot-0150", host.Network.Bots.Bots[149].Name);
        Assert.Equal("visitor-0001", host.Network.Bots.Bots[150].Name);
        using var document = System.Text.Json.JsonDocument.Parse(stream.ToArray());
        Assert.Equal(200, document.RootElement.GetProperty("each").GetArrayLength());
        host.Network.Bots.StopAll();
    }
}
