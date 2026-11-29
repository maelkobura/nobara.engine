// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using Nobara.Core;
using Nobara.Core.Logging;

namespace Nobara.Frames.Null;

/// <summary>
/// The null window backend: a window without a display on one virtual
/// monitor, events that callers queue instead of an operating system, and a
/// pace for the frames, which no display paces.
/// </summary>
internal sealed class NullBackend : IWindowBackend, INullWindow
{
    /// <summary>The name of the backend, which <c>frames.backend</c> uses.</summary>
    public const string BackendName = "null";

    /// <summary>The virtual monitor: a 1920 by 1080 display at 60 Hz, with a few video modes.</summary>
    public static readonly MonitorInfo Display = new(
        0,
        "Null display",
        new WindowRect(0, 0, 1920, 1080),
        new VideoMode(1920, 1080, 60),
        [new VideoMode(3840, 2160, 60), new VideoMode(2560, 1440, 60), new VideoMode(1920, 1080, 60), new VideoMode(1280, 720, 60)],
        1f);

    private static readonly IReadOnlyList<MonitorInfo> Monitors = [Display];

    private readonly ConcurrentQueue<Injected> _pending = new();
    private readonly ManualResetEventSlim _wake = new();
    /// <summary>The longest delay that later frames make up for by not waiting.</summary>
    private static readonly TimeSpan MaxLag = TimeSpan.FromMilliseconds(50);

    private readonly TimeProvider _time;
    private readonly Logger _logger;
    private readonly long _maxLag;
    private Dictionary<Scancode, string>? _keyNames;
    private NullWindow? _window;
    private long _interval;
    private long _next;
    private volatile bool _inUse;
    private volatile bool _disposed;

    public NullBackend(TimeProvider time, Logger logger)
    {
        _time = time;
        _logger = logger;
        _maxLag = (long)(MaxLag.TotalSeconds * time.TimestampFrequency);
    }

    public string Name => BackendName;

    public bool InUse => _inUse;

    /// <summary>Gets the window, once created.</summary>
    public NullWindow? Window => _window;

    /// <summary>Sets the highest number of frames per second; 0 for no limit. Set it on the loop thread.</summary>
    public int FrameRate
    {
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _interval = value == 0 ? 0 : (long)Math.Round((double)_time.TimestampFrequency / value);
        }
    }

    public IReadOnlyList<MonitorInfo> GetMonitors() => Monitors;

    public IBackendWindow CreateWindow(string title, WindowSize size)
    {
        _window = new NullWindow(title, size);
        _inUse = true;
        _logger.Info(_interval == 0
            ? "The null window backend runs frames without a limit."
            : $"The null window backend runs at most {_time.TimestampFrequency / (double)_interval:0.##} frames per second.");
        return _window;
    }

    /// <summary>
    /// Waits as long as nFrames asks, and at least until the frame rate allows
    /// the next frame, unless an event is queued meanwhile; then hands every
    /// queued event to <paramref name="sink"/>.
    /// </summary>
    [HotPath]
    public TimeSpan PumpEvents(IWindowEventSink sink, TimeSpan wait)
    {
        long now = _time.GetTimestamp();
        TimeSpan pace = _interval > 0 && _next > now ? _time.GetElapsedTime(now, _next) : TimeSpan.Zero;
        TimeSpan longest = wait > pace ? wait : pace;
        TimeSpan waited = TimeSpan.Zero;
        if (longest > TimeSpan.Zero)
        {
            // Events queued before the wait wait with it; one queued during the wait ends it.
            _wake.Reset();
            _wake.Wait((int)Math.Ceiling(longest.TotalMilliseconds));
            waited = _time.GetElapsedTime(now);
        }

        if (_interval > 0)
        {
            // Deadlines follow a fixed schedule: a frame that the timer of the operating system woke late
            // shortens the waits of the next ones, so the rate holds on average. A frame later than
            // MaxLag starts a new schedule rather than running a long burst of frames. A wait that an
            // event ended early leaves the deadline as it is.
            now = _time.GetTimestamp();
            if (now >= _next)
            {
                _next = now - _next < Math.Max(_interval, _maxLag) ? _next + _interval : now + _interval;
            }
        }

        while (_pending.TryDequeue(out Injected e))
        {
            Deliver(sink, e);
        }

        return waited;
    }

    public string GetKeyName(Scancode scancode)
    {
        _keyNames ??= KeyNames();
        return _keyNames.GetValueOrDefault(scancode, string.Empty);
    }

    public void Resize(WindowSize size, float scale = 1f)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size.Width, nameof(size));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size.Height, nameof(size));
        if (!(scale > 0) || float.IsInfinity(scale))
        {
            throw new ArgumentOutOfRangeException(nameof(scale), scale, "The scale is a positive number of pixels per logical unit.");
        }

        Queue(new Injected(InjectedKind.Resize) { Size = size, Scale = scale });
    }

    public void SetFocus(bool focused) => Queue(new Injected(InjectedKind.Focus) { Flag = focused });

    public void SetMinimized(bool minimized) => Queue(new Injected(InjectedKind.Minimize) { Flag = minimized });

    public void RequestClose() => Queue(new Injected(InjectedKind.Close));

    public void SendLifecycle(WindowEventKind kind)
    {
        if (kind is not (WindowEventKind.Suspending or WindowEventKind.Resumed or WindowEventKind.SurfaceLost or WindowEventKind.SurfaceRecreated))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Only the events of the life cycle can be sent: Suspending, Resumed, SurfaceLost, SurfaceRecreated.");
        }

        Queue(new Injected(InjectedKind.Lifecycle) { Lifecycle = kind });
    }

    public void Input(RawInputEvent e, string? text = null) => Queue(new Injected(InjectedKind.Input) { Input = e, Text = text });

    public void Key(Scancode scancode, bool down, KeyModifiers modifiers = KeyModifiers.None) =>
        Input(RawInputEvent.Key(down, scancode, modifiers));

    public void Text(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Input(RawInputEvent.Text(), text);
    }

    public void Dispose()
    {
        _disposed = true;
        _inUse = false;
        _window?.Dispose();
        _window = null;
        _pending.Clear();
    }

    private void Queue(in Injected e)
    {
        if (_disposed)
        {
            return;
        }

        _pending.Enqueue(e);
        _wake.Set();
    }

    [HotPath]
    private void Deliver(IWindowEventSink sink, in Injected e)
    {
        NullWindow window = _window!;
        switch (e.Kind)
        {
            case InjectedKind.Resize:
                window.Resize(e.Size, e.Scale);
                sink.OnWindowEvent(WindowEventKind.Resized);
                break;
            case InjectedKind.Focus:
                window.HasFocus = e.Flag;
                sink.OnWindowEvent(e.Flag ? WindowEventKind.FocusGained : WindowEventKind.FocusLost);
                break;
            case InjectedKind.Minimize:
                window.IsMinimized = e.Flag;
                sink.OnWindowEvent(e.Flag ? WindowEventKind.Minimized : WindowEventKind.Restored);
                break;
            case InjectedKind.Close:
                sink.OnCloseRequested();
                break;
            case InjectedKind.Lifecycle:
                sink.OnWindowEvent(e.Lifecycle);
                break;
            case InjectedKind.Input:
                sink.OnInput(e.Input, e.Text);
                break;
        }
    }

    // The names of the keys on a US layout: digits as printed, other keys by the name of their scancode.
    private static Dictionary<Scancode, string> KeyNames()
    {
        var names = new Dictionary<Scancode, string>();
        foreach (Scancode scancode in Enum.GetValues<Scancode>())
        {
            if (scancode == Scancode.Unknown)
            {
                continue;
            }

            string name = scancode.ToString();
            names[scancode] = name.StartsWith("Digit", StringComparison.Ordinal) ? name["Digit".Length..] : name;
        }

        return names;
    }

    private enum InjectedKind : byte
    {
        Resize,
        Focus,
        Minimize,
        Close,
        Lifecycle,
        Input,
    }

    private readonly record struct Injected(InjectedKind Kind)
    {
        public WindowSize Size { get; init; }

        public float Scale { get; init; }

        public bool Flag { get; init; }

        public WindowEventKind Lifecycle { get; init; }

        public RawInputEvent Input { get; init; }

        public string? Text { get; init; }
    }
}
