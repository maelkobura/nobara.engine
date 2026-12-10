// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Game;
using Nobara.Network.Tests.Support;

namespace Nobara.Network.Tests;

/// <summary>The inputs of the players and the clock of the client, over a link with simulated latency and loss.</summary>
public sealed class InputTests
{
    private const double FrameSeconds = 1.0 / 30;

    [Fact]
    public void Inputs_reach_the_server_at_the_tick_they_carry_under_latency()
    {
        using var rig = new InputRig();
        rig.SetLatency(TimeSpan.FromMilliseconds(50));
        rig.Run(240);
        rig.Applied.Clear();
        long repeated = rig.ServerStatistics.Repeated;

        rig.Run(120);

        // Each input carries the network tick it was submitted at: the server applies it at that tick.
        Assert.True(rig.Applied.Count >= 110);
        Assert.All(rig.Applied, a => Assert.Equal(a.ServerTick, a.Value));
        Assert.Equal(repeated, rig.ServerStatistics.Repeated);
        Assert.Equal(0, rig.ServerStatistics.Late);
    }

    [Theory]
    [InlineData(5, 0.01)]
    [InlineData(1, 1)]
    public void Redundancy_makes_up_for_a_fifth_of_the_packets_lost(int redundancy, double worstShare)
    {
        // A margin of four ticks leaves the time for the copies of an input lost in up to three packets in a row.
        using var rig = new InputRig(configure: (server, client) => client.Setting(NetworkSettings.InputLead, "4").Setting(NetworkSettings.InputRedundancy, redundancy.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        rig.SetLatency(TimeSpan.FromMilliseconds(50));
        rig.Run(240);
        rig.SetLoss(0.2);
        rig.Applied.Clear();

        rig.Run(600);

        int missed = rig.Applied.Count(a => a.ServerTick != a.Value);
        Assert.True(rig.Applied.Count >= 590);
        Assert.True(missed <= rig.Applied.Count * worstShare, $"{missed} ticks of {rig.Applied.Count} ran without their input.");
        if (redundancy == 1)
        {
            // Without copies, about one input in five never arrives.
            Assert.True(missed >= rig.Applied.Count / 10, $"{missed} ticks of {rig.Applied.Count} ran without their input.");
        }
    }

    [Fact]
    public void A_missing_input_repeats_the_last_one_received()
    {
        using var rig = new InputRig();
        rig.Run(120);
        rig.SetLoss(1);
        rig.Applied.Clear();
        long repeated = rig.ServerStatistics.Repeated;

        rig.Run(10);

        // Nothing arrives: the last input received stands for every tick.
        Assert.True(rig.ServerStatistics.Repeated - repeated >= 5);
        ulong last = rig.Applied[^1].Value;
        Assert.True(rig.Applied[^1].ServerTick > last);
        Assert.All(rig.Applied.Where(a => a.ServerTick > last), a => Assert.Equal(last, a.Value));
    }

    [Fact]
    public void The_clock_converges_then_follows_a_change_of_latency_without_a_jump()
    {
        using var rig = new InputRig();
        rig.SetLatency(TimeSpan.FromMilliseconds(50));
        rig.Run(300);
        ClientClockStatistics settled = rig.Clock;
        Assert.True(Math.Abs(settled.Lead - settled.TargetLead) < 1, $"Lead {settled.Lead} after convergence.");
        Assert.Equal(1, settled.Jumps);
        Assert.Equal(TimeSpan.FromMilliseconds(100), settled.RoundTripTime);

        // The latency triples: the inputs arrive later, and the clock speeds up for a while to win back its lead.
        rig.SetLatency(TimeSpan.FromMilliseconds(150));
        rig.ClientTicks.Clear();
        double fastest = 1;
        for (int i = 0; i < 600; i++)
        {
            rig.Run(1);
            fastest = Math.Max(fastest, rig.Clock.Cadence);
        }

        ClientClockStatistics followed = rig.Clock;
        Assert.True(fastest > 1);
        Assert.True(fastest <= 1 + ClockController.MaxAdjustment + 1e-9);
        Assert.True(Math.Abs(followed.Lead - followed.TargetLead) < 1, $"Lead {followed.Lead} after the change.");
        Assert.Equal(1, followed.Jumps);

        // No jump: the network ticks of the client go up one by one.
        for (int i = 1; i < rig.ClientTicks.Count; i++)
        {
            Assert.Equal(rig.ClientTicks[i - 1] + 1, rig.ClientTicks[i]);
        }

        // And the inputs reach the server in time again.
        rig.Applied.Clear();
        rig.Run(60);
        Assert.All(rig.Applied, a => Assert.Equal(a.ServerTick, a.Value));
    }

    [Fact]
    public void Inputs_too_old_or_too_far_ahead_are_dropped_and_malformed_ones_rejected()
    {
        using var rig = new InputRig(encrypt: false);
        rig.Run(60);
        ulong serverTick = rig.Server.Probe.Context.Resolve<IGameTime>().Tick;
        uint id = MessageType.Hash(InputRig.InputName);
        InputStatistics before = rig.ServerStatistics;

        // A packet whose only tick the server ran long ago.
        rig.SendRaw(id, Packet(serverTick - 20, new TestInput { Value = 999 }));

        // A packet far ahead of the queue.
        rig.SendRaw(id, Packet(serverTick + 500, new TestInput { Value = 999 }));
        rig.Run(2);

        InputStatistics after = rig.ServerStatistics;
        Assert.Equal(before.Late + 1, after.Late);
        Assert.Equal(before.Rejected + 1, after.Rejected);
        Assert.DoesNotContain(rig.Applied, a => a.Value == 999);
        Assert.Equal(0, rig.ServerConnection.RejectedMessages);

        // No input in the packet, more inputs than ticks, bytes after the inputs: not a packet of inputs.
        rig.SendRaw(id, [1, 0]);
        rig.SendRaw(id, [1, 3, 0, 0, 0]);
        byte[] trailing = [.. Packet(serverTick + 2, new TestInput { Value = 7 }), 0xFF];
        rig.SendRaw(id, trailing);
        rig.Run(1);
        Assert.Equal(3, rig.ServerConnection.RejectedMessages);
        Assert.Equal(ConnectionState.Connected, rig.ServerConnection.State);
    }

    [Fact]
    public void A_flood_of_packets_is_rejected_beyond_two_a_tick()
    {
        using var rig = new InputRig(encrypt: false);
        rig.Run(30);
        ulong serverTick = rig.Server.Probe.Context.Resolve<IGameTime>().Tick;
        uint id = MessageType.Hash(InputRig.InputName);
        for (int i = 0; i < InputService.PacketBurst + 10; i++)
        {
            rig.SendRaw(id, Packet(serverTick + 2, new TestInput { Value = 1 }));
        }

        rig.Run(1);

        Assert.True(rig.ServerConnection.RejectedMessages >= 5);
    }

    [Fact]
    public void The_client_does_not_send_before_its_clock_is_synchronized()
    {
        using var rig = new InputRig(connect: false);
        Assert.False(rig.Client.Network.Inputs.IsSynchronized);
        Assert.Equal(0ul, rig.Client.Network.Inputs.Tick);
        Assert.True(rig.Server.Network.Inputs.IsSynchronized);
        Assert.Equal(default, rig.Client.Network.Inputs.Clock);

        rig.Connect();
        rig.Run(5);

        Assert.True(rig.Client.Network.Inputs.IsSynchronized);
        Assert.True(rig.Client.Network.Inputs.Tick > rig.Server.Network.Inputs.Tick);
        Assert.True(rig.ServerStatistics.Received > 0);
    }

    [Fact]
    public void Declarations_need_the_game_time_and_a_single_type()
    {
        Exception? withoutGame = null;
        Exception? second = null;
        using var bare = new NetworkHarness(Side.Server)
        {
            Setup = p => withoutGame = Record.Exception(() => p.Network.Inputs.Declare<TestInput>("example.input")),
        }.Start();
        using var game = new NetworkHarness(Side.Server)
        {
            WithGameTime = true,
            Setup = p =>
            {
                p.Network.Inputs.Declare<TestInput>("example.input");
                second = Record.Exception(() => p.Network.Inputs.Declare<TestInput>("example.other"));
            },
        }.Start();

        Assert.False(bare.Network.Inputs.IsAvailable);
        Assert.IsType<InvalidOperationException>(withoutGame);
        Assert.True(game.Network.Inputs.IsAvailable);
        Assert.IsType<InvalidOperationException>(second);
    }

    [Fact]
    public void A_steady_tick_allocates_nothing()
    {
        using var rig = new InputRig(encrypt: false);
        rig.Run(120);
        InputService client = rig.Client.Service.InputService;
        InputService server = rig.Server.Service.InputService;
        ulong tick = rig.Server.Probe.Context.Resolve<IGameTime>().Tick;
        byte[] packet = InputRig.Record(MessageType.Hash(InputRig.InputName), Packet(tick + 3, new TestInput { Value = 1 }, new TestInput { Value = 2 }));
        InputType<TestInput> type = rig.ClientType!;

        // The runtime may allocate now and then on this thread, such as while it compiles methods again: a round without allocation must come.
        long allocated = -1;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            client.Submit(type, new TestInput { Value = 5 });
            client.TryGetSubmitted(type, client.Tick, out _);
            client.Flush();
            rig.Server.Service.Receive(rig.ServerConnection, NetworkChannel.Inputs, packet);
            server.BeginServerTick(++tick);
            server.Flush();
            rig.Server.Service.GameTimeHook!.BeforeFlush();
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            rig.Run(1);
        }

        Assert.Equal(0, allocated);
    }

    [Fact]
    public void A_client_gets_the_input_it_submitted_at_exactly_a_tick()
    {
        using var rig = new InputRig();
        rig.Run(60);
        INetworkInputs inputs = rig.Client.Network.Inputs;
        InputType<TestInput> type = rig.ClientType!;
        ulong newest = rig.ClientTicks[^1];
        ulong earlier = rig.ClientTicks[^10];

        // The submit system gives its network tick as the input: each tick reads back its own.
        Assert.True(inputs.TryGetSubmitted(type, newest, out TestInput last));
        Assert.Equal(newest, last.Value);
        Assert.True(inputs.TryGetSubmitted(type, earlier, out TestInput before));
        Assert.Equal(earlier, before.Value);
    }

    [Fact]
    public void A_tick_never_submitted_gives_nothing()
    {
        using var rig = new InputRig();
        rig.Run(10);
        INetworkInputs inputs = rig.Client.Network.Inputs;
        InputType<TestInput> type = rig.ClientType!;

        // Before its clock was synchronized, the client submitted nothing; the next tick has not run yet.
        Assert.False(inputs.TryGetSubmitted(type, rig.ClientTicks[0] - 1, out TestInput missing));
        Assert.Equal(default, missing);
        Assert.False(inputs.TryGetSubmitted(type, rig.ClientTicks[^1] + 1, out _));
        Assert.False(inputs.TryGetSubmitted(type, 0, out _));
    }

    [Fact]
    public void A_tick_older_than_the_kept_inputs_gives_nothing()
    {
        using var rig = new InputRig();
        rig.Run(120);
        INetworkInputs inputs = rig.Client.Network.Inputs;
        InputType<TestInput> type = rig.ClientType!;
        ulong newest = rig.ClientTicks[^1];
        ulong oldestKept = newest - ClientInputStream.Capacity + 1;
        Assert.Contains(oldestKept - 1, rig.ClientTicks);

        Assert.True(inputs.TryGetSubmitted(type, oldestKept, out TestInput kept));
        Assert.Equal(oldestKept, kept.Value);
        Assert.False(inputs.TryGetSubmitted(type, oldestKept - 1, out _));
        Assert.False(inputs.TryGetSubmitted(type, rig.ClientTicks[0], out _));
    }

    [Fact]
    public void A_second_submit_in_the_same_tick_is_the_one_kept()
    {
        using var rig = new InputRig();
        rig.Run(30);
        INetworkInputs inputs = rig.Client.Network.Inputs;
        InputType<TestInput> type = rig.ClientType!;
        ulong tick = inputs.Tick;

        Assert.True(inputs.Submit(type, new TestInput { Value = 100 }));
        Assert.True(inputs.Submit(type, new TestInput { Value = 200, Buttons = 3 }));

        Assert.Equal(tick, inputs.Tick);
        Assert.True(inputs.TryGetSubmitted(type, tick, out TestInput input));
        Assert.Equal(200ul, input.Value);
        Assert.Equal(3, input.Buttons);
    }

    [Fact]
    public void A_server_or_a_client_whose_connection_ended_gets_no_submitted_input()
    {
        using var rig = new InputRig();
        rig.Run(30);
        ulong tick = rig.ClientTicks[^1];

        Assert.False(rig.Server.Network.Inputs.TryGetSubmitted(rig.ServerType!, rig.Server.Network.Inputs.Tick, out _));
        Assert.True(rig.Client.Network.Inputs.TryGetSubmitted(rig.ClientType!, tick, out _));

        rig.Client.Network.Disconnect(rig.Client.Network.Connections[0]);
        rig.Run(3);

        Assert.False(rig.Client.Network.Inputs.TryGetSubmitted(rig.ClientType!, tick, out _));
    }

    [Fact]
    public void Reading_a_submitted_input_refuses_the_type_of_another_context()
    {
        using var rig = new InputRig();

        Assert.Throws<ArgumentException>(() => rig.Client.Network.Inputs.TryGetSubmitted(rig.ServerType!, 1, out _));
    }

    /// <summary>A packet of inputs: the newest tick, the count, and the inputs from the oldest.</summary>
    internal static byte[] Packet(ulong newest, params TestInput[] inputs)
    {
        var buffer = new byte[256];
        var writer = new BitWriter(buffer);
        writer.WriteVarUInt64(newest);
        writer.WriteByte((byte)inputs.Length);
        foreach (TestInput input in inputs)
        {
            NetSerializer.Write(ref writer, input);
        }

        return buffer[..writer.BytesWritten];
    }

    /// <summary>
    /// A server and a client over links whose latency and loss the test sets,
    /// moved one frame of a tick at a time: the client submits, at each tick,
    /// its network tick as the input; the server records what it applies.
    /// </summary>
    internal sealed class InputRig : IDisposable
    {
        public const string InputName = "example.input";

        private readonly LinkHub _hub = new();
        private readonly Pair _pair;
        private LinkTransport? _clientLink;
        private readonly bool _inProcess;
        private LinkTransport? _serverLink;

        public InputRig(bool encrypt = true, bool connect = true, Action<NetworkHarness, NetworkHarness>? configure = null, bool inProcess = true)
        {
            _inProcess = inProcess;
            _pair = new Pair(
                new NetworkHarness(Side.Server) { WithGameTime = true, Setup = SetUpServer },
                new NetworkHarness(Side.Client) { WithGameTime = true, Setup = SetUpClient });
            configure?.Invoke(_pair.Server, _pair.Client);
            if (!encrypt)
            {
                _pair.Server.Setting(NetworkSettings.Encryption, "false");
                _pair.Client.Setting(NetworkSettings.Encryption, "false");
            }

            _pair.Server.Start();
            _pair.Client.Start();
            _pair.Server.Network.Listen("link", "server");
            if (connect)
            {
                Connect();
            }
        }

        public NetworkHarness Server => _pair.Server;

        public NetworkHarness Client => _pair.Client;

        public InputType<TestInput>? ClientType { get; private set; }

        public InputType<TestInput>? ServerType { get; private set; }

        public NetworkConnection ServerConnection => _pair.ServerConnection;

        /// <summary>Gets the inputs the server applied: its tick, and the value of the input.</summary>
        public List<(ulong ServerTick, ulong Value)> Applied { get; } = [];

        /// <summary>Gets the network ticks of the client at which it submitted.</summary>
        public List<ulong> ClientTicks { get; } = [];

        public InputStatistics ServerStatistics => Server.Network.Inputs.GetStatistics(ServerConnection);

        public ClientClockStatistics Clock => Client.Network.Inputs.Clock;

        public void Connect()
        {
            _pair.Client.Network.Connect("server", "link");
            for (int i = 0; i < 20 && _pair.ClientConnection?.State != ConnectionState.Connected; i++)
            {
                Run(1);
            }

            Assert.Equal(ConnectionState.Connected, _pair.ClientConnection!.State);
        }

        public void SetLatency(TimeSpan oneWay)
        {
            _clientLink!.Latency = oneWay;
            _serverLink!.Latency = oneWay;
        }

        public void SetLoss(double loss)
        {
            _clientLink!.Loss = loss;
            _serverLink!.Loss = loss;
        }

        public void Run(int frames)
        {
            for (int i = 0; i < frames; i++)
            {
                _hub.Now += FrameSeconds;
                _pair.Frame();
            }
        }

        /// <summary>Sends the bytes of a message from the client as one record, as a client that does not follow the protocol would.</summary>
        public void SendRaw(uint id, byte[] payload, NetworkChannel channel = NetworkChannel.Inputs) =>
            _clientLink!.SendRaw(_pair.ClientConnection!.Peer, channel, Record(id, payload));

        internal static byte[] Record(uint id, byte[] payload) => MessageTests.Record(id, payload);

        public void Dispose() => _pair.Dispose();

        private void SetUpServer(Probe probe)
        {
            _serverLink = new LinkTransport(_hub) { InProcess = _inProcess };
            probe.Context.Resolve<INetworkTransports>().Register(probe.Context, _serverLink);
            InputType<TestInput> type = probe.Network.Inputs.Declare<TestInput>(InputName);
            ServerType = type;
            probe.Context.Resolve<ITickSchedule>().AddSystem(probe.Context, "example.game.apply", TickStages.Intents, new ApplySystem(this, probe.Network, type));
        }

        private void SetUpClient(Probe probe)
        {
            _clientLink = new LinkTransport(_hub);
            probe.Context.Resolve<INetworkTransports>().Register(probe.Context, _clientLink);
            InputType<TestInput> type = probe.Network.Inputs.Declare<TestInput>(InputName);
            ClientType = type;
            probe.Context.Resolve<ITickSchedule>().AddSystem(probe.Context, "example.game.submit", TickStages.Intents, new SubmitSystem(this, probe.Network.Inputs, type));
        }

        private sealed class ApplySystem(InputRig rig, INetwork network, InputType<TestInput> type) : ITickSystem
        {
            public void Run(in TickTime time)
            {
                foreach (NetworkConnection connection in network.Connections)
                {
                    if (network.Inputs.TryGet(type, connection, out TestInput input))
                    {
                        rig.Applied.Add((time.Tick, input.Value));
                    }
                }
            }
        }

        private sealed class SubmitSystem(InputRig rig, INetworkInputs inputs, InputType<TestInput> type) : ITickSystem
        {
            public void Run(in TickTime time)
            {
                if (inputs.Submit(type, new TestInput { Value = inputs.Tick }))
                {
                    rig.ClientTicks.Add(inputs.Tick);
                }
            }
        }
    }
}

/// <summary>An input of the tests: the network tick it was submitted at, and buttons.</summary>
[NetSerializable]
internal partial struct TestInput
{
    [NetVarInt]
    public ulong Value;

    public byte Buttons;
}
