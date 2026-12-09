// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Game;
using Nobara.Network.MemoryTransport;
using Nobara.Network.Tests.Support;

namespace Nobara.Network.Tests;

/// <summary>
/// The path of a solo game through the integrated server that nContext
/// drives: the client runs its frames on the test thread, the core runs the
/// server on its own loop thread, and both reach each other through the memory
/// transport only.
/// </summary>
public sealed class IntegratedServerTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    [Fact]
    public void Plays_a_solo_game_and_returns_to_the_menu_three_times_without_leaving_world_state_behind()
    {
        using var solo = new Solo();

        for (int game = 1; game <= 3; game++)
        {
            Assert.True(solo.Server.CanStart);
            WorldSession session = solo.Enter();

            Assert.Equal(SessionState.Active, session.State);
            NetworkConnection connection = solo.Client.Network.Connections.Single();
            Assert.Equal(MemoryTransportModule.TransportName, connection.Transport);
            Assert.Equal(1, Volatile.Read(ref solo.ServerWorlds));
            Assert.Equal(1, solo.ClientWorlds);

            solo.Leave();

            Assert.Equal(IntegratedServerState.None, solo.Server.State);
            Assert.Null(solo.Server.UnexpectedStop);
            Assert.Empty(solo.Client.Network.Connections);
            Assert.Equal(0, Volatile.Read(ref solo.ServerWorlds));
            Assert.Equal(0, solo.ClientWorlds);
        }

        // The server saved and ended its world each time, before its context was destroyed.
        Assert.Equal(3, solo.Journal.Count(e => e == "server: world ending (Stopping)"));
        Assert.DoesNotContain(solo.Client.Log.Entries, e => e.Exception is WorldStateLeakException || e.Level >= LogLevel.Error);
    }

    [Fact]
    public void An_integrated_server_open_to_the_network_takes_a_UDP_client_and_no_longer_pauses()
    {
        using var solo = new Solo(h => h.Setting(NetworkSettings.Address, "127.0.0.1").Setting(NetworkSettings.Port, NetworkHarness.FreeUdpPort()));
        solo.Enter();
        NetworkConnection host = solo.Client.Network.Connections.Single();

        // Closed to the network, the server pauses; a request of the host runs on its loop thread.
        solo.AskServer(host, Requests.Pause);
        Assert.Equal("paused", solo.LastAnswer);

        NetworkOpening opening = solo.Client.Network.OpenToNetwork();
        Assert.Same(opening, solo.Client.Network.OpenToNetwork());
        solo.RunUntil(() => opening.State != NetworkOpeningState.Pending, "the opening");

        Assert.Equal(NetworkOpeningState.Opened, opening.State);
        Assert.StartsWith("127.0.0.1:", opening.Address, StringComparison.Ordinal);

        // The pause under way is lifted, and a new one is refused.
        solo.AskServer(host, Requests.ReadPause);
        Assert.Equal("running, cannot pause", solo.LastAnswer);
        solo.AskServer(host, Requests.Pause);
        Assert.StartsWith("refused: The simulation cannot pause: the server listens on the network", solo.LastAnswer, StringComparison.Ordinal);

        // Another process joins over UDP, in the same world.
        using var remote = new NetworkHarness(Side.Client) { WithMemoryTransport = true, WithGameTime = true };
        remote.Setting(NetworkSettings.PlayerName, "Remote").Start();
        NetworkConnection overUdp = remote.Network.Connect(opening.Address!);
        solo.RunUntil(
            () =>
            {
                remote.Frame();
                return overUdp.State is ConnectionState.Connected or ConnectionState.Disconnected;
            },
            "the remote client");

        Assert.Equal(ConnectionState.Connected, overUdp.State);
        Assert.True(overUdp.IsEncrypted);
        Assert.Equal(ConnectionState.Connected, host.State);

        // The server notes the entry on its own loop thread, which may come after the client sees itself connected.
        solo.RunUntil(
            () =>
            {
                remote.Frame();
                return solo.EnteredTransports.Length >= 2;
            },
            "the entry of the remote client");
        Assert.Equal(["memory", "udp"], solo.EnteredTransports.Order());
        solo.Leave();
    }

    [Fact]
    public void A_crash_of_the_integrated_server_leads_the_client_out_of_its_world_with_the_reason_and_a_new_game_starts()
    {
        using var solo = new Solo();
        solo.Enter();
        NetworkConnection host = solo.Client.Network.Connections.Single();

        solo.Client.Network.Send(host, solo.Client.Probe.Protocol.Chat, new Chat { Number = Requests.Crash });
        solo.RunUntil(() => solo.Server.State == IntegratedServerState.None && solo.Client.Probe.Sessions.State == SessionState.None, "the end of the game");

        IntegratedServerNotice stop = solo.Server.UnexpectedStop!;
        Assert.Equal(IntegratedServerNoticeKind.Stopped, stop.Kind);
        Assert.True(stop.IsFailure);
        Assert.Equal(NetworkHarness.GameId, stop.ModuleId);
        Assert.Contains("the world broke", stop.Reason, StringComparison.Ordinal);
        Assert.Single(solo.LostEvents);
        Assert.Equal(ContextState.Running, solo.Client.Engine.MainContext.State);

        // The process goes on, and hosts the next game.
        solo.CrashOnRequest = false;
        Assert.Equal(SessionState.Active, solo.Enter().State);
        Assert.Null(solo.Server.UnexpectedStop);
        solo.Leave();
    }

    [Fact]
    public void A_server_that_fails_to_start_is_reported_and_the_next_game_starts()
    {
        using var solo = new Solo { FailServerStart = true };

        solo.Server.Start();
        solo.RunUntil(() => solo.Server.State == IntegratedServerState.None, "the failure");

        IntegratedServerNotice stop = solo.Server.UnexpectedStop!;
        Assert.Equal(IntegratedServerNoticeKind.StartFailed, stop.Kind);
        Assert.Equal(NetworkHarness.GameId, stop.ModuleId);
        Assert.Equal(LifecycleStep.Initialization, stop.Step);
        Assert.Contains("no world file", stop.Reason, StringComparison.Ordinal);
        Assert.Single(solo.LostEvents);

        solo.FailServerStart = false;
        Assert.Equal(SessionState.Active, solo.Enter().State);
        solo.Leave();
    }

    [Fact]
    public void A_world_that_cannot_open_stops_the_server_and_gives_the_client_its_reason()
    {
        using var solo = new Solo { FailWorld = true };

        solo.Server.Start();
        solo.RunUntil(() => solo.Server.State != IntegratedServerState.Starting, "the start");
        solo.Client.Network.Connect(MemoryTransportModule.DefaultAddress, MemoryTransportModule.TransportName);
        WorldSession session = solo.Client.Probe.Sessions.Start();
        solo.RunUntil(() => solo.Server.State == IntegratedServerState.None && session.State == SessionState.Ended, "the failure");

        IntegratedServerNotice stop = solo.Server.UnexpectedStop!;
        Assert.False(stop.IsFailure);
        Assert.Equal(
            "The integrated server stopped itself: The world could not open: loading task 'read the world' of module 'example.game' failed: the save is damaged",
            stop.Reason);
        // The session of the client ends with the server: its connection failed or closed, or the lost server ended it.
        Assert.Equal(SessionState.Ended, session.State);
        Assert.Single(solo.LostEvents);
    }

    [Fact]
    public void A_stop_of_the_process_during_a_solo_game_ends_the_world_of_the_server_before_the_client_stops()
    {
        using var solo = new Solo();
        solo.Enter();

        solo.Client.Engine.MainContext.RequestStop();
        solo.Client.Engine.MainContext.Run();

        Assert.Equal(ContextState.Stopped, solo.Client.Engine.MainContext.State);
        Assert.Equal(["client: world ending (Stopping)", "server: world ending (Stopping)"], solo.Journal.Where(e => e.Contains("ending", StringComparison.Ordinal)));
        Assert.Equal(0, Volatile.Read(ref solo.ServerWorlds));
    }

    [Fact]
    public void Joining_a_dedicated_server_creates_no_server_context_and_a_refusal_reaches_the_state()
    {
        using var dedicated = new NetworkHarness(Side.Server) { WithMemoryTransport = true, WithGameTime = true }.Start();
        string address = dedicated.Network.Listen(INetworkTransports.UdpName, "127.0.0.1:0");
        using var solo = new Solo();

        solo.Client.Network.Connect(address);
        WorldSession session = solo.Client.Probe.Sessions.Start();
        solo.RunUntil(
            () =>
            {
                dedicated.Frame();
                return session.State is SessionState.Active or SessionState.Ended;
            },
            "the session");

        Assert.Equal(SessionState.Active, session.State);
        Assert.Equal(IntegratedServerState.None, solo.Server.State);
        Assert.False(solo.Client.ContextControl.HasIntegratedServer);
        solo.Client.Probe.Sessions.End();
        solo.RunUntil(() => solo.Client.Probe.Sessions.State == SessionState.None, "the end");

        // A server of another version refuses: the reason reaches the state through its session.
        using var other = new NetworkHarness(Side.Server) { WithMemoryTransport = true, WithGameTime = true, GameVersion = "2.0.0" }.Start();
        string otherAddress = other.Network.Listen(INetworkTransports.UdpName, "127.0.0.1:0");
        solo.Client.Network.Stop();
        solo.Client.Network.Connect(otherAddress);
        session = solo.Client.Probe.Sessions.Start();
        solo.RunUntil(
            () =>
            {
                other.Frame();
                return session.State == SessionState.Ended;
            },
            "the refusal");

        Assert.Contains("version", session.Failure!.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(IntegratedServerState.None, solo.Server.State);
    }

    /// <summary>The requests that the host sends to its server, as the number of a chat message.</summary>
    private static class Requests
    {
        public const int Crash = -1;
        public const int Pause = -2;
        public const int ReadPause = -3;
    }

    /// <summary>
    /// A client that hosts integrated servers, and the game module of both
    /// contexts: it holds a world tied to each session, counted for the leak
    /// check, and answers the requests of the host on the loop thread of the
    /// server.
    /// </summary>
    private sealed class Solo : IDisposable
    {
        private readonly List<string> _enteredTransports = [];
        private volatile string? _answer;

        public int ServerWorlds;

        public Solo(Action<NetworkHarness>? configure = null)
        {
            Client = new NetworkHarness(Side.Client)
            {
                WithMemoryTransport = true,
                WithGameTime = true,
                RealTime = true,
                DevelopmentMode = true,
                Setup = p =>
                {
                    if (p.Context.Side == Side.Server)
                    {
                        AttachServer(p);
                    }
                    else
                    {
                        AttachClient(p);
                    }
                },
            };
            configure?.Invoke(Client);
            Client.Start();
            Server = Client.Probe.Context.Resolve<IIntegratedServer>();
        }

        public NetworkHarness Client { get; }

        public IIntegratedServer Server { get; }

        public int ClientWorlds { get; private set; }

        public ConcurrentQueue<string> Journal { get; } = new();

        /// <summary>Gets what the client logged of the global events that tell it its integrated server is lost.</summary>
        public string[] LostEvents => [.. Client.Log.Entries.Select(e => e.Message).Where(m => m.StartsWith("Global event 'IntegratedServerLost'", StringComparison.Ordinal))];

        public volatile bool FailServerStart;

        public volatile bool FailWorld;

        public volatile bool CrashOnRequest = true;

        public string? LastAnswer => _answer;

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

        /// <summary>Starts the integrated server, connects to it, and runs the client until its world session is active: what a loading state does.</summary>
        public WorldSession Enter()
        {
            Server.Start();
            RunUntil(() => Server.State != IntegratedServerState.Starting, "the start of the integrated server");
            Assert.Equal(IntegratedServerState.Running, Server.State);
            Client.Network.Connect(MemoryTransportModule.DefaultAddress, MemoryTransportModule.TransportName);
            WorldSession session = Client.Probe.Sessions.Start();
            RunUntil(() => session.State != SessionState.Starting, "the world session of the client");
            return session;
        }

        /// <summary>Ends the world session of the client and destroys the integrated server: what a return to the menu does.</summary>
        public void Leave()
        {
            Client.Probe.Sessions.End();
            Server.Stop();
            RunUntil(() => Server.State == IntegratedServerState.None && Client.Probe.Sessions.State == SessionState.None && Client.Network.Connections.Count == 0, "the return to the menu");
        }

        /// <summary>Sends a request to the server and waits for its answer.</summary>
        public void AskServer(NetworkConnection host, int request)
        {
            _answer = null;
            Assert.True(Client.Network.Send(host, Client.Probe.Protocol.Chat, new Chat { Number = request }));
            RunUntil(() => _answer is not null, "the answer of the server");
        }

        public void RunUntil(Func<bool> condition, string what)
        {
            DateTime end = DateTime.UtcNow + Timeout;
            while (!condition())
            {
                if (DateTime.UtcNow > end)
                {
                    throw new TimeoutException($"Timed out waiting for {what}.");
                }

                Client.Frame();
                Thread.Sleep(1);
            }
        }

        public void Dispose() => Client.Dispose();

        // On the loop thread of the client.
        private void AttachClient(Probe probe)
        {
            IWorldSessions sessions = probe.Sessions;
            sessions.SubscribeStarting(probe.Context, _ => ClientWorlds++);
            sessions.SubscribeEnding(probe.Context, s => Journal.Enqueue($"client: world ending ({s.EndReason})"));
            sessions.SubscribeEnded(probe.Context, _ => ClientWorlds--);
            sessions.RegisterWorldStateCounter(probe.Context, "worlds", () => ClientWorlds);
        }

        // On the loop thread of the server, when its game module initializes.
        private void AttachServer(Probe probe)
        {
            if (FailServerStart)
            {
                throw new InvalidDataException("no world file");
            }

            IWorldSessions sessions = probe.Sessions;
            INetwork network = probe.Network;
            IGameTime time = probe.Context.Resolve<IGameTime>();
            sessions.SubscribeStarting(probe.Context, session =>
            {
                Interlocked.Increment(ref ServerWorlds);
                if (FailWorld)
                {
                    session.Loading.Add("read the world").Fail("the save is damaged");
                }
            });
            sessions.SubscribeEnding(probe.Context, s => Journal.Enqueue($"server: world ending ({s.EndReason})"));
            sessions.SubscribeEnded(probe.Context, s =>
            {
                Interlocked.Decrement(ref ServerWorlds);

                // A server state gives up a world that cannot open, and the integrated server stops.
                if (s.Failure is not null)
                {
                    probe.Context.Resolve<IStateStack>().PopAll();
                }
            });
            sessions.RegisterWorldStateCounter(probe.Context, "worlds", () => Volatile.Read(ref ServerWorlds));
            network.SubscribeConnections(probe.Context, c =>
            {
                if (c.State == ConnectionState.Connected)
                {
                    lock (_enteredTransports)
                    {
                        _enteredTransports.Add(c.Transport);
                    }
                }
            });
            network.Subscribe(probe.Context, probe.Protocol.Chat, (NetworkConnection _, in Chat chat) =>
            {
                switch (chat.Number)
                {
                    case Requests.Crash when CrashOnRequest:
                        throw new InvalidOperationException("the world broke");
                    case Requests.Pause:
                        try
                        {
                            time.Paused = true;
                            _answer = "paused";
                        }
                        catch (InvalidOperationException exception)
                        {
                            _answer = "refused: " + exception.Message;
                        }

                        break;
                    case Requests.ReadPause:
                        _answer = (time.Paused ? "paused" : "running") + (time.CanPause ? ", can pause" : ", cannot pause");
                        break;
                }
            });
        }
    }
}
