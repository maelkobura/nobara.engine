// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;
using Nobara.Audio.Build;
using Nobara.Audio.Tests.Support;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Loading;
using Nobara.Core.Logging;
using Nobara.Core.Loop;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Entity.Build;
using Nobara.Game;
using Nobara.Network;
using Nobara.Network.Entities;
using Nobara.Network.Entities.Tests.Support;
using Nobara.ResourceCompiler;
using Nobara.ResourceCompiler.Nof;
using F = Nobara.Formats;

namespace Nobara.Audio.Network.Tests.Support;

/// <summary>
/// One engine of the tests: the real modules of audio, entities, and the
/// network, a test audio backend on a client, and a game module with sounds
/// and an entity definition. A server and its clients run in separate
/// engines, linked by <see cref="TestLink"/>, on the thread of the test,
/// which moves their clocks: one frame is one tick.
/// </summary>
internal sealed class SoundEngine : IDisposable
{
    public const string GameId = "example.game";

    public const string BackendId = "example.audio.test";

    public const string PlayState = "state:example.game.play";

    public const string IdleState = "state:example.game.idle";

    public const string PigId = "entity:example.game.pig";

    public const string BarkId = "sound:example.game.bark";

    public const string SirenId = "sound:example.game.siren";

    private static readonly Lazy<CompilationResult> Resources = new(CompileResources);

    private readonly List<F.SettingValue> _settings = [];

    public SoundEngine(Side side, LinkHub hub)
    {
        Side = side;
        Hub = hub;
        Root = Path.Combine(Path.GetTempPath(), "nobara-audio-network-tests", Guid.NewGuid().ToString("N"));
    }

    public Side Side { get; }

    public LinkHub Hub { get; }

    public string Root { get; }

    public ManualClock Clock { get; } = new();

    public MemoryLogSink Log { get; } = new();

    public TestAudioBackend Backend { get; } = new("test");

    public Engine Engine { get; private set; } = null!;

    public SoundGame Game { get; private set; } = null!;

    public INetwork Network => Game.Network;

    public INetworkEntities Entities => Game.Context.Resolve<INetworkEntities>();

    public IServerSounds Sounds => Game.Context.Resolve<IServerSounds>();

    public IAudioSystem Audio => Game.Context.Resolve<IAudioSystem>();

    public ISoundRegistry Registry => Game.Context.Resolve<ISoundRegistry>();

    public TestAudioDevice Device => Backend.Device ?? throw new InvalidOperationException("No device.");

    public EntityWorld World => Game.Worlds.TryGet(DimensionId.Default, out EntityWorld? world) ? world : throw new InvalidOperationException("No entity world.");

    public SoundEngine Setting(string key, string value, F.SettingValue.Types.Operation operation = F.SettingValue.Types.Operation.Set)
    {
        _settings.RemoveAll(s => s.Key == key);
        _settings.Add(new F.SettingValue { Key = key, Operation = operation, Value = value });
        return this;
    }

    public SoundEngine Start()
    {
        var loop = new F.Loop { TickRate = 30 };
        loop.Phases.Add(new F.Phase { Name = "Input" });
        loop.Phases.Add(new F.Phase { Name = "Simulation", Fixed = true });
        loop.Phases.Add(new F.Phase { Name = "PostSimulation" });
        loop.Phases.Add(new F.Phase { Name = "Render" });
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
        foreach (string id in Side == Side.Client ? [.. Modules, BackendId] : Modules)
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
        "nobara.game", "nobara.context", "nobara.entity", "nobara.network", "nobara.network.entities", AudioModule.ModuleId, GameId,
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

    private static byte[] BackendManifest()
    {
        var manifest = new F.ModuleManifest { Format = 1, Id = BackendId, Version = "1.0.0", Level = F.Level.Platform, Side = F.Side.Client, BackendOf = AudioModule.ModuleId };
        manifest.Dependencies.Add(new F.Dependency { Id = AudioModule.ModuleId, Range = "^1.0" });
        return manifest.ToByteArray();
    }

    private static CompilationResult CompileResources()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "Resources");
        var compiler = new ResourceCompiler.ResourceCompiler(new ResourceCompilerOptions
        {
            ModuleId = GameId,
            ResourcesDirectory = root,
            Dependencies =
            [
                CompiledModule.FromAssembly(typeof(EntityModule).Assembly.Location)!,
                CompiledModule.FromAssembly(typeof(AudioModule).Assembly.Location)!,
            ],
            Plugins = [new EntityPlugin(), new AudioPlugin()],
        });
        CompilationResult result = compiler.Compile(Directory.EnumerateFiles(root, "*.nof"));
        if (!result.Success)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
        }

        return result;
    }

    private static Stream? OpenGameResource(string name)
    {
        CompilationResult game = Resources.Value;
        if (name == "nobara/resources.pb")
        {
            return new MemoryStream(game.Bundle!.ToByteArray(), writable: false);
        }

        const string Prefix = "nobara/files/";
        EmbeddedFile? file = name.StartsWith(Prefix, StringComparison.Ordinal) ? game.Files.FirstOrDefault(f => f.Path == name[Prefix.Length..]) : null;
        return file is null ? null : new MemoryStream(file.Content ?? File.ReadAllBytes(file.SourcePath), writable: false);
    }

    private sealed class Source(SoundEngine engine) : IModuleSource
    {
        public ModuleImage Discover(ExpectedModule module) => new(module.Id, "memory:" + module.Id, module.Id switch
        {
            "nobara.game" => Embedded(typeof(GameModule)),
            "nobara.context" => Embedded(typeof(ContextModule)),
            "nobara.entity" => Embedded(typeof(EntityModule)),
            "nobara.network" => Embedded(typeof(NetworkModule)),
            "nobara.network.entities" => Embedded(typeof(NetworkEntitiesModule)),
            AudioModule.ModuleId => Embedded(typeof(AudioModule)),
            BackendId => BackendManifest(),
            _ => GameManifest(),
        });

        public LoadedModule Load(ModuleImage image) => image.Id switch
        {
            "nobara.game" => new LoadedModule(typeof(GameModule).Assembly, () => new GameModule()),
            "nobara.context" => new LoadedModule(typeof(ContextModule).Assembly, () => new ContextModule()),
            "nobara.entity" => new LoadedModule(typeof(EntityModule).Assembly, () => new EntityModule()),
            "nobara.network" => new LoadedModule(typeof(NetworkModule).Assembly, () => new NetworkModule()),
            "nobara.network.entities" => new LoadedModule(typeof(NetworkEntitiesModule).Assembly, () => new NetworkEntitiesModule()),
            AudioModule.ModuleId => new LoadedModule(typeof(AudioModule).Assembly, () => new AudioModule()),
            BackendId => new LoadedModule(null, () => new BackendModule(engine.Backend)),
            _ => new LoadedModule(typeof(SoundGame).Assembly, () => engine.Game = new SoundGame(engine.Hub), OpenGameResource),
        };
    }

    /// <summary>The module of the audio backend of a client: it registers the test backend.</summary>
    private sealed class BackendModule(TestAudioBackend backend) : IModule
    {
        public void Initialize(ModuleContext context) => context.Resolve<IAudioBackends>().Register(context, backend);
    }
}

/// <summary>
/// The game module of an engine of the tests: it creates the entity world of
/// the default dimension with each world session, registers the test link,
/// and measures what an emission allocates on the loop thread.
/// </summary>
internal sealed class SoundGame(LinkHub hub) : IModule
{
    public ModuleContext Context { get; private set; } = null!;

    public INetwork Network { get; private set; } = null!;

    public IWorldSessions Sessions { get; private set; } = null!;

    public IEntityWorlds Worlds { get; private set; } = null!;

    public TestLink Link { get; private set; } = null!;

    public void Initialize(ModuleContext context)
    {
        Context = context;
        Network = context.Resolve<INetwork>();
        Sessions = context.Resolve<IWorldSessions>();
        Worlds = context.Resolve<IEntityWorlds>();
        Link = new TestLink(hub);
        context.Resolve<INetworkTransports>().Register(context, Link);
        Sessions.SubscribeStarting(context, _ => Worlds.Create(context, DimensionId.Default));
        Sessions.SubscribeEnded(context, _ => Worlds.Destroy(context, DimensionId.Default));
        IStateStack states = context.Resolve<IStateStack>();
        states.Register(context, SoundEngine.PlayState, () => new PlayState(Sessions));
        states.Register(context, SoundEngine.IdleState, () => new IdleState());
    }

    private sealed class PlayState(IWorldSessions sessions) : ApplicationState
    {
        public override void Enter() => sessions.Start();
    }

    private sealed class IdleState : ApplicationState
    {
    }
}

/// <summary>A server and its clients, each in its own engine, run frame after frame by the test.</summary>
internal sealed class SoundSession : IDisposable
{
    public const string Address = "server";

    private SoundSession(SoundEngine server)
    {
        Server = server;
    }

    public SoundEngine Server { get; }

    public List<SoundEngine> Clients { get; } = [];

    /// <summary>Starts a server that listens on the link, and clients that connect to it and enter the world.</summary>
    public static SoundSession Start(int clients)
    {
        var hub = new LinkHub();
        var server = new SoundEngine(Side.Server, hub);
        var session = new SoundSession(server);
        try
        {
            server.Start();
            server.Network.Listen(TestLink.TransportName, Address);
            for (int i = 0; i < clients; i++)
            {
                session.AddClient();
            }

            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    public SoundEngine AddClient()
    {
        var client = new SoundEngine(Side.Client, Server.Hub);
        Clients.Add(client);
        client.Setting("network.playerName", "player" + Clients.Count, F.SettingValue.Types.Operation.Default);
        client.Start();
        client.Network.Connect(Address, TestLink.TransportName);
        client.Game.Sessions.Start();
        PumpUntil(() => client.Network.Connections.Count == 1 && client.Network.Connections[0].State == ConnectionState.Connected && client.Game.Sessions.State == SessionState.Active);
        client.Registry.CompleteDecoding();
        return client;
    }

    /// <summary>Gets the connection of the server to a client.</summary>
    public NetworkConnection ConnectionOf(SoundEngine client) => Server.Network.Connections[Clients.IndexOf(client)];

    /// <summary>Gets the area of interest of a client, on the server.</summary>
    public InterestArea AreaOf(SoundEngine client) =>
        Server.Network.Areas.TryGet(ConnectionOf(client), out InterestArea? area) ? area : throw new InvalidOperationException("No area.");

    public void Frame()
    {
        foreach (SoundEngine client in Clients)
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

    /// <summary>Creates a pig on the server at a position and replicates it.</summary>
    public EntityId Spawn(WorldPosition position)
    {
        EntityWorld world = Server.World;
        EntityDefinition definition = Server.Game.Worlds.GetDefinition(SoundEngine.PigId);
        EntityId entity = world.Instantiate(definition);
        world.Set(entity, Server.Game.Worlds.WorldTransform, WorldTransform.At(position));
        Server.Entities.Replicate(DimensionId.Default, entity, definition);
        return entity;
    }

    public void Dispose()
    {
        foreach (SoundEngine client in Clients)
        {
            client.Dispose();
        }

        Server.Dispose();
    }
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
