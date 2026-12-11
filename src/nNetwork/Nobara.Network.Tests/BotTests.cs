// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Network.Tests.Support;
using Xunit.Abstractions;

namespace Nobara.Network.Tests;

/// <summary>
/// Bots: lightweight clients of one context, connected over UDP on the
/// loopback to a server that treats them as players.
/// </summary>
public sealed class BotTests(ITestOutputHelper output)
{
    [Fact]
    public void A_bot_enters_the_world_under_its_name_and_its_inputs_reach_the_server()
    {
        using var rig = new BotRig(dispersed: false);
        NetworkBot bot = Assert.Single(rig.StartBots(1));

        rig.PumpUntil(() => rig.InputsOfEveryBot(10));

        NetworkPlayer player = Assert.Single(rig.Server.Network.Players.Players);
        Assert.Equal("bot-0001", player.Identity.Name);
        Assert.Equal(OfflineIdentity.DeriveUuid("bot-0001"), player.Identity.Uuid);
        Assert.Equal(player.Identity, bot.Identity);
        Assert.True(bot.Connection!.IsEncrypted);

        // The server applied the inputs the script gave, at their tick.
        Assert.All(rig.Applied[player.Connection.Id], a => Assert.Equal(a.Tick, a.Value));

        // The context that hosts the bot is not connected, and its modules heard of nothing.
        Assert.Empty(rig.Host.Network.Connections);
        Assert.Empty(rig.Host.Network.Players.Players);
        Assert.Equal(NetworkRole.None, rig.Host.Network.Role);
        Assert.Equal(0, rig.HostConnectionChanges);
    }

    [Theory]
    [InlineData(10, true)]
    [InlineData(10, false)]
    [InlineData(200, true)]
    [InlineData(200, false)]
    public void Many_bots_connect_send_their_inputs_and_get_their_area_from_one_process(int count, bool dispersed)
    {
        using var rig = new BotRig(dispersed);
        long memoryBefore = GC.GetTotalMemory(forceFullCollection: true);
        var watch = Stopwatch.StartNew();
        IReadOnlyList<NetworkBot> bots = rig.StartBots(count);

        rig.PumpUntil(() => rig.Host.Network.Bots.ConnectedCount == count, 60_000);
        TimeSpan connected = watch.Elapsed;
        rig.PumpUntil(() => rig.InputsOfEveryBot(30), 60_000);

        // Every bot is a player of the server, with its area of interest.
        Assert.Equal(count, rig.Server.Network.Connections.Count);
        Assert.Equal(count, rig.Server.Network.Areas.Areas.Count);
        Assert.Equal(count, bots.Select(b => b.Identity!.Value.Uuid).Distinct().Count());
        foreach (InterestArea area in rig.Server.Network.Areas.Areas)
        {
            int sharing = rig.Server.Network.Areas.CountAreas(area.Dimension, AreaCell.Of(area.Position));
            Assert.Equal(dispersed ? 1 : count, sharing);
        }

        // Measure the steady state: a second of frames once every bot sends.
        TimeSpan cpuSteady = Process.GetCurrentProcess().TotalProcessorTime;
        var steady = Stopwatch.StartNew();
        rig.Frames(30);
        TimeSpan steadyCpu = Process.GetCurrentProcess().TotalProcessorTime - cpuSteady;
        long memoryAfter = GC.GetTotalMemory(forceFullCollection: true);
        BotMeasurements measurements = rig.Host.Network.Bots.Measure();
        Assert.Equal(count, measurements.Connected);
        Assert.All(measurements.Bots, b => Assert.True(b.Statistics.InputBytes > 0 && b.Statistics.InputsSent > 0, b.Name));
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{count} bots, dispersed: {dispersed}; connected in {connected.TotalSeconds:0.00} s"));
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"memory per bot, with its server connection: {(memoryAfter - memoryBefore) / count / 1024.0:0.0} KiB"));
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"CPU of the process per bot and per frame at steady state (server included): {steadyCpu.TotalMilliseconds / count / 30:0.000} ms; wall time of 30 frames {steady.Elapsed.TotalMilliseconds:0} ms"));
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"totals: received {measurements.Totals.BytesReceived} B, sent {measurements.Totals.BytesSent} B, mean RTT {measurements.Totals.RoundTrip.TotalMilliseconds:0.0} ms, max {measurements.MaxRoundTrip.TotalMilliseconds:0.0} ms"));
    }

    [Fact]
    public void A_stopped_bot_leaves_the_server_and_the_others_go_on()
    {
        using var rig = new BotRig(dispersed: true);
        IReadOnlyList<NetworkBot> bots = rig.StartBots(3);
        rig.PumpUntil(() => rig.InputsOfEveryBot(5));

        rig.Host.Network.Bots.Stop(bots[1]);
        rig.PumpUntil(() => rig.Server.Network.Connections.Count == 2);
        int before = rig.Applied.Values.Sum(a => a.Count);
        rig.Frames(10);

        Assert.False(bots[1].IsConnected);
        Assert.Equal(ConnectionState.Disconnected, bots[1].Connection!.State);
        Assert.Equal(2, rig.Host.Network.Bots.ConnectedCount);
        Assert.True(rig.Applied.Values.Sum(a => a.Count) > before);
        Assert.DoesNotContain(rig.Server.Network.Players.Players, p => p.Identity.Name == bots[1].Name);
        Assert.Equal(3, rig.Host.Network.Bots.Measure().Bots.Count);
    }

    [Fact]
    public void A_bot_allocates_nothing_per_tick_once_it_sends()
    {
        using var rig = new BotRig(dispersed: true);
        rig.StartBots(10);
        rig.PumpUntil(() => rig.InputsOfEveryBot(30));

        // The frames of the host only: the server runs in this thread too, and allocates for its own reasons.
        // Up to ten rounds of thirty frames: a round without a byte proves the steady state.
        long allocated = long.MaxValue;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            allocated = 0;
            for (int i = 0; i < 30; i++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                rig.Host.Frame();
                allocated += GC.GetAllocatedBytesForCurrentThread() - before;
                rig.Server.Frame();
            }
        }

        Assert.Equal(0, allocated);
    }

    [Fact]
    public void The_measurements_are_written_as_json()
    {
        using var rig = new BotRig(dispersed: true);
        rig.StartBots(2);
        rig.PumpUntil(() => rig.InputsOfEveryBot(5));

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            rig.Host.Network.Bots.Measure().WriteJson(writer);
        }

        using JsonDocument document = JsonDocument.Parse(stream.ToArray());
        JsonElement root = document.RootElement;
        Assert.Equal(2, root.GetProperty("bots").GetInt32());
        Assert.Equal(2, root.GetProperty("connected").GetInt32());
        Assert.True(root.GetProperty("totals").GetProperty("inputsSent").GetInt64() > 0);
        Assert.Equal("bot-0002", root.GetProperty("each")[1].GetProperty("name").GetString());
    }

    /// <summary>A server that applies the inputs of its players, and a client context that hosts bots.</summary>
    private sealed class BotRig : IDisposable
    {
        private readonly NetworkHarness _server;
        private readonly NetworkHarness _host;
        private readonly string _address;
        private InputType<TestInput>? _hostType;
        private int _expected;

        public BotRig(bool dispersed)
        {
            _server = new NetworkHarness(Side.Server) { WithGameTime = true, Setup = p => SetUpServer(p, dispersed) };
            _server.Setting(NetworkSettings.MaxConnections, "256");
            _host = new NetworkHarness(Side.Client) { WithGameTime = true, Setup = SetUpHost };
            try
            {
                _server.Start();
                _host.Start();
                _address = _server.Network.Listen(INetworkTransports.UdpName, "127.0.0.1:0");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public NetworkHarness Server => _server;

        public NetworkHarness Host => _host;

        /// <summary>Gets the inputs the server applied, by connection: its tick, and the value of the input.</summary>
        public Dictionary<int, List<(ulong Tick, ulong Value)>> Applied { get; } = [];

        /// <summary>Gets how many times the modules of the host heard a connection change.</summary>
        public int HostConnectionChanges { get; private set; }

        public IReadOnlyList<NetworkBot> StartBots(int count)
        {
            _expected += count;
            return _host.Network.Bots.Start(_hostType!, new TickScript(), new BotOptions { Address = _address, Count = count, StartsPerFrame = 20 });
        }

        /// <summary>Gets whether the server applied at least some inputs of every connected player.</summary>
        public bool InputsOfEveryBot(int inputs) =>
            _host.Network.Bots.ConnectedCount == _expected
            && _server.Network.Connections.Count == _expected
            && _server.Network.Connections.All(c => c.State == ConnectionState.Connected && Applied.TryGetValue(c.Id, out var applied) && applied.Count >= inputs);

        public void PumpUntil(Func<bool> condition, int timeoutMilliseconds = 20_000)
        {
            var watch = Stopwatch.StartNew();
            while (!condition())
            {
                if (watch.ElapsedMilliseconds > timeoutMilliseconds)
                {
                    throw new TimeoutException($"The condition did not hold in time: {_host.Network.Bots.ConnectedCount} bots connected, {_server.Network.Connections.Count} connections on the server.");
                }

                Frames(1);
                Thread.Sleep(1);
            }
        }

        public void Frames(int count)
        {
            for (int i = 0; i < count; i++)
            {
                _host.Frame();
                _server.Frame();
            }
        }

        public void Dispose()
        {
            _host.Dispose();
            _server.Dispose();
        }

        private void SetUpServer(Probe probe, bool dispersed)
        {
            InputType<TestInput> type = probe.Network.Inputs.Declare<TestInput>(InputTests.InputRig.InputName);
            probe.Context.Resolve<ITickSchedule>().AddSystem(probe.Context, "example.game.apply", TickStages.Intents, new ApplySystem(this, probe.Network, type));

            // Dispersed: each bot a thousand blocks from the others, by the number in its name; grouped: all at the origin.
            probe.Network.Players.SetWorldEntryProvider(probe.Context, new Entries(player =>
            {
                int number = dispersed ? int.Parse(player.Name.AsSpan(4), CultureInfo.InvariantCulture) : 0;
                return new WorldEntry(DimensionId.Default, WorldPosition.FromBlocks(number * 1000, 0, 0));
            }));
        }

        private void SetUpHost(Probe probe)
        {
            _hostType = probe.Network.Inputs.Declare<TestInput>(InputTests.InputRig.InputName);
            probe.Network.SubscribeConnections(probe.Context, _ => HostConnectionChanges++);
        }

        private sealed class ApplySystem(BotRig rig, INetwork network, InputType<TestInput> type) : ITickSystem
        {
            public void Run(in TickTime time)
            {
                foreach (NetworkConnection connection in network.Connections)
                {
                    if (network.Inputs.TryGet(type, connection, out TestInput input))
                    {
                        if (!rig.Applied.TryGetValue(connection.Id, out var applied))
                        {
                            rig.Applied[connection.Id] = applied = [];
                        }

                        applied.Add((time.Tick, input.Value));
                    }
                }
            }
        }

        private sealed class Entries(Func<PlayerIdentity, WorldEntry> entry) : IWorldEntryProvider
        {
            public ValueTask<WorldEntry> GetEntryAsync(NetworkConnection connection, PlayerIdentity player, CancellationToken cancellation) => ValueTask.FromResult(entry(player));
        }

        /// <summary>Gives each bot the tick of its input as its value, and its index as its buttons.</summary>
        private sealed class TickScript : IBotScript<TestInput>
        {
            public TestInput Next(NetworkBot bot, ulong tick) => new() { Value = tick, Buttons = (byte)bot.Index };
        }
    }
}
