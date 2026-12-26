// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.Numerics;
using Google.Protobuf;
using Nobara.Blocks;
using Nobara.Blocks.Build;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Loading;
using Nobara.Core.Logging;
using Nobara.Entity;
using Nobara.Fluid.Build;
using Nobara.Game;
using Nobara.Items;
using Nobara.Items.Build;
using Nobara.Lighting;
using Nobara.Network;
using Nobara.Network.Entities;
using Nobara.Network.Entities.Tests.Support;
using Nobara.Network.Voxel;
using Nobara.ResourceCompiler;
using Nobara.ResourceCompiler.Nof;
using Nobara.Voxel;
using F = Nobara.Formats;

namespace Nobara.Fluid.Tests;

/// <summary>An engine with nFluid, the modules it needs, and a game module that owns the fluids, the blocks, the shapes, and the grids of the tests.</summary>
internal sealed class FluidHarness : IDisposable
{
    public const string GameId = "example.game";

    /// <summary>The identifier of the module that a test adds beside the game, with resources of its own.</summary>
    public const string AddonId = "example.volcano";

    public const string Water = "<Fluid><Name>Water</Name><Content><Mode>Levels</Mode></Content></Fluid>";
    public const string Oil = "<Fluid><Name>Oil</Name><Content><Mode>Volume</Mode></Content></Fluid>";

    public const string Blocks = """
        <Block><Name>Stone</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block>
        <Block><Name>Torch</Name><Content><Shape>shape:nobara.model</Shape><Collision>none</Collision></Content><Properties><DestroyedByFluids>true</DestroyedByFluids></Properties></Block>
        <Block><Name>Sponge</Name><Content><Shape>shape:nobara.model</Shape><Collision>none</Collision></Content><Properties><RefusesFluids>true</RefusesFluids></Properties></Block>
        <Block><Name>Slab</Name><Content><Shape>shape:example.game.slab</Shape></Content></Block>
        <Block><Name>Stairs</Name><Content><Shape>shape:example.game.stairs</Shape><Orientations>horizontal</Orientations></Content></Block>
        <Block><Name>Tank</Name><Content><Shape>shape:example.game.tank</Shape></Content></Block>
        <Block><Name>Door</Name><Content><Shape>shape:example.game.door</Shape><States><Int name="closed" min="0" max="1"/></States></Content></Block>
        """;

    private const string PlayState = "state:example.game.play";
    private const string IdleState = "state:example.game.idle";

    private static readonly (string Id, Type Type, Func<IModule> Create)[] RealModules =
    [
        ("nobara.game", typeof(GameModule), () => new GameModule()),
        ("nobara.context", typeof(ContextModule), () => new ContextModule()),
        ("nobara.entity", typeof(EntityModule), () => new EntityModule()),
        ("nobara.items", typeof(ItemsModule), () => new ItemsModule()),
        ("nobara.blocks", typeof(BlocksModule), () => new BlocksModule()),
        ("nobara.voxel", typeof(VoxelModule), () => new VoxelModule()),
        (FluidModule.ModuleId, typeof(FluidModule), () => new FluidModule()),
    ];

    private static readonly (string Id, Type Type, Func<IModule> Create) LitModule = (LightingModule.Id, typeof(LightingModule), () => new LightingModule());

    private static readonly (string Id, Type Type, Func<IModule> Create) NetworkedModule = ("nobara.network", typeof(NetworkModule), () => new NetworkModule());

    /// <summary>The modules that send the chunks to clients.</summary>
    private static readonly (string Id, Type Type, Func<IModule> Create)[] StreamingModules =
    [
        ("nobara.network.entities", typeof(NetworkEntitiesModule), () => new NetworkEntitiesModule()),
        (NetworkVoxelModule.ModuleId, typeof(NetworkVoxelModule), () => new NetworkVoxelModule()),
    ];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "nobara-fluid-tests", Guid.NewGuid().ToString("N"));
    private readonly ManualClock _clock = new();
    private readonly byte[] _resources;
    private readonly LinkHub? _hub;
    private readonly byte[]? _addon;
    private readonly Action<ModuleContext>? _initialize;
    private readonly bool _streams;
    private readonly bool _lights;
    private readonly (string Key, string Value)[] _settings;
    private Engine? _engine;

    private FluidHarness(byte[] resources, LinkHub? hub, byte[]? addon, Action<ModuleContext>? initialize, (string Key, string Value)[]? settings, bool lights) =>
        (_resources, _hub, _addon, _initialize, _streams, _settings, _lights) = (resources, hub, addon, initialize, settings is not null, settings ?? [], lights);

    /// <summary>Gets the free part of a tank, from 0 to 1: data of its block.</summary>
    public static BlockDataType<float> Room { get; } = new(
        "example.game.room",
        static (value, writer) =>
        {
            BinaryPrimitives.WriteSingleLittleEndian(writer.GetSpan(sizeof(float)), value);
            writer.Advance(sizeof(float));
        },
        static source => BinaryPrimitives.ReadSingleLittleEndian(source));

    public MemoryLogSink Log { get; } = new();

    public ModuleContext Context { get; private set; } = null!;

    /// <summary>Gets the module under test.</summary>
    public FluidModule Module { get; private set; } = null!;

    public IFluidLayer Layer => Context.Resolve<IFluidLayer>();

    public IFluidRegistry Fluids => Context.Resolve<IFluidRegistry>();

    public IVoxelWorlds Worlds => Context.Resolve<IVoxelWorlds>();

    public IVoxelBatches Batches => Context.Resolve<IVoxelBatches>();

    /// <summary>Gets the transport, when a hub links the engine to another one.</summary>
    public TestLink Link { get; private set; } = null!;

    /// <summary>Gets the modules of the engine, with nNetwork when a hub links it to another one, nNetwork.Voxel when it has settings for it, and nLighting when the test asks for light.</summary>
    private IEnumerable<(string Id, Type Type, Func<IModule> Create)> Loaded => [.. _hub is null ? [] : new[] { NetworkedModule }, .. RealModules, .. _hub is not null && _streams ? StreamingModules : [], .. _lights ? new[] { LitModule } : []];

    public static FluidHarness Start(string fluids = Water + Oil, bool developmentMode = true, Side side = Side.Server, int? budget = null, int? workers = null, LinkHub? hub = null, string? addon = null, Action<ModuleContext>? initialize = null, (string Key, string Value)[]? streaming = null, bool lights = false)
    {
        CompiledModule game = CompileGame(fluids);
        byte[]? added = null;
        if (addon is not null)
        {
            CompilationResult result = Compile(addon, AddonId, game);
            Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
            added = result.Bundle!.ToByteArray();
        }

        var harness = new FluidHarness(game.Resources.ToByteArray(), hub, added, initialize, streaming, lights);
        try
        {
            harness.Load(developmentMode, side, budget, workers);
        }
        catch
        {
            harness.Dispose();
            throw;
        }

        return harness;
    }

    /// <summary>Compiles the module of the game: its blocks, and resources that the test gives.</summary>
    public static CompiledModule CompileGame(string resources)
    {
        CompilationResult result = Compile($"<Nobara version=\"1.0.0\" namespace=\"Example/Game\">{Blocks}{resources}</Nobara>");
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        return new CompiledModule(new F.ModuleManifest { Format = 1, Id = GameId, Version = "1.0.0" }, null, result.Bundle!);
    }

    public static CompilationResult Compile(string nof, string id = GameId, params CompiledModule[] dependencies)
    {
        string root = Path.Combine(Path.GetTempPath(), "nobara-fluid-tests", "nof-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "game.nof"), nof);
            var compiler = new ResourceCompiler.ResourceCompiler(new ResourceCompilerOptions
            {
                ModuleId = id,
                ResourcesDirectory = root,
                Dependencies = [.. new[] { typeof(ItemsModule), typeof(BlocksModule), typeof(FluidModule) }.Select(t => CompiledModule.FromAssembly(t.Assembly.Location)!), .. dependencies],
                Plugins = [new ItemPlugin(), new BlockPlugin(), new FluidPlugin(), new FluidReactionPlugin()],
            });
            return compiler.Compile(Directory.EnumerateFiles(root, "*.nof"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    public uint State(string name) => Context.Resolve<IBlockRegistry>().Get("block:example.game." + name).DefaultState;

    public Fluid Fluid(string name) => Fluids.Get("fluid:example.game." + name);

    /// <summary>Creates a grid that keeps its chunks.</summary>
    public Grid CreateGrid(GridBounds? bounds = null) => Worlds.CreateGrid(Context, DimensionId.Default, new GridOptions { Bounds = bounds });

    public void Place(Grid grid, BlockCoordinate position, uint state)
    {
        if (state == 0) Batches.Break(grid, default, BlockCause.Hand, [position]);
        else Batches.Place(grid, default, BlockCause.Hand, [new BlockPlacement(position, state)]);
        Tick();
    }

    public void Tick(int count = 1)
    {
        for (int i = 0; i < count; i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(1.0 / 30));
            _engine!.MainContext.RunFrame();
        }
    }

    public void Dispose()
    {
        _engine?.Dispose();
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    /// <summary>Tells whether a key belongs to the user, of which a distribution gives the default only.</summary>
    private static bool IsOfUser(string key) => key is VoxelSettings.ViewRadius or VoxelSettings.ViewHeight or NetworkSettings.PlayerName;

    private void Load(bool developmentMode, Side side, int? budget, int? workers)
    {
        var distribution = new F.DistributionManifest
        {
            Format = 1,
            Id = "example",
            Name = "Example",
            Version = "0.1.0",
            ErrorPolicy = new F.ErrorPolicy { DefaultPolicy = F.Policy.Stop },
            Loop = new F.Loop { TickRate = 30 },
            States = new F.InitialStates { Server = PlayState, Client = _streams ? IdleState : PlayState },
        };
        distribution.Loop.Phases.Add(new F.Phase { Name = "Input" });
        distribution.Loop.Phases.Add(new F.Phase { Name = "Simulation", Fixed = true });
        distribution.Loop.Phases.Add(new F.Phase { Name = "PostSimulation" });
        foreach (string id in Loaded.Select(m => m.Id).Append(GameId).Concat(_addon is null ? [] : [AddonId]))
        {
            distribution.Modules.Add(new F.DistributionModule { Id = id, Version = "1.0.0", Hash = ByteString.CopyFrom(new byte[32]) });
        }

        if (budget is { } operations) distribution.Settings.Add(new F.SettingValue { Operation = F.SettingValue.Types.Operation.Set, Key = FluidSettings.OperationsPerTick, Value = operations.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        foreach ((string key, string value) in _settings) distribution.Settings.Add(new F.SettingValue { Operation = IsOfUser(key) ? F.SettingValue.Types.Operation.Default : F.SettingValue.Types.Operation.Set, Key = key, Value = value });
        distribution.Settings.Add(new F.SettingValue { Operation = F.SettingValue.Types.Operation.Set, Key = VoxelSettings.UnloadDelay, Value = "0" });
        _engine = Engine.Load(new EngineOptions
        {
            Side = side,
            DistributionManifest = distribution.ToByteArray(),
            ModuleSource = new Source(this),
            Paths = EnginePaths.At(_root),
            TimeProvider = _clock,
            FramePacing = FramePacing.Free,
            DevelopmentMode = developmentMode,
            WorkerCount = workers,
            LogToConsole = false,
            LogToFile = false,
            LogSinks = [Log],
            MinimumLogLevel = LogLevel.Debug,
        });
        _engine.MainContext.Start();
        Tick(2);
    }

    private sealed class Source(FluidHarness harness) : IModuleSource
    {
        public ModuleImage Discover(ExpectedModule module)
        {
            if (harness.Loaded.FirstOrDefault(m => m.Id == module.Id).Type is { } type)
            {
                using Stream stream = type.Assembly.GetManifestResourceStream("nobara/module.pb")!;
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                return new ModuleImage(module.Id, "memory:" + module.Id, copy.ToArray());
            }

            var game = new F.ModuleManifest { Format = 1, Id = module.Id, Version = "1.0.0", Level = F.Level.Game, Side = F.Side.Both };
            foreach (string dependency in harness.Loaded.Select(m => m.Id)) game.Dependencies.Add(new F.Dependency { Id = dependency, Range = "^1.0" });
            if (module.Id == GameId)
            {
                game.States.Add(new F.StateDeclaration { Id = PlayState });
                game.States.Add(new F.StateDeclaration { Id = IdleState });
            }
            else game.Dependencies.Add(new F.Dependency { Id = GameId, Range = "^1.0" });
            return new ModuleImage(module.Id, "memory:" + module.Id, game.ToByteArray());
        }

        public LoadedModule Load(ModuleImage image)
        {
            if (image.Id == AddonId) return new LoadedModule(null, () => new AddonModule(), name => name == "nobara/resources.pb" ? new MemoryStream(harness._addon!) : null);
            (string Id, Type Type, Func<IModule> Create) real = harness.Loaded.FirstOrDefault(m => m.Id == image.Id);
            return real.Type is not null
                ? new LoadedModule(real.Type.Assembly, () => image.Id == FluidModule.ModuleId ? harness.Module = (FluidModule)real.Create() : real.Create())
                : new LoadedModule(null, () => new GameTestModule(harness), name => name == "nobara/resources.pb" ? new MemoryStream(harness._resources) : null);
        }
    }

    private sealed class AddonModule : IModule;

    private sealed class GameTestModule(FluidHarness harness) : IModule
    {
        public void Register(ModuleContext context)
        {
            harness.Context = context;
        }

        public void Initialize(ModuleContext context)
        {
            if (harness._hub is { } hub) context.Resolve<INetworkTransports>().Register(context, harness.Link = new TestLink(hub));
            IShapeRegistry shapes = context.Resolve<IShapeRegistry>();
            shapes.Register(context, new BoxShape("slab", _ => [new CollisionBox(Vector3.Zero, new Vector3(1, 0.5f, 1))]));
            shapes.Register(context, new BoxShape("stairs", _ => [new CollisionBox(Vector3.Zero, new Vector3(1, 0.5f, 1)), new CollisionBox(Vector3.Zero, new Vector3(1, 1, 0.5f))]));
            shapes.Register(context, new BoxShape("door", request => request.State == request.Type.FirstState ? [new CollisionBox(Vector3.Zero, new Vector3(1, 1, 0.25f))] : [new CollisionBox(Vector3.Zero, new Vector3(1, 1, 0.75f))]));
            shapes.Register(context, new TankShape());
            context.Resolve<IChunkSerialization>().Declare(context, Room);
            context.Resolve<IStateStack>().Register(context, PlayState, () => new Play(context.Resolve<IWorldSessions>()));
            context.Resolve<IStateStack>().Register(context, IdleState, () => new Idle());
            harness._initialize?.Invoke(context);
        }
    }

    private sealed class Play(IWorldSessions sessions) : ApplicationState
    {
        public override void Enter() => sessions.Start();
    }

    private sealed class Idle : ApplicationState;

    private sealed class BoxShape(string name, Func<BlockShapeRequest, CollisionBox[]> boxes) : IBlockShape
    {
        public string Id => "shape:example.game." + name;

        public bool IsInstanceDependent => false;

        public ShapeEvaluation Evaluate(in BlockShapeRequest request)
        {
            var collision = new CollisionShape(boxes(request));
            return new ShapeEvaluation(collision, FaceMask.Empty, ContactMasks.FromCollision(collision));
        }
    }

    private sealed class TankShape : IBlockShape
    {
        public string Id => "shape:example.game.tank";

        public bool IsInstanceDependent => true;

        public ShapeEvaluation Evaluate(in BlockShapeRequest request) =>
            new(new CollisionShape([new CollisionBox(Vector3.Zero, new Vector3(1, 0.25f, 1))]), FaceMask.Empty, ContactMasks.Empty, fluidCapacity: request.Data.Get(Room));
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
            lock (_entries) return _entries.ToArray();
        }
    }

    public void Write(in LogEntry entry)
    {
        lock (_entries) _entries.Add(entry);
    }

    public void Flush()
    {
    }
}
