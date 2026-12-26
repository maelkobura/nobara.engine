// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;
using Google.Protobuf.Reflection;
using Nobara.Blocks;
using Nobara.Blocks.Build;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Loading;
using Nobara.Core.Logging;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Frames;
using Nobara.Game;
using Nobara.Graphics;
using Nobara.Items;
using Nobara.Items.Build;
using Nobara.Lighting;
using Nobara.Network;
using Nobara.Network.Entities;
using Nobara.Network.Voxel;
using Nobara.Network.Voxel.Tests.Support;
using Nobara.Renderer;
using Nobara.ResourceCompiler;
using Nobara.ResourceCompiler.Nof;
using Nobara.Save;
using Nobara.Voxel;
using Nobara.Voxel.Renderer;
using Nobara.Voxel.Renderer.Tests.Support;
using Nobara.World.Build;
using Nobara.World.Tests.Schemas;
using F = Nobara.Formats;

namespace Nobara.World.Tests.Support;

/// <summary>
/// An engine whose modules live in memory: nWorld and the modules it needs, a
/// generator module, <c>example.terrain</c>, and the content modules that a
/// test compiles.
/// </summary>
internal sealed class WorldHarness : IDisposable
{
    public const string TerrainId = "example.terrain";
    public const string PlayId = "example.play";
    public const string HillsType = "example.terrain.hills";
    private const string SaveId = "nobara.save";
    private const string WindowId = "example.window";
    private const string GraphicsId = "example.graphics";
    private const string PlayState = "state:example.play.play";

    private static readonly (string Id, Type Type, Func<IModule> Create)[] RealModules =
    [
        ("nobara.game", typeof(GameModule), () => new GameModule()),
        ("nobara.context", typeof(ContextModule), () => new ContextModule()),
        ("nobara.entity", typeof(EntityModule), () => new EntityModule()),
        ("nobara.items", typeof(ItemsModule), () => new ItemsModule()),
        ("nobara.blocks", typeof(BlocksModule), () => new BlocksModule()),
        ("nobara.voxel", typeof(VoxelModule), () => new VoxelModule()),
        ("nobara.lighting", typeof(LightingModule), () => new LightingModule()),
        (SaveId, typeof(SaveModule), () => new SaveModule()),
        ("nobara.network", typeof(NetworkModule), () => new NetworkModule()),
        ("nobara.network.entities", typeof(NetworkEntitiesModule), () => new NetworkEntitiesModule()),
        ("nobara.network.voxel", typeof(NetworkVoxelModule), () => new NetworkVoxelModule()),
        ("nobara.world", typeof(WorldModule), () => new WorldModule()),
    ];

    // Those of a client that draws, before nWorld.
    private static readonly (string Id, Type Type, Func<IModule> Create)[] RenderModules =
    [
        ("nobara.frames", typeof(FramesModule), () => new FramesModule()),
        ("nobara.graphics", typeof(GraphicsModule), () => new GraphicsModule()),
        ("nobara.renderer", typeof(RendererModule), () => new RendererModule()),
        ("nobara.voxel.renderer", typeof(VoxelRendererModule), () => new VoxelRendererModule()),
    ];

    private readonly List<(string Id, byte[] Resources)> _content = [];

    /// <summary>Gets the binary files of the content modules, by their path in the resources folder.</summary>
    public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets the generator module, as the compiler reads it from its assembly.</summary>
    public static CompiledModule Terrain { get; } = new(
        new F.ModuleManifest { Format = 1, Id = TerrainId, Version = "1.0.0" },
        TerrainSchemas(),
        new F.ResourceBundle { Format = 1, Module = TerrainId });

    private static CompiledModule[] Platform { get; } =
    [
        CompiledModule.FromAssembly(typeof(ItemsModule).Assembly.Location)!,
        CompiledModule.FromAssembly(typeof(BlocksModule).Assembly.Location)!,
        CompiledModule.FromAssembly(typeof(WorldModule).Assembly.Location)!,
        CompiledModule.FromAssembly(typeof(RendererModule).Assembly.Location)!,
        CompiledModule.FromAssembly(typeof(VoxelRendererModule).Assembly.Location)!,
        Terrain,
    ];

    public string Root { get; } = Path.Combine(Path.GetTempPath(), "nobara-world-tests", Guid.NewGuid().ToString("N"));

    public MemoryLogSink Log { get; } = new();

    public ManualClock Clock { get; } = new();

    /// <summary>Gets nWorld, once it is loaded.</summary>
    public WorldModule? World { get; private set; }

    /// <summary>Gets the context of the generator module.</summary>
    public ModuleContext Context { get; private set; } = null!;

    /// <summary>Gets the registration of the type of generator, on a server.</summary>
    public GeneratorTypeRegistration Registration { get; private set; } = null!;

    /// <summary>Gets or sets what the generator module does when it initializes, instead of registering its type.</summary>
    public Action<ModuleContext>? OnInitialize { get; set; }

    /// <summary>Gets the context of a module that does not depend on the generator module.</summary>
    public ModuleContext PlayContext { get; private set; } = null!;

    /// <summary>Gets or sets what the error policy does when the generator module, which the content modules need, fails.</summary>
    public F.Policy TerrainPolicy { get; set; } = F.Policy.Stop;

    /// <summary>Gets or sets what the error policy does when the module that does not depend on the generator module fails.</summary>
    public F.Policy PlayPolicy { get; set; } = F.Policy.Stop;

    /// <summary>Gets or sets what that module does when it initializes.</summary>
    public Action<ModuleContext>? OnPlayInitialize { get; set; }

    /// <summary>Gets or sets what that module does when it is released.</summary>
    public Action? OnPlayRelease { get; set; }

    /// <summary>Gets or sets what happens when the initial state is entered, such as the start of a session.</summary>
    public Action<ModuleContext>? OnEnter { get; set; }

    /// <summary>Gets or sets the type of generator that the generator module registers.</summary>
    public GeneratorType Type { get; set; } = Hills;

    /// <summary>Gets or sets whether nLighting is there.</summary>
    public bool WithLighting { get; set; }

    /// <summary>Gets or sets whether the client meshes its chunks, with nVoxel.Renderer on a window and a graphics backend that show nothing.</summary>
    public bool WithRenderer { get; set; }

    /// <summary>Gets the modules that a test adds to the distribution, on which the content modules depend.</summary>
    public List<(string Id, Type Type, Func<IModule> Create)> Modules { get; } = [];

    /// <summary>Gets or sets where nSave keeps the worlds; without it, nSave is not there.</summary>
    public IStorageBackend? Backend { get; set; }

    /// <summary>Gets or sets what links a server and its clients; without it, the network modules are not there.</summary>
    public LinkHub? Hub { get; set; }

    /// <summary>Gets or sets the number of worker threads.</summary>
    public int? WorkerCount { get; set; }

    public bool DevelopmentMode { get; set; } = true;

    /// <summary>Gets the defaults of configuration keys that a test changes.</summary>
    public Dictionary<string, string> Defaults { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets the type of generator of the tests.</summary>
    public static GeneratorType Hills { get; } = new GeneratorType(HillsType)
        .WithBiomeParameters<HillsBiome>("hillsbiome")
        .WithSettings<HillsSettings>("hillssettings")
        .WithStages(HillsStages.Declare);

    /// <summary>Compiles the resources of a module that depends on nBlocks, nWorld, and the generator module.</summary>
    public static CompilationResult Compile(string moduleId, string nof, params CompiledModule[] dependencies) => Compile(moduleId, nof, [], dependencies);

    /// <summary>Compiles resources that name binary files, whose content plays no part.</summary>
    public static CompilationResult Compile(string moduleId, string nof, IEnumerable<string> files, CompiledModule[] dependencies)
    {
        string root = Path.Combine(Path.GetTempPath(), "nobara-world-tests", "nof-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "world.nof"), nof);
            foreach (string file in files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, file))!);
                File.WriteAllBytes(Path.Combine(root, file), []);
            }

            var compiler = new ResourceCompiler.ResourceCompiler(new ResourceCompilerOptions
            {
                ModuleId = moduleId,
                ResourcesDirectory = root,
                Dependencies = [.. Platform, .. dependencies],
                Plugins = [new ItemPlugin(), new BlockPlugin(), new WorldPlugin(), new HillsBiomePlugin()],
            });
            return compiler.Compile(Directory.EnumerateFiles(root, "*.nof"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Compiles a module that must compile, for another module to depend on.</summary>
    public static CompiledModule Module(string moduleId, string nof, params CompiledModule[] dependencies)
    {
        CompilationResult result = Compile(moduleId, nof, dependencies);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        return new CompiledModule(new F.ModuleManifest { Format = 1, Id = moduleId, Version = "1.0.0" }, null, result.Bundle!);
    }

    /// <summary>Adds content modules, which load in this order.</summary>
    public WorldHarness With(params CompiledModule[] modules)
    {
        _content.AddRange(modules.Select(m => (m.Id, m.Resources.ToByteArray())));
        return this;
    }

    public Engine Load(Side side = Side.Server)
    {
        var distribution = new F.DistributionManifest
        {
            Format = 1,
            Id = "example",
            Name = "Example",
            Version = "0.1.0",
            ErrorPolicy = new F.ErrorPolicy { DefaultPolicy = F.Policy.Stop },
            Loop = new F.Loop { TickRate = 30 },
            States = new F.InitialStates { Server = PlayState, Client = PlayState },
        };
        distribution.Loop.Phases.Add(new F.Phase { Name = "Input" });
        distribution.Loop.Phases.Add(new F.Phase { Name = "Simulation", Fixed = true });
        distribution.Loop.Phases.Add(new F.Phase { Name = "PostSimulation" });
        if (WithRenderer) distribution.Loop.Phases.Add(new F.Phase { Name = "Render" });
        foreach (string id in _content.Select(c => c.Id).Append(TerrainId))
        {
            distribution.ErrorPolicy.Modules.Add(new F.ModulePolicy { Module = id, Policy = TerrainPolicy });
        }

        distribution.ErrorPolicy.Modules.Add(new F.ModulePolicy { Module = PlayId, Policy = PlayPolicy });
        foreach (string id in RealModules.Select(m => m.Id).Where(id => (WithLighting || id != "nobara.lighting") && (Backend is not null || id != SaveId) && (Hub is not null || !id.StartsWith("nobara.network", StringComparison.Ordinal))).Concat(WithRenderer ? [WindowId, GraphicsId, .. RenderModules.Select(m => m.Id)] : []).Concat(Modules.Select(m => m.Id)).Append(PlayId).Append(TerrainId).Concat(_content.Select(c => c.Id)))
        {
            distribution.Modules.Add(new F.DistributionModule { Id = id, Version = "1.0.0", Hash = ByteString.CopyFrom(new byte[32]) });
        }

        return Engine.Load(new EngineOptions
        {
            Side = side,
            DistributionManifest = distribution.ToByteArray(),
            ModuleSource = new Source(this),
            Paths = EnginePaths.At(Root),
            TimeProvider = Clock,
            FramePacing = FramePacing.Free,
            DevelopmentMode = DevelopmentMode,
            WorkerCount = WorkerCount,
            LogToConsole = false,
            LogToFile = false,
            LogSinks = [Log],
            MinimumLogLevel = LogLevel.Debug,
        });
    }

    public Engine Start(Side side = Side.Server)
    {
        Engine engine = Load(side);
        engine.MainContext.Start();
        return engine;
    }

    public void Tick(Engine engine, int count = 1)
    {
        for (int i = 0; i < count; i++)
        {
            Clock.Advance(TimeSpan.FromSeconds(1.0 / 30));
            engine.MainContext.RunFrame();
        }
    }

    /// <summary>Runs ticks until a condition holds. Chunks are generated in jobs: the limit is a time, not a number of ticks.</summary>
    public void RunUntil(Engine engine, Func<bool> condition)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(30))
        {
            if (condition())
            {
                return;
            }

            Tick(engine);
            Thread.Sleep(0);
        }

        Assert.Fail("The condition was not met in time.");
    }

    public void Dispose()
    {
        if (Directory.Exists(Root))
        {
            Directory.Delete(Root, recursive: true);
        }
    }

    // The set that the build of the generator module embeds: its schema, and
    // those that it imports as nWorld embeds them.
    private static byte[] TerrainSchemas()
    {
        FileDescriptorSet set = FileDescriptorSet.Parser.ParseFrom(CompiledModule.FromAssembly(typeof(WorldModule).Assembly.Location)!.Schemas);
        FileDescriptor schema = HillsReflection.Descriptor;
        foreach (FileDescriptorProto file in set.File.Where(f => f.Name is "biome.proto" or "biome_map.proto" or "generator.proto" or "generation.proto" or "feature.proto" or "structure.proto" or "structure_template.proto" or "started_structure.proto" or "template_export.proto" or "generation_view.proto").ToList())
        {
            set.File.Remove(file);
        }

        set.File.Add(FileDescriptorProto.Parser.ParseFrom(schema.SerializedData));
        return set.ToByteArray();
    }

    private static F.ModuleManifest Manifest(string id, params string[] dependencies)
    {
        var manifest = new F.ModuleManifest { Format = 1, Id = id, Version = "1.0.0", Level = F.Level.Game, Side = F.Side.Both };
        foreach (string dependency in dependencies)
        {
            manifest.Dependencies.Add(new F.Dependency { Id = dependency, Range = "^1.0" });
        }

        return manifest;
    }

    // A module that provides the only backend of another one.
    private static F.ModuleManifest BackendManifest(string id, string of, params string[] dependencies)
    {
        F.ModuleManifest manifest = Manifest(id, [of, .. dependencies]);
        (manifest.Level, manifest.Side, manifest.BackendOf) = (F.Level.Platform, F.Side.Client, of);
        return manifest;
    }

    // Optional: a module of the client alone cannot be required on both sides.
    private F.ModuleManifest WithModules(F.ModuleManifest manifest)
    {
        manifest.Dependencies.Add(Modules.Select(m => new F.Dependency { Id = m.Id, Range = "^1.0", Optional = true }));
        return manifest;
    }

    private (string Id, Type Type, Func<IModule> Create) FindReal(string id) => RealModules.Concat(RenderModules).Concat(Modules).FirstOrDefault(m => m.Id == id);

    private sealed class Source(WorldHarness harness) : IModuleSource
    {
        public ModuleImage Discover(ExpectedModule module)
        {
            byte[] manifest;
            if (harness.FindReal(module.Id).Type is { } type)
            {
                using Stream stream = type.Assembly.GetManifestResourceStream("nobara/module.pb")!;
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                F.ModuleManifest real = F.ModuleManifest.Parser.ParseFrom(copy.ToArray());
                foreach (F.SettingDeclaration setting in real.Settings.Where(s => harness.Defaults.ContainsKey(s.Key)))
                {
                    setting.DefaultValue = harness.Defaults[setting.Key];
                }

                manifest = real.ToByteArray();
            }
            else if (module.Id == WindowId)
            {
                manifest = BackendManifest(WindowId, "nobara.frames").ToByteArray();
            }
            else if (module.Id == GraphicsId)
            {
                manifest = BackendManifest(GraphicsId, "nobara.graphics", "nobara.frames").ToByteArray();
            }
            else if (module.Id == TerrainId)
            {
                string[] lighting = harness.WithLighting ? ["nobara.lighting"] : [];
                manifest = Manifest(TerrainId, ["nobara.world", "nobara.blocks", .. lighting]).ToByteArray();
            }
            else if (module.Id == PlayId)
            {
                string[] save = harness.Backend is null ? [] : [SaveId];
                string[] network = harness.Hub is null ? [] : ["nobara.network", "nobara.network.voxel"];
                F.ModuleManifest play = Manifest(PlayId, ["nobara.world", "nobara.game", "nobara.context", "nobara.voxel", .. save, .. network]);
                if (harness.WithRenderer) play.Dependencies.Add(((string[])["nobara.renderer", "nobara.voxel.renderer"]).Select(id => new F.Dependency { Id = id, Range = "^1.0", Optional = true }));
                if (harness.Backend is not null) play.BackendOf = SaveId;
                play.States.Add(new F.StateDeclaration { Id = PlayState });
                manifest = harness.WithModules(play).ToByteArray();
            }
            else
            {
                manifest = harness.WithModules(Manifest(module.Id, "nobara.world", "nobara.blocks", TerrainId)).ToByteArray();
            }

            return new ModuleImage(module.Id, "memory:" + module.Id, manifest);
        }

        public LoadedModule Load(ModuleImage image)
        {
            (string Id, Type Type, Func<IModule> Create) real = harness.FindReal(image.Id);
            if (real.Type is not null)
            {
                return new LoadedModule(real.Type.Assembly, () =>
                {
                    IModule created = real.Create();
                    if (created is WorldModule world) harness.World = world;
                    return created;
                });
            }

            if (image.Id == WindowId) return new LoadedModule(null, () => new WindowBackendModule(new FakeWindowBackend()));
            if (image.Id == GraphicsId) return new LoadedModule(null, () => new GraphicsBackendModule(new FakeGraphicsBackend("fake")));
            if (image.Id == TerrainId)
            {
                return new LoadedModule(
                    typeof(TerrainModule).Assembly,
                    () => new TerrainModule(harness),
                    name => name == "nobara/schemas.pb" ? new MemoryStream(Terrain.Schemas!) : null);
            }

            if (image.Id == PlayId)
            {
                return new LoadedModule(null, () => new PlayModule(harness));
            }

            byte[] resources = harness._content.Single(c => c.Id == image.Id).Resources;
            return new LoadedModule(null, () => new ContentModule(), name =>
                name == "nobara/resources.pb" ? new MemoryStream(resources)
                : harness.Files.FirstOrDefault(f => name == "nobara/files/" + f.Key).Value is { } file ? new MemoryStream(file)
                : null);
        }
    }

    private sealed class TerrainModule(WorldHarness harness) : IModule
    {
        public void Register(ModuleContext context)
        {
            harness.Context = context;
            context.Resources.RegisterDecoder("hillsbiome", data => new HillsBiome(data));
            context.Resources.RegisterDecoder("hillssettings", data => new HillsSettings(data));
            Samples.Crystals.Register(context);
        }

        public void Initialize(ModuleContext context)
        {
            if (harness.OnInitialize is { } initialize)
            {
                initialize(context);
            }
            else if (context.TryResolve(out IGeneratorRegistry? generators))
            {
                harness.Registration = generators.RegisterType(context, harness.Type);
            }
        }
    }

    private sealed class PlayModule(WorldHarness harness) : IModule
    {
        public void Release(ModuleContext context) => harness.OnPlayRelease?.Invoke();

        public void Initialize(ModuleContext context)
        {
            harness.PlayContext = context;
            if (harness.Backend is { } backend) context.Resolve<IStorageBackends>().Register(context, backend);
            if (harness.Hub is { } hub)
            {
                context.Resolve<INetworkTransports>().Register(context, new LinkTransport(hub));
                if (context.Side == Side.Server) context.Resolve<INetwork>().Players.SetWorldEntryProvider(context, new Entry());
            }

            harness.OnPlayInitialize?.Invoke(context);
            context.Resolve<IStateStack>().Register(context, PlayState, () => new EntryState(harness));
        }
    }

    private sealed class ContentModule : IModule;

    private sealed class WindowBackendModule(FakeWindowBackend backend) : IModule
    {
        public void Initialize(ModuleContext context) => context.Resolve<IWindowBackends>().Register(context, backend);
    }

    private sealed class GraphicsBackendModule(FakeGraphicsBackend backend) : IModule
    {
        public void Initialize(ModuleContext context) => context.Resolve<IGraphicsBackends>().Register(context, backend);
    }

    private sealed class Entry : IWorldEntryProvider
    {
        public ValueTask<WorldEntry> GetEntryAsync(NetworkConnection connection, PlayerIdentity player, CancellationToken cancellation) =>
            ValueTask.FromResult(new WorldEntry(DimensionId.Default, WorldPosition.FromBlocks(16, 16, 16)));
    }

    private sealed class EntryState(WorldHarness harness) : ApplicationState
    {
        public override void Enter() => harness.OnEnter?.Invoke(harness.PlayContext);
    }
}

internal sealed class ManualClock : TimeProvider
{
    private long _ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Interlocked.Read(ref _ticks);

    public void Advance(TimeSpan time) => Interlocked.Add(ref _ticks, time.Ticks);
}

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
