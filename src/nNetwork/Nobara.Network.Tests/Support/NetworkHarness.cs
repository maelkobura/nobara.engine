// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;
using Nobara.Core;
using Nobara.Core.Loading;
using Nobara.Core.Logging;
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

    private readonly List<F.SettingValue> _settings = [];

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

    /// <summary>Gets or sets whether the loop has the phase <c>PostSimulation</c>.</summary>
    public bool WithSendPhase { get; set; } = true;

    /// <summary>Gets or sets the code each instance of the game module runs when it initializes.</summary>
    public Action<Probe>? Setup { get; set; }

    /// <summary>Gets the engine, once started.</summary>
    public Engine Engine { get; private set; } = null!;

    /// <summary>Gets the game module of the main context, once started.</summary>
    public Probe Probe { get; private set; } = null!;

    /// <summary>Gets the network of the main context, once started.</summary>
    public INetwork Network => Probe.Network;

    /// <summary>Gets the implementation of the network, for the tests that reach the transports.</summary>
    internal NetworkService Service => (NetworkService)Probe.Network;

    /// <summary>Sets a configuration key of nNetwork, as the distribution would.</summary>
    public NetworkHarness Setting(string key, string value)
    {
        bool distribution = key is NetworkSettings.Timeout or NetworkSettings.RejectionLimit;
        _settings.Add(new F.SettingValue { Key = key, Operation = distribution ? F.SettingValue.Types.Operation.Set : F.SettingValue.Types.Operation.Default, Value = value });
        return this;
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
        };
        distribution.ErrorPolicy.Modules.Add(new F.ModulePolicy { Module = GameId, Policy = GamePolicy });
        distribution.Settings.AddRange(_settings);
        foreach (string id in new[] { NetworkModule.ModuleId, GameId })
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
                // A log file still open; the temporary folder is left behind.
            }
        }
    }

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
        manifest.Dependencies.Add(new F.Dependency { Id = NetworkModule.ModuleId, Range = "^1.0" });
        return manifest.ToByteArray();
    }

    private sealed class Source(NetworkHarness harness) : IModuleSource
    {
        public ModuleImage Discover(ExpectedModule module) =>
            new(module.Id, "memory:" + module.Id, module.Id == NetworkModule.ModuleId ? Embedded(typeof(NetworkModule)) : GameManifest());

        public LoadedModule Load(ModuleImage image) => image.Id == NetworkModule.ModuleId
            ? new LoadedModule(typeof(NetworkModule).Assembly, () => new NetworkModule())
            // The code of the tests is the code of the game module: an exception it throws is charged to it.
            : new LoadedModule(typeof(Probe).Assembly, () =>
            {
                var probe = new Probe(harness.Setup);
                harness.Probe = probe;
                return probe;
            });
    }
}

/// <summary>The game module of a harness: it declares the protocol of the tests, and runs the code a test gives it.</summary>
internal sealed class Probe(Action<Probe>? setup) : IModule
{
    public ModuleContext Context { get; private set; } = null!;

    public INetwork Network { get; private set; } = null!;

    public Protocol Protocol { get; private set; } = null!;

    public void Initialize(ModuleContext context)
    {
        Context = context;
        Network = context.Resolve<INetwork>();
        Protocol = Protocol.Declare(Network);
        setup?.Invoke(this);
    }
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
    public static Pair Udp(Action<Probe>? server = null, Action<Probe>? client = null, Action<NetworkHarness>? configure = null)
    {
        var pair = new Pair(new NetworkHarness(Side.Server) { Setup = server }, new NetworkHarness(Side.Client) { Setup = client });
        try
        {
            configure?.Invoke(pair.Server);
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
