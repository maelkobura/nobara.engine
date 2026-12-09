// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Loading;
using Nobara.Core.Loop;
using Nobara.Core.Logging;
using Nobara.Blocks;
using Nobara.Entity;
using Nobara.Event;
using Nobara.Game;
using Nobara.Items;
using Nobara.Network.Entities;
using Nobara.Network.MemoryTransport;
using F = Nobara.Formats;

namespace Nobara.Network.Tests.Support;

/// <summary>
/// One engine whose modules live in memory: the real network module, and a
/// game module whose steps run the code a test gives it. A test runs two of
/// them, a server and a client, on its own thread, and moves their clocks.
/// </summary>
internal sealed class NetworkHarness : IDisposable
{
    public const string GameId = "example.game";

    /// <summary>The state of a server: it opens the world session when it enters.</summary>
    public const string PlayState = "state:example.play";

    /// <summary>The state of a client: it does nothing; a test starts the session when it needs one.</summary>
    public const string IdleState = "state:example.idle";

    private readonly List<F.SettingValue> _settings = [];
    private ContextHost? _contextHost;

    public NetworkHarness(Side side)
    {
        Side = side;
        Root = Path.Combine(Path.GetTempPath(), "nobara-network-tests", Guid.NewGuid().ToString("N"));
    }

    public Side Side { get; }

    /// <summary>Gets the scratch folder of the data folders.</summary>
    public string Root { get; }

    /// <summary>Gets the clock of the loop, which only the test moves.</summary>
    public ManualClock Clock { get; } = new();

    /// <summary>Gets the messages the engine logged.</summary>
    public MemoryLogSink Log { get; } = new();

    /// <summary>Gets or sets the error policy of the game module.</summary>
    public F.Policy GamePolicy { get; set; } = F.Policy.Stop;

    /// <summary>Gets or sets the version of the game module.</summary>
    public string GameVersion { get; set; } = "1.0.0";

    /// <summary>Gets the other game modules of the engine, which do nothing, with their sides.</summary>
    public List<(string Id, F.Side Side)> ExtraModules { get; } = [];

    /// <summary>Gets or sets whether the engine runs the game time, the items, and the blocks, which register session index tables.</summary>
    public bool WithRegistries { get; set; }

    /// <summary>Gets or sets whether the engine runs the game time, the entities, and the extension that links players to entities.</summary>
    public bool WithEntities { get; set; }

    /// <summary>Gets or sets whether the engine runs the game time.</summary>
    public bool WithGameTime { get; set; }

    /// <summary>Gets or sets whether the engine runs the event module.</summary>
    public bool WithEvents { get; set; }

    /// <summary>Gets or sets whether the engine runs the extension that carries packets in memory between the contexts of the process.</summary>
    public bool WithMemoryTransport { get; set; }

    /// <summary>
    /// Gets or sets whether the engine runs on the system clock, as it must
    /// when a client hosts an integrated server: the server context is paced
    /// by its own ticks. <see cref="Frame"/> then runs a frame without moving
    /// any clock.
    /// </summary>
    public bool RealTime { get; set; }

    /// <summary>Gets the modules of other assemblies the engine runs for real, by identifier, such as an authentication module.</summary>
    public Dictionary<string, Type> RealModules { get; } = [];

    /// <summary>Gets or sets whether the engine runs in development mode.</summary>
    public bool DevelopmentMode { get; set; }

    /// <summary>Gets or sets whether a server opens its world session as it starts.</summary>
    public bool OpenWorld { get; set; } = true;

    /// <summary>Gets or sets whether the loop has the phase <c>PostSimulation</c>.</summary>
    public bool WithSendPhase { get; set; } = true;

    /// <summary>Gets or sets the initial state of the server side, which the code of the test registers; <see cref="PlayState"/> when <see langword="null"/>.</summary>
    public string? ServerState { get; set; }

    /// <summary>Gets the other states of the game module on the client side, which the code of the test registers.</summary>
    public List<string> ClientStates { get; } = [];

    /// <summary>Gets or sets the code each instance of the game module runs when it initializes.</summary>
    public Action<Probe>? Setup { get; set; }

    /// <summary>Gets the engine, once started.</summary>
    public Engine Engine { get; private set; } = null!;

    /// <summary>Gets the game module of the main context, once started.</summary>
    public Probe Probe { get; private set; } = null!;

    /// <summary>Gets the game module of the integrated server, once it initialized; it runs on the loop thread of the server.</summary>
    public Probe? ServerProbe { get; private set; }

    /// <summary>Gets the lever on contexts of the main context, held by the context module.</summary>
    public ContextControl ContextControl => _contextHost?.Control ?? throw new InvalidOperationException("The context module of the main context has not registered yet.");

    /// <summary>Gets the network of the main context, once started.</summary>
    public INetwork Network => Probe.Network;

    /// <summary>Gets the implementation of the network, for the tests that reach the transports.</summary>
    internal NetworkService Service => (NetworkService)Probe.Network;

    /// <summary>Sets a configuration key of nNetwork, as the distribution would.</summary>
    public NetworkHarness Setting(string key, string value)
    {
        bool distribution = key is NetworkSettings.Timeout or NetworkSettings.RejectionLimit or NetworkSettings.Encryption or NetworkSettings.HandshakeTimeout or NetworkSettings.AreaMargin or NetworkSettings.InputRedundancy or NetworkSettings.InputQueue or NetworkSettings.InputLead;
        _settings.Add(new F.SettingValue { Key = key, Operation = distribution ? F.SettingValue.Types.Operation.Set : F.SettingValue.Types.Operation.Default, Value = value });
        return this;
    }

    /// <summary>Finds a UDP port of the loopback interface that no program uses now, for a server that listens with <see cref="INetwork.Listen()"/>.</summary>
    public static string FreeUdpPort()
    {
        using var socket = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
        return ((System.Net.IPEndPoint)socket.Client.LocalEndPoint!).Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Loads and starts the engine.</summary>
    public NetworkHarness Start()
    {
        var loop = new F.Loop { TickRate = 30 };
        loop.Phases.Add(new F.Phase { Name = "Input" });
        loop.Phases.Add(new F.Phase { Name = "Simulation", Fixed = true });
        if (WithSendPhase)
        {
            loop.Phases.Add(new F.Phase { Name = "PostSimulation" });
        }

        loop.Phases.Add(new F.Phase { Name = "Render", Side = F.Side.Client });
        var distribution = new F.DistributionManifest
        {
            Format = 1,
            Id = "example",
            Name = "Example",
            Version = "0.1.0",
            ErrorPolicy = new F.ErrorPolicy { DefaultPolicy = F.Policy.Stop },
            Loop = loop,
            States = new F.InitialStates { Client = IdleState, Server = ServerState ?? PlayState },
        };
        distribution.ErrorPolicy.Modules.Add(new F.ModulePolicy { Module = GameId, Policy = GamePolicy });
        distribution.Settings.AddRange(_settings);
        foreach (string id in Modules)
        {
            distribution.Modules.Add(new F.DistributionModule { Id = id, Version = id == GameId ? GameVersion : "1.0.0", Hash = ByteString.CopyFrom(new byte[32]) });
        }

        Engine = Engine.Load(new EngineOptions
        {
            Side = Side,
            DistributionManifest = distribution.ToByteArray(),
            ModuleSource = new Source(this),
            Paths = EnginePaths.At(Root),
            TimeProvider = RealTime ? null : Clock,
            DevelopmentMode = DevelopmentMode,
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
        if (!RealTime)
        {
            Clock.Advance(TimeSpan.FromSeconds(1.0 / 30));
        }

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
                // A log file still open; the temporary folder is left behind.
            }
        }
    }

    private IEnumerable<string> Modules =>
        (WithEvents ? new[] { "nobara.event" } : [])
            .Concat(WithEntities || WithRegistries || WithGameTime ? new[] { "nobara.game" } : [])
            .Concat(WithEntities ? new[] { "nobara.entity" } : [])
            .Concat(["nobara.context", NetworkModule.ModuleId])
            .Concat(WithMemoryTransport ? new[] { MemoryTransportModule.ModuleId } : [])
            .Concat(WithEntities ? new[] { NetworkEntitiesModule.ModuleId } : [])
            .Concat(WithRegistries ? new[] { "nobara.items", "nobara.blocks" } : [])
            .Concat(RealModules.Keys)
            .Concat([GameId])
            .Concat(ExtraModules.Select(m => m.Id));

    private static byte[] Embedded(Type module)
    {
        using Stream stream = module.Assembly.GetManifestResourceStream(AssemblyModuleSource.ManifestResource)!;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private byte[] ExtraManifest(string id)
    {
        var manifest = new F.ModuleManifest { Format = 1, Id = id, Version = "1.0.0", Level = F.Level.Game, Side = ExtraModules.Single(m => m.Id == id).Side };
        return manifest.ToByteArray();
    }

    private byte[] GameManifest()
    {
        var manifest = new F.ModuleManifest { Format = 1, Id = GameId, Version = GameVersion, Level = F.Level.Game, Side = F.Side.Both };
        manifest.Dependencies.Add(new F.Dependency { Id = NetworkModule.ModuleId, Range = "^1.0" });
        manifest.Dependencies.Add(new F.Dependency { Id = "nobara.context", Range = "^1.0" });
        manifest.Dependencies.Add(new F.Dependency { Id = "nobara.event", Range = "^1.0", Optional = true });
        manifest.Dependencies.Add(new F.Dependency { Id = "nobara.game", Range = "^1.0", Optional = true });
        manifest.Dependencies.Add(new F.Dependency { Id = "nobara.blocks", Range = "^1.0", Optional = true });
        manifest.Dependencies.Add(new F.Dependency { Id = "nobara.items", Range = "^1.0", Optional = true });

        manifest.Dependencies.Add(new F.Dependency { Id = "nobara.entity", Range = "^1.0", Optional = true });
        manifest.Dependencies.Add(new F.Dependency { Id = NetworkEntitiesModule.ModuleId, Range = "^1.0", Optional = true });
        manifest.Dependencies.Add(new F.Dependency { Id = MemoryTransportModule.ModuleId, Range = "^1.0", Optional = true });
        foreach (string id in RealModules.Keys)
        {
            // The game module reads and sets the keys of the modules it depends on.
            manifest.Dependencies.Add(new F.Dependency { Id = id, Range = "^1.0", Optional = true });
        }

        manifest.States.Add(new F.StateDeclaration { Id = PlayState });
        manifest.States.Add(new F.StateDeclaration { Id = IdleState });
        foreach (string state in ClientStates)
        {
            manifest.States.Add(new F.StateDeclaration { Id = state, Side = F.Side.Client });
        }

        if (ServerState is not null)
        {
            manifest.States.Add(new F.StateDeclaration { Id = ServerState, Side = F.Side.Server });
        }
        return manifest.ToByteArray();
    }

    private sealed class Source(NetworkHarness harness) : IModuleSource
    {
        public ModuleImage Discover(ExpectedModule module) => new(module.Id, "memory:" + module.Id, module.Id switch
        {
            NetworkModule.ModuleId => Embedded(typeof(NetworkModule)),
            "nobara.context" => Embedded(typeof(ContextModule)),
            "nobara.event" => Embedded(typeof(EventModule)),
            "nobara.game" => Embedded(typeof(GameModule)),
            "nobara.items" => Embedded(typeof(ItemsModule)),
            "nobara.blocks" => Embedded(typeof(BlocksModule)),

            "nobara.entity" => Embedded(typeof(EntityModule)),
            NetworkEntitiesModule.ModuleId => Embedded(typeof(NetworkEntitiesModule)),
            MemoryTransportModule.ModuleId => Embedded(typeof(MemoryTransportModule)),
            GameId => harness.GameManifest(),
            _ when harness.RealModules.TryGetValue(module.Id, out Type? real) => Embedded(real),
            _ => harness.ExtraManifest(module.Id),
        });

        public LoadedModule Load(ModuleImage image) => image.Id switch
        {
            NetworkModule.ModuleId => new LoadedModule(typeof(NetworkModule).Assembly, () => new NetworkModule()),
            "nobara.context" => new LoadedModule(typeof(ContextModule).Assembly, () => new ContextHost(harness)),
            "nobara.event" => new LoadedModule(typeof(EventModule).Assembly, () => new EventModule()),
            "nobara.game" => new LoadedModule(typeof(GameModule).Assembly, () => new GameModule()),
            "nobara.items" => new LoadedModule(typeof(ItemsModule).Assembly, () => new ItemsModule()),
            "nobara.blocks" => new LoadedModule(typeof(BlocksModule).Assembly, () => new BlocksModule()),

            "nobara.entity" => new LoadedModule(typeof(EntityModule).Assembly, () => new EntityModule()),
            NetworkEntitiesModule.ModuleId => new LoadedModule(typeof(NetworkEntitiesModule).Assembly, () => new NetworkEntitiesModule()),
            MemoryTransportModule.ModuleId => new LoadedModule(typeof(MemoryTransportModule).Assembly, () => new MemoryTransportModule()),
            _ when harness.RealModules.TryGetValue(image.Id, out Type? real) => new LoadedModule(real.Assembly, () => (IModule)Activator.CreateInstance(real)!),
            not GameId => new LoadedModule(typeof(Probe).Assembly, () => new EmptyModule()),

            // The code of the tests is the code of the game module: an exception it throws is charged to it.
            _ => new LoadedModule(typeof(Probe).Assembly, () => new Probe(harness.Setup, harness.OpenWorld, harness.Initialized)),
        };
    }

    /// <summary>
    /// The context module, wrapped so that the test reaches the lever on
    /// contexts that the context module holds through its reservation of
    /// <c>core.contexts</c>: in the engines of these tests, nothing else
    /// creates the integrated server.
    /// </summary>
    private sealed class ContextHost(NetworkHarness harness) : IModule
    {
        private readonly IModule _inner = new ContextModule();
        private ModuleContext? _context;

        public ContextControl Control => _context!.GetContextControl();

        public void Register(ModuleContext context)
        {
            _context = context;
            if (context.Side == harness.Side)
            {
                harness._contextHost = this;
            }

            _inner.Register(context);
        }

        public void Initialize(ModuleContext context) => _inner.Initialize(context);

        public void Start(ModuleContext context) => _inner.Start(context);

        public void Stop(ModuleContext context) => _inner.Stop(context);

        public void Release(ModuleContext context) => _inner.Release(context);

        public void OnDependencyDisabled(ModuleContext context, ModuleInfo dependency) => _inner.OnDependencyDisabled(context, dependency);
    }

    /// <summary>Keeps the game module of each context: the main one, and the integrated server.</summary>
    private void Initialized(Probe probe)
    {
        if (probe.Context.Side == Side)
        {
            Probe = probe;
        }
        else
        {
            ServerProbe = probe;
        }
    }
}

/// <summary>The game module of a harness: it declares the protocol of the tests, and runs the code a test gives it.</summary>
internal sealed class Probe(Action<Probe>? setup, bool openWorld, Action<Probe>? initialized = null) : IModule
{
    public ModuleContext Context { get; private set; } = null!;

    public INetwork Network { get; private set; } = null!;

    public IWorldSessions Sessions { get; private set; } = null!;

    public Protocol Protocol { get; private set; } = null!;

    public void Initialize(ModuleContext context)
    {
        Context = context;
        Network = context.Resolve<INetwork>();
        Sessions = context.Resolve<IWorldSessions>();
        IStateStack states = context.Resolve<IStateStack>();
        states.Register(context, NetworkHarness.PlayState, () => new OpenState(Sessions, openWorld));
        states.Register(context, NetworkHarness.IdleState, () => new IdleState());
        Protocol = Protocol.Declare(Network);
        initialized?.Invoke(this);
        setup?.Invoke(this);
    }
}

/// <summary>A game module that does nothing.</summary>
internal sealed class EmptyModule : IModule
{
}

/// <summary>The state of a server: it opens the world session, unless a test opens it later.</summary>
internal sealed class OpenState(IWorldSessions sessions, bool open) : ApplicationState
{
    public override void Enter()
    {
        if (open)
        {
            sessions.Start();
        }
    }
}

/// <summary>The state of a client, which does nothing.</summary>
internal sealed class IdleState : ApplicationState
{
}

/// <summary>The message types of the tests, declared the same way on both sides.</summary>
internal sealed class Protocol
{
    private Protocol(INetwork network)
    {
        Chat = network.Declare<Chat>("example.chat", NetworkChannel.Messages, MessageDirection.ClientToServer);
        Bulk = network.Declare<Chat>("example.bulk", NetworkChannel.Messages, MessageDirection.ClientToServer, MessageRate.Unlimited);
        Ping = network.Declare<Ping>("example.ping", NetworkChannel.UnreliableMessages, MessageDirection.Both, MessageRate.Unlimited);
        Notice = network.Declare<Notice>("example.notice", NetworkChannel.Messages, MessageDirection.ServerToClient);
    }

    /// <summary>Gets a reliable message from clients, at the default rate.</summary>
    public MessageType<Chat> Chat { get; }

    /// <summary>Gets a reliable message from clients, with no rate limit.</summary>
    public MessageType<Chat> Bulk { get; }

    /// <summary>Gets an unreliable message both ways.</summary>
    public MessageType<Ping> Ping { get; }

    /// <summary>Gets a reliable message from the server.</summary>
    public MessageType<Notice> Notice { get; }

    public static Protocol Declare(INetwork network) => new(network);
}

[NetSerializable]
internal partial struct Chat
{
    [NetVarInt]
    public int Number;

    [NetRange(0, 1000)]
    public int Mood;
}

[NetSerializable]
internal partial struct Ping
{
    public uint Sequence;
}

[NetSerializable]
internal partial struct Notice
{
    public int Value;

    public bool Final;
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

/// <summary>A server and a client, each in its own engine, run frame after frame by the test.</summary>
internal sealed class Pair : IDisposable
{
    public Pair(NetworkHarness server, NetworkHarness client)
    {
        Server = server;
        Client = client;
    }

    public NetworkHarness Server { get; }

    public NetworkHarness Client { get; }

    /// <summary>Starts a server that listens with UDP on the loopback interface, and a client that connects to it.</summary>
    public static Pair Udp(Action<Probe>? server = null, Action<Probe>? client = null, Action<NetworkHarness>? configure = null, bool encrypt = true, Action<NetworkHarness>? configureClient = null)
    {
        var pair = new Pair(new NetworkHarness(Side.Server) { Setup = server }, new NetworkHarness(Side.Client) { Setup = client });
        try
        {
            if (!encrypt)
            {
                // Raw packets of the tests are not encrypted.
                pair.Server.Setting(NetworkSettings.Encryption, "false");
                pair.Client.Setting(NetworkSettings.Encryption, "false");
            }

            configure?.Invoke(pair.Server);
            configureClient?.Invoke(pair.Client);
            pair.Server.Start();
            pair.Client.Start();
            pair.Address = pair.Server.Network.Listen(INetworkTransports.UdpName, "127.0.0.1:0");
            pair.Client.Network.Connect(pair.Address);
            pair.PumpUntil(() => pair.Server.Network.Connections.Count == 1 && pair.ClientConnection?.State == ConnectionState.Connected);
            return pair;
        }
        catch
        {
            pair.Dispose();
            throw;
        }
    }

    /// <summary>Gets the address where the server listens.</summary>
    public string Address { get; private set; } = string.Empty;

    /// <summary>Gets the connection of the client to the server.</summary>
    public NetworkConnection? ClientConnection => Client.Network.Connections.Count > 0 ? Client.Network.Connections[0] : null;

    /// <summary>Gets the connection of the server to the client.</summary>
    public NetworkConnection ServerConnection => Server.Network.Connections[0];

    /// <summary>Runs frames of both engines until a condition holds, waiting for the threads of the transports.</summary>
    public void PumpUntil(Func<bool> condition, int timeoutMilliseconds = 10000)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.ElapsedMilliseconds > timeoutMilliseconds)
            {
                throw new TimeoutException("The condition did not hold in time.");
            }

            Frame();
            Thread.Sleep(1);
        }
    }

    /// <summary>Runs one frame of the client, then one of the server.</summary>
    public void Frame()
    {
        Client.Frame();
        Server.Frame();
    }

    public void Dispose()
    {
        Client.Dispose();
        Server.Dispose();
    }
}
