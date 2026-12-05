// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Loop;
using Nobara.Core.Tests.Support;
using F = Nobara.Formats;

namespace Nobara.Core.Tests;

/// <summary>The process bridge: one object that the contexts of a process share.</summary>
[Collection(RealTimeCollection.Name)]
public sealed class ProcessBridgeTests : IDisposable
{
    private const string Host = "example.host";
    private const string Link = "example.link";
    private readonly TestDistribution _distribution = new() { Workers = 2 };
    private readonly List<(Side Side, object Bridge)> _seen = [];
    private ContextControl? _control;

    public void Dispose() => _distribution.Dispose();

    // The module of the client that creates and destroys the integrated server.
    private TestDistribution WithHost() => _distribution.Module(
        Host,
        m =>
        {
            m.Side = F.Side.Client;
            m.Reserves.Add(LoopReservations.Contexts);
        },
        m => m.OnInitialize = c => _control = c.GetContextControl());

    // A module of both sides that reserves the bridge and records what each context gets.
    private TestDistribution WithLink() => _distribution.Module(
        Link,
        m => m.Reserves.Add(LoopReservations.Bridge),
        m => m.OnRegister = c =>
        {
            ExampleBridge bridge = c.GetProcessBridge<ExampleBridge>();
            lock (_seen)
            {
                _seen.Add((c.Side, bridge));
            }
        });

    private (Engine Engine, IntegratedServerDriver Driver) Start()
    {
        Engine engine = Engine.Load(_distribution.Options(clock: TimeProvider.System));
        engine.MainContext.Start();
        return (engine, new IntegratedServerDriver(engine, () => _control!));
    }

    [Fact]
    public void Refuses_a_module_that_does_not_reserve_the_bridge()
    {
        using Engine engine = _distribution
            .Module("example.other", behavior: m => m.OnInitialize = c => c.GetProcessBridge<ExampleBridge>())
            .Policy("example.other", F.Policy.Log)
            .Load();
        engine.MainContext.Start();

        Assert.Contains(_distribution.Log.Entries, e => e.Source == "example.other" && e.Exception?.Message ==
            "Module 'example.other' cannot use the process bridge: only the module that reserves 'core.bridge' can.");
    }

    [Fact]
    public void Gives_the_same_instance_to_the_client_and_the_integrated_server()
    {
        WithHost();
        WithLink().Module("example.world", m => m.Side = F.Side.Server);
        (Engine engine, IntegratedServerDriver driver) = Start();
        using (engine)
        {
            Assert.Equal(IntegratedServerNoticeKind.Started, driver.Create().Kind);
            driver.Destroy();

            Assert.Equal([Side.Client, Side.Server], _seen.Select(s => s.Side));
            Assert.Same(_seen[0].Bridge, _seen[1].Bridge);
        }
    }

    [Fact]
    public void Keeps_the_same_instance_when_the_integrated_server_is_created_again()
    {
        WithHost();
        WithLink().Module("example.world", m => m.Side = F.Side.Server);
        (Engine engine, IntegratedServerDriver driver) = Start();
        using (engine)
        {
            driver.Create();
            driver.Destroy();
            driver.Create();
            driver.Destroy();

            Assert.Equal([Side.Client, Side.Server, Side.Server], _seen.Select(s => s.Side));
            Assert.All(_seen, s => Assert.Same(_seen[0].Bridge, s.Bridge));
            Assert.False(((ExampleBridge)_seen[0].Bridge).Disposed);
        }
    }

    [Fact]
    public void Refuses_a_type_other_than_the_first()
    {
        InvalidOperationException? refused = null;
        using Engine engine = _distribution
            .Module(Link, m => m.Reserves.Add(LoopReservations.Bridge), m => m.OnRegister = c =>
            {
                c.GetProcessBridge<ExampleBridge>();
                refused = Assert.Throws<InvalidOperationException>(() => c.GetProcessBridge<OtherBridge>());
            })
            .Load();
        engine.MainContext.Start();

        Assert.Equal(
            $"The process bridge is a '{typeof(ExampleBridge).FullName}'; it cannot be used as a '{typeof(OtherBridge).FullName}'.",
            refused!.Message);
    }

    [Fact]
    public void Disposes_the_bridge_when_the_engine_is_disposed_after_every_context_stops()
    {
        bool disposedBeforeRelease = false;
        WithHost();
        WithLink().Module("example.world", m => m.Side = F.Side.Server, m => m.OnRelease = _ =>
        {
            lock (_seen)
            {
                disposedBeforeRelease |= ((ExampleBridge)_seen[0].Bridge).Disposed;
            }
        });
        (Engine engine, IntegratedServerDriver driver) = Start();
        driver.Create();
        var bridge = (ExampleBridge)_seen[0].Bridge;
        Assert.False(bridge.Disposed);

        engine.Dispose();

        Assert.True(bridge.Disposed);
        Assert.False(disposedBeforeRelease);
        Assert.Equal(1, bridge.DisposeCount);
    }

    private sealed class ExampleBridge : IDisposable
    {
        private int _disposeCount;

        public int DisposeCount => Volatile.Read(ref _disposeCount);

        public bool Disposed => DisposeCount > 0;

        public void Dispose() => Interlocked.Increment(ref _disposeCount);
    }

    private sealed class OtherBridge;
}
