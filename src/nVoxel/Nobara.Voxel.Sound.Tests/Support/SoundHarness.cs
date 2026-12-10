// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Google.Protobuf;
using Nobara.Audio;
using Nobara.Audio.Build;
using Nobara.Blocks;
using Nobara.Blocks.Build;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Loading;
using Nobara.Core.Logging;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Items;
using Nobara.Items.Build;
using Nobara.Motion;
using Nobara.Physics;
using Nobara.Physics.Bepu;
using Nobara.ResourceCompiler.Nof;
using Nobara.ResourceCompiler;
using F = Nobara.Formats;

namespace Nobara.Voxel.Sound.Tests.Support;

/// <summary>
/// A client engine with nVoxel, nAudio on a backend that plays nothing,
/// nVoxel.Sound, and a test game: blocks with sounds, and two grids besides
/// the terrain, one at the origin and one moved and turned. The listener
/// stands at the origin. With <see cref="WithPhysics"/>, nPhysics, its
/// BEPUphysics backend, and Motion run too, on a terrain whose ground is
/// <see cref="Floor"/>.
/// </summary>
internal sealed class SoundHarness : IDisposable
{
    public const string Game = "example.world";
    public const string PlayState = "state:example.world.play";

    private static readonly string[] ModuleIds =
    [
        "nobara.game", "nobara.context", "nobara.entity", "nobara.items", "nobara.blocks", "nobara.voxel",
        AudioModule.ModuleId, "example.audio", VoxelSoundModule.ModuleId, PhysicsModule.ModuleId, BepuModule.ModuleId, MotionModule.ModuleId, Game,
    ];

    private static readonly string[] PhysicsModuleIds = [PhysicsModule.ModuleId, BepuModule.ModuleId, MotionModule.ModuleId];

    private readonly List<string> _folders = [];

    public SoundHarness()
    {
        Root = Folder("data");
    }

    public string Root { get; }

    /// <summary>Gets or sets the blocks of the test game, in place of those of <c>Resources/blocks.nof</c>.</summary>
    public string? Blocks { get; set; }

    /// <summary>Gets or sets whether the distribution has nVoxel.Sound; it does by default.</summary>
    public bool WithSound { get; set; } = true;

    /// <summary>Gets or sets whether the distribution has nAudio and a backend; they are there by default.</summary>
    public bool WithAudio { get; set; } = true;

    /// <summary>
    /// Gets or sets whether the distribution has nPhysics, its BEPUphysics
    /// backend, and Motion; they are not there by default. With them, nPhysics
    /// holds the transforms of the grids, and the terrain has a ground that
    /// <see cref="Floor"/> makes, active once <see cref="ActivateTerrain"/> ran.
    /// </summary>
    public bool WithPhysics { get; set; }

    public MemoryLogSink Log { get; } = new();

    public ManualClock Clock { get; } = new();

    public TestAudioBackend Backend { get; } = new("test");

    public WorldProbe Probe { get; private set; } = null!;

    /// <summary>Gets the instance of nVoxel.Sound, once the engine loaded it.</summary>
    public VoxelSoundModule? SoundModule { get; private set; }

    public Engine Engine { get; private set; } = null!;

    public TestAudioDevice Device => Backend.Device!;

    public IAudioSystem Audio => Probe.Context.Resolve<IAudioSystem>();

    /// <summary>Gets how many sounds started on the device since it opened.</summary>
    public int Plays => Device.Voices.Sum(v => v.Plays);

    public Grid Terrain
    {
        get
        {
            Assert.True(Probe.Worlds.TryGetTerrain(DimensionId.Default, out Grid? terrain));
            return terrain!;
        }
    }

    public Engine Start()
    {
        (byte[] bundle, Dictionary<string, byte[]> files) = Compile();
        var distribution = new F.DistributionManifest
        {
            Format = 1,
            Id = "example",
            Name = "Example",
            Version = "0.1.0",
            ErrorPolicy = new F.ErrorPolicy { DefaultPolicy = F.Policy.Stop },
            Loop = Loop(),
            States = new F.InitialStates { Client = PlayState },
        };
        foreach (string id in ModuleIds.Where(id => (WithAudio || id is not (AudioModule.ModuleId or "example.audio" or VoxelSoundModule.ModuleId)) && (WithSound || id != VoxelSoundModule.ModuleId) && (WithPhysics || !PhysicsModuleIds.Contains(id))))
        {
            distribution.Modules.Add(new F.DistributionModule { Id = id, Version = "1.0.0", Hash = ByteString.CopyFrom(new byte[32]) });
        }

        Engine = Engine.Load(new EngineOptions
        {
            Side = Side.Client,
            DistributionManifest = distribution.ToByteArray(),
            ModuleSource = new Source(this, bundle, files),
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

        if (WithAudio)
        {
            Probe.Context.Resolve<ISoundRegistry>().CompleteDecoding();
        }

        // The session starts on the first frames; the sounds of the blocks are heard from the origin.
        Frames(3);
        Assert.Equal(SessionState.Active, Probe.Sessions.State);
        return Engine;
    }

    /// <summary>Runs frames of one tick each.</summary>
    public void Frames(int count = 1)
    {
        for (int i = 0; i < count; i++)
        {
            Clock.Advance(TimeSpan.FromSeconds(1.0 / 30));
            Engine.MainContext.RunFrame();
        }
    }

    public uint State(string block) => Probe.Blocks.Get("block:example.world." + block).DefaultState;

    /// <summary>
    /// Runs frames and gives the voices of the device that started in them, by
    /// the order of their slot: their sound still plays when the frames end.
    /// </summary>
    public List<TestVoice> Started(Action action, int frames = 1)
    {
        int[] before = [.. Device.Voices.Select(v => v.Plays)];
        action();
        Frames(frames);
        return [.. Device.Voices.Where((v, i) => v.Plays > before[i])];
    }

    /// <summary>Gets the state of the lamp, lit or not.</summary>
    public uint Lamp(bool lit)
    {
        BlockType type = Probe.Blocks.Get("block:example.world.lamp");
        return Probe.Blocks.With(type.DefaultState, type.GetProperty("lit"), lit ? 1 : 0);
    }

    /// <summary>Places blocks with a hand batch, applied at the next tick.</summary>
    public VoxelBatchHandle Place(Grid grid, params (BlockCoordinate Position, uint State)[] blocks) =>
        Probe.Batches.Place(grid, BlockActor.OfCommand("test"), BlockCause.Hand, [.. blocks.Select(b => new BlockPlacement(b.Position, b.State))]);

    /// <summary>Breaks blocks with a hand batch, applied at the next tick.</summary>
    public VoxelBatchHandle Break(Grid grid, params BlockCoordinate[] positions) =>
        Probe.Batches.Break(grid, BlockActor.OfCommand("test"), BlockCause.Hand, positions);

    /// <summary>
    /// Holds an area of the terrain around a point at the level
    /// <see cref="TicketLevel.Active"/>, so that nPhysics simulates the bodies
    /// and the characters there, and runs frames until its chunks are active.
    /// </summary>
    public void ActivateTerrain(in WorldPosition center, ChunkArea area)
    {
        Grid terrain = Terrain;
        Probe.Tickets.Add(Probe.Loading.AddAreaTicket(Probe.Context, terrain, center, area, TicketLevel.Active));
        ChunkCoordinate middle = VoxelCoordinates.ToChunk(VoxelCoordinates.ToBlock(center));

        // Chunks load in jobs: wait on the clock, not on a number of frames, and let the workers run.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (int frame = 0; watch.Elapsed < TimeSpan.FromSeconds(30); frame++)
        {
            bool active = true;
            for (int y = -area.Height; y <= area.Height && active; y++)
            {
                for (int z = -area.Radius; z <= area.Radius && active; z++)
                {
                    for (int x = -area.Radius; x <= area.Radius && active; x++)
                    {
                        if (area.Contains(x, y, z))
                        {
                            active = Probe.Loading.GetStatus(terrain, new ChunkCoordinate(middle.X + x, middle.Y + y, middle.Z + z)).IsActive;
                        }
                    }
                }
            }

            if (active)
            {
                return;
            }

            Frames(1);
            if (frame % 16 == 15)
            {
                Thread.Sleep(1);
            }
        }

        throw new InvalidOperationException("The terrain did not load.");
    }

    /// <summary>Makes a character of a new entity, its feet at a point.</summary>
    public EntityId AddCharacter(in WorldPosition feet)
    {
        EntityWorld world = Probe.World;
        EntityId entity = world.Create(world.GetArchetype(Probe.Entities.WorldTransform));
        world.Set(entity, Probe.Entities.WorldTransform, WorldTransform.At(feet));
        Probe.Physics.AddCharacter(DimensionId.Default, entity, CharacterBody.Default);
        return entity;
    }

    /// <summary>Gives a character the horizontal velocity it wants, in blocks per second.</summary>
    public void Walk(EntityId character, Vector3 velocity)
    {
        Assert.True(Probe.Entities.TryGetComponent(out ComponentType<MovementIntent> intent));
        Probe.World.Set(character, intent, new MovementIntent { Velocity = velocity });
    }

    /// <summary>Gets where the feet of a character are.</summary>
    public WorldPosition Feet(EntityId character) => Probe.World.Read(character, Probe.Entities.WorldTransform).Position;

    /// <summary>Gets the state of a character after the last step.</summary>
    public CharacterState CharacterStateOf(EntityId character)
    {
        Assert.True(Probe.Entities.TryGetComponent(out ComponentType<CharacterState> state));
        return Probe.World.Read(character, state);
    }

    /// <summary>Creates a grid at a place, with blocks of one state written straight into its chunks: without hooks, so without sounds.</summary>
    public Grid CreateGrid(in WorldPosition origin, uint state, params BlockCoordinate[] blocks)
    {
        Grid grid = Probe.Worlds.CreateGrid(Probe.Context, DimensionId.Default, new GridOptions { Transform = WorldTransform.At(origin) });
        foreach (BlockCoordinate block in blocks)
        {
            grid.Storage.GetOrCreateChunk(VoxelCoordinates.ToChunk(block)).Palette.Set(VoxelCoordinates.ToIndex(block), state);
        }

        return grid;
    }

    public void Dispose()
    {
        Engine?.Dispose();
        foreach (string folder in _folders.Where(Directory.Exists))
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A file still open; the temporary folder is left behind.
            }
        }
    }

    private static F.Loop Loop()
    {
        var loop = new F.Loop { TickRate = 30 };
        loop.Phases.Add(new F.Phase { Name = "Input" });
        loop.Phases.Add(new F.Phase { Name = "Simulation", Fixed = true });
        loop.Phases.Add(new F.Phase { Name = "PostSimulation" });
        loop.Phases.Add(new F.Phase { Name = "Render" });
        return loop;
    }

    private (byte[] Bundle, Dictionary<string, byte[]> Files) Compile()
    {
        string resources = Folder("resources");
        string source = Path.Combine(AppContext.BaseDirectory, "Resources");
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string to = Path.Combine(resources, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }

        if (!WithAudio)
        {
            File.Delete(Path.Combine(resources, "sounds.nof"));
        }

        if (Blocks is not null)
        {
            File.WriteAllText(Path.Combine(resources, "blocks.nof"), $"""<Nobara version="1.0.0" namespace="Example/World">{Blocks}</Nobara>""");
        }

        var compiler = new ResourceCompiler.ResourceCompiler(new ResourceCompilerOptions
        {
            ModuleId = Game,
            ResourcesDirectory = resources,
            Dependencies =
            [
                CompiledModule.FromAssembly(typeof(ItemsModule).Assembly.Location)!,
                CompiledModule.FromAssembly(typeof(BlocksModule).Assembly.Location)!,
                CompiledModule.FromAssembly(typeof(AudioModule).Assembly.Location)!,
                CompiledModule.FromAssembly(typeof(VoxelSoundModule).Assembly.Location)!,
            ],
            Plugins = [new ItemPlugin(), new BlockPlugin(), new AudioPlugin()],
        });
        CompilationResult result = compiler.Compile(Directory.EnumerateFiles(resources, "*.nof"));
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        return (result.Bundle!.ToByteArray(), result.Files.ToDictionary(f => f.Path, f => f.Content?.ToArray() ?? File.ReadAllBytes(f.SourcePath), StringComparer.Ordinal));
    }

    private string Folder(string name)
    {
        string folder = Path.Combine(Path.GetTempPath(), "nobara-voxel-sound-tests", Guid.NewGuid().ToString("N"), name);
        Directory.CreateDirectory(folder);
        _folders.Add(Path.GetDirectoryName(folder)!);
        return folder;
    }

    private static byte[] Embedded(Type module)
    {
        using Stream stream = module.Assembly.GetManifestResourceStream(AssemblyModuleSource.ManifestResource)!;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>
    /// Gives an embedded manifest both sides. Motion runs on the server only; these tests use it to move grids in
    /// the world of a client, the side where sounds play, so that they hear what a moving grid does.
    /// </summary>
    private static byte[] OnBothSides(byte[] embedded)
    {
        F.ModuleManifest manifest = F.ModuleManifest.Parser.ParseFrom(embedded);
        manifest.Side = F.Side.Both;
        return manifest.ToByteArray();
    }

    private byte[] GameManifest()
    {
        var manifest = new F.ModuleManifest { Format = 1, Id = Game, Version = "1.0.0", Level = F.Level.Game, Side = F.Side.Client };
        if (WithPhysics)
        {
            // nPhysics holds the transforms of the grids.
            foreach (string dependency in new[] { "nobara.entity", PhysicsModule.ModuleId, MotionModule.ModuleId })
            {
                manifest.Dependencies.Add(new F.Dependency { Id = dependency, Range = "^1.0" });
            }
        }
        else
        {
            manifest.Reserves.Add(GridTransformWriter.Reservation);   // the tests move grids, as the physics module does in a game
        }

        foreach (string dependency in new[] { "nobara.game", "nobara.context", "nobara.items", "nobara.blocks", "nobara.voxel" })
        {
            manifest.Dependencies.Add(new F.Dependency { Id = dependency, Range = "^1.0" });
        }

        if (WithAudio)
        {
            manifest.Dependencies.Add(new F.Dependency { Id = AudioModule.ModuleId, Range = "^1.0" });
        }

        if (WithSound)
        {
            manifest.Dependencies.Add(new F.Dependency { Id = VoxelSoundModule.ModuleId, Range = "^1.0" });
        }

        manifest.States.Add(new F.StateDeclaration { Id = PlayState });
        return manifest.ToByteArray();
    }

    private static byte[] BackendManifest()
    {
        var manifest = new F.ModuleManifest { Format = 1, Id = "example.audio", Version = "1.0.0", Level = F.Level.Platform, Side = F.Side.Client, BackendOf = AudioModule.ModuleId };
        manifest.Dependencies.Add(new F.Dependency { Id = AudioModule.ModuleId, Range = "^1.0" });
        return manifest.ToByteArray();
    }

    private static byte[] PhysicsBackendManifest()
    {
        var manifest = new F.ModuleManifest { Format = 1, Id = BepuModule.ModuleId, ShortName = "PhysicsBepu", Version = "1.0.0", Level = F.Level.Platform, Side = F.Side.Both, BackendOf = PhysicsModule.ModuleId };
        manifest.Dependencies.Add(new F.Dependency { Id = PhysicsModule.ModuleId, Range = "^1.0" });
        manifest.Dependencies.Add(new F.Dependency { Id = "nobara.voxel", Range = "^1.0" });
        manifest.Settings.Add(new F.SettingDeclaration { Key = BepuSettings.SpreadThreshold, Scope = F.SettingDeclaration.Types.Scope.Distribution, Type = F.SettingDeclaration.Types.Type.Int, DefaultValue = "100" });
        return manifest.ToByteArray();
    }

    private sealed class Source(SoundHarness harness, byte[] bundle, Dictionary<string, byte[]> files) : IModuleSource
    {
        public ModuleImage Discover(ExpectedModule module)
        {
            byte[] manifest = module.Id switch
            {
                "nobara.game" => Embedded(typeof(GameModule)),
                "nobara.context" => Embedded(typeof(ContextModule)),
                "nobara.entity" => Embedded(typeof(EntityModule)),
                "nobara.items" => Embedded(typeof(ItemsModule)),
                "nobara.blocks" => Embedded(typeof(BlocksModule)),
                "nobara.voxel" => Embedded(typeof(VoxelModule)),
                AudioModule.ModuleId => Embedded(typeof(AudioModule)),
                VoxelSoundModule.ModuleId => Embedded(typeof(VoxelSoundModule)),
                PhysicsModule.ModuleId => Embedded(typeof(PhysicsModule)),
                MotionModule.ModuleId => OnBothSides(Embedded(typeof(MotionModule))),
                BepuModule.ModuleId => PhysicsBackendManifest(),
                "example.audio" => BackendManifest(),
                _ => harness.GameManifest(),
            };
            return new ModuleImage(module.Id, "memory:" + module.Id, manifest);
        }

        public LoadedModule Load(ModuleImage image) => image.Id switch
        {
            "nobara.game" => new LoadedModule(typeof(GameModule).Assembly, () => new GameModule()),
            "nobara.context" => new LoadedModule(typeof(ContextModule).Assembly, () => new ContextModule()),
            "nobara.entity" => new LoadedModule(typeof(EntityModule).Assembly, () => new EntityModule()),
            "nobara.items" => new LoadedModule(typeof(ItemsModule).Assembly, () => new ItemsModule()),
            "nobara.blocks" => new LoadedModule(typeof(BlocksModule).Assembly, () => new BlocksModule()),
            "nobara.voxel" => new LoadedModule(typeof(VoxelModule).Assembly, () => new VoxelModule()),
            AudioModule.ModuleId => new LoadedModule(typeof(AudioModule).Assembly, () => new AudioModule()),
            VoxelSoundModule.ModuleId => new LoadedModule(typeof(VoxelSoundModule).Assembly, () => harness.SoundModule = new VoxelSoundModule()),
            PhysicsModule.ModuleId => new LoadedModule(typeof(PhysicsModule).Assembly, () => new PhysicsModule()),
            BepuModule.ModuleId => new LoadedModule(typeof(BepuModule).Assembly, () => new BepuModule()),
            MotionModule.ModuleId => new LoadedModule(typeof(MotionModule).Assembly, () => new MotionModule()),
            "example.audio" => new LoadedModule(null, () => new BackendModule(harness.Backend)),
            _ => new LoadedModule(null, () => harness.Probe = new WorldProbe(harness), Open),
        };

        private Stream? Open(string name)
        {
            if (name == "nobara/resources.pb")
            {
                return new MemoryStream(bundle, writable: false);
            }

            const string Prefix = "nobara/files/";
            return name.StartsWith(Prefix, StringComparison.Ordinal) && files.TryGetValue(name[Prefix.Length..], out byte[]? file) ? new MemoryStream(file, writable: false) : null;
        }
    }

    private sealed class BackendModule(TestAudioBackend backend) : IModule
    {
        public void Initialize(ModuleContext context) => context.Resolve<IAudioBackends>().Register(context, backend);
    }
}

/// <summary>The test game: two grids besides the terrain, and the listener at the origin.</summary>
internal sealed class WorldProbe(SoundHarness harness) : IModule
{
    /// <summary>Where the moved grid stands, and how it is turned: a quarter turn around the vertical axis.</summary>
    public static readonly WorldTransform MovedTransform = new(WorldPosition.FromBlocks(50, 10, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2), Vector3.One);

    private AudioListener? _listener;

    /// <summary>Gets the listener, once the module started on a client with audio.</summary>
    public AudioListener? Listener => _listener;

    public ModuleContext Context { get; private set; } = null!;

    public IVoxelWorlds Worlds { get; private set; } = null!;

    public IBlockRegistry Blocks { get; private set; } = null!;

    public IVoxelBatches Batches { get; private set; } = null!;

    public IWorldSessions Sessions { get; private set; } = null!;

    public IBlockHooks Hooks { get; private set; } = null!;

    public IChunkLoading Loading { get; private set; } = null!;

    /// <summary>Gets the tickets of the terrain the tests placed; they are disposed when the session ends.</summary>
    public List<AreaTicket> Tickets { get; } = [];

    /// <summary>Gets nPhysics, with <see cref="SoundHarness.WithPhysics"/>.</summary>
    public IPhysicsSystem Physics { get; private set; } = null!;

    /// <summary>Gets Motion, with <see cref="SoundHarness.WithPhysics"/>.</summary>
    public IMotionSystem Motion { get; private set; } = null!;

    /// <summary>Gets nEntity, with <see cref="SoundHarness.WithPhysics"/>.</summary>
    public IEntityWorlds Entities { get; private set; } = null!;

    public EntityWorld World => Entities.TryGet(DimensionId.Default, out EntityWorld? world) ? world : throw new InvalidOperationException("No entity world.");

    /// <summary>Gets the grid at the origin that is not the terrain.</summary>
    public Grid Plain { get; private set; } = null!;

    /// <summary>Gets the grid that stands at <see cref="MovedTransform"/>.</summary>
    public Grid Moved { get; private set; } = null!;

    public void Register(ModuleContext context) => Context = context;

    public void Initialize(ModuleContext context)
    {
        Worlds = context.Resolve<IVoxelWorlds>();
        Blocks = context.Resolve<IBlockRegistry>();
        Batches = context.Resolve<IVoxelBatches>();
        Hooks = context.Resolve<IBlockHooks>();
        Sessions = context.Resolve<IWorldSessions>();
        Loading = context.Resolve<IChunkLoading>();
        if (harness.WithPhysics)
        {
            Physics = context.Resolve<IPhysicsSystem>();
            Motion = context.Resolve<IMotionSystem>();
            Entities = context.Resolve<IEntityWorlds>();
            Loading.AddProvider(context, new Floor(Blocks.Get("block:example.world.stone").DefaultState, Blocks.Get("block:example.world.wood").DefaultState, Blocks.Get("block:example.world.dust").DefaultState));
        }

        context.Resolve<IStateStack>().Register(context, SoundHarness.PlayState, () => new PlayState(Sessions));
        Sessions.SubscribeStarted(context, _ =>
        {
            Plain = Worlds.CreateGrid(context, DimensionId.Default, new GridOptions { Transform = WorldTransform.Identity });
            Moved = Worlds.CreateGrid(context, DimensionId.Default, new GridOptions { Transform = MovedTransform });
        });
        Sessions.SubscribeEnding(context, _ =>
        {
            foreach (AreaTicket ticket in Tickets)
            {
                ticket.Dispose();
            }

            Tickets.Clear();
        });
        Sessions.SubscribeEnded(context, _ =>
        {
            Worlds.Destroy(context, Plain);
            Worlds.Destroy(context, Moved);
        });
    }

    public void Start(ModuleContext context)
    {
        if (harness.WithAudio)
        {
            _listener = context.Resolve<IAudioSystem>().ClaimListener(context);
            _listener.Teleport(WorldPosition.FromBlocks(0, 0, 0), Quaternion.Identity);
        }
    }

    public void Stop(ModuleContext context) => _listener?.Dispose();

    private sealed class PlayState(IWorldSessions sessions) : ApplicationState
    {
        public override void Enter() => sessions.Start();
    }
}

/// <summary>
/// The ground of the terrain with nPhysics: every block below y = 0, stone
/// where x is below <see cref="WoodX"/>, wood up to <see cref="DustX"/>, and
/// dust, which has no sound, beyond.
/// </summary>
internal sealed class Floor(uint stone, uint wood, uint dust) : IChunkProvider
{
    /// <summary>The first column of wood, along X.</summary>
    public const int WoodX = 8;

    /// <summary>The first column of dust, along X.</summary>
    public const int DustX = 16;

    public bool Accepts(in ChunkRequest request) => request.IsTerrain;

    public void Produce(in ChunkRequest request, Span<uint> states)
    {
        if (request.Chunk.Y >= 0)
        {
            return;
        }

        int left = request.Chunk.X * VoxelCoordinates.ChunkSize;
        for (int i = 0; i < states.Length; i++)
        {
            int x = left + (i % VoxelCoordinates.ChunkSize);
            states[i] = x < WoodX ? stone : x < DustX ? wood : dust;
        }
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
