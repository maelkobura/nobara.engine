// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Reflection;
using Google.Protobuf;
using Nobara.Core;
using Nobara.Core.Loading;
using Nobara.Core.Logging;
using Nobara.Core.Loop;
using Nobara.Graphics;
using Nobara.Input;
using Nobara.Input.Build;
using Nobara.ResourceCompiler;
using Nobara.ResourceCompiler.Nof;
using F = Nobara.Formats;

namespace Nobara.Frames.Null.Tests.Support;

/// <summary>
/// An engine whose modules live in memory: the real nFrames, nFrames.Null,
/// and nInput, the real nGraphics with a graphics backend of the test when
/// asked, another window backend when asked, and a game module with one
/// action, whose steps run the code a test gives them.
/// </summary>
internal sealed class NullHarness : IDisposable
{
    public const string Game = "example.game";
    public const string OtherWindow = "example.window";
    public const string FakeGraphics = "example.graphics";
    public const string Jump = "inputaction:example.input.jump";

    private static readonly Lazy<byte[]> Resources = new(CompileResources);

    private readonly List<F.SettingValue> _settings = [];

    public NullHarness()
    {
        Root = Path.Combine(Path.GetTempPath(), "nobara-frames-null-tests", Guid.NewGuid().ToString("N"));
    }

    /// <summary>Gets the scratch folder of the data folders.</summary>
    public string Root { get; }

    /// <summary>Gets the clock of the loop, which only the test moves; the null backend paces frames on real time.</summary>
    public ManualClock Clock { get; } = new();

    /// <summary>Gets the messages the engine logged.</summary>
    public MemoryLogSink Log { get; } = new();

    /// <summary>Gets or sets whether another window backend registers before the null backend.</summary>
    public bool WithOtherWindow { get; set; }

    /// <summary>Gets or sets whether the distribution holds nGraphics and a graphics backend.</summary>
    public bool WithGraphics { get; set; }

    /// <summary>Gets or sets whether the game module reserves <c>core.contexts</c>, which lets it intercept stop requests.</summary>
    public bool ReservesContexts { get; set; }

    /// <summary>Gets or sets what sets up the game module.</summary>
    public Action<Probe>? Behavior { get; set; }

    /// <summary>Gets the game module, once loaded.</summary>
    public Probe Probe { get; private set; } = null!;

    /// <summary>Gets the service of the null backend.</summary>
    public INullWindow Window => Probe.Context.Resolve<INullWindow>();

    /// <summary>Gives a configuration key a default of the distribution.</summary>
    public NullHarness Setting(string key, string value)
    {
        _settings.RemoveAll(s => s.Key == key);
        _settings.Add(new F.SettingValue { Key = key, Operation = F.SettingValue.Types.Operation.Default, Value = value });
        return this;
    }

    /// <summary>Loads and starts the engine.</summary>
    public Engine Start()
    {
        var distribution = new F.DistributionManifest
        {
            Format = 1,
            Id = "example",
            Name = "Example",
            Version = "0.1.0",
            ErrorPolicy = new F.ErrorPolicy { DefaultPolicy = F.Policy.Stop },
            Loop = StandardLoop(),
        };
        distribution.Settings.AddRange(_settings);
        foreach (string id in ModuleIds())
        {
            distribution.Modules.Add(new F.DistributionModule { Id = id, Version = "1.0.0", Hash = ByteString.CopyFrom(new byte[32]) });
        }

        Engine engine = Engine.Load(new EngineOptions
        {
            Side = Side.Client,
            DistributionManifest = distribution.ToByteArray(),
            ModuleSource = new Source(this),
            Paths = EnginePaths.At(Root),
            TimeProvider = Clock,
            FramePacing = FramePacing.Free,
            LogToConsole = false,
            LogToFile = false,
            LogSinks = [Log],
            MinimumLogLevel = LogLevel.Debug,
        });
        try
        {
            engine.MainContext.Start();
        }
        catch
        {
            engine.Dispose();
            throw;
        }

        return engine;
    }

    /// <summary>Runs one frame that lasts one tick on the clock of the loop: 1/30 s.</summary>
    public void Frame(Engine engine)
    {
        Clock.Advance(TimeSpan.FromSeconds(1.0 / 30));
        engine.MainContext.RunFrame();
    }

    public void Dispose()
    {
        if (Directory.Exists(Root))
        {
            Directory.Delete(Root, recursive: true);
        }
    }

    private IEnumerable<string> ModuleIds()
    {
        yield return "nobara.frames";
        if (WithOtherWindow)
        {
            yield return OtherWindow;
        }

        yield return "nobara.frames.null";
        yield return InputModule.ModuleId;
        if (WithGraphics)
        {
            yield return "nobara.graphics";
            yield return FakeGraphics;
        }

        yield return Game;
    }

    private static F.Loop StandardLoop()
    {
        var loop = new F.Loop { TickRate = 30 };
        loop.Phases.Add(new F.Phase { Name = "Input" });
        loop.Phases.Add(new F.Phase { Name = "Simulation", Fixed = true });
        loop.Phases.Add(new F.Phase { Name = "Render", Side = F.Side.Client });
        return loop;
    }

    private static byte[] CompileResources()
    {
        const string nof = """
            <Nobara version="1.0.0" namespace="Example/Input">
              <InputMap><Name>OnFoot</Name><Content><Active>true</Active></Content></InputMap>
              <InputAction>
                <Name>Jump</Name>
                <Content><Value>Button</Value><Map>inputmap:example.input.onfoot</Map><Bindings><Key>Key.Space</Key></Bindings></Content>
              </InputAction>
            </Nobara>
            """;
        string root = Path.Combine(Path.GetTempPath(), "nobara-frames-null-tests", "nof-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "input.nof"), nof);
            var compiler = new ResourceCompiler.ResourceCompiler(new ResourceCompilerOptions
            {
                ModuleId = Game,
                ResourcesDirectory = root,
                Dependencies = [CompiledModule.FromAssembly(typeof(InputModule).Assembly.Location)!],
                Plugins = [new InputPlugin()],
            });
            CompilationResult result = compiler.Compile(Directory.EnumerateFiles(root, "*.nof"));
            Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
            return result.Bundle!.ToByteArray();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // The manifest that the SDK compiled from module.nobara, so the tests read the real keys.
    private static byte[] Embedded(Assembly assembly)
    {
        using Stream stream = assembly.GetManifestResourceStream(AssemblyModuleSource.ManifestResource)
            ?? throw new InvalidOperationException($"{assembly.GetName().Name} embeds no compiled manifest.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static F.ModuleManifest BackendManifest(string id, string of)
    {
        var manifest = new F.ModuleManifest { Format = 1, Id = id, Version = "1.0.0", Level = F.Level.Platform, Side = F.Side.Client, BackendOf = of };
        manifest.Dependencies.Add(new F.Dependency { Id = of, Range = "^1.0" });
        return manifest;
    }

    private F.ModuleManifest GameManifest()
    {
        var manifest = new F.ModuleManifest { Format = 1, Id = Game, Version = "1.0.0", Level = F.Level.Game, Side = F.Side.Client };
        manifest.Dependencies.Add(new F.Dependency { Id = "nobara.frames", Range = "^1.0" });
        manifest.Dependencies.Add(new F.Dependency { Id = "nobara.frames.null", Range = "^1.0" });
        manifest.Dependencies.Add(new F.Dependency { Id = InputModule.ModuleId, Range = "^1.0" });
        if (ReservesContexts)
        {
            manifest.Reserves.Add("core.contexts");
        }

        return manifest;
    }

    private sealed class Source(NullHarness harness) : IModuleSource
    {
        public ModuleImage Discover(ExpectedModule module)
        {
            byte[] manifest = module.Id switch
            {
                "nobara.frames" => Embedded(typeof(FramesModule).Assembly),
                "nobara.frames.null" => Embedded(typeof(NullModule).Assembly),
                "nobara.graphics" => Embedded(typeof(GraphicsModule).Assembly),
                InputModule.ModuleId => Embedded(typeof(InputModule).Assembly),
                OtherWindow => BackendManifest(OtherWindow, "nobara.frames").ToByteArray(),
                FakeGraphics => BackendManifest(FakeGraphics, "nobara.graphics").ToByteArray(),
                _ => harness.GameManifest().ToByteArray(),
            };
            return new ModuleImage(module.Id, "memory:" + module.Id, manifest);
        }

        public LoadedModule Load(ModuleImage image) => image.Id switch
        {
            "nobara.frames" => new LoadedModule(typeof(FramesModule).Assembly, () => new FramesModule()),
            "nobara.frames.null" => new LoadedModule(typeof(NullModule).Assembly, () => new NullModule()),
            "nobara.graphics" => new LoadedModule(typeof(GraphicsModule).Assembly, () => new GraphicsModule()),
            InputModule.ModuleId => new LoadedModule(typeof(InputModule).Assembly, () => new InputModule()),
            OtherWindow => new LoadedModule(null, () => new OtherWindowModule()),
            FakeGraphics => new LoadedModule(null, () => new FakeGraphicsModule()),
            _ => new LoadedModule(
                null,
                () =>
                {
                    var probe = new Probe();
                    harness.Probe = probe;
                    harness.Behavior?.Invoke(probe);
                    return probe;
                },
                name => name == "nobara/resources.pb" ? new MemoryStream(Resources.Value) : null),
        };
    }

    /// <summary>The module of another window backend, <c>other</c>, which registers before the null backend.</summary>
    private sealed class OtherWindowModule : IModule
    {
        public void Initialize(ModuleContext context) => context.Resolve<IWindowBackends>().Register(context, new OtherBackend());
    }

    /// <summary>A graphics backend that must never be asked for a device on a window without a display.</summary>
    private sealed class FakeGraphicsModule : IModule
    {
        public void Initialize(ModuleContext context) => context.Resolve<IGraphicsBackends>().Register(context, new RefusedGraphicsBackend());
    }

    private sealed class RefusedGraphicsBackend : IGraphicsBackend
    {
        public string Name => "fake";

        public GraphicsDevice CreateDevice(IWindow window, in GraphicsDeviceOptions options) =>
            throw new InvalidOperationException("nGraphics asked for a device on a window without a display.");
    }
}

/// <summary>A window backend that nothing in these tests chooses: it fails when used.</summary>
internal sealed class OtherBackend : IWindowBackend
{
    public string Name => "other";

    public IReadOnlyList<MonitorInfo> GetMonitors() => throw new InvalidOperationException("The other backend is not the one chosen.");

    public IBackendWindow CreateWindow(string title, WindowSize size) => throw new InvalidOperationException("The other backend is not the one chosen.");

    public TimeSpan PumpEvents(IWindowEventSink sink, TimeSpan wait) => TimeSpan.Zero;

    public string GetKeyName(Scancode scancode) => string.Empty;

    public void Dispose()
    {
    }
}

/// <summary>The game module: it has a layer of nInput and samples it at each tick.</summary>
internal sealed class Probe : IModule, IPhaseHandler
{
    public ModuleContext Context { get; private set; } = null!;

    public IInputSystem Input { get; private set; } = null!;

    public InputLayer Layer { get; private set; } = null!;

    public InputSampler Sampler { get; private set; } = null!;

    /// <summary>Gets what the tick read of the jump action, one entry per tick.</summary>
    public List<ActionState> Jumps { get; } = new(1024);

    public Action<Probe>? OnRegister { get; set; }

    public void Register(ModuleContext context)
    {
        Context = context;
        context.Loop.Subscribe("Simulation", this);
        OnRegister?.Invoke(this);
    }

    public void Initialize(ModuleContext context)
    {
        Input = context.Resolve<IInputSystem>();
    }

    public void Start(ModuleContext context)
    {
        Layer = Input.AddLayer(context, new InputLayerOptions { Name = "game", Priority = InputLayerPriority.Game });
        Sampler = Layer.CreateSampler();
    }

    public void Run(in PhaseTime time)
    {
        Sampler.Sample();
        Jumps.Add(Sampler.Read(Input.GetAction(NullHarness.Jump)));
    }
}

/// <summary>A clock that moves only when the test advances it.</summary>
internal sealed class ManualClock : TimeProvider
{
    private long _ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Interlocked.Read(ref _ticks);

    public void Advance(TimeSpan time) => Interlocked.Add(ref _ticks, time.Ticks);
}

/// <summary>Keeps the messages logged by the engine.</summary>
internal sealed class MemoryLogSink : ILogSink
{
    private readonly List<LogEntry> _entries = [];

    public IReadOnlyList<LogEntry> Entries
    {
        get
        {
            lock (_entries)
            {
                return _entries.ToArray();
            }
        }
    }

    public void Write(in LogEntry entry)
    {
        lock (_entries)
        {
            _entries.Add(entry);
        }
    }

    public void Flush()
    {
    }
}
