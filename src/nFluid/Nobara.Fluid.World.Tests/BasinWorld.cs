// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Google.Protobuf;
using Nobara.Blocks;
using Nobara.Blocks.Build;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Loading;
using Nobara.Core.Logging;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Fluid.Build;
using Nobara.Game;
using Nobara.Items;
using Nobara.Items.Build;
using Nobara.ResourceCompiler;
using Nobara.ResourceCompiler.Nof;
using Nobara.Voxel;
using Nobara.World;
using Nobara.World.Build;
using F = Nobara.Formats;

namespace Nobara.Fluid.World.Tests;

internal delegate void ChunkAction(in StageChunk chunk);

/// <summary>Gives the block of a cell of the world of a test.</summary>
internal delegate uint Ground(int x, int y, int z);

/// <summary>A stage that a test writes in place.</summary>
internal sealed class ActionStage(ChunkAction action) : IGenerationStage
{
    [HotPath]
    public void Run(in StageChunk chunk) => action(chunk);
}

/// <summary>
/// A server whose terrain is a function of the position, then stages that the
/// test adds. The band goes from -64 to 63, over stone.
/// </summary>
internal sealed class BasinWorld : IDisposable
{
    public const int MinY = -64;
    public const int MaxY = 63;

    private const string GameId = "example.game";
    private const string PlayState = "state:example.game.play";

    private const string Resources = """
        <Nobara version="1.0.0" namespace="Example/Game">
        <Block><Name>Stone</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block>
        <Block><Name>Flower</Name><Content><Shape>shape:nobara.model</Shape><Collision>none</Collision></Content><Properties><DestroyedByFluids>true</DestroyedByFluids></Properties></Block>
        <Block><Name>Reed</Name><Content><Shape>shape:nobara.model</Shape><Collision>none</Collision><Footprint><Cell y="1"/></Footprint></Content><Properties><DestroyedByFluids>true</DestroyedByFluids></Properties></Block>
        <Block><Name>Slab</Name><Content><Shape>shape:example.game.slab</Shape></Content></Block>
        <Fluid><Name>Water</Name><Content><Mode>Levels</Mode></Content></Fluid>
        <Fluid><Name>Lava</Name><Content><Mode>Levels</Mode><FormsSources>false</FormsSources></Content></Fluid>
        <Fluid><Name>Oil</Name><Content><Mode>Volume</Mode></Content></Fluid>
        <Generator><Name>Basin</Name><Content><Type>example.game.basin</Type><Band min="-64" max="63"/><Fill>block:example.game.stone</Fill></Content></Generator>
        </Nobara>
        """;

    private static readonly (string Id, Type Type, Func<IModule> Create)[] RealModules =
    [
        ("nobara.game", typeof(GameModule), () => new GameModule()),
        ("nobara.context", typeof(ContextModule), () => new ContextModule()),
        ("nobara.entity", typeof(EntityModule), () => new EntityModule()),
        ("nobara.items", typeof(ItemsModule), () => new ItemsModule()),
        ("nobara.blocks", typeof(BlocksModule), () => new BlocksModule()),
        ("nobara.voxel", typeof(VoxelModule), () => new VoxelModule()),
        (FluidModule.ModuleId, typeof(FluidModule), () => new FluidModule()),
        ("nobara.world", typeof(WorldModule), () => new WorldModule()),
        (FluidWorldModule.ModuleId, typeof(FluidWorldModule), () => new FluidWorldModule()),
    ];

    private static readonly byte[] Compiled = Compile();

    private readonly List<IDisposable> _tickets = [];
    private readonly ManualClock _clock = new();
    private readonly Func<BasinWorld, Ground> _ground;
    private readonly Action<BasinWorld, StageList>? _declare;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "nobara-fluid-world-tests", Guid.NewGuid().ToString("N"));

    /// <summary>Starts the server.</summary>
    /// <param name="ground">Creates the terrain, once the blocks exist.</param>
    /// <param name="declare">Adds the stages after the terrain.</param>
    /// <param name="workers">The number of worker threads.</param>
    public BasinWorld(Func<BasinWorld, Ground> ground, Action<BasinWorld, StageList>? declare, int? workers = null)
    {
        (_ground, _declare) = (ground, declare);
        Engine = Load(workers);
        Engine.MainContext.Start();
        Until(() => Context.Resolve<IWorldSessions>().State == SessionState.Active);
    }

    /// <summary>The height of the highest block under the air of the sky in each column, written by the first stage.</summary>
    public static GenerationData<int> Heights { get; } = new("example.game.heights", 1024);

    public Engine Engine { get; }

    public MemoryLogSink Log { get; } = new();

    public ModuleContext Context { get; private set; } = null!;

    public IFluidLayer Layer => Context.Resolve<IFluidLayer>();

    public IFluidGeneration Tools => Context.Resolve<IFluidGeneration>();

    public IFluidSimulation Simulation => Context.Resolve<IFluidSimulation>();

    public IChunkLoading Loading => Context.Resolve<IChunkLoading>();

    public Grid Terrain => Context.Resolve<IVoxelWorlds>().TryGetTerrain(DimensionId.Default, out Grid? terrain) ? terrain! : throw new InvalidOperationException();

    public uint State(string name) => Context.Resolve<IBlockRegistry>().Get("block:example.game." + name).DefaultState;

    public Fluid Fluid(string name) => Context.Resolve<IFluidRegistry>().Get("fluid:example.game." + name);

    public FluidCell Get(int x, int y, int z) => Layer.Get(Terrain, new BlockCoordinate(x, y, z));

    public uint Block(int x, int y, int z) => Terrain.GetBlock(new BlockCoordinate(x, y, z));

    /// <summary>Makes chunks active, and waits until they are loaded.</summary>
    public void Hold(params ChunkCoordinate[] chunks) => Hold(TicketLevel.Active, chunks);

    /// <summary>Holds chunks at a level, and waits until they are loaded.</summary>
    public void Hold(TicketLevel level, params ChunkCoordinate[] chunks)
    {
        foreach (ChunkCoordinate chunk in chunks) _tickets.Add(Loading.AddTicket(Context, Terrain, chunk, level));
        Until(() => chunks.All(c => Loading.GetStatus(Terrain, c).IsLoaded));
    }

    /// <summary>Every chunk of the band in a square of columns.</summary>
    public static ChunkCoordinate[] Area(int fromX, int toX, int fromZ, int toZ) =>
        [.. from y in Enumerable.Range(-2, 4) from z in Enumerable.Range(fromZ, toZ - fromZ + 1) from x in Enumerable.Range(fromX, toX - fromX + 1) select new ChunkCoordinate(x, y, z)];

    /// <summary>Gives the position of every cell that holds fluid in chunks.</summary>
    public Dictionary<BlockCoordinate, FluidCell> Dump(params ChunkCoordinate[] chunks)
    {
        var found = new Dictionary<BlockCoordinate, FluidCell>();
        var cells = new FluidCell[Chunk.Volume];
        foreach (ChunkCoordinate at in chunks)
        {
            Assert.True(Terrain.Storage.TryGetChunk(at, out Chunk? chunk));
            if (!Layer.Copy(chunk!, cells)) continue;
            for (int i = 0; i < cells.Length; i++)
            {
                if (!cells[i].IsEmpty) found.Add(VoxelCoordinates.ToBlock(at, new LocalBlockCoordinate(i & 31, i >> 10, (i >> 5) & 31)), cells[i]);
            }
        }

        return found;
    }

    /// <summary>Gives the SHA-256 of the blocks and of the fluids of chunks.</summary>
    public string Fingerprint(params ChunkCoordinate[] chunks)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        uint[] states = new uint[Chunk.Volume];
        var cells = new FluidCell[Chunk.Volume];
        foreach (ChunkCoordinate at in chunks)
        {
            Assert.True(Terrain.Storage.TryGetChunk(at, out Chunk? chunk));
            for (int i = 0; i < states.Length; i++) states[i] = chunk!.GetState(i);
            if (!Layer.Copy(chunk!, cells)) Array.Clear(cells);
            hash.AppendData(MemoryMarshal.AsBytes(states.AsSpan()));
            hash.AppendData(MemoryMarshal.AsBytes(cells.AsSpan()));
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public void Break(int x, int y, int z)
    {
        Context.Resolve<IVoxelBatches>().Break(Terrain, default, BlockCause.Hand, [new BlockCoordinate(x, y, z)]);
        Tick();
    }

    public void Tick(int count = 1)
    {
        for (int i = 0; i < count; i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(1.0 / 30));
            Engine.MainContext.RunFrame();
        }
    }

    public void Until(Func<bool> condition)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(60), "The condition was not met in time. " + string.Join(Environment.NewLine, Log.Entries.Where(e => e.Level >= LogLevel.Warning).Take(5).Select(e => e.Message)));
            Tick();
            Thread.Sleep(0);
        }
    }

    public void Dispose()
    {
        Engine.Dispose();
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private static byte[] Compile()
    {
        string root = Path.Combine(Path.GetTempPath(), "nobara-fluid-world-tests", "nof-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "game.nof"), Resources);
            CompilationResult result = new ResourceCompiler.ResourceCompiler(new ResourceCompilerOptions
            {
                ModuleId = GameId,
                ResourcesDirectory = root,
                Dependencies = [.. new[] { typeof(ItemsModule), typeof(BlocksModule), typeof(FluidModule), typeof(WorldModule) }.Select(t => CompiledModule.FromAssembly(t.Assembly.Location)!)],
                Plugins = [new ItemPlugin(), new BlockPlugin(), new FluidPlugin(), new FluidReactionPlugin(), new WorldPlugin()],
            }).Compile(Directory.EnumerateFiles(root, "*.nof"));
            Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
            return result.Bundle!.ToByteArray();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private void Declare(StageList stages)
    {
        Ground ground = _ground(this);
        stages.Add("example.game.ground", new StageOptions { Writes = [GenerationData.Blocks, Heights] }, _ => new ActionStage((in StageChunk chunk) =>
        {
            Span<uint> blocks = chunk.Blocks;
            BlockCoordinate origin = chunk.Origin;
            for (int i = 0; i < blocks.Length; i++) blocks[i] = ground(origin.X + (i & 31), origin.Y + (i >> 10), origin.Z + ((i >> 5) & 31));
            Span<int> heights = chunk.Write(Heights);
            for (int i = 0; i < heights.Length; i++)
            {
                int y = MaxY;
                while (y >= MinY && ground(origin.X + (i & 31), y, origin.Z + (i >> 5)) == 0) y--;
                heights[i] = y;
            }
        }));
        _declare?.Invoke(this, stages);
    }

    private Engine Load(int? workers)
    {
        var distribution = new F.DistributionManifest
        {
            Format = 1,
            Id = "example",
            Name = "Example",
            Version = "0.1.0",
            ErrorPolicy = new F.ErrorPolicy { DefaultPolicy = F.Policy.Stop },
            Loop = new F.Loop { TickRate = 30 },
            States = new F.InitialStates { Server = PlayState, Client = PlayState },
        };
        distribution.Loop.Phases.Add(new F.Phase { Name = "Input" });
        distribution.Loop.Phases.Add(new F.Phase { Name = "Simulation", Fixed = true });
        distribution.Loop.Phases.Add(new F.Phase { Name = "PostSimulation" });
        foreach (string id in RealModules.Select(m => m.Id).Append(GameId))
        {
            distribution.Modules.Add(new F.DistributionModule { Id = id, Version = "1.0.0", Hash = ByteString.CopyFrom(new byte[32]) });
        }

        return Engine.Load(new EngineOptions
        {
            Side = Side.Server,
            DistributionManifest = distribution.ToByteArray(),
            ModuleSource = new Source(this),
            Paths = EnginePaths.At(_root),
            TimeProvider = _clock,
            FramePacing = FramePacing.Free,
            DevelopmentMode = true,
            WorkerCount = workers,
            LogToConsole = false,
            LogToFile = false,
            LogSinks = [Log],
            MinimumLogLevel = LogLevel.Debug,
        });
    }

    private sealed class Source(BasinWorld world) : IModuleSource
    {
        public ModuleImage Discover(ExpectedModule module)
        {
            if (RealModules.FirstOrDefault(m => m.Id == module.Id).Type is { } type)
            {
                using Stream stream = type.Assembly.GetManifestResourceStream("nobara/module.pb")!;
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                return new ModuleImage(module.Id, "memory:" + module.Id, copy.ToArray());
            }

            var manifest = new F.ModuleManifest { Format = 1, Id = module.Id, Version = "1.0.0", Level = F.Level.Game, Side = F.Side.Both };
            foreach (string id in RealModules.Select(m => m.Id)) manifest.Dependencies.Add(new F.Dependency { Id = id, Range = "^1.0" });
            manifest.States.Add(new F.StateDeclaration { Id = PlayState });
            return new ModuleImage(module.Id, "memory:" + module.Id, manifest.ToByteArray());
        }

        public LoadedModule Load(ModuleImage image) =>
            RealModules.FirstOrDefault(m => m.Id == image.Id) is { Type: { } type, Create: { } create }
                ? new LoadedModule(type.Assembly, create)
                : new LoadedModule(null, () => new GameTestModule(world), name => name == "nobara/resources.pb" ? new MemoryStream(Compiled) : null);
    }

    private sealed class GameTestModule(BasinWorld world) : IModule
    {
        public void Initialize(ModuleContext context)
        {
            world.Context = context;
            context.Resolve<IShapeRegistry>().Register(context, new SlabShape());
            _ = context.Resolve<IGeneratorRegistry>().RegisterType(context, new GeneratorType("example.game.basin").WithStages(world.Declare));
            context.Resolve<IStateStack>().Register(context, PlayState, () => new Play(world));
        }
    }

    private sealed class Play(BasinWorld world) : ApplicationState
    {
        public override void Enter()
        {
            IWorldGeneration generation = world.Context.Resolve<IWorldGeneration>();
            generation.SetWorldSeed(new GenerationSeed(20260101));
            _ = generation.SetGenerator(world.Context, DimensionId.Default, world.Context.Resolve<IGeneratorRegistry>().Get("generator:example.game.basin"));
            world.Context.Resolve<IWorldSessions>().Start();
        }
    }

    private sealed class SlabShape : IBlockShape
    {
        public string Id => "shape:example.game.slab";

        public bool IsInstanceDependent => false;

        public ShapeEvaluation Evaluate(in BlockShapeRequest request)
        {
            var collision = new CollisionShape([new CollisionBox(Vector3.Zero, new Vector3(1, 0.5f, 1))]);
            return new ShapeEvaluation(collision, FaceMask.Empty, ContactMasks.FromCollision(collision));
        }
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
