// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.CompilerServices;
using Nobara.Core.Jobs;
using Nobara.Core.Loop;
using Nobara.Core.Tests.Support;
using F = Nobara.Formats;

namespace Nobara.Core.Tests;

[Collection(RealTimeCollection.Name)]
public sealed class IntegratedServerTests : IDisposable
{
    private const string Host = "example.host";
    private readonly TestDistribution _distribution = new() { Workers = 2 };
    private ContextControl? _control;

    public void Dispose() => _distribution.Dispose();

    // The module of the client that creates and destroys the integrated server, as nContext does.
    private TestDistribution WithHost() => _distribution.Module(
        Host,
        m =>
        {
            m.Side = F.Side.Client;
            m.Reserves.Add(LoopReservations.Contexts);
        },
        m => m.OnInitialize = c => _control = c.GetContextControl());

    private (Engine Engine, IntegratedServerDriver Driver) Start()
    {
        Engine engine = Engine.Load(_distribution.Options(clock: TimeProvider.System));
        engine.MainContext.Start();
        return (engine, new IntegratedServerDriver(engine, () => _control!));
    }

    [Fact]
    public void Creates_runs_and_destroys_the_server_context_on_its_own_loop_thread()
    {
        Thread? serverThread = null;
        int serverTicks = 0;
        WithHost().Module("example.world", m => m.Side = F.Side.Server, m =>
        {
            m.OnRegister = c => c.Loop.Subscribe("Simulation", new PhaseHandler(_ =>
            {
                serverThread = Thread.CurrentThread;
                Interlocked.Increment(ref serverTicks);
            }));
        });
        (Engine engine, IntegratedServerDriver driver) = Start();
        using (engine)
        {
            Assert.True(driver.Control.CanCreateIntegratedServer);
            IntegratedServerNotice started = driver.Create();
            Assert.Equal(IntegratedServerNoticeKind.Started, started.Kind);
            Assert.Equal(IntegratedServerState.Running, driver.Control.IntegratedServerState);
            Assert.True(driver.Control.HasIntegratedServer);
            Assert.False(driver.Control.CanCreateIntegratedServer);

            driver.RunUntil(() => Volatile.Read(ref serverTicks) >= 3, "server ticks");
            IntegratedServerNotice stopped = driver.Destroy();

            Assert.Equal(IntegratedServerNoticeKind.Stopped, stopped.Kind);
            Assert.True(stopped.Requested);
            Assert.False(stopped.IsFailure);
            Assert.NotEqual(Environment.CurrentManagedThreadId, serverThread!.ManagedThreadId);
            Assert.False(serverThread.IsAlive);
            Assert.Equal(IntegratedServerState.None, driver.Control.IntegratedServerState);
            Assert.Equal(["example.world"], _distribution.Journal.Of("Release"));
            Assert.Equal(ContextState.Running, engine.MainContext.State);
        }
    }

    [Fact]
    public void Creates_and_destroys_fifty_times_without_leaking_modules_threads_or_subscriptions()
    {
        var instances = new List<WeakReference>();
        var threads = new List<Thread>();
        WithHost().Module("example.world", m => m.Side = F.Side.Server, m =>
        {
            lock (instances)
            {
                instances.Add(new WeakReference(m));
            }

            m.OnRegister = c => c.Loop.Subscribe("Simulation", new PhaseHandler(_ => { }));
            m.OnStart = _ =>
            {
                lock (threads)
                {
                    threads.Add(Thread.CurrentThread);
                }
            };
        });
        (Engine engine, IntegratedServerDriver driver) = Start();
        using (engine)
        {
            for (int i = 0; i < 50; i++)
            {
                Assert.Equal(IntegratedServerNoticeKind.Started, driver.Create().Kind);
                Assert.Equal(IntegratedServerNoticeKind.Stopped, driver.Destroy().Kind);
            }

            Assert.Equal(50, _distribution.Journal.Of("Start").Count(id => id == "example.world"));
            Assert.Equal(50, _distribution.Journal.Of("Release").Count(id => id == "example.world"));
            Assert.All(threads, t => Assert.False(t.IsAlive));
            Assert.Equal(50, threads.Distinct().Count());
            CollectAll();
            Assert.All(instances, w => Assert.False(w.IsAlive, "a module instance of a destroyed server context is still referenced"));
        }
    }

    [Fact]
    public void Runs_both_contexts_at_the_same_time_at_their_own_tick_rates()
    {
        int clientTicks = 0;
        int serverTicks = 0;
        int clientThread = Environment.CurrentManagedThreadId;
        int serverThread = 0;
        WithHost()
            .Module("example.client", m => m.Side = F.Side.Client, m => m.OnRegister = c =>
                c.Loop.Subscribe("Simulation", new PhaseHandler(_ => Interlocked.Increment(ref clientTicks))))
            .Module("example.clock", m =>
            {
                m.Side = F.Side.Server;
                m.Reserves.Add("loop.simulation");
            }, m =>
            {
                m.OnRegister = c => c.Loop.Subscribe("Simulation", new PhaseHandler(_ =>
                {
                    serverThread = Environment.CurrentManagedThreadId;
                    Interlocked.Increment(ref serverTicks);
                }));
                m.OnStart = c => c.Loop.GetTickControl().TickRate = 60;
            });
        (Engine engine, IntegratedServerDriver driver) = Start();
        using (engine)
        {
            driver.Create();
            driver.Run(TimeSpan.FromMilliseconds(200));
            int clientBefore = Volatile.Read(ref clientTicks);
            int serverBefore = Volatile.Read(ref serverTicks);
            driver.Run(TimeSpan.FromSeconds(1));
            int client = Volatile.Read(ref clientTicks) - clientBefore;
            int server = Volatile.Read(ref serverTicks) - serverBefore;
            driver.Destroy();

            // 30 and 60 ticks per second; the machines of the integration service are slow and shared.
            Assert.InRange(client, 15, 40);
            Assert.InRange(server, 30, 75);
            Assert.True(server > client * 1.4, $"server {server} ticks, client {client} ticks");
            Assert.NotEqual(clientThread, serverThread);
        }
    }

    [Fact]
    public void Instantiates_a_module_of_both_sides_once_per_context_without_sharing()
    {
        var contexts = new List<(Side Side, object Service, int Instance)>();
        int count = 0;
        WithHost().Module("example.both", behavior: m =>
        {
            int instance = Interlocked.Increment(ref count);
            m.OnRegister = c => c.Publish(new List<int> { instance });
            m.OnInitialize = c =>
            {
                lock (contexts)
                {
                    contexts.Add((c.Side, c.Resolve<List<int>>(), instance));
                }
            };
        });
        (Engine engine, IntegratedServerDriver driver) = Start();
        using (engine)
        {
            driver.Create();
            driver.Destroy();

            Assert.Equal(2, contexts.Count);
            Assert.Equal([Side.Client, Side.Server], contexts.Select(c => c.Side));
            Assert.NotSame(contexts[0].Service, contexts[1].Service);
            Assert.NotEqual(contexts[0].Instance, contexts[1].Instance);
            Assert.Equal([contexts[0].Instance], (List<int>)contexts[0].Service);
            Assert.Equal([contexts[1].Instance], (List<int>)contexts[1].Service);
        }
    }

    [Fact]
    public void Waits_for_the_jobs_of_the_server_context_before_its_modules_release()
    {
        var done = new JobCounter();
        var clientDone = new JobCounter();
        int clientJobs = 0;
        bool releasedWithJobsInFlight = false;
        WithHost()
            .Module("example.client", m => m.Side = F.Side.Client, m => m.OnRegister = c =>
                c.Loop.Subscribe("Simulation", new PhaseHandler(_ =>
                {
                    // Background jobs of the client stay in flight across the destruction.
                    clientDone.Scheduled();
                    c.Jobs.Schedule(new SlowJob(clientDone, 20), priority: JobPriority.Background);
                })))
            .Module("example.world", m => m.Side = F.Side.Server, m =>
            {
                m.OnRegister = c => c.Loop.Subscribe("Simulation", new PhaseHandler(_ =>
                {
                    done.Scheduled();
                    c.Jobs.Schedule(new SlowJob(done, 20), priority: JobPriority.Background);
                }));
                m.OnRelease = _ => releasedWithJobsInFlight = done.InFlight > 0;
            })
            .Module("example.count", m => m.Side = F.Side.Client, m => m.OnRegister = c =>
                c.Loop.Subscribe("PostSimulation", new PhaseHandler(_ => Interlocked.Increment(ref clientJobs))));
        (Engine engine, IntegratedServerDriver driver) = Start();
        using (engine)
        {
            driver.Create();
            // Waits on the jobs in flight too: a frame may last longer than a job, so its jobs may all be done when it ends.
            driver.RunUntil(() => done.Started >= 2 && clientDone.Started >= 2 && clientDone.InFlight > 0, "jobs of both contexts in flight");
            driver.Destroy();
            int before = Volatile.Read(ref clientJobs);
            driver.Run(TimeSpan.FromMilliseconds(100));

            Assert.False(releasedWithJobsInFlight);
            Assert.Equal(0, done.InFlight);
            Assert.True(Volatile.Read(ref clientJobs) > before, "the client stopped running after the destruction");
            Assert.True(clientDone.Started > 2, "the jobs of the client stopped running");
        }
    }

    [Fact]
    public void Reports_a_failure_at_initialization_of_the_server_context_and_keeps_the_client()
    {
        WithHost()
            .Module("example.client", m => m.Side = F.Side.Client)
            .Module("example.world", m => m.Side = F.Side.Server, m => m.OnInitialize = _ =>
            {
                if (_failWorld)
                {
                    throw new InvalidDataException("no world file");
                }
            });
        (Engine engine, IntegratedServerDriver driver) = Start();
        using (engine)
        {
            IntegratedServerNotice notice = driver.Create();

            Assert.Equal(IntegratedServerNoticeKind.StartFailed, notice.Kind);
            Assert.True(notice.IsFailure);
            Assert.Equal("example.world", notice.ModuleId);
            Assert.Equal(LifecycleStep.Initialization, notice.Step);
            Assert.Contains("no world file", notice.Reason, StringComparison.Ordinal);
            Assert.True(File.Exists(notice.CrashReport));
            Assert.Equal(IntegratedServerState.None, driver.Control.IntegratedServerState);
            Assert.Equal(ContextState.Running, engine.MainContext.State);
            driver.Run(TimeSpan.FromMilliseconds(50));
            Assert.Equal(IntegratedServerNoticeKind.Started, ReplaceWorldAndCreate(driver).Kind);
            driver.Destroy();
        }
    }

    private IntegratedServerNotice ReplaceWorldAndCreate(IntegratedServerDriver driver)
    {
        _failWorld = false;
        return driver.Create();
    }

    private bool _failWorld = true;

    [Fact]
    public void Stops_the_server_context_alone_when_a_system_throws_and_writes_the_crash_report()
    {
        bool emergency = false;
        WithHost()
            .Module("example.client", m => m.Side = F.Side.Client)
            .Module("example.world", m => m.Side = F.Side.Server, m =>
            {
                m.OnRegister = c =>
                {
                    c.AddEmergencyHook(_ => emergency = true);
                    c.Loop.Subscribe("Simulation", new PhaseHandler(time =>
                    {
                        if (time.Tick == 3 && _failWorld)
                        {
                            throw new InvalidOperationException("the world broke");
                        }
                    }));
                };
            });
        (Engine engine, IntegratedServerDriver driver) = Start();
        using (engine)
        {
            int seen = driver.Notices.Count;
            Assert.Equal(IntegratedServerNoticeKind.Started, driver.Create().Kind);
            IntegratedServerNotice stopped = driver.WaitForStop(seen);

            Assert.Equal(IntegratedServerNoticeKind.Stopped, stopped.Kind);
            Assert.False(stopped.Requested);
            Assert.True(stopped.IsFailure);
            Assert.Equal("example.world", stopped.ModuleId);
            Assert.Equal(LifecycleStep.Execution, stopped.Step);
            Assert.True(File.Exists(stopped.CrashReport));
            Assert.Contains("Context: server", File.ReadAllText(stopped.CrashReport), StringComparison.Ordinal);
            Assert.True(emergency);
            Assert.Equal(ContextState.Running, engine.MainContext.State);
            Assert.Contains(_distribution.Log.Entries, e => e.Context == "server" && e.Source == "example.world" && e.Exception?.Message == "the world broke");

            driver.Control.DestroyIntegratedServer();

            // The client goes on and can host the next game.
            Assert.Equal(IntegratedServerNoticeKind.Started, ReplaceWorldAndCreate(driver).Kind);
            driver.Destroy();
        }
    }

    [Fact]
    public void Decodes_the_resources_once_for_both_contexts()
    {
        int decoded = 0;
        const string Blocks = "example.blocks";
        F.ResourceBundle bundle = TestResources.Compile(Blocks, TestResources.Nof("Example/Blocks", "<Block><Name>Dirt</Name><Content><DisplayName>Dirt</DisplayName><Hardness>10</Hardness></Content></Block>"));
        int[] counts = new int[2];
        WithHost()
            .Module(Blocks, behavior: m =>
            {
                m.OnRegister = c => c.Resources.RegisterDecoder("block", data =>
                {
                    Interlocked.Increment(ref decoded);
                    return Nobara.Core.Tests.Schemas.Block.Parser.ParseFrom(data.Content.Span);
                });
                m.OnInitialize = c => counts[c.Side == Side.Server ? 1 : 0] = c.Resources.GetAll<Nobara.Core.Tests.Schemas.Block>("block").Count;
            })
            .Data(Blocks, bundle, TestResources.Schemas);
        (Engine engine, IntegratedServerDriver driver) = Start();
        using (engine)
        {
            driver.Create();
            driver.Destroy();
            driver.Create();
            driver.Destroy();

            Assert.Equal(1, decoded);
            Assert.Equal([1, 1], counts);
        }
    }

    [Fact]
    public void A_client_frame_allocates_nothing_more_while_the_server_context_runs()
    {
        WithHost()
            .Module("example.client", m => m.Side = F.Side.Client, m => m.OnRegister = c => c.Loop.Subscribe("Simulation", new PhaseHandler(_ => { })))
            .Module("example.world", m => m.Side = F.Side.Server, m => m.OnRegister = c => c.Loop.Subscribe("Simulation", new PhaseHandler(_ => { })));
        (Engine engine, IntegratedServerDriver driver) = Start();
        using (engine)
        {
            driver.Create();
            driver.Run(TimeSpan.FromMilliseconds(100));

            long allocated = 0;
            for (int round = 0; round < 10; round++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 20; i++)
                {
                    engine.MainContext.RunFrame();
                }

                allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                if (allocated == 0)
                {
                    break;
                }
            }

            Assert.Equal(IntegratedServerState.Running, driver.Control.IntegratedServerState);
            Assert.Equal(0, allocated);
            driver.Destroy();
        }
    }

    [Fact]
    public void Refuses_a_second_server_a_creation_while_one_stops_and_a_creation_from_the_server_context()
    {
        ContextControl? serverLever = null;
        Exception? fromServer = null;
        var release = new ManualResetEventSlim();
        WithHost().Module("example.flow", m =>
        {
            m.Side = F.Side.Server;
            m.Reserves.Add(LoopReservations.Contexts);
        }, m =>
        {
            m.OnInitialize = c =>
            {
                serverLever = c.GetContextControl();
                fromServer = Record.Exception(() => serverLever.CreateIntegratedServer());
            };
            m.OnStop = _ => release.Wait(TimeSpan.FromSeconds(10));
        });
        (Engine engine, IntegratedServerDriver driver) = Start();
        using (engine)
        {
            driver.Create();
            InvalidOperationException second = Assert.Throws<InvalidOperationException>(() => driver.Control.CreateIntegratedServer());
            driver.Control.DestroyIntegratedServer();
            Assert.Equal(IntegratedServerState.Stopping, driver.Control.IntegratedServerState);
            driver.Control.DestroyIntegratedServer();
            InvalidOperationException stopping = Assert.Throws<InvalidOperationException>(() => driver.Control.CreateIntegratedServer());
            release.Set();
            driver.WaitForStop(1);

            Assert.Equal("An integrated server already exists; a process hosts one at a time.", second.Message);
            Assert.Equal("The integrated server is stopping; create the next one once its Stopped notice arrives.", stopping.Message);
            Assert.Equal("Module 'example.flow' runs in the server context; only the main context creates an integrated server.", Assert.IsType<InvalidOperationException>(fromServer).Message);
            Assert.False(serverLever!.CanCreateIntegratedServer);

            // Once the server context is gone, destroying it does nothing.
            driver.Control.DestroyIntegratedServer();
            Assert.Equal(IntegratedServerState.None, driver.Control.IntegratedServerState);
        }
    }

    [Fact]
    public void A_dedicated_server_cannot_host_an_integrated_server()
    {
        _distribution.Module("example.flow", m => m.Reserves.Add(LoopReservations.Contexts), m => m.OnInitialize = c => _control = c.GetContextControl());
        using Engine engine = _distribution.Load(Side.Server);
        engine.MainContext.Start();

        Assert.False(_control!.CanCreateIntegratedServer);
        Assert.Equal("A dedicated server cannot host an integrated server.", Assert.Throws<NotSupportedException>(_control.CreateIntegratedServer).Message);
    }

    [Fact]
    public void A_client_whose_distribution_has_no_server_module_cannot_host_one()
    {
        WithHost();
        using Engine engine = _distribution.Load();
        engine.MainContext.Start();

        Assert.False(_control!.CanCreateIntegratedServer);
        Assert.Throws<NotSupportedException>(_control.CreateIntegratedServer);
    }

    [Fact]
    public void Stopping_the_main_context_destroys_the_integrated_server_first()
    {
        WithHost()
            .Module("example.client", m => m.Side = F.Side.Client)
            .Module("example.world", m => m.Side = F.Side.Server);
        (Engine engine, IntegratedServerDriver driver) = Start();
        using (engine)
        {
            driver.Create();
            engine.MainContext.Stop();

            Assert.Equal(IntegratedServerState.None, _control!.IntegratedServerState);
            string[] releases = _distribution.Journal.Of("Release");
            Assert.Equal(["example.world", "example.client", Host], releases);
        }
    }

    // A module of the server side that intercepts the stop requests, as nContext
    // does, and stops its context a few frames after it receives one, as it
    // would once its world is saved.
    private TestDistribution WithGracefulServer(List<string> steps, Action<ModuleContext>? onStart = null) => _distribution.Module(
        "example.server_states",
        m =>
        {
            m.Side = F.Side.Server;
            m.Reserves.Add(LoopReservations.Contexts);
        },
        m =>
        {
            int countdown = -1;
            m.OnRegister = c =>
            {
                c.InterceptStopRequests(() =>
                {
                    lock (steps)
                    {
                        steps.Add("stop request");
                    }

                    countdown = 3;
                });
                c.Loop.SubscribeFrameStart(new PhaseHandler(_ =>
                {
                    if (countdown > 0 && --countdown == 0)
                    {
                        lock (steps)
                        {
                            steps.Add("world saved");
                        }

                        c.RequestStop();
                    }
                }));
            };
            m.OnStart = c => onStart?.Invoke(c);
            m.OnStop = _ =>
            {
                lock (steps)
                {
                    steps.Add("server stops");
                }
            };
        });

    [Fact]
    public void Destroying_hands_a_stop_request_to_the_module_that_intercepts_them_in_the_server_context()
    {
        var steps = new List<string>();
        WithHost();
        WithGracefulServer(steps);
        (Engine engine, IntegratedServerDriver driver) = Start();
        using (engine)
        {
            driver.Create();
            IntegratedServerNotice stopped = driver.Destroy();

            Assert.True(stopped.Requested);
            Assert.False(stopped.IsFailure);
            Assert.Equal(["stop request", "world saved", "server stops"], steps);
        }
    }

    [Fact]
    public void Stopping_the_main_context_lets_the_server_context_end_its_world_first()
    {
        var steps = new List<string>();
        WithHost().Module("example.client", m => m.Side = F.Side.Client, m => m.OnStop = _ =>
        {
            lock (steps)
            {
                steps.Add("client stops");
            }
        });
        WithGracefulServer(steps);
        (Engine engine, IntegratedServerDriver driver) = Start();
        using (engine)
        {
            driver.Create();
            engine.MainContext.Stop();

            Assert.Equal(["stop request", "world saved", "server stops", "client stops"], steps);
        }
    }

    [Fact]
    public void A_server_context_that_stops_by_itself_gives_its_reason_to_the_client()
    {
        var steps = new List<string>();
        ModuleContext? server = null;
        WithHost();
        WithGracefulServer(steps, c => server = c);
        (Engine engine, IntegratedServerDriver driver) = Start();
        using (engine)
        {
            int seen = driver.Notices.Count;
            driver.Create();

            // A client cannot explain the stop of its own context.
            Assert.Throws<InvalidOperationException>(() => driver.Control.SetStopReason("no"));
            server!.GetContextControl().SetStopReason("The world 'Valley' cannot be read.");
            server.ForwardStopRequest();
            IntegratedServerNotice stopped = driver.WaitForStop(seen);

            Assert.False(stopped.Requested);
            Assert.False(stopped.IsFailure);
            Assert.Equal("The integrated server stopped itself: The world 'Valley' cannot be read.", stopped.Reason);
        }
    }

    [Fact]
    public void Disposing_the_engine_waits_for_the_integrated_server()
    {
        Thread? thread = null;
        WithHost().Module("example.world", m => m.Side = F.Side.Server, m => m.OnRegister = c =>
            c.Loop.Subscribe("Simulation", new PhaseHandler(_ => thread = Thread.CurrentThread)));
        (Engine engine, IntegratedServerDriver driver) = Start();
        driver.Create();
        driver.RunUntil(() => thread is not null, "a tick of the server context");

        engine.Dispose();

        Assert.False(thread!.IsAlive);
        Assert.Contains("example.world", _distribution.Journal.Of("Release"));
    }

    [Fact]
    public void Distinguishes_the_contexts_in_the_logs_and_the_profiler()
    {
        _distribution.Profiling = true;
        WithHost().Module("example.world", m => m.Side = F.Side.Server, m => m.OnRegister = c => c.Loop.Subscribe("Simulation", new PhaseHandler(_ => { })));
        (Engine engine, IntegratedServerDriver driver) = Start();
        using (engine)
        {
            driver.Create();
            driver.RunUntil(() => engine.Profiler.Snapshot().Any(e => e.Context == "server" && e.Module == "example.world"), "a measure of the server context");
            driver.Destroy();

            Assert.Contains(_distribution.Log.Entries, e => e.Context == "server" && e.Message.StartsWith("The server context is running", StringComparison.Ordinal));
            Assert.Contains(_distribution.Log.Entries, e => e.Context == "client" && e.Message.StartsWith("The client context is running", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void A_server_created_after_a_reload_starts_from_the_reloaded_resources_only()
    {
        _distribution.DevelopmentMode = true;
        const string Blocks = "example.blocks";
        string Dirt(int hardness) => TestResources.Nof("Example/Blocks", $"<Block><Name>Dirt</Name><Content><DisplayName>Dirt</DisplayName><Hardness>{hardness}</Hardness></Content></Block>");
        var reloads = new List<Side>();
        var hardness = new List<(Side Side, int Hardness)>();
        WithHost()
            .Module(Blocks, behavior: m =>
            {
                m.OnRegister = c =>
                {
                    c.Resources.RegisterDecoder("block", data => Nobara.Core.Tests.Schemas.Block.Parser.ParseFrom(data.Content.Span));
                    c.Resources.RegisterReloadHandler("block", _ =>
                    {
                        lock (reloads)
                        {
                            reloads.Add(c.Side);
                        }
                    });
                };
                m.OnInitialize = c =>
                {
                    lock (hardness)
                    {
                        hardness.Add((c.Side, c.Resources.GetAll<Nobara.Core.Tests.Schemas.Block>("block")[0].Hardness));
                    }
                };
            })
            .Data(Blocks, TestResources.Compile(Blocks, Dirt(10)), TestResources.Schemas);
        (Engine engine, IntegratedServerDriver driver) = Start();
        using (engine)
        {
            engine.ReloadResources(Blocks, Google.Protobuf.MessageExtensions.ToByteArray(TestResources.Compile(Blocks, Dirt(20))));
            driver.RunUntil(() => reloads.Count == 1, "the reload of the client");
            driver.Create();
            driver.Run(TimeSpan.FromMilliseconds(100));
            engine.ReloadResources(Blocks, Google.Protobuf.MessageExtensions.ToByteArray(TestResources.Compile(Blocks, Dirt(30))));
            driver.RunUntil(() => { lock (reloads) { return reloads.Count == 3; } }, "the reload of both contexts");
            driver.Destroy();

            Assert.Equal([Side.Client, Side.Client, Side.Server], reloads.Order());
            Assert.Equal((Side.Server, 20), hardness[1]);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CollectAll()
    {
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    private sealed class JobCounter
    {
        private int _scheduled;
        private int _started;
        private int _finished;

        public int Started => Volatile.Read(ref _started);

        public int InFlight => Volatile.Read(ref _scheduled) - Volatile.Read(ref _finished);

        public void Scheduled() => Interlocked.Increment(ref _scheduled);

        public void Begin() => Interlocked.Increment(ref _started);

        public void End() => Interlocked.Increment(ref _finished);
    }

    private readonly struct SlowJob(JobCounter counter, int milliseconds) : IJob
    {
        public void Execute()
        {
            counter.Begin();
            Thread.Sleep(milliseconds);
            counter.End();
        }
    }
}
