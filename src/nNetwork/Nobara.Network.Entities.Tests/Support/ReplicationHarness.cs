// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Loading;
using Nobara.Core.Logging;
using Nobara.Core.Loop;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Entity.Build;
using Nobara.Game;
using Nobara.ResourceCompiler;
using Nobara.ResourceCompiler.Nof;
using F = Nobara.Formats;

namespace Nobara.Network.Entities.Tests.Support;

/// <summary>
/// One engine of the tests: the real modules of entities, of the network,
/// and of the extension, and a game module that marks its components. A
/// server and its clients run in separate engines, linked by
/// <see cref="TestLink"/>, on the thread of the test, which moves their
/// clocks: one frame is one tick.
/// </summary>
internal sealed class ReplicationEngine : IDisposable
{
    public const string GameId = "example.game";

    public const string PlayState = "state:example.game.play";

    public const string IdleState = "state:example.game.idle";

    public const string PigId = "entity:example.game.pig";

    public const string FarmerId = "entity:example.game.farmer";

    private static readonly Lazy<byte[]> Resources = new(CompileResources);

    private readonly List<F.SettingValue> _settings = [];

    public ReplicationEngine(Side side, LinkHub hub)
    {
        Side = side;
        Hub = hub;
        Root = Path.Combine(Path.GetTempPath(), "nobara-network-entities-tests", Guid.NewGuid().ToString("N"));
    }

    public Side Side { get; }

    public LinkHub Hub { get; }

    public string Root { get; }

    public ManualClock Clock { get; } = new();

    public MemoryLogSink Log { get; } = new();

    public Engine Engine { get; private set; } = null!;

    public TestGame Game { get; private set; } = null!;

    public NetworkEntitiesModule Extension { get; private set; } = null!;

    public INetwork Network => Game.Network;

    public INetworkEntities Entities => Game.Entities;

    public EntityWorld World => Game.Worlds.TryGet(DimensionId.Default, out EntityWorld? world) ? world : throw new InvalidOperationException("No entity world.");

    public ReplicationEngine Setting(string key, string value, F.SettingValue.Types.Operation operation = F.SettingValue.Types.Operation.Set)
    {
        _settings.RemoveAll(s => s.Key == key);
        _settings.Add(new F.SettingValue { Key = key, Operation = operation, Value = value });
        return this;
    }

    public ReplicationEngine Start()
    {
        var loop = new F.Loop { TickRate = 30 };
        loop.Phases.Add(new F.Phase { Name = "Input" });
        loop.Phases.Add(new F.Phase { Name = "Simulation", Fixed = true });
        loop.Phases.Add(new F.Phase { Name = "PostSimulation" });
        var distribution = new F.DistributionManifest
        {
            Format = 1,
            Id = "example",
            Name = "Example",
            Version = "0.1.0",
            ErrorPolicy = new F.ErrorPolicy { DefaultPolicy = F.Policy.Stop },
            Loop = loop,
            States = new F.InitialStates { Client = IdleState, Server = PlayState },
        };
        distribution.Settings.AddRange(_settings);
        foreach (string id in Modules)
        {
            distribution.Modules.Add(new F.DistributionModule { Id = id, Version = "1.0.0", Hash = ByteString.CopyFrom(new byte[32]) });
        }

        Engine = Engine.Load(new EngineOptions
        {
            Side = Side,
            DistributionManifest = distribution.ToByteArray(),
            ModuleSource = new Source(this),
            Paths = EnginePaths.At(Root),
            TimeProvider = Clock,
            DevelopmentMode = true,
            FramePacing = FramePacing.Free,
            LogToConsole = false,
            LogToFile = false,
            LogSinks = [Log],
            MinimumLogLevel = LogLevel.Debug,
        });
        try
        {
            Engine.MainContext.Start();
        }
        catch
        {
            Engine.Dispose();
            throw;
        }

        return this;
    }

    /// <summary>Runs one frame that lasts one tick.</summary>
    public void Frame()
    {
        Clock.Advance(TimeSpan.FromSeconds(1.0 / 30));
        Engine.MainContext.RunFrame();
    }

    public void Dispose()
    {
        Engine?.Dispose();
        if (Directory.Exists(Root))
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
                // A file still open; the temporary folder is left behind.
            }
        }
    }

    private static readonly string[] Modules =
    [
        "nobara.game", "nobara.context", "nobara.entity", "nobara.network", NetworkEntitiesModule.ModuleId, GameId,
    ];

    private static byte[] Embedded(Type module)
    {
        using Stream stream = module.Assembly.GetManifestResourceStream(AssemblyModuleSource.ManifestResource)!;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static byte[] GameManifest()
    {
        var manifest = new F.ModuleManifest { Format = 1, Id = GameId, Version = "1.0.0", Level = F.Level.Game, Side = F.Side.Both };
        foreach (string id in Modules.Where(m => m != GameId))
        {
            manifest.Dependencies.Add(new F.Dependency { Id = id, Range = "^1.0" });
        }

        manifest.States.Add(new F.StateDeclaration { Id = PlayState });
        manifest.States.Add(new F.StateDeclaration { Id = IdleState });
        return manifest.ToByteArray();
    }

    private static byte[] CompileResources()
    {
        string root = Path.Combine(Path.GetTempPath(), "nobara-network-entities-tests", "resources-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(
                Path.Combine(root, "animals.nof"),
                """
                <Nobara version="1.0.0" namespace="Example/Game">
                  <Entity>
                    <Name>Pig</Name>
                    <Content>
                      <Component ref="nobara.entity.transform" />
                      <Component ref="example.game.health"><Value>10</Value></Component>
                      <Component ref="example.game.sprite"><Frame>7</Frame></Component>
                    </Content>
                  </Entity>
                  <Entity>
                    <Name>Farmer</Name>
                    <Content>
                      <Component ref="nobara.entity.transform" />
                      <Component ref="example.game.health"><Value>20</Value></Component>
                      <Component ref="example.game.purse" />
                    </Content>
                  </Entity>
                </Nobara>
                """);
            var compiler = new ResourceCompiler.ResourceCompiler(new ResourceCompilerOptions
            {
                ModuleId = GameId,
                ResourcesDirectory = root,
                Dependencies = [CompiledModule.FromAssembly(typeof(EntityModule).Assembly.Location)!],
                Plugins = [new EntityPlugin()],
            });
            CompilationResult result = compiler.Compile(Directory.EnumerateFiles(root, "*.nof"));
            if (!result.Success)
            {
                throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
            }

            return result.Bundle!.ToByteArray();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class Source(ReplicationEngine engine) : IModuleSource
    {
        public ModuleImage Discover(ExpectedModule module) => new(module.Id, "memory:" + module.Id, module.Id switch
        {
            "nobara.game" => Embedded(typeof(GameModule)),
            "nobara.context" => Embedded(typeof(ContextModule)),
            "nobara.entity" => Embedded(typeof(EntityModule)),
            "nobara.network" => Embedded(typeof(NetworkModule)),
            NetworkEntitiesModule.ModuleId => Embedded(typeof(NetworkEntitiesModule)),
            _ => GameManifest(),
        });

        public LoadedModule Load(ModuleImage image) => image.Id switch
        {
            "nobara.game" => new LoadedModule(typeof(GameModule).Assembly, () => new GameModule()),
            "nobara.context" => new LoadedModule(typeof(ContextModule).Assembly, () => new ContextModule()),
            "nobara.entity" => new LoadedModule(typeof(EntityModule).Assembly, () => new EntityModule()),
            "nobara.network" => new LoadedModule(typeof(NetworkModule).Assembly, () => new NetworkModule()),
            NetworkEntitiesModule.ModuleId => new LoadedModule(typeof(NetworkEntitiesModule).Assembly, () => engine.Extension = new NetworkEntitiesModule()),
            _ => new LoadedModule(
                typeof(TestGame).Assembly,
                () => engine.Game = new TestGame(),
                name => name == "nobara/resources.pb" ? new MemoryStream(Resources.Value) : null),
        };
    }
}

/// <summary>A component that travels in differences, to everyone who sees the entity.</summary>
[NetSerializable]
internal partial struct Health
{
    [NetVarInt]
    public int Value;

    [NetRange(0, 100)]
    public int Mood;
}

/// <summary>A component that travels in full, to the owner only.</summary>
[NetSerializable]
internal partial struct Purse
{
    [NetVarInt]
    public int Coins;
}

/// <summary>A component of the client, which the definition gives and nothing replicates.</summary>
internal struct Sprite(int frame)
{
    public int Frame = frame;
}

/// <summary>
/// The game module of an engine of the tests. It registers and marks its
/// components, creates the entity world of the default dimension with each
/// world session, and measures what the replication allocates on the loop
/// thread: the tick systems of the extension, and on a client the receipt of
/// the snapshots.
/// </summary>
internal sealed class TestGame : IModule
{
    public ModuleContext Context { get; private set; } = null!;

    public INetwork Network { get; private set; } = null!;

    public IWorldSessions Sessions { get; private set; } = null!;

    public IEntityWorlds Worlds { get; private set; } = null!;

    public INetworkEntities Entities { get; private set; } = null!;

    public IPlayerEntities Players { get; private set; } = null!;

    public TestLink Link { get; private set; } = null!;

    public ComponentType<Health> Health { get; private set; }

    public ComponentType<Purse> Purse { get; private set; }

    public ComponentType<Sprite> Sprite { get; private set; }

    /// <summary>Gets or sets whether the allocations of the loop thread are counted.</summary>
    public bool Measuring { get; set; }

    /// <summary>Gets the bytes allocated by the tick system of the extension while measuring.</summary>
    public long Allocated { get; set; }

    /// <summary>Gets the bytes allocated from the start of a frame to the end of the phase <c>Input</c> while measuring: the receipt of the snapshots on a client.</summary>
    public long ReceiptAllocated { get; set; }

    /// <summary>Gets the transforms the tick systems of a client wrote, each tick, for the entities a test follows.</summary>
    public Action? AfterInterpolation { get; set; }

    public void Register(ModuleContext context)
    {
        var meter = new ReceiptMeter(this);
        context.Loop.SubscribeFrameStart(meter.Start);
        context.Loop.Subscribe("Input", meter.End);
    }

    public void Initialize(ModuleContext context)
    {
        Context = context;
        Network = context.Resolve<INetwork>();
        Sessions = context.Resolve<IWorldSessions>();
        Worlds = context.Resolve<IEntityWorlds>();
        Entities = context.Resolve<INetworkEntities>();
        Players = context.Resolve<IPlayerEntities>();
        Link = new TestLink(Hub ?? throw new InvalidOperationException("No link hub."));
        context.Resolve<INetworkTransports>().Register(context, Link);
        Health = Worlds.RegisterComponent<Health>(context, "example.game.health");
        Purse = Worlds.RegisterComponent<Purse>(context, "example.game.purse");
        Sprite = Worlds.RegisterComponent<Sprite>(context, "example.game.sprite");
        Entities.Mark(context, Health);
        Entities.Mark(context, Purse, new ComponentReplication { Mode = ReplicationMode.Full, Audience = ReplicationAudience.Owner });
        Sessions.SubscribeStarting(context, _ => Worlds.Create(context, DimensionId.Default));
        Sessions.SubscribeEnded(context, _ => Worlds.Destroy(context, DimensionId.Default));
        IStateStack states = context.Resolve<IStateStack>();
        states.Register(context, ReplicationEngine.PlayState, () => new PlayState(Sessions));
        states.Register(context, ReplicationEngine.IdleState, () => new IdleState());
        Setup?.Invoke(this);
        ITickSchedule schedule = context.Resolve<ITickSchedule>();
        var meter = new Meter(this);
        string system = context.Side == Side.Server ? ReplicationServer.SystemName : ReplicationClient.SystemName;
        string stage = context.Side == Side.Server ? TickStages.Late : TickStages.Intents;
        schedule.AddSystem(context, ReplicationEngine.GameId + ".before", stage, meter.Before, new TickSystemOptions { Before = [system], Side = context.Side });
        schedule.AddSystem(context, ReplicationEngine.GameId + ".after", stage, meter.After, new TickSystemOptions { After = [system], Side = context.Side, Reads = [Worlds.GetComponent(Worlds.WorldTransform).Data] });
    }

    /// <summary>Gets or sets the hub the link of the next engine joins; set by the session before each engine starts, on the thread of the test.</summary>
    public static LinkHub? Hub
    {
        get => _hub;
        set => _hub = value;
    }

    [ThreadStatic]
    private static LinkHub? _hub;

    [ThreadStatic]
    private static Action<TestGame>? _setup;

    /// <summary>
    /// Gets or sets whether the allocations are counted on every thread, the
    /// workers of the jobs included, rather than on the loop thread only. Only
    /// a test that runs alone may set it, since other tests would count too.
    /// </summary>
    public static bool CountEveryThread { get; set; }

    private static long AllocatedBytes() => CountEveryThread ? GC.GetTotalAllocatedBytes(precise: true) : GC.GetAllocatedBytesForCurrentThread();

    /// <summary>Gets or sets what each engine started on the thread of the test does at the end of the initialization of its game module.</summary>
    public static Action<TestGame>? Setup
    {
        get => _setup;
        set => _setup = value;
    }

    private sealed class PlayState(IWorldSessions sessions) : ApplicationState
    {
        public override void Enter() => sessions.Start();
    }

    private sealed class IdleState : ApplicationState
    {
    }

    private sealed class Meter(TestGame game)
    {
        private long _start;

        public ITickSystem Before => new Mark(() => _start = AllocatedBytes());

        public ITickSystem After => new Mark(() =>
        {
            long allocated = AllocatedBytes() - _start;
            if (game.Measuring)
            {
                game.Allocated += allocated;
            }

            game.AfterInterpolation?.Invoke();
        });
    }

    private sealed class Mark(Action action) : ITickSystem
    {
        public void Run(in TickTime time) => action();
    }

    private sealed class ReceiptMeter(TestGame game)
    {
        private long _start;

        public IPhaseHandler Start => new Phase(() => _start = AllocatedBytes());

        public IPhaseHandler End => new Phase(() =>
        {
            long allocated = AllocatedBytes() - _start;
            if (game.Measuring)
            {
                game.ReceiptAllocated += allocated;
            }
        });
    }

    private sealed class Phase(Action action) : IPhaseHandler
    {
        public void Run(in PhaseTime time) => action();
    }
}

/// <summary>A server and its clients, each in its own engine, run frame after frame by the test.</summary>
internal sealed class ReplicationSession : IDisposable
{
    public const string Address = "server";

    private ReplicationSession(ReplicationEngine server)
    {
        Server = server;
    }

    public ReplicationEngine Server { get; }

    public List<ReplicationEngine> Clients { get; } = [];

    public ReplicationEngine Client => Clients[0];

    /// <summary>Starts a server that listens on the link, and clients that connect to it and enter the world.</summary>
    public static ReplicationSession Start(int clients = 1, Action<ReplicationEngine>? configure = null)
    {
        var hub = new LinkHub();
        TestGame.Hub = hub;
        var server = new ReplicationEngine(Side.Server, hub);
        var session = new ReplicationSession(server);
        try
        {
            configure?.Invoke(server);
            server.Start();
            server.Network.Listen(TestLink.TransportName, Address);
            for (int i = 0; i < clients; i++)
            {
                session.AddClient(configure);
            }

            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    public ReplicationEngine AddClient(Action<ReplicationEngine>? configure = null)
    {
        TestGame.Hub = Server.Hub;
        var client = new ReplicationEngine(Side.Client, Server.Hub);
        Clients.Add(client);
        client.Setting("network.playerName", "player" + Clients.Count, F.SettingValue.Types.Operation.Default);
        configure?.Invoke(client);
        client.Start();
        client.Network.Connect(Address, TestLink.TransportName);
        client.Game.Sessions.Start();
        PumpUntil(() => client.Network.Connections.Count == 1 && client.Network.Connections[0].State == ConnectionState.Connected && client.Game.Sessions.State == SessionState.Active);
        return client;
    }

    /// <summary>Gets the connection of the server to a client.</summary>
    public NetworkConnection ConnectionOf(ReplicationEngine client)
    {
        int index = Clients.IndexOf(client);
        return Server.Network.Connections[index];
    }

    /// <summary>Gets the player of a client, on the server.</summary>
    public NetworkPlayer PlayerOf(ReplicationEngine client) => ConnectionOf(client).Player!;

    public void Frame()
    {
        foreach (ReplicationEngine client in Clients)
        {
            client.Frame();
        }

        Server.Frame();
    }

    public void Frames(int count)
    {
        for (int i = 0; i < count; i++)
        {
            Frame();
        }
    }

    public void PumpUntil(Func<bool> condition, int maxFrames = 600)
    {
        for (int i = 0; i < maxFrames; i++)
        {
            if (condition())
            {
                return;
            }

            Frame();
        }

        if (!condition())
        {
            throw new TimeoutException("The condition did not hold in time.");
        }
    }

    /// <summary>Creates an entity of a definition on the server, at a position, and replicates it.</summary>
    public EntityId Spawn(string definition, WorldPosition position, NetworkConnection? owner = null)
    {
        EntityWorld world = Server.World;
        EntityId entity = world.Instantiate(Server.Game.Worlds.GetDefinition(definition));
        world.Set(entity, Server.Game.Worlds.WorldTransform, WorldTransform.At(position));
        Server.Entities.Replicate(DimensionId.Default, entity, Server.Game.Worlds.GetDefinition(definition), owner);
        return entity;
    }

    /// <summary>Gets the entity of a client that stands for an entity of the server.</summary>
    public bool TryGetOnClient(ReplicationEngine client, EntityId serverEntity, out EntityId local)
    {
        local = default;
        return Server.Entities.TryGetNetworkId(DimensionId.Default, serverEntity, out NetworkEntityId id) && client.Entities.TryGetEntity(id, out local);
    }

    public void Dispose()
    {
        foreach (ReplicationEngine client in Clients)
        {
            client.Dispose();
        }

        Server.Dispose();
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
