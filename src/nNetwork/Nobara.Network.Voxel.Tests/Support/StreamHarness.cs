// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Google.Protobuf;
using Nobara.Blocks;
using Nobara.Blocks.Build;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Loading;
using Nobara.Core.Loop;
using Nobara.Core.Logging;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Items;
using Nobara.Items.Build;
using Nobara.ResourceCompiler;
using Nobara.ResourceCompiler.Nof;
using Nobara.Voxel;
using F = Nobara.Formats;

namespace Nobara.Network.Voxel.Tests.Support;

/// <summary>
/// One engine of the tests: the real modules of the voxel world, of the
/// network, and of the extension, and a game module whose code the test
/// gives. A server and its clients run in separate engines, linked by
/// <see cref="LinkTransport"/>, on the thread of the test, which moves their
/// clocks.
/// </summary>
internal sealed class StreamEngine : IDisposable
{
    public const string GameId = "example.game";

    /// <summary>The state of a server: it opens the world session.</summary>
    public const string PlayState = "state:example.game.play";

    /// <summary>The state of a client: it does nothing.</summary>
    public const string IdleState = "state:example.game.idle";

    /// <summary>The block of the terrain.</summary>
    public const string StoneId = "block:example.game.stone";

    private static readonly Lazy<byte[]> Resources = new(CompileResources);
    private readonly List<F.SettingValue> _settings = [];

    public StreamEngine(Side side, LinkHub hub)
    {
        Side = side;
        Hub = hub;
        Root = Path.Combine(Path.GetTempPath(), "nobara-network-voxel-tests", Guid.NewGuid().ToString("N"));
    }

    public Side Side { get; }

    public LinkHub Hub { get; }

    public string Root { get; }

    public ManualClock Clock { get; } = new();

    public MemoryLogSink Log { get; } = new();

    /// <summary>Gets or sets where a client enters the world, on a server.</summary>
    public WorldEntry Entry { get; set; } = new(DimensionId.Default, WorldPosition.FromBlocks(16, 16, 16));

    /// <summary>Gets the world session a client started as it connected.</summary>
    public WorldSession? Session { get; set; }

    /// <summary>Gets or sets the code the game module runs as it initializes.</summary>
    public Action<World>? Setup { get; set; }

    public Engine Engine { get; private set; } = null!;

    /// <summary>Gets the game module, once started.</summary>
    public World World { get; private set; } = null!;

    /// <summary>Gets the extension, once started.</summary>
    public NetworkVoxelModule Extension { get; private set; } = null!;

    public INetwork Network => World.Network;

    /// <summary>Sets a configuration key, as the distribution would; a later value of a key replaces the earlier one.</summary>
    public StreamEngine Setting(string key, string value, bool distribution = true)
    {
        _settings.RemoveAll(s => s.Key == key);
        _settings.Add(new F.SettingValue { Key = key, Operation = distribution ? F.SettingValue.Types.Operation.Set : F.SettingValue.Types.Operation.Default, Value = value });
        return this;
    }

    /// <summary>Loads and starts the engine.</summary>
    public StreamEngine Start()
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
        "nobara.game", "nobara.context", "nobara.entity", "nobara.items", "nobara.blocks", "nobara.voxel",
        "nobara.network", "nobara.network.entities", NetworkVoxelModule.ModuleId, GameId,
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
        string root = Path.Combine(Path.GetTempPath(), "nobara-network-voxel-tests", "resources-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(
                Path.Combine(root, "blocks.nof"),
                "<Nobara version=\"1.0.0\" namespace=\"Example/Game\"><Block><Name>Stone</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block></Nobara>");
            var compiler = new ResourceCompiler.ResourceCompiler(new ResourceCompilerOptions
            {
                ModuleId = GameId,
                ResourcesDirectory = root,
                Dependencies = [CompiledModule.FromAssembly(typeof(ItemsModule).Assembly.Location)!, CompiledModule.FromAssembly(typeof(BlocksModule).Assembly.Location)!],
                Plugins = [new ItemPlugin(), new BlockPlugin()],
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

    private sealed class Source(StreamEngine engine) : IModuleSource
    {
        public ModuleImage Discover(ExpectedModule module) => new(module.Id, "memory:" + module.Id, module.Id switch
        {
            "nobara.game" => Embedded(typeof(GameModule)),
            "nobara.context" => Embedded(typeof(ContextModule)),
            "nobara.entity" => Embedded(typeof(EntityModule)),
            "nobara.items" => Embedded(typeof(ItemsModule)),
            "nobara.blocks" => Embedded(typeof(BlocksModule)),
            "nobara.voxel" => Embedded(typeof(VoxelModule)),
            "nobara.network" => Embedded(typeof(NetworkModule)),
            "nobara.network.entities" => Embedded(typeof(Nobara.Network.Entities.NetworkEntitiesModule)),
            NetworkVoxelModule.ModuleId => Embedded(typeof(NetworkVoxelModule)),
            _ => GameManifest(),
        });

        public LoadedModule Load(ModuleImage image) => image.Id switch
        {
            "nobara.game" => new LoadedModule(typeof(GameModule).Assembly, () => new GameModule()),
            "nobara.context" => new LoadedModule(typeof(ContextModule).Assembly, () => new ContextModule()),
            "nobara.entity" => new LoadedModule(typeof(EntityModule).Assembly, () => new EntityModule()),
            "nobara.items" => new LoadedModule(typeof(ItemsModule).Assembly, () => new ItemsModule()),
            "nobara.blocks" => new LoadedModule(typeof(BlocksModule).Assembly, () => new BlocksModule()),
            "nobara.voxel" => new LoadedModule(typeof(VoxelModule).Assembly, () => new VoxelModule()),
            "nobara.network" => new LoadedModule(typeof(NetworkModule).Assembly, () => new NetworkModule()),
            "nobara.network.entities" => new LoadedModule(typeof(Nobara.Network.Entities.NetworkEntitiesModule).Assembly, () => new Nobara.Network.Entities.NetworkEntitiesModule()),
            NetworkVoxelModule.ModuleId => new LoadedModule(typeof(NetworkVoxelModule).Assembly, () => engine.Extension = new NetworkVoxelModule()),
            _ => new LoadedModule(
                typeof(World).Assembly,
                () => engine.World = new World(engine),
                name => name == "nobara/resources.pb" ? new MemoryStream(Resources.Value) : null),
        };
    }
}

/// <summary>
/// The game module of an engine of the tests. On a server, it opens the world
/// session, places clients at <see cref="StreamEngine.Entry"/>, generates a
/// terrain of stone and air below Y = 0, and measures what the tick system of
/// the extension allocates. On a client, it records what the server sends.
/// On both, it measures what the phase <c>Input</c> allocates: the receipt of
/// the messages of a frame, and on a server the caps on views.
/// </summary>
internal sealed class World(StreamEngine engine) : IModule
{
    public ModuleContext Context { get; private set; } = null!;

    public INetwork Network { get; private set; } = null!;

    public IWorldSessions Sessions { get; private set; } = null!;

    public IVoxelWorlds Worlds { get; private set; } = null!;

    public IChunkLoading Loading { get; private set; } = null!;

    public IVoxelBatches Batches { get; private set; } = null!;

    public IBlockRegistry Blocks { get; private set; } = null!;

    public INetworkChunks Chunks { get; private set; } = null!;

    public LinkTransport Link { get; private set; } = null!;

    /// <summary>Gets what a client received, in order.</summary>
    public Received Received { get; } = new();

    /// <summary>Gets the bytes the tick system of the extension allocated on the loop thread while <see cref="Measuring"/> was set.</summary>
    public long Allocated { get; set; }

    /// <summary>Gets or sets whether the allocations of the tick system of the extension are counted.</summary>
    public bool Measuring { get; set; }

    /// <summary>Gets or sets the bytes the engine allocated on the loop thread from the start of a frame to the end of the phase <c>Input</c>, while <see cref="Measuring"/> was set: where a client receives messages, and where a server updates the caps on views.</summary>
    public long ReceiptAllocated { get; set; }

    public void Register(ModuleContext context)
    {
        // The start of the frame comes before the phase Input, whose handlers of nNetwork and of the extension run before those of this module.
        var meter = new ReceiptMeter(this);
        context.Loop.SubscribeFrameStart(meter.Start);
        context.Loop.Subscribe("Input", meter.End);
    }

    public void Initialize(ModuleContext context)
    {
        Context = context;
        Network = context.Resolve<INetwork>();
        Sessions = context.Resolve<IWorldSessions>();
        Worlds = context.Resolve<IVoxelWorlds>();
        Loading = context.Resolve<IChunkLoading>();
        Batches = context.Resolve<IVoxelBatches>();
        Blocks = context.Resolve<IBlockRegistry>();
        Chunks = context.Resolve<INetworkChunks>();
        Link = new LinkTransport(engine.Hub);
        context.Resolve<INetworkTransports>().Register(context, Link);
        IStateStack states = context.Resolve<IStateStack>();
        states.Register(context, StreamEngine.PlayState, () => new PlayState(Sessions));
        states.Register(context, StreamEngine.IdleState, () => new IdleState());
        if (context.Side == Side.Server)
        {
            Network.Players.SetWorldEntryProvider(context, new FixedEntry(() => engine.Entry));
            Loading.AddProvider(context, new NoiseProvider(() => Blocks.Get(StreamEngine.StoneId).DefaultState));
            ITickSchedule schedule = context.Resolve<ITickSchedule>();
            var meter = new Meter(this);
            schedule.AddSystem(context, StreamEngine.GameId + ".before", TickStages.Late, meter.Before, new TickSystemOptions { Before = [ChunkStreamer.SystemName], Side = Side.Server });
            schedule.AddSystem(context, StreamEngine.GameId + ".after", TickStages.Late, meter.After, new TickSystemOptions { After = [ChunkStreamer.SystemName], Side = Side.Server });
        }
        else
        {
            Received.Attach(this, engine.Extension.Wire!);
        }

        engine.Setup?.Invoke(this);
    }

    /// <summary>Gets the terrain of the default dimension.</summary>
    public Grid Terrain => Worlds.TryGetTerrain(DimensionId.Default, out Grid? terrain) ? terrain! : throw new InvalidOperationException("No terrain yet.");

    private sealed class PlayState(IWorldSessions sessions) : ApplicationState
    {
        public override void Enter() => sessions.Start();
    }

    private sealed class IdleState : ApplicationState
    {
    }

    private sealed class FixedEntry(Func<WorldEntry> entry) : IWorldEntryProvider
    {
        public ValueTask<WorldEntry> GetEntryAsync(NetworkConnection connection, PlayerIdentity player, CancellationToken cancellation) => ValueTask.FromResult(entry());
    }

    /// <summary>Counts what the loop thread allocates between the two systems around the tick system of the extension.</summary>
    private sealed class Meter(World world)
    {
        private long _start;

        public ITickSystem Before => new Mark(() => _start = GC.GetAllocatedBytesForCurrentThread());

        public ITickSystem After => new Mark(() =>
        {
            long allocated = GC.GetAllocatedBytesForCurrentThread() - _start;
            if (world.Measuring)
            {
                world.Allocated += allocated;
            }
        });
    }

    private sealed class Mark(Action action) : ITickSystem
    {
        public void Run(in TickTime time) => action();
    }

    /// <summary>Counts what the loop thread allocates from the start of a frame to the end of the phase <c>Input</c>.</summary>
    private sealed class ReceiptMeter(World world)
    {
        private long _start;

        public IPhaseHandler Start => new Phase(() => _start = GC.GetAllocatedBytesForCurrentThread());

        public IPhaseHandler End => new Phase(() =>
        {
            long allocated = GC.GetAllocatedBytesForCurrentThread() - _start;
            if (world.Measuring)
            {
                world.ReceiptAllocated += allocated;
            }
        });
    }

    private sealed class Phase(Action action) : IPhaseHandler
    {
        public void Run(in PhaseTime time) => action();
    }

    /// <summary>Stone and air at random below Y = 0, the same for a chunk each time; air above.</summary>
    private sealed class NoiseProvider(Func<uint> stone) : IChunkProvider
    {
        private uint _stone = uint.MaxValue;

        public bool Accepts(in ChunkRequest request)
        {
            if (_stone == uint.MaxValue)
            {
                _stone = stone();
            }

            return request.IsTerrain;
        }

        public void Produce(in ChunkRequest request, Span<uint> states)
        {
            if (request.Chunk.Y >= 0)
            {
                return;
            }

            uint seed = (uint)HashCode.Combine(request.Chunk.X, request.Chunk.Y, request.Chunk.Z) | 1;
            for (int i = 0; i < states.Length; i++)
            {
                // A xorshift: the bits barely compress, so that a chunk weighs about 4 KiB.
                seed ^= seed << 13;
                seed ^= seed >> 17;
                seed ^= seed << 5;
                states[i] = (seed & 1) != 0 ? _stone : 0;
            }
        }
    }
}

/// <summary>
/// A local generator of the terrain, such as a distribution adds to a client:
/// it counts the chunks of a terrain it is asked for and fills those below
/// Y = 0 with one state. Add it with the default priority, below the provider
/// of the network.
/// </summary>
internal sealed class CountingProvider(Func<uint> stone) : IChunkProvider
{
    private uint _stone = uint.MaxValue;
    private int _calls;

    /// <summary>Gets the number of times a chunk of a terrain was asked of the provider.</summary>
    public int Calls => Volatile.Read(ref _calls);

    public bool Accepts(in ChunkRequest request)
    {
        if (!request.IsTerrain)
        {
            return false;
        }

        if (_stone == uint.MaxValue)
        {
            _stone = stone();
        }

        Interlocked.Increment(ref _calls);
        return true;
    }

    public void Produce(in ChunkRequest request, Span<uint> states)
    {
        if (request.Chunk.Y < 0)
        {
            states.Fill(_stone);
        }
    }
}

/// <summary>What a client received of the extension, decoded, in order.</summary>
internal sealed class Received
{
    private readonly ChunkFragmentAssembler _assembler = new();
    private readonly ChunkFragmentAssembler _diffAssembler = new(ChunkWire.MaxDiffSize);

    /// <summary>Gets or sets whether a refused fragment or record fails the test; a test that sends malformed records clears it.</summary>
    public bool Strict { get; set; } = true;

    /// <summary>Gets the chunk records, in the order they arrived.</summary>
    public List<ChunkRecordHeader> Records { get; } = [];

    /// <summary>Gets the differences, in the order they arrived.</summary>
    public List<DiffSeen> Diffs { get; } = [];

    /// <summary>Gets the areas, in the order they arrived.</summary>
    public List<AreaMessage> Areas { get; } = [];

    /// <summary>Gets the chunks to forget, in the order they arrived.</summary>
    public List<ChunkCoordinate> Unloads { get; } = [];

    /// <summary>Gets every message, in order: 'c' for a record, 'a' for an area, 'u' for an unload, with its index in its list.</summary>
    public List<(char Kind, int Index)> Order { get; } = [];

    /// <summary>Gets the chunks the client holds: those received and not forgotten since.</summary>
    public HashSet<ChunkCoordinate> Held { get; } = [];

    public void Attach(World world, ChunkWire wire)
    {
        world.Network.Subscribe(world.Context, wire.Chunk, (_, payload) =>
        {
            if (_assembler.Add(payload, out ReadOnlySpan<byte> record, out string? reason) == FragmentResult.Complete)
            {
                bool valid = ChunkWire.TryReadHeader(record, out ChunkRecordHeader header, out reason);
                Assert.True(valid || !Strict, reason);
                if (valid)
                {
                    Order.Add(('c', Records.Count));
                    Records.Add(header);
                    Held.Add(header.Chunk);
                }
            }

            Assert.True(reason is null || !Strict, reason);
        });
        world.Network.Subscribe(world.Context, wire.Diff, (_, payload) =>
        {
            if (_diffAssembler.Add(payload, out ReadOnlySpan<byte> record, out string? reason) == FragmentResult.Complete)
            {
                bool valid = ChunkDiffWire.TryReadHeader(record, out ChunkDiffHeader header, out reason);
                Assert.True(valid || !Strict, reason);
                if (valid)
                {
                    Diffs.Add(new DiffSeen(header, record.ToArray()));
                }
            }

            Assert.True(reason is null || !Strict, reason);
        });
        world.Network.Subscribe(world.Context, wire.Area, (NetworkConnection _, in AreaMessage message) =>
        {
            Order.Add(('a', Areas.Count));
            Areas.Add(message);
        });
        world.Network.Subscribe(world.Context, wire.Unload, (NetworkConnection _, in ChunkUnloadMessage message) =>
        {
            var chunk = new ChunkCoordinate(message.X, message.Y, message.Z);
            Order.Add(('u', Unloads.Count));
            Unloads.Add(chunk);
            Assert.True(Held.Remove(chunk), $"The chunk {chunk} to forget was not held.");
        });
    }

    /// <summary>Forgets what arrived so far, but not the chunks held.</summary>
    public void Clear()
    {
        Records.Clear();
        Diffs.Clear();
        Areas.Clear();
        Unloads.Clear();
        Order.Clear();
    }
}

/// <summary>A difference a client received: its header, and its whole record.</summary>
internal sealed class DiffSeen(ChunkDiffHeader header, byte[] record)
{
    /// <summary>Gets the header.</summary>
    public ChunkDiffHeader Header { get; } = header;

    /// <summary>Gets the whole record.</summary>
    public byte[] Record { get; } = record;

    /// <summary>Gets whether the body is a whole chunk.</summary>
    public bool IsFull => Header.IsFull;

    /// <summary>Gets whether the payload was compressed.</summary>
    public bool IsCompressed => Header.IsCompressed;

    /// <summary>Reads the display events of the payload, with the states of the server.</summary>
    public List<ChunkDisplayEvent> Events()
    {
        var events = new List<ChunkDisplayEvent>();
        DiffReader reader = Open(out _);
        Assert.True(ChunkDiffWire.TryReadEvents(ref reader, null, Header.Chunk, events, out string? reason), reason);
        return events;
    }

    /// <summary>Gets the number of cells of a list, after its events and its table of names.</summary>
    public int CellCount()
    {
        Assert.False(IsFull);
        DiffReader reader = Open(out _);
        Assert.True(ChunkDiffWire.TryReadEvents(ref reader, null, Header.Chunk, [], out string? reason), reason);
        if (Header.HasMetadata)
        {
            for (int table = 0; table < 2; table++)
            {
                ulong names = reader.ReadVarUInt();
                for (ulong i = 0; i < names; i++)
                {
                    Assert.NotNull(reader.ReadString(ChunkDiffWire.MaxNameBytes));
                }
            }
        }

        int count = (int)reader.ReadVarUInt();
        Assert.False(reader.HasError);
        return count;
    }

    private DiffReader Open(out byte[] storage)
    {
        storage = new byte[Header.RawLength];
        Assert.True(ChunkDiffWire.TryGetPayload(Record, Header, storage, out ReadOnlySpan<byte> payload, out string? reason), reason);
        byte[] copy = payload.ToArray();
        storage = copy;
        return new DiffReader(storage);
    }
}

/// <summary>A server and its clients, each in its own engine, run frame after frame by the test.</summary>
internal sealed class StreamPair : IDisposable
{
    private readonly LinkHub _hub = new();
    private readonly Action<World>? _client;

    public StreamPair(Action<StreamEngine>? configure = null, Action<World>? server = null, Action<World>? client = null)
    {
        _client = client;
        Server = new StreamEngine(Side.Server, _hub) { Setup = server };
        Server.Setting(NetworkSettings.Encryption, "false");

        // A small world, so that a test sends every chunk of an area in a few seconds.
        Server.Setting(VoxelSettings.ViewRadius, "3", distribution: false);
        Server.Setting(VoxelSettings.ViewHeight, "1", distribution: false);
        Server.Setting(VoxelSettings.SimulationRadius, "1");
        Server.Setting(VoxelSettings.SimulationHeight, "1");
        configure?.Invoke(Server);
        Server.Start();
        Server.Network.Listen("link", "server");
    }

    public StreamEngine Server { get; }

    public List<StreamEngine> Clients { get; } = [];

    /// <summary>Gets the first client.</summary>
    public StreamEngine Client => Clients[0];

    /// <summary>Gets the area of the first client, on the server.</summary>
    public InterestArea Area => AreaOf(Client);

    /// <summary>Starts a client that connects and starts its world session, and runs frames until its area exists on the server.</summary>
    public StreamEngine Connect(string name = "Alice", bool wait = true)
    {
        var client = new StreamEngine(Side.Client, _hub) { Setup = _client };
        client.Setting(NetworkSettings.Encryption, "false");
        client.Setting(NetworkSettings.PlayerName, name, distribution: false);
        Clients.Add(client);
        client.Start();
        client.Network.Connect("server", "link");
        client.Session = client.World.Sessions.Start();
        if (wait)
        {
            RunUntil(() => client.Network.Connections.Count == 1 && client.Network.Connections[0].State == ConnectionState.Connected && TryAreaOf(client, out _));
        }

        return client;
    }

    /// <summary>Gets the connection of a client on the server, from the name of its player.</summary>
    public NetworkConnection ServerConnection(StreamEngine client)
    {
        string name = client.Network.Connections[0].Player!.Identity.Name;
        return Server.Network.Connections.Single(c => c.Player?.Identity.Name == name);
    }

    public InterestArea AreaOf(StreamEngine client) => TryAreaOf(client, out InterestArea? area) ? area! : throw new InvalidOperationException("The client has no area.");

    /// <summary>Gets the measurements of a client on the server.</summary>
    public ChunkStreamStatistics Statistics(StreamEngine client)
    {
        Assert.True(Server.World.Chunks.TryGetStatistics(ServerConnection(client), out ChunkStreamStatistics statistics));
        return statistics;
    }

    /// <summary>Runs one frame of each client, then one of the server.</summary>
    public void Frame()
    {
        foreach (StreamEngine client in Clients)
        {
            client.Frame();
        }

        Server.Frame();
    }

    /// <summary>Runs frames until a condition holds; chunks load in jobs, so it waits on the clock of the machine, not on a number of frames.</summary>
    public void RunUntil(Func<bool> condition, string what = "the condition", int seconds = 30)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; !condition(); i++)
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(seconds), $"Timed out waiting for {what}.");
            Frame();
            if (i % 8 == 7)
            {
                Thread.Sleep(1);
            }
        }
    }

    /// <summary>Runs frames until the server has nothing more to send to any client and every chunk it loads is loaded.</summary>
    public void Settle()
    {
        RunUntil(
            () => Server.World.Loading.PendingChunks == 0
                && Clients.All(c => TryAreaOf(c, out _) && Statistics(c).PendingChunks == 0 && Statistics(c).SimulationAreaTime is not null),
            "every chunk sent");

        // The last messages reach the clients.
        Frame();
        Frame();
    }

    public void Dispose()
    {
        foreach (StreamEngine client in Clients)
        {
            client.Dispose();
        }

        Server.Dispose();
    }

    private bool TryAreaOf(StreamEngine client, out InterestArea? area)
    {
        area = null;
        if (client.Network.Connections.Count == 0 || client.Network.Connections[0].Player is null)
        {
            return false;
        }

        string name = client.Network.Connections[0].Player!.Identity.Name;
        NetworkConnection? connection = Server.Network.Connections.FirstOrDefault(c => c.Player?.Identity.Name == name);
        return connection is not null && Server.Network.Areas.TryGet(connection, out area);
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

/// <summary>Keeps the messages logged by an engine.</summary>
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
