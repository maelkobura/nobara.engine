// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;
using Nobara.Blocks;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Loading;
using Nobara.Core.Logging;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Items;
using Nobara.Network;
using Nobara.Network.Entities;
using Nobara.Voxel;
using F = Nobara.Formats;

namespace Nobara.Physics.Tests.Support;

/// <summary>
/// Runs the real modules from nGame to nVoxel and nPhysics on a server
/// context, or on a client context with the replication of entities, with the backends of <see cref="Backends"/> registered by a test
/// backend module, and a game module, <see cref="Probe"/>, that starts a world
/// session.
/// </summary>
internal sealed class PhysicsHarness : IDisposable
{
    public const string GameId = "example.game";
    public const string BackendModuleId = "example.physics";
    private const string PlayStateId = "state:example.game.play";

    public PhysicsHarness()
    {
        Root = Path.Combine(Path.GetTempPath(), "nobara-physics-tests", Guid.NewGuid().ToString("N"));
    }

    public string Root { get; }

    public ManualClock Clock { get; } = new();

    public MemoryLogSink Log { get; } = new();

    /// <summary>Gets the backends that the test backend module registers, in order; without any, the module is absent.</summary>
    public List<TestPhysicsBackend> Backends { get; } = [new TestPhysicsBackend()];

    /// <summary>Gets the values of the keys of nPhysics, by key.</summary>
    public Dictionary<string, string> Settings { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets or sets the area of the active ticket that the harness places around the origin once the session starts, so that the bodies there are simulated; <see langword="null"/> for none.</summary>
    public ChunkArea? ActiveArea { get; set; } = new ChunkArea(4, 2);

    /// <summary>Gets or sets whether the engine is a client, with nNetwork and the replication of entities, which connects to no server.</summary>
    public bool Client { get; set; }

    /// <summary>Gets or sets whether a server engine runs nNetwork and the replication of entities too, without any client.</summary>
    public bool Replication { get; set; }

    /// <summary>Gets or sets whether the game module reserves <c>voxel.grid.transform</c> instead of nPhysics, to test the refusal.</summary>
    public bool GameReservesGridTransforms { get; set; }

    public PhysicsProbe Probe { get; private set; } = null!;

    public TestPhysicsBackend Backend => Backends[0];

    public IPhysicsSystem Physics => Probe.Physics;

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
            States = new F.InitialStates { Server = PlayStateId },
        };
        var ids = new List<string> { "nobara.game", "nobara.context", "nobara.entity", "nobara.items", "nobara.blocks", "nobara.voxel", PhysicsModule.ModuleId };
        if (Client || Replication)
        {
            ids.Add("nobara.network");
            ids.Add(NetworkEntitiesModule.ModuleId);
        }

        if (Client)
        {
            distribution.States.Client = PlayStateId;
        }

        if (Backends.Count > 0)
        {
            ids.Add(BackendModuleId);
        }

        ids.Add(GameId);
        foreach (string id in ids)
        {
            distribution.Modules.Add(new F.DistributionModule { Id = id, Version = "1.0.0", Hash = ByteString.CopyFrom(new byte[32]) });
        }

        var engine = Engine.Load(new EngineOptions
        {
            Side = Client ? Side.Client : Side.Server,
            DistributionManifest = distribution.ToByteArray(),
            ModuleSource = new Source(this),
            Paths = EnginePaths.At(Root),
            TimeProvider = Clock,
            FramePacing = FramePacing.Free,
            DevelopmentMode = true,
            LogToConsole = false,
            LogToFile = false,
            LogSinks = [Log],
            MinimumLogLevel = LogLevel.Debug,
        });
        engine.MainContext.Start();
        engine.MainContext.RunFrame();   // enters the play state, which starts the world session, without a tick
        if (ActiveArea is { } area)
        {
            Probe.Activate(WorldPosition.FromBlocks(16, 16, 16), area);
        }

        return engine;
    }

    /// <summary>Gets or sets the ticks per second, before the start.</summary>
    public uint TickRate { get; set; } = 30;

    /// <summary>Advances the clock by one tick and runs a frame, as many times as asked.</summary>
    public void Tick(Engine engine, int count = 1)
    {
        for (int i = 0; i < count; i++)
        {
            Clock.Advance(TimeSpan.FromSeconds(1.0 / TickRate));
            engine.MainContext.RunFrame();
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(Root))
        {
            Directory.Delete(Root, recursive: true);
        }
    }

    private F.Loop StandardLoop()
    {
        var loop = new F.Loop { TickRate = TickRate };
        loop.Phases.Add(new F.Phase { Name = "Input" });
        loop.Phases.Add(new F.Phase { Name = "Simulation", Fixed = true });
        loop.Phases.Add(new F.Phase { Name = "PostSimulation" });
        return loop;
    }

    private sealed class Source(PhysicsHarness harness) : IModuleSource
    {
        public ModuleImage Discover(ExpectedModule module)
        {
            F.ModuleManifest manifest = module.Id switch
            {
                "nobara.game" => Manifest("nobara.game", "Game"),
                "nobara.context" => Manifest("nobara.context", "Context"),
                "nobara.entity" => Manifest("nobara.entity", "Entity", "nobara.game", "nobara.context"),
                "nobara.items" => Manifest("nobara.items", "Items", "nobara.game"),
                "nobara.blocks" => Manifest("nobara.blocks", "Blocks", "nobara.items"),
                "nobara.voxel" => Manifest("nobara.voxel", "Voxel", "nobara.game", "nobara.items", "nobara.blocks", "nobara.entity", "nobara.context"),
                PhysicsModule.ModuleId => Manifest(PhysicsModule.ModuleId, "Physics", "nobara.game", "nobara.context", "nobara.entity", "nobara.voxel", "nobara.blocks"),
                BackendModuleId => BackendManifest(),
                "nobara.network" => Embedded(typeof(NetworkModule)),
                NetworkEntitiesModule.ModuleId => Embedded(typeof(NetworkEntitiesModule)),
                _ => GameManifest(),
            };
            return new ModuleImage(module.Id, "memory:" + module.Id, manifest.ToByteArray());
        }

        public LoadedModule Load(ModuleImage image) => image.Id switch
        {
            "nobara.game" => new LoadedModule(typeof(GameModule).Assembly, () => new GameModule()),
            "nobara.context" => new LoadedModule(typeof(ContextModule).Assembly, () => new ContextModule()),
            "nobara.entity" => new LoadedModule(typeof(EntityModule).Assembly, () => new EntityModule()),
            "nobara.items" => new LoadedModule(typeof(ItemsModule).Assembly, () => new ItemsModule()),
            "nobara.blocks" => new LoadedModule(typeof(BlocksModule).Assembly, () => new BlocksModule()),
            "nobara.voxel" => new LoadedModule(typeof(VoxelModule).Assembly, () => new VoxelModule()),
            PhysicsModule.ModuleId => new LoadedModule(typeof(PhysicsModule).Assembly, () => new PhysicsModule()),
            BackendModuleId => new LoadedModule(typeof(TestBackendModule).Assembly, () => new TestBackendModule(harness.Backends)),
            "nobara.network" => new LoadedModule(typeof(NetworkModule).Assembly, () => new NetworkModule()),
            NetworkEntitiesModule.ModuleId => new LoadedModule(typeof(NetworkEntitiesModule).Assembly, () => new NetworkEntitiesModule()),
            _ => new LoadedModule(typeof(PhysicsProbe).Assembly, () => harness.Probe = new PhysicsProbe()),
        };

        private F.ModuleManifest GameManifest()
        {
            var manifest = new F.ModuleManifest { Format = 1, Id = GameId, Version = "1.0.0", Level = F.Level.Game, Side = F.Side.Both };
            foreach (string dependency in new[] { PhysicsModule.ModuleId, "nobara.voxel", "nobara.entity", "nobara.context", "nobara.game" })
            {
                manifest.Dependencies.Add(new F.Dependency { Id = dependency, Range = "^1.0" });
            }

            manifest.States.Add(new F.StateDeclaration { Id = PlayStateId });
            if (harness.GameReservesGridTransforms)
            {
                manifest.Reserves.Add(GridTransformWriter.Reservation);
            }

            return manifest;
        }

        private static F.ModuleManifest Embedded(Type module)
        {
            using Stream stream = module.Assembly.GetManifestResourceStream(AssemblyModuleSource.ManifestResource)!;
            return F.ModuleManifest.Parser.ParseFrom(stream);
        }

        private static F.ModuleManifest BackendManifest()
        {
            var manifest = new F.ModuleManifest { Format = 1, Id = BackendModuleId, Version = "1.0.0", Level = F.Level.Platform, Side = F.Side.Both, BackendOf = PhysicsModule.ModuleId };
            manifest.Dependencies.Add(new F.Dependency { Id = PhysicsModule.ModuleId, Range = "^1.0" });
            return manifest;
        }

        private F.ModuleManifest Manifest(string id, string shortName, params string[] dependencies)
        {
            var manifest = new F.ModuleManifest { Format = 1, Id = id, ShortName = shortName, Version = "1.0.0", Level = F.Level.Platform, Side = F.Side.Both };
            foreach (string dependency in dependencies)
            {
                manifest.Dependencies.Add(new F.Dependency { Id = dependency, Range = "^1.0" });
            }

            if (id is "nobara.items" or "nobara.blocks")
            {
                manifest.Dependencies.Add(new F.Dependency { Id = "nobara.network", Range = "^1.0", Optional = true });   // as their own manifests say
            }

            switch (id)
            {
                case "nobara.game":
                    manifest.Reserves.Add("loop.simulation");
                    break;
                case "nobara.context":
                    manifest.Reserves.Add("core.contexts");
                    break;
                case "nobara.items":
                    manifest.Settings.Add(Setting("items.defaultMaxStack", F.SettingDeclaration.Types.Type.Int, "64"));
                    break;
                case "nobara.blocks":
                    manifest.Settings.Add(Setting("blocks.maxStatesPerType", F.SettingDeclaration.Types.Type.Int, "1024"));
                    break;
                case "nobara.voxel":
                    foreach ((string key, F.SettingDeclaration.Types.Type type, string value) in VoxelSettingsDeclared)
                    {
                        manifest.Settings.Add(Setting(key, type, value));
                    }

                    break;
                case PhysicsModule.ModuleId:
                    if (!harness.GameReservesGridTransforms)
                    {
                        manifest.Reserves.Add(GridTransformWriter.Reservation);
                    }

                    manifest.Dependencies.Add(new F.Dependency { Id = "nobara.network", Range = "^1.0", Optional = true });
                    manifest.Dependencies.Add(new F.Dependency { Id = NetworkEntitiesModule.ModuleId, Range = "^1.0", Optional = true });

                    manifest.Settings.Add(Setting(PhysicsSettings.Backend, F.SettingDeclaration.Types.Type.String, harness.Value(PhysicsSettings.Backend, "auto")));
                    manifest.Settings.Add(Setting(PhysicsSettings.Substeps, F.SettingDeclaration.Types.Type.Int, harness.Value(PhysicsSettings.Substeps, "8")));
                    manifest.Settings.Add(Setting(PhysicsSettings.VelocityIterations, F.SettingDeclaration.Types.Type.Int, harness.Value(PhysicsSettings.VelocityIterations, "1")));
                    break;
            }

            return manifest;
        }

        private static F.SettingDeclaration Setting(string key, F.SettingDeclaration.Types.Type type, string value) => new()
        {
            Key = key,
            Scope = F.SettingDeclaration.Types.Scope.Distribution,
            Type = type,
            DefaultValue = value,
        };
    }

    private string Value(string key, string fallback) => Settings.TryGetValue(key, out string? value) ? value : fallback;

    private static readonly (string Key, F.SettingDeclaration.Types.Type Type, string Default)[] VoxelSettingsDeclared =
    [
        (VoxelSettings.ViewRadius, F.SettingDeclaration.Types.Type.Int, "8"),
        (VoxelSettings.ViewHeight, F.SettingDeclaration.Types.Type.Int, "4"),
        (VoxelSettings.SimulationRadius, F.SettingDeclaration.Types.Type.Int, "4"),
        (VoxelSettings.SimulationHeight, F.SettingDeclaration.Types.Type.Int, "2"),
        (VoxelSettings.RandomTicksPerChunk, F.SettingDeclaration.Types.Type.Int, "3"),
        (VoxelSettings.ReducedTickInterval, F.SettingDeclaration.Types.Type.Int, "4"),
        (VoxelSettings.UnloadDelay, F.SettingDeclaration.Types.Type.Int, "300"),
        (VoxelSettings.ChunksPerTick, F.SettingDeclaration.Types.Type.Int, "64"),
        (VoxelSettings.UnloadsPerTick, F.SettingDeclaration.Types.Type.Int, "512"),
        (VoxelSettings.FreezeInactiveDimensions, F.SettingDeclaration.Types.Type.Bool, "true"),
    ];
}

/// <summary>The backend module of the tests: it registers the backends of the harness.</summary>
internal sealed class TestBackendModule(List<TestPhysicsBackend> backends) : IModule
{
    public ModuleContext Context { get; private set; } = null!;

    public void Register(ModuleContext context) => Context = context;

    public void Initialize(ModuleContext context)
    {
        IPhysicsBackends registry = context.Resolve<IPhysicsBackends>();
        foreach (TestPhysicsBackend backend in backends)
        {
            registry.Register(context, backend);
        }
    }
}

/// <summary>The game module of the tests: it resolves the services and starts a world session.</summary>
internal sealed class PhysicsProbe : IModule
{
    public ModuleContext Context { get; private set; } = null!;

    public IPhysicsSystem Physics { get; private set; } = null!;

    public IPhysicsBackends Backends { get; private set; } = null!;

    public IEntityWorlds Entities { get; private set; } = null!;

    public IVoxelWorlds Voxels { get; private set; } = null!;

    public IGameTime Time { get; private set; } = null!;

    public ITickSchedule Schedule { get; private set; } = null!;

    public EntityWorld World => Entities.TryGet(DimensionId.Default, out EntityWorld? world) ? world : throw new InvalidOperationException("No entity world.");

    public void Register(ModuleContext context) => Context = context;

    public void Initialize(ModuleContext context)
    {
        Physics = context.Resolve<IPhysicsSystem>();
        Backends = context.Resolve<IPhysicsBackends>();
        Entities = context.Resolve<IEntityWorlds>();
        Voxels = context.Resolve<IVoxelWorlds>();
        Time = context.Resolve<IGameTime>();
        Schedule = context.Resolve<ITickSchedule>();
        Loading = context.Resolve<IChunkLoading>();
        IWorldSessions sessions = context.Resolve<IWorldSessions>();
        sessions.SubscribeEnding(context, _ =>
        {
            foreach (AreaTicket ticket in Tickets)
            {
                ticket.Dispose();
            }

            Tickets.Clear();
        });
        context.Resolve<IStateStack>().Register(context, "state:example.game.play", () => new PlayState(sessions));
    }

    public IChunkLoading Loading { get; private set; } = null!;

    /// <summary>Gets the active tickets this module placed; they are disposed when the session ends.</summary>
    public List<AreaTicket> Tickets { get; } = [];

    /// <summary>Holds an area of the terrain of the default dimension at the level <see cref="TicketLevel.Active"/>: nPhysics simulates the bodies there.</summary>
    public AreaTicket Activate(in WorldPosition center, ChunkArea area)
    {
        if (!Voxels.TryGetTerrain(DimensionId.Default, out Grid? terrain))
        {
            throw new InvalidOperationException("No terrain.");
        }

        AreaTicket ticket = Loading.AddAreaTicket(Context, terrain!, center, area, TicketLevel.Active);
        Tickets.Add(ticket);
        return ticket;
    }

    /// <summary>Creates an entity with a world transform, outside entity systems.</summary>
    public EntityId CreateEntity(in WorldTransform transform)
    {
        EntityWorld world = World;
        EntityId entity = world.Create(world.GetArchetype(Entities.WorldTransform));
        world.Set(entity, Entities.WorldTransform, transform);
        return entity;
    }

    /// <summary>Creates an entity and makes it a body.</summary>
    public BodyHandle CreateBody(in WorldPosition position, BodyKind kind = BodyKind.Dynamic, PhysicsShape? shape = null, float mass = 1f)
    {
        EntityId entity = CreateEntity(WorldTransform.At(position));
        return Physics.AddBody(DimensionId.Default, entity, new BodyDescription { Kind = kind, Shape = shape ?? Physics.CreateSphere(0.5f), Mass = mass });
    }

    public WorldTransform TransformOf(BodyHandle body) => Physics.GetState(body).Transform;

    private sealed class PlayState(IWorldSessions sessions) : ApplicationState
    {
        public override void Enter() => sessions.Start();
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
