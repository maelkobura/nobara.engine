// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;
using Nobara.Blocks;
using Nobara.Blocks.Build;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Loading;
using Nobara.Core.Logging;
using Nobara.Entity;
using Nobara.Entity.Build;
using Nobara.Game;
using Nobara.Items;
using Nobara.Items.Build;
using Nobara.ResourceCompiler;
using Nobara.ResourceCompiler.Nof;
using Nobara.Voxel;
using F = Nobara.Formats;

namespace Nobara.Save.Tests.Support;

/// <summary>
/// Starts an engine with nSave and the modules it depends on, a test module
/// that registers <see cref="Backends"/>, and the real modules of
/// <see cref="Modules"/>, such as a backend extension, in a temporary folder.
/// </summary>
public sealed class SaveHarness : IDisposable
{
    /// <summary>The identifier of the test module, which registers <see cref="Backends"/> and holds the probe.</summary>
    public const string TestModuleId = "example.save";

    /// <summary>The initial state of the server, from the test module: it starts a world session when <see cref="WithSession"/> is set.</summary>
    public const string PlayStateId = "state:example.save.play";

    // The modules nSave depends on, in an order where each one follows its dependencies.
    private static readonly (string Id, Type Module)[] Platform =
    [
        ("nobara.game", typeof(GameModule)),
        ("nobara.context", typeof(ContextModule)),
        ("nobara.entity", typeof(EntityModule)),
        ("nobara.items", typeof(ItemsModule)),
        ("nobara.blocks", typeof(BlocksModule)),
        ("nobara.voxel", typeof(VoxelModule)),
        (SaveModule.ModuleId, typeof(SaveModule)),
    ];

    private readonly List<F.SettingValue> _settings = [];

    /// <summary>Initializes a new instance of the <see cref="SaveHarness"/> class.</summary>
    public SaveHarness()
    {
        Root = Path.Combine(Path.GetTempPath(), "nobara-save-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    /// <summary>Gets the root of the engine paths.</summary>
    public string Root { get; }

    /// <summary>Gets the clock of the engine, which <see cref="Tick"/> advances by one tick.</summary>
    public ManualClock Clock { get; } = new();

    /// <summary>Gets the journal.</summary>
    public MemoryLogSink Log { get; } = new();

    /// <summary>Gets the backends that the test module registers, in order.</summary>
    public List<IStorageBackend> Backends { get; } = [];

    /// <summary>Gets the real modules to load besides nSave, by identifier and module type.</summary>
    public List<(string Id, Type Module)> Modules { get; } = [];

    /// <summary>Gets the context of the test module once the engine is loaded.</summary>
    public ModuleContext Context { get; private set; } = null!;

    /// <summary>Gets or sets whether the server starts a world session, so that entity worlds exist.</summary>
    public bool WithSession { get; set; }

    /// <summary>Gets or sets the compiled resources of the test module (<see cref="Compile"/>), or <see langword="null"/> for none.</summary>
    public byte[]? Resources { get; set; }

    /// <summary>Gets or sets what the test module does while it initializes, after it registered the backends.</summary>
    public Action<ModuleContext>? OnInitialize { get; set; }

    /// <summary>Sets a distribution value of a configuration key.</summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    /// <returns>The harness.</returns>
    public SaveHarness Setting(string key, string value)
    {
        _settings.Add(new F.SettingValue { Key = key, Operation = F.SettingValue.Types.Operation.Set, Value = value });
        return this;
    }

    /// <summary>Loads and starts a server engine.</summary>
    /// <returns>The engine.</returns>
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
        distribution.States = new F.InitialStates { Server = PlayStateId };
        distribution.Settings.AddRange(_settings);
        foreach (string id in Platform.Select(m => m.Id).Concat(Modules.Select(m => m.Id)).Append(TestModuleId))
        {
            distribution.Modules.Add(new F.DistributionModule { Id = id, Version = "1.0.0", Hash = ByteString.CopyFrom(new byte[32]) });
        }

        Engine engine = Engine.Load(new EngineOptions
        {
            Side = Side.Server,
            DistributionManifest = distribution.ToByteArray(),
            ModuleSource = new Source(this),
            Paths = EnginePaths.At(Root),
            FramePacing = FramePacing.Free,
            TimeProvider = Clock,
            LogToConsole = false,
            LogToFile = false,
            LogSinks = [Log],
            MinimumLogLevel = LogLevel.Debug,
        });
        try
        {
            engine.MainContext.Start();
            for (int frame = 0; WithSession && frame < 10 && Context.Resolve<IWorldSessions>().State != SessionState.Active; frame++)
            {
                Tick(engine);
            }
        }
        catch
        {
            engine.Dispose();
            throw;
        }

        return engine;
    }

    /// <summary>Runs one frame, one tick later.</summary>
    /// <param name="engine">The engine.</param>
    public void Tick(Engine engine)
    {
        Clock.Advance(TimeSpan.FromSeconds(1.0 / 30));
        engine.MainContext.RunFrame();
    }

    /// <summary>Compiles resources of the test module, such as blocks and entities.</summary>
    /// <param name="body">The elements of one <c>.nof</c> file of the namespace <c>Example/Save</c>.</param>
    /// <returns>The bundle, for <see cref="Resources"/>.</returns>
    public static byte[] Compile(string body)
    {
        string root = Path.Combine(Path.GetTempPath(), "nobara-save-resources", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "content.nof"), $"<Nobara version=\"1.0.0\" namespace=\"Example/Save\">{body}</Nobara>");
            var compiler = new ResourceCompiler.ResourceCompiler(new ResourceCompilerOptions
            {
                ModuleId = TestModuleId,
                ResourcesDirectory = root,
                Dependencies =
                [
                    CompiledModule.FromAssembly(typeof(ItemsModule).Assembly.Location)!,
                    CompiledModule.FromAssembly(typeof(BlocksModule).Assembly.Location)!,
                    CompiledModule.FromAssembly(typeof(EntityModule).Assembly.Location)!,
                ],
                Plugins = [new ItemPlugin(), new BlockPlugin(), new EntityPlugin()],
            });
            CompilationResult result = compiler.Compile(Directory.EnumerateFiles(root, "*.nof"));
            if (!result.Success) throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
            return result.Bundle!.ToByteArray();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A file still open; the temporary folder is left behind.
        }
    }

    private static byte[] Embedded(Type module)
    {
        using Stream stream = module.Assembly.GetManifestResourceStream(AssemblyModuleSource.ManifestResource)!;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private byte[] TestManifest()
    {
        var manifest = new F.ModuleManifest { Format = 1, Id = TestModuleId, Version = "1.0.0", Level = F.Level.Platform, Side = F.Side.Server, BackendOf = SaveModule.ModuleId };
        foreach ((string id, _) in Platform) manifest.Dependencies.Add(new F.Dependency { Id = id, Range = "^1.0" });
        foreach ((string id, _) in Modules) manifest.Dependencies.Add(new F.Dependency { Id = id, Range = "^1.0", Optional = true });
        manifest.States.Add(new F.StateDeclaration { Id = PlayStateId });
        return manifest.ToByteArray();
    }

    private static F.Loop StandardLoop()
    {
        var loop = new F.Loop { TickRate = 30 };
        loop.Phases.Add(new F.Phase { Name = "Input" });
        loop.Phases.Add(new F.Phase { Name = "Simulation", Fixed = true });
        loop.Phases.Add(new F.Phase { Name = "PostSimulation" });
        return loop;
    }

    private Type? RealModule(string id) =>
        Platform.Concat(Modules).FirstOrDefault(m => m.Id == id).Module;

    private sealed class Source(SaveHarness harness) : IModuleSource
    {
        public ModuleImage Discover(ExpectedModule module)
        {
            Type? real = harness.RealModule(module.Id);
            byte[] manifest = real is null ? harness.TestManifest() : Embedded(real);
            return new ModuleImage(module.Id, "memory:" + module.Id, manifest);
        }

        public LoadedModule Load(ModuleImage image)
        {
            Type? real = harness.RealModule(image.Id);
            return real is null
                ? new LoadedModule(
                    typeof(SaveHarness).Assembly,
                    () => new TestModule(harness),
                    name => name == "nobara/resources.pb" && harness.Resources is not null ? new MemoryStream(harness.Resources) : null)
                : new LoadedModule(real.Assembly, () => (IModule)Activator.CreateInstance(real)!);
        }
    }

    private sealed class TestModule(SaveHarness harness) : IModule
    {
        public void Register(ModuleContext context) => harness.Context = context;

        public void Initialize(ModuleContext context)
        {
            foreach (IStorageBackend backend in harness.Backends)
            {
                context.Resolve<IStorageBackends>().Register(context, backend);
            }

            IWorldSessions sessions = context.Resolve<IWorldSessions>();
            context.Resolve<IStateStack>().Register(context, PlayStateId, () => new PlayState(harness.WithSession ? sessions : null));
            harness.OnInitialize?.Invoke(context);
        }
    }

    /// <summary>The initial state of the server, which starts a world session when the harness asks for one.</summary>
    private sealed class PlayState(IWorldSessions? sessions) : ApplicationState
    {
        public override void Enter() => sessions?.Start();
    }
}

/// <summary>A journal sink that keeps its entries in memory.</summary>
public sealed class MemoryLogSink : ILogSink
{
    private readonly List<LogEntry> _entries = [];

    /// <summary>Gets the entries written so far.</summary>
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

    /// <inheritdoc/>
    public void Write(in LogEntry entry)
    {
        lock (_entries)
        {
            _entries.Add(entry);
        }
    }

    /// <inheritdoc/>
    public void Flush()
    {
    }
}

/// <summary>A clock that moves only when a test advances it.</summary>
public sealed class ManualClock : TimeProvider
{
    private long _ticks;

    /// <inheritdoc/>
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    /// <inheritdoc/>
    public override long GetTimestamp() => Interlocked.Read(ref _ticks);

    /// <summary>Moves the clock forward.</summary>
    /// <param name="time">The time.</param>
    public void Advance(TimeSpan time) => Interlocked.Add(ref _ticks, time.Ticks);
}
