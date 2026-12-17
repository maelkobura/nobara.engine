// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Core.Tests.Support;
using Nobara.Network.MemoryTransport;
using Nobara.Network.Tests.Support;

namespace Nobara.Network.Tests;

/// <summary>
/// The memory transport between a client and the integrated server it hosts,
/// in one engine: the test runs the frames of the client, and the core runs
/// the server on its own loop thread.
/// </summary>
public sealed class MemoryTransportEngineTests
{
    private const string Memory = MemoryTransportModule.TransportName;
    private const string Local = MemoryTransportModule.DefaultAddress;

    [Fact]
    public void A_client_and_its_integrated_server_connect_and_exchange_through_memory_without_encryption()
    {
        var server = new ServerSide();
        using NetworkHarness client = Host(server);
        var driver = new IntegratedServerDriver(client.Engine, () => client.ContextControl);
        Assert.Equal(IntegratedServerNoticeKind.Started, driver.Create().Kind);

        int notices = 0;
        int pings = 0;
        client.Network.Subscribe(client.Probe.Context, client.Probe.Protocol.Notice, (NetworkConnection _, in Notice n) => notices += n.Value);
        client.Network.Subscribe(client.Probe.Context, client.Probe.Protocol.Ping, (NetworkConnection _, in Ping p) => pings++);

        NetworkConnection connection = client.Network.Connect(Local, Memory);
        driver.RunUntil(() => connection.State == ConnectionState.Connected, "the handshake");

        // The handshake went through every step but the key exchange.
        Assert.Equal(Memory, connection.Transport);
        Assert.False(connection.IsEncrypted);
        Assert.Null(connection.ServerIdentity);
        Assert.True(server.Entered.Wait(IntegratedServerDriver.Timeout));

        for (int i = 0; i < 5; i++)
        {
            Assert.True(client.Network.Send(connection, client.Probe.Protocol.Chat, new Chat { Number = i, Mood = 1 }));
            Assert.True(client.Network.Send(connection, client.Probe.Protocol.Ping, new Ping { Sequence = (uint)i }));
        }

        driver.RunUntil(() => notices == 5 && pings == 5, "the answers of the server");
        Assert.Equal(5, server.Chats);
        Assert.Equal(5, server.Pings);

        client.Network.Disconnect(connection);
        Assert.True(server.Closed.Wait(IntegratedServerDriver.Timeout));
        Assert.Equal(DisconnectReason.ClosedByPeer, server.CloseReason);
        Assert.Equal(IntegratedServerNoticeKind.Stopped, driver.Destroy().Kind);
    }

    [Fact]
    public void The_client_of_an_integrated_server_knows_the_identity_of_its_world()
    {
        var world = new Guid("6b1f0d3e-8c2a-4f7b-9e51-2d4c8a7f0b13");
        var server = new ServerSide();
        using NetworkHarness client = Host(server, harness =>
        {
            Action<Probe>? attach = harness.Setup;
            harness.Setup = p =>
            {
                attach?.Invoke(p);
                if (p.Context.Side == Side.Server)
                {
                    p.Network.Players.SetWorldId(p.Context, world);
                }
            };
        });
        var driver = new IntegratedServerDriver(client.Engine, () => client.ContextControl);
        Assert.Equal(IntegratedServerNoticeKind.Started, driver.Create().Kind);

        NetworkConnection connection = client.Network.Connect(Local, Memory);
        driver.RunUntil(() => connection.State == ConnectionState.Connected, "the handshake");

        Assert.Equal(world, connection.WorldId);
        client.Network.Disconnect(connection);
        Assert.Equal(IntegratedServerNoticeKind.Stopped, driver.Destroy().Kind);
    }

    [Fact]
    public void Destroying_the_server_context_during_an_exchange_disconnects_the_client_with_a_reason()
    {
        var server = new ServerSide();
        using NetworkHarness client = Host(server);
        var driver = new IntegratedServerDriver(client.Engine, () => client.ContextControl);
        driver.Create();
        var closings = new List<DisconnectReason?>();
        client.Network.SubscribeConnections(client.Probe.Context, c =>
        {
            if (c.State == ConnectionState.Disconnected)
            {
                closings.Add(c.DisconnectReason);
            }
        });

        NetworkConnection connection = client.Network.Connect(Local, Memory);
        driver.RunUntil(() => connection.State == ConnectionState.Connected, "the handshake");
        for (int i = 0; i < 20; i++)
        {
            client.Network.Send(connection, client.Probe.Protocol.Bulk, new Chat { Number = i });
        }

        driver.Destroy();
        driver.RunUntil(() => connection.State == ConnectionState.Disconnected, "the disconnection");

        Assert.Equal(DisconnectReason.ClosedByPeer, connection.DisconnectReason);
        Assert.Equal([DisconnectReason.ClosedByPeer], closings);
        Assert.Empty(client.Network.Connections);
    }

    [Fact]
    public void A_memory_client_and_a_UDP_client_are_connected_to_the_same_server_at_once()
    {
        var server = new ServerSide { ListenUdp = true };
        using NetworkHarness host = Host(server);
        var driver = new IntegratedServerDriver(host.Engine, () => host.ContextControl);
        driver.Create();
        driver.RunUntil(() => server.UdpAddress is not null, "the UDP transport of the server");

        // Another process of the same distribution, which holds the extension too: a module of both sides is on both sides.
        using var remote = new NetworkHarness(Side.Client) { WithMemoryTransport = true };
        remote.Setting(NetworkSettings.PlayerName, "Remote").Start();
        NetworkConnection overUdp = remote.Network.Connect(server.UdpAddress!);
        NetworkConnection inMemory = host.Network.Connect(Local, Memory);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (overUdp.State != ConnectionState.Connected || inMemory.State != ConnectionState.Connected)
        {
            Assert.True(watch.Elapsed < IntegratedServerDriver.Timeout, $"The clients did not connect: UDP {overUdp.State} {overUdp.Refusal}, memory {inMemory.State} {inMemory.DisconnectReason}.");
            host.Frame();
            remote.Frame();
            Thread.Sleep(1);
        }

        Assert.True(overUdp.IsEncrypted);
        Assert.False(inMemory.IsEncrypted);

        // The server notes the entries on its own loop thread, which may come after the clients see themselves connected.
        while (server.EnteredTransports.Length < 2)
        {
            Assert.True(watch.Elapsed < IntegratedServerDriver.Timeout, "The server did not note the entries of both clients.");
            host.Frame();
            remote.Frame();
            Thread.Sleep(1);
        }

        Assert.Equal(["memory", "udp"], server.EnteredTransports.Order());

        // Both reach the server, each on its own transport.
        host.Network.Send(inMemory, host.Probe.Protocol.Chat, new Chat { Number = 1 });
        remote.Network.Send(overUdp, remote.Probe.Protocol.Chat, new Chat { Number = 2 });
        watch.Restart();
        while (server.Chats < 2)
        {
            Assert.True(watch.Elapsed < IntegratedServerDriver.Timeout, "The messages did not arrive.");
            host.Frame();
            remote.Frame();
            Thread.Sleep(1);
        }

        driver.Destroy();
    }

    [Fact]
    public void Fifty_cycles_of_connection_and_destruction_of_the_server_leave_nothing_behind()
    {
        var server = new ServerSide();
        using NetworkHarness client = Host(server);
        var driver = new IntegratedServerDriver(client.Engine, () => client.ContextControl);

        for (int cycle = 0; cycle < 50; cycle++)
        {
            Assert.Equal(IntegratedServerNoticeKind.Started, driver.Create().Kind);
            NetworkConnection connection = client.Network.Connect(Local, Memory);
            driver.RunUntil(() => connection.State == ConnectionState.Connected, "the handshake");
            client.Network.Send(connection, client.Probe.Protocol.Chat, new Chat { Number = cycle });
            Assert.Equal(IntegratedServerNoticeKind.Stopped, driver.Destroy().Kind);
            driver.RunUntil(() => connection.State == ConnectionState.Disconnected, "the disconnection");
            Assert.Empty(client.Network.Connections);
        }

        // The transport of the client keeps no connection, and the bridge of the process no listener.
        var transport = (MemoryNetworkTransport)client.Service.GetTransport(Memory);
        Assert.Equal(0, transport.EndpointCount);
        Assert.False(transport.Bridge.HasListener);
        Assert.Equal(0, transport.Bridge.PendingCount);
        Assert.Equal(0, transport.Bridge.AcceptedCount);
    }

    [Fact]
    public void Simulated_latency_applies_in_development_mode()
    {
        var server = new ServerSide();
        using NetworkHarness client = Host(server, h => h.Setting(MemoryTransportSettings.Latency, "60").Setting(MemoryTransportSettings.Loss, "0"), development: true);
        var driver = new IntegratedServerDriver(client.Engine, () => client.ContextControl);
        driver.Create();

        NetworkConnection connection = client.Network.Connect(Local, Memory);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        driver.RunUntil(() => connection.State == ConnectionState.Connected, "the handshake");

        // The handshake takes several round trips of 120 ms.
        Assert.True(watch.ElapsedMilliseconds >= 240, $"The handshake took {watch.ElapsedMilliseconds} ms.");
        Assert.Equal(TimeSpan.FromMilliseconds(120), connection.RoundTripTime);
        driver.Destroy();
    }

    [Fact]
    public void Simulated_conditions_are_ignored_outside_development_mode()
    {
        var server = new ServerSide();
        using NetworkHarness client = Host(server, h => h.Setting(MemoryTransportSettings.Latency, "500"));
        var driver = new IntegratedServerDriver(client.Engine, () => client.ContextControl);
        driver.Create();

        NetworkConnection connection = client.Network.Connect(Local, Memory);
        driver.RunUntil(() => connection.State == ConnectionState.Connected, "the handshake");

        Assert.Equal(TimeSpan.Zero, connection.RoundTripTime);
        Assert.Contains(client.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains(MemoryTransportSettings.Latency, StringComparison.Ordinal));
        driver.Destroy();
    }

    /// <summary>A client that can host an integrated server whose game module listens with the memory transport.</summary>
    private static NetworkHarness Host(ServerSide server, Action<NetworkHarness>? configure = null, bool development = false)
    {
        var harness = new NetworkHarness(Side.Client)
        {
            WithMemoryTransport = true,
            RealTime = true,
            DevelopmentMode = development,
            Setup = p =>
            {
                if (p.Context.Side == Side.Server)
                {
                    server.Attach(p);
                }
            },
        };
        configure?.Invoke(harness);
        try
        {
            return harness.Start();
        }
        catch
        {
            harness.Dispose();
            throw;
        }
    }

    /// <summary>What the game module of the integrated server does and sees, read by the test thread.</summary>
    private sealed class ServerSide
    {
        private readonly List<string> _enteredTransports = [];
        private volatile string? _udpAddress;
        private int _chats;
        private int _pings;

        public bool ListenUdp { get; init; }

        public string? UdpAddress => _udpAddress;

        public int Chats => Volatile.Read(ref _chats);

        public int Pings => Volatile.Read(ref _pings);

        public ManualResetEventSlim Entered { get; } = new();

        public ManualResetEventSlim Closed { get; } = new();

        public DisconnectReason? CloseReason { get; private set; }

        public string[] EnteredTransports
        {
            get
            {
                lock (_enteredTransports)
                {
                    return [.. _enteredTransports];
                }
            }
        }

        /// <summary>Runs on the loop thread of the server, when its game module initializes.</summary>
        public void Attach(Probe probe)
        {
            INetwork network = probe.Network;
            network.Listen(Memory, Local);
            if (ListenUdp)
            {
                _udpAddress = network.Listen(INetworkTransports.UdpName, "127.0.0.1:0");
            }

            network.SubscribeConnections(probe.Context, c =>
            {
                if (c.State == ConnectionState.Connected)
                {
                    lock (_enteredTransports)
                    {
                        _enteredTransports.Add(c.Transport);
                    }

                    Entered.Set();
                }
                else if (c.State == ConnectionState.Disconnected)
                {
                    CloseReason = c.DisconnectReason;
                    Closed.Set();
                }
            });
            network.Subscribe(probe.Context, probe.Protocol.Chat, (NetworkConnection sender, in Chat _) =>
            {
                Interlocked.Increment(ref _chats);
                network.Send(sender, probe.Protocol.Notice, new Notice { Value = 1 });
            });
            network.Subscribe(probe.Context, probe.Protocol.Ping, (NetworkConnection sender, in Ping p) =>
            {
                Interlocked.Increment(ref _pings);
                network.Send(sender, probe.Protocol.Ping, p);
            });
        }
    }
}
