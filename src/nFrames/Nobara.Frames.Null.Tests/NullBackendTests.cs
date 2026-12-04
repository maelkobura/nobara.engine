// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using Nobara.Core;
using Nobara.Frames.Null.Tests.Support;
using Nobara.Input;

namespace Nobara.Frames.Null.Tests;

/// <summary>nFrames and nInput on the null backend: no window, no display, events queued by the test.</summary>
public sealed class NullBackendTests : IDisposable
{
    private readonly NullHarness _harness = new();

    public NullBackendTests()
    {
        // No wait between frames, unless a test asks for one.
        _harness.Setting(NullSettings.FrameRate, "0");
    }

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void Starts_nFrames_and_nInput_on_a_window_without_a_display()
    {
        using Engine engine = _harness.Start();
        IWindowSystem windows = _harness.Probe.Context.Resolve<IWindowSystem>();

        Assert.Equal("null", windows.BackendName);
        Assert.True(_harness.Window.InUse);
        IWindow window = windows.MainWindow;
        Assert.False(window.HasDisplay);
        Assert.Equal(NativeSurfaceKind.None, window.Surface.Kind);
        Assert.Null(window.OpenGL);
        Assert.Equal(new WindowSize(1280, 720), window.Size);
        Assert.Equal(WindowMode.Windowed, window.Mode);
        Assert.True(window.HasFocus);
        MonitorInfo monitor = Assert.Single(windows.Monitors);
        Assert.Equal("Null display", monitor.Name);
        Assert.Equal("Z", windows.Input.GetKeyName(Scancode.Z));
        Assert.Equal("4", windows.Input.GetKeyName(Scancode.Digit4));

        _harness.Frame(engine);
        Assert.Single(_harness.Probe.Jumps);
    }

    [Fact]
    public void Is_chosen_by_its_name_when_another_backend_registers_first()
    {
        _harness.WithOtherWindow = true;
        _harness.Setting(FramesSettings.Backend, "NULL");

        using Engine engine = _harness.Start();

        Assert.Equal("null", _harness.Probe.Context.Resolve<IWindowSystem>().BackendName);
        Assert.Contains(_harness.Log.Entries, e => e.Message.Contains("Window created by backend 'null'", StringComparison.Ordinal));
    }

    [Fact]
    public void Shows_the_display_modes_of_the_configuration_on_its_virtual_monitor()
    {
        _harness.Setting(FramesSettings.Mode, "exclusive").Setting(FramesSettings.FullscreenWidth, "1280").Setting(FramesSettings.FullscreenHeight, "720");
        using Engine engine = _harness.Start();
        IWindow window = _harness.Probe.Context.Resolve<IWindowSystem>().MainWindow;
        Assert.Equal(WindowMode.Exclusive, window.Mode);
        Assert.Equal(new VideoMode(1280, 720, 60), window.ExclusiveMode);
        Assert.Equal(new WindowSize(1280, 720), window.PixelSize);

        var events = new List<WindowEventKind>();
        using WindowSubscription subscription = _harness.Probe.Context.Resolve<IWindowSystem>().Subscribe(_harness.Probe.Context, e => events.Add(e.Kind));
        _harness.Probe.Context.Settings.Set(FramesSettings.Mode, "borderless");
        _harness.Frame(engine); // the change reaches nFrames at the end of the frame
        _harness.Frame(engine);

        Assert.Equal(WindowMode.Borderless, window.Mode);
        Assert.Equal(new WindowSize(1920, 1080), window.Size);
        Assert.Equal([WindowEventKind.ModeChanged, WindowEventKind.Resized], events);
    }

    [Fact]
    public void Delivers_queued_window_events_at_the_next_frame()
    {
        using Engine engine = _harness.Start();
        IWindowSystem windows = _harness.Probe.Context.Resolve<IWindowSystem>();
        var events = new List<WindowEventKind>();
        using WindowSubscription subscription = windows.Subscribe(_harness.Probe.Context, e => events.Add(e.Kind));

        _harness.Window.Resize(new WindowSize(800, 600), 2f);
        _harness.Window.SetFocus(false);
        _harness.Window.SetMinimized(true);
        _harness.Window.SendLifecycle(WindowEventKind.Suspending);
        Assert.Empty(events);
        _harness.Frame(engine);

        Assert.Equal([WindowEventKind.Resized, WindowEventKind.ScaleChanged, WindowEventKind.FocusLost, WindowEventKind.Minimized, WindowEventKind.Suspending], events);
        IWindow window = windows.MainWindow;
        Assert.Equal(new WindowSize(800, 600), window.Size);
        Assert.Equal(new WindowSize(1600, 1200), window.PixelSize);
        Assert.Equal(2f, window.Scale);
        Assert.False(window.HasFocus);
        Assert.True(window.IsMinimized);

        events.Clear();
        _harness.Window.SetMinimized(false);
        _harness.Window.SetFocus(true);
        _harness.Window.SendLifecycle(WindowEventKind.Resumed);
        _harness.Frame(engine);
        Assert.Equal([WindowEventKind.Restored, WindowEventKind.FocusGained, WindowEventKind.Resumed], events);
        Assert.Throws<ArgumentOutOfRangeException>(() => _harness.Window.SendLifecycle(WindowEventKind.Resized));
        Assert.Throws<ArgumentOutOfRangeException>(() => _harness.Window.Resize(new WindowSize(0, 600)));
    }

    [Fact]
    public void A_queued_close_request_reaches_the_module_that_intercepts_stop_requests()
    {
        int intercepted = 0;
        _harness.ReservesContexts = true;
        _harness.Behavior = p => p.OnRegister = probe => probe.Context.InterceptStopRequests(() => intercepted++);
        using Engine engine = _harness.Start();

        _harness.Window.RequestClose();
        _harness.Frame(engine);
        _harness.Frame(engine); // the core hands the request to the interceptor at the start of the next frame

        Assert.Equal(1, intercepted);
        Assert.False(engine.MainContext.IsStopRequested);
    }

    [Fact]
    public void A_queued_close_request_stops_the_context_without_an_interceptor()
    {
        using Engine engine = _harness.Start();

        _harness.Window.RequestClose();
        _harness.Frame(engine);

        Assert.True(engine.MainContext.IsStopRequested);
    }

    [Fact]
    public void A_queued_key_is_read_by_an_action_of_nInput_at_the_next_tick()
    {
        using Engine engine = _harness.Start();
        _harness.Frame(engine);

        _harness.Window.Key(Scancode.Space, down: true);
        _harness.Frame(engine);
        _harness.Window.Key(Scancode.Space, down: false);
        _harness.Frame(engine);

        List<ActionState> jumps = _harness.Probe.Jumps;
        Assert.Equal(3, jumps.Count);
        Assert.False(jumps[0].IsHeld);
        Assert.True(jumps[1].WasPressed);
        Assert.True(jumps[1].IsHeld);
        Assert.True(jumps[2].WasReleased);
        Assert.False(jumps[2].IsHeld);
    }

    [Fact]
    public void Delivers_queued_text_and_raw_events_in_order()
    {
        using Engine engine = _harness.Start();
        IRawInput input = _harness.Probe.Context.Resolve<IWindowSystem>().Input;

        _harness.Window.Text("é");
        _harness.Window.Input(RawInputEvent.MouseMotion(10, 20, 3, -1));
        _harness.Window.Input(RawInputEvent.MouseButtonEvent(true, MouseButton.Left, 1, 10, 20));
        _harness.Frame(engine);

        RawInputEvent[] events = input.Events.ToArray();
        Assert.Equal([RawInputKind.TextInput, RawInputKind.MouseMotion, RawInputKind.MouseButtonDown], events.Select(e => e.Kind));
        Assert.Equal("é", input.GetText(events[0]).ToString());
        Assert.Equal(3, events[1].DeltaX);
    }

    [Fact]
    public void Events_queued_from_another_thread_arrive_at_the_next_frame()
    {
        using Engine engine = _harness.Start();
        Thread[] threads = [.. Enumerable.Range(0, 4).Select(_ => new Thread(() =>
        {
            for (int i = 0; i < 250; i++)
            {
                _harness.Window.Input(RawInputEvent.MouseMotion(0, 0, 1, 0));
            }
        }))];
        foreach (Thread thread in threads)
        {
            thread.Start();
        }

        foreach (Thread thread in threads)
        {
            thread.Join();
        }

        _harness.Frame(engine);

        Assert.Equal(1000, _harness.Probe.Context.Resolve<IWindowSystem>().Input.Events.Length);
    }

    [Fact]
    public void Paces_frames_at_the_frame_rate_of_its_key_and_follows_a_change()
    {
        _harness.Setting(NullSettings.FrameRate, "50");
        using Engine engine = _harness.Start();
        _harness.Frame(engine);

        var watch = Stopwatch.StartNew();
        for (int i = 0; i < 10; i++)
        {
            _harness.Frame(engine);
        }

        // Ten frames at 50 per second follow a schedule of 200 ms. The frame before the watch may have
        // ended late, by up to the 50 ms that the backend catches up on: ten frames take at least 150 ms,
        // far more than without a limit.
        Assert.True(watch.Elapsed >= TimeSpan.FromMilliseconds(145), $"Ten frames took {watch.Elapsed.TotalMilliseconds} ms.");

        _harness.Probe.Context.Settings.Set(NullSettings.FrameRate, 0);
        _harness.Frame(engine); // the change reaches the backend at the end of the frame
        watch.Restart();
        for (int i = 0; i < 10; i++)
        {
            _harness.Frame(engine);
        }

        Assert.True(watch.Elapsed < TimeSpan.FromMilliseconds(190), $"Ten frames without a limit took {watch.Elapsed.TotalMilliseconds} ms.");
    }

    [Fact]
    public void An_event_queued_during_the_wait_ends_it()
    {
        _harness.Setting(NullSettings.FrameRate, "1");
        using Engine engine = _harness.Start();
        _harness.Frame(engine); // sets the deadline of the next frame one second away

        var watch = Stopwatch.StartNew();
        using var timer = new Timer(_ => _harness.Window.Key(Scancode.Space, down: true), null, 50, Timeout.Infinite);
        _harness.Frame(engine);

        Assert.True(watch.Elapsed < TimeSpan.FromMilliseconds(800), $"The frame waited {watch.Elapsed.TotalMilliseconds} ms.");
        Assert.True(_harness.Probe.Jumps[^1].WasPressed);
    }

    [Fact]
    public void Graphics_refuses_the_null_backend_with_a_clear_message()
    {
        _harness.WithGraphics = true;

        EngineStopException stop = Assert.Throws<EngineStopException>(() => _harness.Start());

        Assert.Equal("nobara.graphics", stop.ModuleId);
        NotSupportedException refusal = Assert.IsType<NotSupportedException>(stop.InnerException);
        Assert.Equal(
            "nGraphics cannot run on the window backend 'null': its window has no display to render to. Set 'frames.backend' to a backend with a display, such as sdl2, or leave nobara.graphics and the modules that depend on it out of this build.",
            refusal.Message);
    }

    [Fact]
    public void A_frame_allocates_nothing_with_or_without_queued_input()
    {
        using Engine engine = _harness.Start();
        for (int i = 0; i < 4; i++)
        {
            Script();
            _harness.Frame(engine);
        }

        // The runtime may allocate now and then on this thread, such as while it compiles methods again: a round without allocation must come.
        long allocated = -1;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            allocated = 0;
            for (int i = 0; i < 20; i++)
            {
                if (i % 2 == 0)
                {
                    Script();
                }

                long before = GC.GetAllocatedBytesForCurrentThread();
                _harness.Frame(engine);
                allocated += GC.GetAllocatedBytesForCurrentThread() - before;
            }
        }

        Assert.Equal(0, allocated);

        void Script()
        {
            _harness.Window.Key(Scancode.Space, down: true);
            _harness.Window.Input(RawInputEvent.MouseMotion(5, 5, 1, 1));
            _harness.Window.Key(Scancode.Space, down: false);
        }
    }
}
