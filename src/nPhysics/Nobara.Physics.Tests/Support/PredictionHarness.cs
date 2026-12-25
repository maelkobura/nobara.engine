// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Google.Protobuf;
using Nobara.Blocks;
using Nobara.Blocks.Build;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Loading;
using Nobara.Core.Logging;
using Nobara.Core.Loop;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Items;
using Nobara.Items.Build;
using Nobara.Network;
using Nobara.Network.Entities;
using Nobara.Network.Voxel;
using Nobara.Physics.Tests.Samples;
using Nobara.ResourceCompiler;
using Nobara.ResourceCompiler.Nof;
using Nobara.Voxel;
using F = Nobara.Formats;

namespace Nobara.Physics.Tests.Support;

/// <summary>
/// A server and a client of the tests, each a whole engine with the real
/// modules from nGame to nNetwork.Voxel and nPhysics, the test backend of
/// nPhysics, and a game module, <see cref="PredictionGame"/>, that plays a
/// player: inputs <see cref="Walk"/>, rules that turn them into a movement,
/// and an entity of the player created by a factory. The two engines talk
/// over <see cref="LinkTransport"/>, whose latency, jitter and loss a test
/// sets. A frame lasts a sixtieth of a second, so that the latency is finer
/// than a tick.
/// </summary>
internal sealed class PredictionPair : IDisposable
{
    /// <summary>The duration of one frame.</summary>
    public static readonly TimeSpan FrameTime = TimeSpan.FromSeconds(1.0 / 60);

    private readonly LinkHub _hub = new();

    /// <param name="spawn">Where the player enters the world.</param>
    /// <param name="clientRules">Whether the client links its inputs to the rules; without, the server alone applies them, and the client does not predict.</param>
    /// <param name="leaps">Whether the rules are <see cref="LeapRules"/>, which give the whole velocity, instead of <see cref="WalkRules"/>.</param>
    /// <param name="swims">Whether they are <see cref="SwimRules"/>.</param>
    public PredictionPair(WorldPosition? spawn = null, bool clientRules = true, bool leaps = false, bool swims = false)
    {
        Server = new PredictionEngine(Side.Server, _hub) { Spawn = spawn ?? WorldPosition.FromBlocks(8, 0, 8), Leaps = leaps, Swims = swims };
        Server.Start();
        Server.Network.Listen("link", "server");
        Client = new PredictionEngine(Side.Client, _hub) { LinksRules = clientRules, Leaps = leaps, Swims = swims };
        Client.Start();
        Client.Network.Connect("server", "link");
        Client.Game.Sessions.Start();
    }

    public PredictionEngine Server { get; }

    public PredictionEngine Client { get; }

    /// <summary>Gets the prediction of the client.</summary>
    public PredictionStatistics Prediction => Client.Game.Physics.Prediction;

    /// <summary>Sets the latency of each way, its jitter, and the loss of the unreliable packets, on both sides.</summary>
    public void SetNetwork(TimeSpan oneWay, TimeSpan jitter = default, double loss = 0)
    {
        foreach (PredictionEngine engine in new[] { Server, Client })
        {
            engine.Game.Link.Latency = oneWay;
            engine.Game.Link.Jitter = jitter;
            engine.Game.Link.Loss = loss;
        }
    }

    /// <summary>Runs one frame of the client, then one of the server.</summary>
    public void Frame()
    {
        _hub.Now += FrameTime.TotalSeconds;
        Client.Frame();
        Server.Frame();
    }

    public void Frames(int count)
    {
        for (int i = 0; i < count; i++)
        {
            Frame();
        }
    }

    /// <summary>Runs frames until a condition holds; chunks load in jobs, so it waits on the clock of the machine, not on a number of frames.</summary>
    public void RunUntil(Func<bool> condition, string what, int seconds = 30)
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

    /// <summary>Runs frames until the world session of the server is active, where a test may make grids.</summary>
    public void UntilServerSession() => RunUntil(() => Server.Game.Sessions.State == SessionState.Active, "the session of the server");

    /// <summary>
    /// Runs frames until the client predicts its player, standing on the ground of the server, and neither
    /// side freezes it. A client whose terrain still loads takes the state of the server, grounded, but does
    /// not move the player: each state would then correct it.
    /// </summary>
    public void UntilPredicting()
    {
        RunUntil(
            () => Server.Game.Player is { } player && Server.Game.World.Read(player, Server.Game.CharacterStateComponent) is { IsGrounded: true, IsFrozen: false }
                && Client.Game.Player is { } local && Client.Game.Physics.IsCharacter(DimensionId.Default, local)
                && Client.Game.World.Read(local, Client.Game.CharacterStateComponent) is { IsGrounded: true, IsFrozen: false },
            "the client predicting its player");
        Frames(30);   // the clock of the client settles
    }

    /// <summary>Gets the position of the player on the server.</summary>
    public WorldPosition ServerPosition => Server.Game.World.Read(Server.Game.Player!.Value, Server.Game.Worlds.WorldTransform).Position;

    /// <summary>Gets the position of the player on the client.</summary>
    public WorldPosition ClientPosition => Client.Game.World.Read(Client.Game.Player!.Value, Client.Game.Worlds.WorldTransform).Position;

    public void Dispose()
    {
        Client.Dispose();
        Server.Dispose();
    }
}

/// <summary>One engine of <see cref="PredictionPair"/>.</summary>
internal sealed class PredictionEngine(Side side, LinkHub hub) : IDisposable
{
    public const string GameId = "example.game";

    public const string BackendModuleId = "example.physics";

    public const string PlayState = "state:example.game.play";

    public const string IdleState = "state:example.game.idle";

    public const string StoneId = "block:example.game.stone";

    private static readonly Lazy<byte[]> Resources = new(CompileResources);

    private static readonly string[] Modules =
    [
        "nobara.game", "nobara.context", "nobara.entity", "nobara.items", "nobara.blocks", "nobara.voxel",
        "nobara.network", NetworkEntitiesModule.ModuleId, NetworkVoxelModule.ModuleId, PhysicsModule.ModuleId, BackendModuleId, GameId,
    ];

    public Side Side { get; } = side;

    public LinkHub Hub { get; } = hub;

    public string Root { get; } = Path.Combine(Path.GetTempPath(), "nobara-physics-prediction-tests", Guid.NewGuid().ToString("N"));

    public ManualClock Clock { get; } = new();

    public MemoryLogSink Log { get; } = new();

    /// <summary>Gets or sets where the server puts the entity of a player, and where the player enters the world.</summary>
    public WorldPosition Spawn { get; set; } = WorldPosition.FromBlocks(8, 0, 8);

    /// <summary>Gets or sets whether the game links its inputs to its rules and applies them; when not, on a client, it only writes its inputs.</summary>
    public bool LinksRules { get; set; } = true;

    /// <summary>Gets or sets whether the rules of the player are <see cref="LeapRules"/> instead of <see cref="WalkRules"/>.</summary>
    public bool Leaps { get; set; }

    /// <summary>Gets or sets whether the rules of the player are <see cref="SwimRules"/>.</summary>
    public bool Swims { get; set; }

    public Engine Engine { get; private set; } = null!;

    public PredictionGame Game { get; private set; } = null!;

    public INetwork Network => Game.Network;

    /// <summary>Gets the module of nPhysics, whose prediction the tests reach.</summary>
    public PhysicsModule Physics { get; private set; } = null!;

    public PredictionEngine Start()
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
        // A small world, so that the client holds its surroundings in a few frames; keys of the distribution are set, those of the player have a default.
        foreach ((string key, string value, bool distributionKey) in new[]
        {
            (NetworkSettings.Encryption, "false", true),
            (VoxelSettings.ViewRadius, "2", false),
            (VoxelSettings.ViewHeight, "1", false),
            (VoxelSettings.SimulationRadius, "1", true),
            (VoxelSettings.SimulationHeight, "1", true),
        })
        {
            distribution.Settings.Add(new F.SettingValue { Key = key, Operation = distributionKey ? F.SettingValue.Types.Operation.Set : F.SettingValue.Types.Operation.Default, Value = value });
        }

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

    public void Frame()
    {
        Clock.Advance(PredictionPair.FrameTime);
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
        foreach (string id in Modules.Where(m => m is not GameId and not BackendModuleId))
        {
            manifest.Dependencies.Add(new F.Dependency { Id = id, Range = "^1.0" });
        }

        manifest.States.Add(new F.StateDeclaration { Id = PlayState });
        manifest.States.Add(new F.StateDeclaration { Id = IdleState });
        return manifest.ToByteArray();
    }

    private static byte[] BackendManifest()
    {
        var manifest = new F.ModuleManifest { Format = 1, Id = BackendModuleId, Version = "1.0.0", Level = F.Level.Platform, Side = F.Side.Both, BackendOf = PhysicsModule.ModuleId };
        manifest.Dependencies.Add(new F.Dependency { Id = PhysicsModule.ModuleId, Range = "^1.0" });
        return manifest.ToByteArray();
    }

    private static byte[] CompileResources()
    {
        string root = Path.Combine(Path.GetTempPath(), "nobara-physics-prediction-tests", "resources-" + Guid.NewGuid().ToString("N"));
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

    private sealed class Source(PredictionEngine engine) : IModuleSource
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
            NetworkEntitiesModule.ModuleId => Embedded(typeof(NetworkEntitiesModule)),
            NetworkVoxelModule.ModuleId => Embedded(typeof(NetworkVoxelModule)),
            PhysicsModule.ModuleId => Embedded(typeof(PhysicsModule)),
            BackendModuleId => BackendManifest(),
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
            NetworkEntitiesModule.ModuleId => new LoadedModule(typeof(NetworkEntitiesModule).Assembly, () => new NetworkEntitiesModule()),
            NetworkVoxelModule.ModuleId => new LoadedModule(typeof(NetworkVoxelModule).Assembly, () => new NetworkVoxelModule()),
            PhysicsModule.ModuleId => new LoadedModule(typeof(PhysicsModule).Assembly, () => engine.Physics = new PhysicsModule()),
            BackendModuleId => new LoadedModule(typeof(TestBackendModule).Assembly, () => new TestBackendModule([new TestPhysicsBackend()])),
            _ => new LoadedModule(
                typeof(PredictionGame).Assembly,
                () => engine.Game = new PredictionGame(engine),
                name => name == "nobara/resources.pb" ? new MemoryStream(Resources.Value) : null),
        };
    }
}

/// <summary>
/// The game module of <see cref="PredictionEngine"/>: the controller of a
/// player in three layers. The input, <see cref="Walk"/>, is written on the
/// client by the test (<see cref="Input"/>); the rules,
/// <see cref="WalkRules"/>, run on both sides and are linked to the inputs
/// for the prediction; the server makes an entity for the player that
/// connects, replicated through a factory, and makes it a character.
/// </summary>
internal sealed class PredictionGame(PredictionEngine engine) : IModule
{
    public const string FactoryName = "example.game.player";


    public ModuleContext Context { get; private set; } = null!;

    public INetwork Network { get; private set; } = null!;

    public INetworkEntities Entities { get; private set; } = null!;

    public IPlayerEntities Players { get; private set; } = null!;

    public IWorldSessions Sessions { get; private set; } = null!;

    public IEntityWorlds Worlds { get; private set; } = null!;

    public IVoxelWorlds Voxels { get; private set; } = null!;

    public IVoxelBatches Batches { get; private set; } = null!;

    public IBlockRegistry Blocks { get; private set; } = null!;

    public IPhysicsSystem Physics { get; private set; } = null!;

    public LinkTransport Link { get; private set; } = null!;

    public ComponentType<Walk> WalkComponent { get; private set; }

    public ComponentType<CharacterState> CharacterStateComponent { get; private set; }

    public ComponentType<PredictionCorrection> CorrectionComponent { get; private set; }

    public ComponentType<MovementIntent> IntentComponent { get; private set; }

    /// <summary>Gets or sets a push the server gives its player at the next tick, after the rules.</summary>
    public Vector3 Push { get; set; }

    /// <summary>Gets or sets the memory the server gives the rules of its player at the next tick, after the rules, as a game that changes it would.</summary>
    public uint? Memory { get; set; }

    /// <summary>Gets the factory of the entity of a player.</summary>
    public EntityFactory Factory { get; private set; } = null!;

    /// <summary>Gets or sets whether the bytes the systems of the prediction allocate are counted, on a client.</summary>
    public bool Measuring { get; set; }

    /// <summary>Gets the bytes the systems of the prediction allocated while measuring, the rules they replay included.</summary>
    public long Allocated { get; set; }

    /// <summary>Gets the bytes allocated from the start of a frame to the end of the phase <c>Input</c> while measuring: the receipt of the messages.</summary>
    public long ReceiptAllocated { get; set; }

    /// <summary>Gets or sets the input the player gives, on a client: written into its entity at the start of each tick.</summary>
    public Walk Input { get; set; }

    /// <summary>Gets the entity of the player: on a server, the one it made; on a client, the one it owns.</summary>
    public EntityId? Player
    {
        get
        {
            if (engine.Side == Side.Server)
            {
                return Network.Connections.Count > 0 && Network.Connections[0].Player is { } player && Players.TryGetEntity(player, out _, out EntityId entity) ? entity : null;
            }

            return Entities.TryGetOwned(Entities.Replicated.Untyped, out _, out EntityId owned) ? owned : null;
        }
    }

    /// <summary>Gets the entity world of the default dimension.</summary>
    public EntityWorld World => Worlds.TryGet(DimensionId.Default, out EntityWorld? world) ? world : throw new InvalidOperationException("No entity world.");

    /// <summary>Gets the state of stone.</summary>
    public uint Stone => Blocks.Get(PredictionEngine.StoneId).DefaultState;

    public void Register(ModuleContext context)
    {
        // Marks around the receipt of the frame, until the end of the phase Input; modules subscribe to the loop while they register.
        long frame = 0;
        context.Loop.SubscribeFrameStart(new PhaseCall(() => frame = GC.GetAllocatedBytesForCurrentThread()));
        context.Loop.Subscribe("Input", new PhaseCall(() =>
        {
            if (Measuring)
            {
                ReceiptAllocated += GC.GetAllocatedBytesForCurrentThread() - frame;
            }
        }));
    }

    public void Initialize(ModuleContext context)
    {
        Context = context;
        Network = context.Resolve<INetwork>();
        Entities = context.Resolve<INetworkEntities>();
        Players = context.Resolve<IPlayerEntities>();
        Sessions = context.Resolve<IWorldSessions>();
        Worlds = context.Resolve<IEntityWorlds>();
        Voxels = context.Resolve<IVoxelWorlds>();
        Batches = context.Resolve<IVoxelBatches>();
        Blocks = context.Resolve<IBlockRegistry>();
        Physics = context.Resolve<IPhysicsSystem>();
        Link = new LinkTransport(engine.Hub);
        context.Resolve<INetworkTransports>().Register(context, Link);
        IStateStack states = context.Resolve<IStateStack>();
        states.Register(context, PredictionEngine.PlayState, () => new PlayState(Sessions));
        states.Register(context, PredictionEngine.IdleState, () => new IdleState());
        Assert.True(Worlds.TryGetComponent(out ComponentType<CharacterState> state));
        CharacterStateComponent = state;
        Assert.True(Worlds.TryGetComponent(out ComponentType<PredictionCorrection> correction));
        CorrectionComponent = correction;
        WalkComponent = Worlds.RegisterComponent<Walk>(context, "example.game.walk");
        InputType<Walk> type = Network.Inputs.Declare<Walk>("example.walk");
        Assert.True(Worlds.TryGetComponent(out ComponentType<MovementIntent> intent));
        IntentComponent = intent;
        var leaps = new LeapRules(Physics, intent, state);
        IInputRules<Walk> played = engine.Leaps ? leaps : engine.Swims ? new SwimRules(Physics, intent, state) : new WalkRules(Physics, Worlds, intent);
        // The systems of the game also write the input and the input before, and the server replicates the entities it makes.
        ComponentType<PreviousWalk> previous = Worlds.RegisterComponent<PreviousWalk>(context, "example.game.previous_walk");
        JobData[] touched;
        if (engine.LinksRules)
        {
            JobData[] rules = PredictedWalk.Link(context, Entities, Worlds, type, WalkComponent, played);
            touched = [.. rules, Worlds.GetComponent(WalkComponent).Data, Worlds.GetComponent(previous).Data, Worlds.GetComponent(Entities.Replicated).Data];
            PredictedWalk.AddRules(context, new WalkSystem(Worlds, WalkComponent, previous, played), touched);
        }
        else
        {
            // A client that only sends its inputs: the server alone moves the player.
            Entities.LinkInputs(context, type, WalkComponent);
            touched = [Worlds.Structure, Worlds.GetComponent(WalkComponent).Data, Worlds.GetComponent(Entities.Replicated).Data];
        }

        Factory = Entities.AddFactory(context, FactoryName, new PlayerFactory(Worlds));
        ITickSchedule schedule = context.Resolve<ITickSchedule>();
        if (context.Side == Side.Server)
        {
            Network.Players.SetWorldEntryProvider(context, new FixedEntry(() => new WorldEntry(DimensionId.Default, engine.Spawn)));
            context.Resolve<IChunkLoading>().AddProvider(context, new GroundTerrain(() => Stone));
            schedule.AddSystem(context, PredictionEngine.GameId + ".players", TickStages.Intents, new TickCall(ServerTick), new TickSystemOptions { Writes = touched, Side = Side.Server });
            if (engine.LinksRules)
            {
                schedule.AddSystem(context, PredictionEngine.GameId + ".push", TickStages.World, new TickCall((in TickTime _) => PushPlayer(leaps)), new TickSystemOptions { After = ["example.game.walk"], Writes = touched, Side = Side.Server });
            }
        }
        else
        {
            schedule.AddSystem(context, PredictionEngine.GameId + ".input", TickStages.Intents, new TickCall(WriteInput), new TickSystemOptions { Writes = touched, Side = Side.Client });
        }

        // Marks around what the prediction runs each tick, which count what it allocates: on a server, the sending of the states; on a
        // client, the capture of the input, the reconciliation with its replays, and the recording.
        long start = 0;
        void Start(in TickTime time) => start = GC.GetAllocatedBytesForCurrentThread();
        void Stop(in TickTime time)
        {
            if (Measuring)
            {
                Allocated += GC.GetAllocatedBytesForCurrentThread() - start;
            }
        }

        int marks = 0;
        void Around(string system, string stage, string? after = null)
        {
            string name = $"{PredictionEngine.GameId}.measure{++marks}";
            schedule.AddSystem(context, name + "_start", stage, new TickCall(Start), new TickSystemOptions { After = after is null ? [] : [after], Before = [system] });
            schedule.AddSystem(context, name + "_stop", stage, new TickCall(Stop), new TickSystemOptions { After = [system] });
        }

        if (context.Side == Side.Server)
        {
            Around(CharacterPrediction.AuthoritySystem, TickStages.Physics, PhysicsSimulation.StepSystem);
        }
        else if (engine.LinksRules)
        {
            Around(PredictionEngine.GameId + ".inputs.capture", INetworkInputs.Stage);
            Around(CharacterPrediction.ReconcileSystem, CharacterPrediction.Stage);
            Around(CharacterPrediction.RecordSystem, TickStages.Physics, PhysicsSimulation.StepSystem);
        }
    }

    /// <summary>On a server: makes a grid with a floor of seven by seven blocks around its origin, at Y = 0 of the grid.</summary>
    public Grid Platform(in WorldPosition origin, Quaternion rotation)
    {
        Grid grid = Voxels.CreateGrid(Context, DimensionId.Default, new GridOptions { Transform = new WorldTransform(origin, rotation, Vector3.One) });
        var cells = new List<BlockPlacement>();
        for (int z = -3; z <= 3; z++)
        {
            for (int x = -3; x <= 3; x++)
            {
                cells.Add(new BlockPlacement(new BlockCoordinate(x, 0, z), Stone));
            }
        }

        Batches.Place(grid, BlockActor.OfCommand("test"), BlockCause.Hand, [.. cells]);
        return grid;
    }

    /// <summary>On a server: makes an entity for a player that has none.</summary>
    private void ServerTick(in TickTime time)
    {
        foreach (NetworkConnection connection in Network.Connections)
        {
            if (connection.Player is not { } player || !Worlds.TryGet(DimensionId.Default, out EntityWorld? world))
            {
                continue;
            }

            if (!Players.TryGetEntity(player, out _, out EntityId entity))
            {
                entity = world.Create();
                world.Add(entity, Worlds.WorldTransform, WorldTransform.At(engine.Spawn));
                Physics.AddCharacter(DimensionId.Default, entity, CharacterBody.Default);
                Entities.Replicate(DimensionId.Default, entity, Factory, default, connection);
                Players.Bind(player, DimensionId.Default, entity);
            }
        }
    }

    /// <summary>On a server, after the rules: gives the player the push and the memory a test asked for, once.</summary>
    private void PushPlayer(LeapRules leaps)
    {
        if (Player is not { } player)
        {
            return;
        }

        if (Push != Vector3.Zero)
        {
            leaps.Knock(World, player, Push);
            Push = Vector3.Zero;
        }

        if (Memory is { } memory)
        {
            World.Write(player, IntentComponent).Memory = memory;
            Memory = null;
        }
    }

    /// <summary>On a client: the input layer writes what the player wants into the entity it owns.</summary>
    private void WriteInput(in TickTime time)
    {
        if (Player is { } entity)
        {
            if (World.Has(entity, WalkComponent.Untyped))
            {
                World.Set(entity, WalkComponent, Input);
            }
            else
            {
                World.Add(entity, WalkComponent, Input);
            }
        }
    }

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

    private sealed class TickCall(TickAction action) : ITickSystem
    {
        public void Run(in TickTime time) => action(time);
    }

    private delegate void TickAction(in TickTime time);

    private sealed class PhaseCall(Action action) : IPhaseHandler
    {
        public void Run(in PhaseTime time) => action();
    }

    /// <summary>Makes the entity of a player on a client: an entity with a transform, which the snapshots place.</summary>
    private sealed class PlayerFactory(IEntityWorlds worlds) : IReplicatedEntityFactory
    {
        public bool TryCreate(DimensionId dimension, EntityWorld world, ReadOnlySpan<byte> data, out EntityId entity)
        {
            entity = world.Create();
            world.Add(entity, worlds.WorldTransform, WorldTransform.At(default));
            return true;
        }

        public void Destroy(DimensionId dimension, EntityWorld world, EntityId entity) => world.Destroy(entity);
    }
}

/// <summary>The terrain of the tests: stone below Y = 0, air above, and a wall two blocks high at X = <see cref="WallX"/> in the chunk at the origin.</summary>
internal sealed class GroundTerrain(Func<uint> stone) : IChunkProvider
{
    /// <summary>The X of the blocks of the wall, from Z = 0 to 15.</summary>
    public const int WallX = 12;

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
        if (request.Chunk.Y < 0)
        {
            states.Fill(_stone);
        }
        else if (request.Chunk == default)
        {
            for (int y = 0; y < 2; y++)
            {
                for (int z = 0; z < WorldPosition.ChunkSize; z++)
                {
                    states[VoxelCoordinates.ToIndex(new BlockCoordinate(WallX, y, z))] = _stone;
                }
            }
        }
    }
}
