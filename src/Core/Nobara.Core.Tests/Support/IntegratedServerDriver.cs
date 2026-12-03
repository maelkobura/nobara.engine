// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Loop;

namespace Nobara.Core.Tests.Support;

/// <summary>
/// Drives a client and its integrated server in a test: the test thread runs
/// the frames of the client, the core runs the server on its own loop thread,
/// and the driver waits for the notices of the server context.
/// </summary>
/// <remarks>
/// It uses only the public API of the core, so the test projects of other
/// modules can link this file (<c>&lt;Compile Include="…" Link="…" /&gt;</c>)
/// next to their own harness. The engine runs on the system clock: the server
/// context is paced by its ticks in real time, and the client frames follow
/// each other with a short sleep.
/// </remarks>
internal sealed class IntegratedServerDriver
{
    private readonly Engine _engine;
    private readonly Func<ContextControl> _control;
    private readonly List<IntegratedServerNotice> _notices = [];

    /// <summary>Initializes a driver.</summary>
    /// <param name="engine">An engine whose main context is a started client.</param>
    /// <param name="control">Gets the context lever of the module of the client that reserves <c>core.contexts</c>.</param>
    public IntegratedServerDriver(Engine engine, Func<ContextControl> control)
    {
        _engine = engine;
        _control = control;
    }

    /// <summary>Gets the default time to wait for a notice.</summary>
    public static TimeSpan Timeout { get; } = TimeSpan.FromSeconds(20);

    /// <summary>Gets the context lever.</summary>
    public ContextControl Control => _control();

    /// <summary>Gets the notices received so far, in order.</summary>
    public IReadOnlyList<IntegratedServerNotice> Notices
    {
        get
        {
            lock (_notices)
            {
                return _notices.ToArray();
            }
        }
    }

    /// <summary>Creates the integrated server and runs client frames until it started or failed to start.</summary>
    /// <returns>The notice that ended the wait.</returns>
    public IntegratedServerNotice Create()
    {
        int seen = Notices.Count;
        Control.CreateIntegratedServer(Receive);
        return WaitFor(seen, n => n.Kind is IntegratedServerNoticeKind.Started or IntegratedServerNoticeKind.StartFailed);
    }

    /// <summary>Destroys the integrated server and runs client frames until its Stopped notice arrives.</summary>
    /// <returns>The notice.</returns>
    public IntegratedServerNotice Destroy()
    {
        int seen = Notices.Count;
        Control.DestroyIntegratedServer();
        return WaitForStop(seen);
    }

    /// <summary>Runs client frames until the next Stopped notice after the given count of notices.</summary>
    /// <param name="seen">The number of notices already received before the wait.</param>
    /// <returns>The notice.</returns>
    public IntegratedServerNotice WaitForStop(int seen) => WaitFor(seen, n => n.Kind is IntegratedServerNoticeKind.Stopped or IntegratedServerNoticeKind.StartFailed);

    /// <summary>Runs client frames during a real time.</summary>
    /// <param name="duration">How long to run.</param>
    public void Run(TimeSpan duration)
    {
        DateTime end = DateTime.UtcNow + duration;
        while (DateTime.UtcNow < end)
        {
            Frame();
        }
    }

    /// <summary>Runs client frames until a condition holds.</summary>
    /// <param name="condition">The condition, tested after each frame.</param>
    /// <param name="what">What the test waits for, for the failure message.</param>
    public void RunUntil(Func<bool> condition, string what)
    {
        DateTime end = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > end)
            {
                throw new TimeoutException($"Timed out waiting for {what}.");
            }

            Frame();
        }
    }

    private IntegratedServerNotice WaitFor(int seen, Func<IntegratedServerNotice, bool> match)
    {
        IntegratedServerNotice? found = null;
        RunUntil(() => (found = Notices.Skip(seen).FirstOrDefault(match)) is not null, "a notice of the integrated server");
        return found!;
    }

    private void Frame()
    {
        _engine.MainContext.RunFrame();
        Thread.Sleep(1);
    }

    private void Receive(IntegratedServerNotice notice)
    {
        lock (_notices)
        {
            _notices.Add(notice);
        }
    }
}
