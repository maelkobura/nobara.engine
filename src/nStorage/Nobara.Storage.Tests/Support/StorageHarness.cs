// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Loading;
using Nobara.Core.Logging;
using Nobara.Game;
using Nobara.Items;
using Nobara.Items.Build;
using Nobara.Network;
using Nobara.Network.Entities.Tests.Support;
using Nobara.ResourceCompiler;
using Nobara.ResourceCompiler.Nof;
using Nobara.Storage.Build;
using Nobara.Storage.Tests.Schemas;
using F = Nobara.Formats;

namespace Nobara.Storage.Tests.Support;

/// <summary>
/// One engine of the tests, its modules in memory: the real modules nGame,
/// nContext, nNetwork, nItems, and nStorage, and a game module whose items
/// are compiled from <see cref="ItemsNof"/> and which registers the component
/// types of the tests. A server and a client run in separate engines, linked
/// by <see cref="TestLink"/>, on the thread of the test.
/// </summary>
internal sealed class StorageHarness : IDisposable
{
    public const string GameId = "example.arms";

    public const string IdleState = "state:example.arms.idle";

    public const string Blade = "item:example.arms.blade";

    public const string Relic = "item:example.arms.relic";

    public const string Chest = "item:example.arms.chest";

    public const string Pebble = "item:example.arms.pebble";

    /// <summary>A module of the client alone, whose item sorts before the others and moves their indices on that side.</summary>
    public const string AcornsId = "example.acorns";

    public const string ClientAcorn = "item:example.acorns.acorn";

    public const string SwordName = "example.arms.sword";

    public const string MarkName = "example.arms.mark";

    public const string ExtraName = "example.arms.extra";

    /// <summary>
    /// The items of the tests: a blade that stacks by 16 and has both test
    /// components, a relic with a unique identity, a chest of 2 × 3 cells, and
    /// a pebble without components.
    /// </summary>
    public const string ItemsNof = """
        <Item><Name>Blade</Name><Content>
          <MaxStack>16</MaxStack>
          <Component ref="example.arms.sword"><Name>Plain</Name><Wear>0</Wear></Component>
          <Component ref="example.arms.mark"><Value>1</Value></Component>
        </Content></Item>
        <Item><Name>Relic</Name>
          <Properties><UniqueIdentity>true</UniqueIdentity></Properties>
          <Content><Component ref="example.arms.sword"><Name>Ancient</Name><Wear>0</Wear></Component></Content>
        </Item>
        <Item><Name>Chest</Name><Content>
          <Component ref="nobara.storage.size"><Width>2</Width><Height>3</Height></Component>
        </Content></Item>
        <Item><Name>Pebble</Name><Content/></Item>
        """;

    /// <summary>An item whose name sorts before the others, which moves their indices.</summary>
    public const string ExtraItem = "<Item><Name>Acorn</Name><Content/></Item>";

    private static readonly string[] Modules = ["nobara.game", "nobara.context", NetworkModule.ModuleId, ItemsModule.ModuleId, StorageModule.ModuleId, GameId];

    public StorageHarness(Side side = Side.Client, LinkHub? hub = null)
    {
        Side = side;
        Hub = hub ?? new LinkHub();
        Root = Path.Combine(Path.GetTempPath(), "nobara-storage-tests", Guid.NewGuid().ToString("N"));
    }

    public Side Side { get; }

    public LinkHub Hub { get; }

    /// <summary>Gets the scratch folder of the engine.</summary>
    public string Root { get; }

    public ManualClock Clock { get; } = new();

    public MemoryLogSink Log { get; } = new();

    /// <summary>Gets or sets the content of the <c>.nof</c> file of the game module.</summary>
    public string Nof { get; set; } = ItemsNof;

    /// <summary>Gets or sets what the game module does last while it initializes, such as registering a predicate.</summary>
    public Action<StorageProbe>? OnInitialize { get; set; }

    /// <summary>Gets or sets whether the engine runs in development mode, which reloads resources.</summary>
    public bool DevelopmentMode { get; set; }

    /// <summary>Gets or sets whether the engine has the module <see cref="AcornsId"/>, of the client side.</summary>
    public bool Acorns { get; set; }

    /// <summary>Gets or sets whether the game module registers a component type before the others, which moves their session indices.</summary>
    public bool ExtraComponent { get; set; }

    /// <summary>Gets or sets the name that a client gives to its server, or <see langword="null"/> for the default one.</summary>
    public string? PlayerName { get; set; }

    public Engine Engine { get; private set; } = null!;

    public StorageProbe Probe { get; private set; } = null!;

    public IItemStacks Stacks => Probe.Stacks;

    public IInventories Inventories => Probe.Inventories;

    /// <summary>Gets the stacks as nStorage implements them, for the internal members.</summary>
    public ItemStacks Internal => (ItemStacks)Probe.Stacks;

    public IItemRegistry Registry => Probe.Registry;

    public INetwork Network => Probe.Network;

    public ItemType Item(string objectId) => Registry.Get(objectId);

    /// <summary>Loads the engine: steps 0 and 1.</summary>
    public Engine Load()
    {
        var loop = new F.Loop { TickRate = 30 };
        loop.Phases.Add(new F.Phase { Name = "Input" });
        loop.Phases.Add(new F.Phase { Name = "Simulation", Fixed = true });
        loop.Phases.Add(new F.Phase { Name = "Render", Side = F.Side.Client });
        var distribution = new F.DistributionManifest
        {
            Format = 1,
            Id = "example",
            Name = "Example",
            Version = "0.1.0",
            ErrorPolicy = new F.ErrorPolicy { DefaultPolicy = F.Policy.Stop },
            Loop = loop,
            States = new F.InitialStates { Client = IdleState, Server = IdleState },
        };
        foreach (string id in Acorns ? [.. Modules, AcornsId] : Modules)
        {
            distribution.Modules.Add(new F.DistributionModule { Id = id, Version = "1.0.0", Hash = ByteString.CopyFrom(new byte[32]) });
        }

        if (PlayerName is not null)
        {
            distribution.Settings.Add(new F.SettingValue { Key = NetworkSettings.PlayerName, Operation = F.SettingValue.Types.Operation.Default, Value = PlayerName });
        }

        byte[] resources = Bundle(GameId, "Example/Arms", Nof);
        byte[]? acorns = Acorns ? Bundle(AcornsId, "Example/Acorns", ExtraItem) : null;
        Engine = Engine.Load(new EngineOptions
        {
            Side = Side,
            DistributionManifest = distribution.ToByteArray(),
            ModuleSource = new Source(this, resources, acorns),
            Paths = EnginePaths.At(Root),
            TimeProvider = Clock,
            FramePacing = FramePacing.Free,
            DevelopmentMode = DevelopmentMode,
            LogToConsole = false,
            LogToFile = false,
            LogSinks = [Log],
            MinimumLogLevel = LogLevel.Debug,
        });
        return Engine;
    }

    /// <summary>Loads and starts the engine.</summary>
    public StorageHarness Start()
    {
        Load();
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

    /// <summary>Reloads the resources of the game module.</summary>
    public void Reload(string nof)
    {
        Engine.ReloadResources(GameId, Bundle(GameId, "Example/Arms", nof));
        Frame();
    }

    /// <summary>Compiles a <c>.nof</c> file of the game module.</summary>
    public static CompilationResult Compile(string nof) => Compile(GameId, "Example/Arms", nof);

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

    private static byte[] Bundle(string moduleId, string ns, string nof)
    {
        CompilationResult result = Compile(moduleId, ns, nof);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        return result.Bundle!.ToByteArray();
    }

    private static CompilationResult Compile(string moduleId, string ns, string nof)
    {
        string root = Path.Combine(Path.GetTempPath(), "nobara-storage-tests", "nof-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "items.nof"), $"<Nobara version=\"1.0.0\" namespace=\"{ns}\">\n{nof}\n</Nobara>");
            var compiler = new ResourceCompiler.ResourceCompiler(new ResourceCompilerOptions
            {
                ModuleId = moduleId,
                ResourcesDirectory = root,
                Dependencies = [CompiledModule.FromAssembly(typeof(ItemsModule).Assembly.Location)!, CompiledModule.FromAssembly(typeof(StorageModule).Assembly.Location)!],
                Plugins = [new ItemPlugin(), new InventoryPlugin()],
            });
            return compiler.Compile(Directory.EnumerateFiles(root, "*.nof"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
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
        foreach (string id in Modules.Where(m => m != GameId))
        {
            manifest.Dependencies.Add(new F.Dependency { Id = id, Range = "^1.0" });
        }

        manifest.States.Add(new F.StateDeclaration { Id = IdleState });
        return manifest.ToByteArray();
    }

    private static byte[] AcornsManifest()
    {
        var manifest = new F.ModuleManifest { Format = 1, Id = AcornsId, Version = "1.0.0", Level = F.Level.Game, Side = F.Side.Client };
        manifest.Dependencies.Add(new F.Dependency { Id = ItemsModule.ModuleId, Range = "^1.0" });
        return manifest.ToByteArray();
    }

    private sealed class Source(StorageHarness harness, byte[] resources, byte[]? acorns) : IModuleSource
    {
        public ModuleImage Discover(ExpectedModule module) => new(module.Id, "memory:" + module.Id, module.Id switch
        {
            "nobara.game" => Embedded(typeof(GameModule)),
            "nobara.context" => Embedded(typeof(ContextModule)),
            NetworkModule.ModuleId => Embedded(typeof(NetworkModule)),
            ItemsModule.ModuleId => Embedded(typeof(ItemsModule)),
            StorageModule.ModuleId => Embedded(typeof(StorageModule)),
            AcornsId => AcornsManifest(),
            _ => GameManifest(),
        });

        public LoadedModule Load(ModuleImage image) => image.Id switch
        {
            "nobara.game" => new LoadedModule(typeof(GameModule).Assembly, () => new GameModule()),
            "nobara.context" => new LoadedModule(typeof(ContextModule).Assembly, () => new ContextModule()),
            NetworkModule.ModuleId => new LoadedModule(typeof(NetworkModule).Assembly, () => new NetworkModule()),
            ItemsModule.ModuleId => new LoadedModule(typeof(ItemsModule).Assembly, () => new ItemsModule()),
            StorageModule.ModuleId => new LoadedModule(typeof(StorageModule).Assembly, () => new StorageModule()),
            AcornsId => new LoadedModule(
                null,
                () => new AcornsModule(),
                name => name == "nobara/resources.pb" && acorns is not null ? new MemoryStream(acorns, writable: false) : null),
            _ => new LoadedModule(
                typeof(StorageProbe).Assembly,
                () => harness.Probe = new StorageProbe(harness.Hub, harness.ExtraComponent, harness.OnInitialize),
                name => name == "nobara/resources.pb" ? new MemoryStream(resources, writable: false) : null),
        };
    }
}

/// <summary>A sword: a value with a string and a list, which a protobuf message carries.</summary>
internal sealed record Sword(string Name, IReadOnlyList<string> Enchantments, int Wear)
{
    public static IEqualityComparer<Sword> Equality { get; } = new SwordEquality();

    private sealed class SwordEquality : IEqualityComparer<Sword>
    {
        public bool Equals(Sword? x, Sword? y) =>
            x is not null && y is not null && x.Name == y.Name && x.Wear == y.Wear && x.Enchantments.SequenceEqual(y.Enchantments);

        public int GetHashCode(Sword obj) => HashCode.Combine(obj.Name, obj.Wear, obj.Enchantments.Count);
    }
}

/// <summary>Converts a sword to and from its message.</summary>
internal sealed class SwordConverter : IItemComponentConverter<Sword, SwordState>
{
    public SwordState Write(Sword value)
    {
        var message = new SwordState { Name = value.Name, Wear = value.Wear };
        message.Enchantments.AddRange(value.Enchantments);
        return message;
    }

    public Sword Read(SwordState message, uint version) => new(message.Name, [.. message.Enchantments], message.Wear);
}

/// <summary>
/// The game module of an engine of the tests: it registers the test link, a
/// serializable component type (the sword) and one without a message (the
/// mark), and opens the world session of a server.
/// </summary>
internal sealed class StorageProbe(LinkHub hub, bool extraComponent, Action<StorageProbe>? onInitialize) : IModule
{
    public ModuleContext Context { get; private set; } = null!;

    public IItemRegistry Registry { get; private set; } = null!;

    public INetwork Network { get; private set; } = null!;

    public IWorldSessions Sessions { get; private set; } = null!;

    public IItemStacks Stacks { get; private set; } = null!;

    public IInventories Inventories { get; private set; } = null!;

    public TestLink Link { get; private set; } = null!;

    public ItemComponentType<Sword> Sword { get; private set; } = null!;

    public ItemComponentType<int> Mark { get; private set; } = null!;

    /// <summary>Gets the sample of the guide, which registers the engraving.</summary>
    public Samples.Forge Forge { get; } = new();

    /// <summary>Gets the component type registered first when the harness asks for it, or <see langword="null"/>.</summary>
    public ItemComponentType<bool>? Extra { get; private set; }

    public void Initialize(ModuleContext context)
    {
        Context = context;
        Registry = context.Resolve<IItemRegistry>();
        Network = context.Resolve<INetwork>();
        Sessions = context.Resolve<IWorldSessions>();
        Stacks = context.Resolve<IItemStacks>();
        Inventories = context.Resolve<IInventories>();
        Link = new TestLink(hub);
        context.Resolve<INetworkTransports>().Register(context, Link);
        context.Resolve<IStateStack>().Register(context, StorageHarness.IdleState, () => new IdleState());
        if (extraComponent)
        {
            Extra = Registry.RegisterComponent(context, StorageHarness.ExtraName, _ => true, EqualityComparer<bool>.Default);
        }

        Sword = Registry.RegisterComponent(
            context,
            StorageHarness.SwordName,
            v => new Sword(v.GetString("Name"), [], v.GetInt("Wear", fallback: 0)),
            Tests.Support.Sword.Equality,
            new SwordConverter());
        Mark = Registry.RegisterComponent(context, StorageHarness.MarkName, v => v.GetInt("Value"), EqualityComparer<int>.Default);
        Forge.Register(context, Registry);
        onInitialize?.Invoke(this);
    }
}

/// <summary>The module of the client alone, which has an item and no code.</summary>
internal sealed class AcornsModule : IModule
{
}

/// <summary>The state of both sides, which does nothing: a server opens its world session when the test says.</summary>
internal sealed class IdleState : ApplicationState
{
}

/// <summary>A server and a client, each in its own engine, run frame after frame by the test.</summary>
internal sealed class StoragePair : IDisposable
{
    public const string Address = "server";

    private StoragePair(StorageHarness server, StorageHarness client)
    {
        Server = server;
        Client = client;
    }

    public StorageHarness Server { get; }

    public StorageHarness Client { get; }

    /// <summary>Gets the clients that joined after the first one.</summary>
    public List<StorageHarness> Others { get; } = [];

    /// <summary>Gets the connection of the server to the client.</summary>
    public NetworkConnection ServerConnection => Server.Network.Connections[0];

    /// <summary>Gets the connection of the client to the server.</summary>
    public NetworkConnection ClientConnection => Client.Network.Connections[0];

    /// <summary>Starts a server that listens on the link, and a client that connects to it.</summary>
    /// <param name="configureClient">Changes the client before it starts, such as to give it other indices.</param>
    /// <param name="configureServer">Changes the server before it starts.</param>
    public static StoragePair Start(Action<StorageHarness>? configureClient = null, Action<StorageHarness>? configureServer = null)
    {
        var hub = new LinkHub();
        var pair = new StoragePair(new StorageHarness(Side.Server, hub), new StorageHarness(Side.Client, hub));
        try
        {
            configureClient?.Invoke(pair.Client);
            configureServer?.Invoke(pair.Server);
            pair.Server.Start();
            pair.Server.Probe.Sessions.Start();
            pair.Server.Network.Listen(TestLink.TransportName, Address);
            pair.Client.Start();
            pair.Client.Network.Connect(Address, TestLink.TransportName);
            pair.PumpUntil(() => pair.Server.Network.Connections.Count == 1
                && pair.Client.Network.Connections.Count == 1
                && pair.Client.Network.Connections[0].State == ConnectionState.Connected);
            return pair;
        }
        catch
        {
            pair.Dispose();
            throw;
        }
    }

    /// <summary>Connects another client.</summary>
    /// <returns>The client, and the connection of the server to it.</returns>
    public (StorageHarness Client, NetworkConnection Connection) Join(Action<StorageHarness>? configure = null)
    {
        var client = new StorageHarness(Side.Client, Server.Hub) { PlayerName = $"Player{Others.Count + 2}" };
        Others.Add(client);
        configure?.Invoke(client);
        client.Start();
        int count = Server.Network.Connections.Count;
        client.Network.Connect(Address, TestLink.TransportName);
        PumpUntil(() => Server.Network.Connections.Count > count && client.Network.Connections[0].State == ConnectionState.Connected && Server.Network.Connections[count].State == ConnectionState.Connected);
        return (client, Server.Network.Connections[count]);
    }

    /// <summary>Runs frames of every engine, enough for a request to be answered.</summary>
    public void Pump(int frames = 3)
    {
        for (int i = 0; i < frames; i++)
        {
            Client.Frame();
            Others.ForEach(static c => c.Frame());
            Server.Frame();
        }
    }

    public void PumpUntil(Func<bool> condition, int maxFrames = 600)
    {
        for (int i = 0; i < maxFrames && !condition(); i++)
        {
            Pump(1);
        }

        if (!condition())
        {
            IEnumerable<string> lines = Server.Log.Entries.Select(e => "server: " + e.Message).TakeLast(10).Concat(Client.Log.Entries.Select(e => "client: " + e.Message).TakeLast(10));
            throw new TimeoutException("The condition did not hold in time. Last messages:" + Environment.NewLine + string.Join(Environment.NewLine, lines));
        }
    }

    public void Dispose()
    {
        Client.Dispose();
        Others.ForEach(static c => c.Dispose());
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
