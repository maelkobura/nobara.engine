// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Google.Protobuf;
using Nobara.Blocks;
using Nobara.Blocks.Build;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Loading;
using Nobara.Core.Logging;
using Nobara.Entity;
using Nobara.Fluid;
using Nobara.Fluid.Build;
using Nobara.Fluid.World;
using Nobara.Game;
using Nobara.Heightmap.Build;
using Nobara.Items;
using Nobara.Items.Build;
using Nobara.ResourceCompiler;
using Nobara.ResourceCompiler.Nof;
using Nobara.Voxel;
using Nobara.World;
using Nobara.World.Build;
using F = Nobara.Formats;

namespace Nobara.Heightmap.Tests.Support;

/// <summary>
/// An engine whose modules live in memory: this module, those that it needs,
/// and content modules, by default the one of <c>Samples/worlds.nof</c>. The
/// default dimension of its session has the generator of that sample.
/// </summary>
internal sealed class HeightmapWorld : IDisposable
{
    public const string GeneratorId = "generator:example.worlds.overworld";
    public const int MinY = -64;
    public const int MaxY = 159;
    private const string PlayId = "example.play";
    private const string PlayState = "state:example.play.play";

    private static readonly (string Id, Type Type, Func<IModule> Create)[] RealModules =
    [
        ("nobara.game", typeof(GameModule), () => new GameModule()),
        ("nobara.context", typeof(ContextModule), () => new ContextModule()),
        ("nobara.entity", typeof(EntityModule), () => new EntityModule()),
        ("nobara.items", typeof(ItemsModule), () => new ItemsModule()),
        ("nobara.blocks", typeof(BlocksModule), () => new BlocksModule()),
        ("nobara.voxel", typeof(VoxelModule), () => new VoxelModule()),
        ("nobara.world", typeof(WorldModule), () => new WorldModule()),
        (FluidModule.ModuleId, typeof(FluidModule), () => new FluidModule()),
        (FluidWorldModule.ModuleId, typeof(FluidWorldModule), () => new FluidWorldModule()),
        (HeightmapModule.ModuleId, typeof(HeightmapModule), () => new HeightmapModule()),
    ];

    private static readonly CompiledModule[] Platform =
        [.. RealModules.Where(m => m.Id is not ("nobara.game" or "nobara.context" or "nobara.entity" or FluidWorldModule.ModuleId)).Select(m => CompiledModule.FromAssembly(m.Type.Assembly.Location)!)];

    private static readonly string RuinFile = Path.Combine(AppContext.BaseDirectory, "Samples", "ruin.nbst");

    private readonly List<IDisposable> _tickets = [];
    private readonly ManualClock _clock = new();
    private readonly CompiledModule[] _content;
    private readonly (string Id, Type Type, Func<IModule> Create)[] _modules;
    private readonly GenerationSeed _seed;
    private readonly Action<ModuleContext>? _initialize;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "nobara-heightmap-tests", Guid.NewGuid().ToString("N"));

    /// <summary>Loads the engine, without some of the modules when the test says so, and, on a server, starts the session.</summary>
    public HeightmapWorld(ulong seed = 20260101, int? workers = null, Side side = Side.Server, Action<ModuleContext>? initialize = null, string[]? without = null, params CompiledModule[] content)
    {
        _modules = [.. RealModules.Where(m => without?.Contains(m.Id) != true)];
        _seed = new GenerationSeed(seed);
        _initialize = initialize;
        _content = content.Length > 0 ? content : [Worlds()];
        Engine = Load(side, workers);
        Engine.MainContext.Start();
        if (side == Side.Server) RunUntil(() => Context.Resolve<IWorldSessions>().State == SessionState.Active);
    }

    public Engine Engine { get; }

    public MemoryLogSink Log { get; } = new();

    public ModuleContext Context { get; private set; } = null!;

    public Grid Terrain => Context.Resolve<IVoxelWorlds>().TryGetTerrain(DimensionId.Default, out Grid? terrain) ? terrain! : throw new InvalidOperationException();

    public IChunkLoading Loading => Context.Resolve<IChunkLoading>();

    public IBlockRegistry Blocks => Context.Resolve<IBlockRegistry>();

    public DimensionGeneration Generation => Context.Resolve<IWorldGeneration>().TryGet(DimensionId.Default, out DimensionGeneration? generation) ? generation : throw new InvalidOperationException();

    /// <summary>Reads a sample, with changes, each of which must find its text.</summary>
    public static string Sample(string name, params (string Old, string New)[] changes)
    {
        string text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", name));
        foreach ((string old, string changed) in changes)
        {
            Assert.Contains(old, text, StringComparison.Ordinal);
            text = text.Replace(old, changed, StringComparison.Ordinal);
        }

        return text;
    }

    /// <summary>Compiles the module of <c>Samples/worlds.nof</c>.</summary>
    public static CompiledModule Worlds(params (string Old, string New)[] changes) => Module("example.worlds", Sample("worlds.nof", changes));

    /// <summary>Compiles the module of <c>Samples/features.nof</c>, which adds features to the biomes of the other sample.</summary>
    public static CompiledModule Features(CompiledModule worlds) => Module("example.features", Sample("features.nof"), worlds);

    /// <summary>Compiles the module of <c>Samples/ruins.nof</c>, which adds a structure to every biome of the other sample.</summary>
    public static CompiledModule Ruins(CompiledModule worlds) => Module("example.ruins", Sample("ruins.nof"), worlds);

    /// <summary>The change that takes the caves away.</summary>
    public static (string Old, string New) NoCaves => ("<Caves threshold=\"0.08\"/>", string.Empty);

    public static CompilationResult Compile(string id, string nof, params CompiledModule[] dependencies)
    {
        string root = Path.Combine(Path.GetTempPath(), "nobara-heightmap-tests", "nof-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "world.nof"), nof);
            File.Copy(RuinFile, Path.Combine(root, "ruin.nbst"));
            var compiler = new ResourceCompiler.ResourceCompiler(new ResourceCompilerOptions
            {
                ModuleId = id,
                ResourcesDirectory = root,
                Dependencies = [.. Platform, .. dependencies],
                Plugins = [new ItemPlugin(), new BlockPlugin(), new FluidPlugin(), new FluidReactionPlugin(), new WorldPlugin(), new HeightmapBiomePlugin(), new HeightmapSettingsPlugin()],
            });
            return compiler.Compile(Directory.EnumerateFiles(root, "*.nof"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    public static CompiledModule Module(string id, string nof, params CompiledModule[] dependencies)
    {
        CompilationResult result = Compile(id, nof, dependencies);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        return new CompiledModule(new F.ModuleManifest { Format = 1, Id = id, Version = "1.0.0" }, null, result.Bundle!);
    }

    public uint Block(string name) => Blocks.Get("block:example." + name).DefaultState;

    public void Tick()
    {
        _clock.Advance(TimeSpan.FromSeconds(1.0 / 30));
        Engine.MainContext.RunFrame();
    }

    public void RunUntil(Func<bool> condition)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(60), "The condition was not met in time. " + string.Join(Environment.NewLine, Log.Entries.Where(e => e.Level >= LogLevel.Warning).Take(5)));
            Tick();
            Thread.Sleep(0);
        }
    }

    public void Hold(ChunkCoordinate chunk) => _tickets.Add(Loading.AddTicket(Context, Terrain, chunk, TicketLevel.Loaded));

    public void Load(IReadOnlyCollection<ChunkCoordinate> chunks)
    {
        foreach (ChunkCoordinate chunk in chunks) Hold(chunk);
        RunUntil(() => chunks.All(c => Loading.GetStatus(Terrain, c).IsLoaded));
    }

    /// <summary>Loads every chunk of the band in a square of columns of chunks.</summary>
    public Area LoadArea(int x, int z, int size, bool reverse = false, int minY = MinY, int maxY = MaxY)
    {
        var chunks = new List<ChunkCoordinate>();
        for (int cy = minY >> 5; cy <= maxY >> 5; cy++)
        {
            for (int cz = z; cz < z + size; cz++)
            {
                for (int cx = x; cx < x + size; cx++) chunks.Add(new ChunkCoordinate(cx, cy, cz));
            }
        }

        if (reverse) chunks.Reverse();
        Load(chunks);
        return new Area(this, x * 32, minY, z * 32, size * 32, maxY - minY + 1);
    }

    public void Dispose()
    {
        Engine.Dispose();
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private Engine Load(Side side, int? workers)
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
        foreach (string id in _modules.Select(m => m.Id).Append(PlayId).Concat(_content.Select(c => c.Id)))
        {
            distribution.Modules.Add(new F.DistributionModule { Id = id, Version = "1.0.0", Hash = ByteString.CopyFrom(new byte[32]) });
        }

        return Engine.Load(new EngineOptions
        {
            Side = side,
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

    private sealed class Source(HeightmapWorld world) : IModuleSource
    {
        public ModuleImage Discover(ExpectedModule module)
        {
            if (world._modules.FirstOrDefault(m => m.Id == module.Id).Type is { } type)
            {
                using Stream stream = type.Assembly.GetManifestResourceStream("nobara/module.pb")!;
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                return new ModuleImage(module.Id, "memory:" + module.Id, copy.ToArray());
            }

            var manifest = new F.ModuleManifest { Format = 1, Id = module.Id, Version = "1.0.0", Level = F.Level.Game, Side = F.Side.Both };
            foreach (string id in world._modules.Select(m => m.Id)) manifest.Dependencies.Add(new F.Dependency { Id = id, Range = "^1.0" });
            if (module.Id == PlayId) manifest.States.Add(new F.StateDeclaration { Id = PlayState });
            return new ModuleImage(module.Id, "memory:" + module.Id, manifest.ToByteArray());
        }

        public LoadedModule Load(ModuleImage image)
        {
            if (world._modules.FirstOrDefault(m => m.Id == image.Id) is { Type: { } type, Create: { } create }) return new LoadedModule(type.Assembly, create);
            if (image.Id == PlayId) return new LoadedModule(null, () => new PlayModule(world));
            byte[] resources = world._content.Single(c => c.Id == image.Id).Resources.ToByteArray();
            return new LoadedModule(null, () => new ContentModule(), name => name switch
            {
                "nobara/resources.pb" => new MemoryStream(resources),
                "nobara/files/ruin.nbst" => File.OpenRead(RuinFile),
                _ => null,
            });
        }
    }

    private sealed class ContentModule : IModule;

    private sealed class PlayModule(HeightmapWorld world) : IModule
    {
        public void Initialize(ModuleContext context)
        {
            world.Context = context;
            world._initialize?.Invoke(context);
            context.Resolve<IStateStack>().Register(context, PlayState, () => new PlayingState(world));
        }
    }

    private sealed class PlayingState(HeightmapWorld world) : ApplicationState
    {
        public override void Enter()
        {
            if (world.Context.Side != Side.Server) return;
            IWorldGeneration generation = world.Context.Resolve<IWorldGeneration>();
            generation.SetWorldSeed(world._seed);
            generation.SetGenerator(world.Context, DimensionId.Default, world.Context.Resolve<IGeneratorRegistry>().Get(GeneratorId));
            world.Context.Resolve<IWorldSessions>().Start();
        }
    }
}

/// <summary>The blocks of a square of columns of chunks, copied once.</summary>
internal sealed class Area
{
    private readonly uint[] _states;
    private readonly FluidCell[] _cells;
    private readonly FluidCell[] _copy = new FluidCell[Chunk.Volume];

    public Area(HeightmapWorld world, int x, int y, int z, int size, int height)
    {
        (World, X, Y, Z, Size, Height) = (world, x, y, z, size, height);
        _states = new uint[size * size * height];
        _cells = new FluidCell[_states.Length];
        for (int cy = y >> 5; cy <= (y + height - 1) >> 5; cy++)
        {
            for (int cz = 0; cz < size >> 5; cz++)
            {
                for (int cx = 0; cx < size >> 5; cx++) Copy(new ChunkCoordinate((x >> 5) + cx, cy, (z >> 5) + cz));
            }
        }
    }

    public HeightmapWorld World { get; }

    public int X { get; }

    public int Y { get; }

    public int Z { get; }

    public int Size { get; }

    public int Height { get; }

    /// <summary>Gets a block by its offset from the lowest corner.</summary>
    public uint this[int x, int y, int z] => _states[x + (Size * (z + (Size * y)))];

    /// <summary>Gets the fluid of a cell by its offset from the lowest corner.</summary>
    public FluidCell Fluid(int x, int y, int z) => _cells[x + (Size * (z + (Size * y)))];

    /// <summary>Gets the offset of the highest block of a column, or -1.</summary>
    public int Top(int x, int z)
    {
        int y = Height - 1;
        while (y >= 0 && this[x, y, z] == 0) y--;
        return y;
    }

    /// <summary>Gets the biome at the surface of a column.</summary>
    public string Biome(int x, int z)
    {
        BiomeSampler sampler = World.Generation.Biomes!;
        return sampler.Generator.Biomes[sampler.Select(new BlockCoordinate(X + x, 0, Z + z))].Biome.ObjectId;
    }

    private void Copy(ChunkCoordinate coordinate)
    {
        Assert.True(World.Terrain.Storage.TryGetChunk(coordinate, out Chunk? chunk));
        BlockCoordinate origin = VoxelCoordinates.ToBlock(coordinate, default);
        if (!World.Context.TryResolve(out IFluidLayer? layer) || !layer.Copy(chunk!, _copy)) Array.Clear(_copy);
        for (int i = 0; i < Chunk.Volume; i++)
        {
            int y = origin.Y + (i >> 10) - Y;
            if (y < 0 || y >= Height) continue;
            int index = origin.X - X + (i & 31) + (Size * (origin.Z - Z + ((i >> 5) & 31) + (Size * y)));
            (_states[index], _cells[index]) = (chunk!.GetState(i), _copy[i]);
        }
    }

    /// <summary>Gets the SHA-256 of the identifiers of the blocks and of the fluids, with what the cells hold; the order of the registries does not change it.</summary>
    public string Fingerprint()
    {
        var names = new Dictionary<uint, int>();
        foreach (uint state in _states.Distinct())
        {
            names[state] = Hash(World.Blocks.TypeOf(state).ObjectId);
        }

        var fluids = new Dictionary<int, int> { [0] = 0 };
        foreach (FluidCell cell in _cells.DistinctBy(c => c.FluidIndex).Where(c => !c.IsEmpty))
        {
            fluids[cell.FluidIndex] = Hash(World.Context.Resolve<IFluidRegistry>().Get(cell)!.ObjectId);
        }

        // Without any fluid, the fingerprint is that of the blocks alone.
        int[] hashed = [.. _states.Select(s => names[s]), .. (fluids.Count > 1 ? _cells : []).Select(c => c.IsEmpty ? 0 : HashCell(fluids[c.FluidIndex], c))];
        return Convert.ToHexStringLower(SHA256.HashData(MemoryMarshal.AsBytes(hashed.AsSpan())));

        static int Hash(string id) => BitConverter.ToInt32(SHA256.HashData(Encoding.UTF8.GetBytes(id)));
        static int HashCell(int fluid, FluidCell cell) => fluid ^ (cell.Amount | (cell.IsSource ? 256 : 0) | (cell.IsReservoir ? 512 : 0));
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
