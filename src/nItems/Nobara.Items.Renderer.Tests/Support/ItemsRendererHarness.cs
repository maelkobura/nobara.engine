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
using Nobara.Core.Logging;
using Nobara.Debug;
using Nobara.Entity;
using Nobara.Frames;
using Nobara.Frames.SDL2;
using Nobara.Game;
using Nobara.Graphics;
using Nobara.Graphics.OpenGL;
using Nobara.Input;
using Nobara.Items;
using Nobara.Items.Build;
using Nobara.Renderer;
using Nobara.Renderer.Build;
using Nobara.ResourceCompiler;
using Nobara.ResourceCompiler.Nof;
using Nobara.Ungp;
using Nobara.Voxel;
using Nobara.Voxel.Renderer;
using F = Nobara.Formats;

namespace Nobara.Items.Renderer.Tests.Support;

/// <summary>
/// A client engine with nItems.Renderer, what it depends on, the pipeline
/// UNGP, and a test game: items of each look, blocks, textures, and a mesh.
/// It runs on fake window and graphics backends, or on OpenGL.
/// </summary>
internal sealed class ItemsRendererHarness(bool gpu = false) : IDisposable
{
    public const string Game = "example.pack";

    private const string PlayState = "state:example.pack.play";

    /// <summary>The items and the blocks of the test game, in the namespace <c>Example/Pack</c>.</summary>
    public const string StandardContent = """
        <Item><Name>Apple</Name><Content><Visual><Sprite>texture://Example/Pack/Apple</Sprite></Visual></Content></Item>
        <Item><Name>Hammer</Name><Content><Visual><Model>mesh:example.pack.hammer</Model></Visual></Content></Item>
        <Item>
          <Name>SketchedStone</Name>
          <Content>
            <Visual><Sprite>texture://Example/Pack/Apple</Sprite></Visual>
            <Component ref="nobara.blocks.placeable"><Block>block:example.pack.stone</Block></Component>
          </Content>
        </Item>
        <Item>
          <Name>ModeledStone</Name>
          <Content>
            <Visual><Model>mesh:example.pack.hammer</Model></Visual>
            <Component ref="nobara.blocks.placeable"><Block>block:example.pack.stone</Block></Component>
          </Content>
        </Item>
        <Item><Name>Idea</Name><Content/></Item>
        <Item><Name>Ghost</Name><Content><Visual><Sprite>texture://Example/Pack/Empty</Sprite></Visual></Content></Item>
        <Block><Name>Stone</Name><Content><Shape>shape:nobara.cube</Shape><CreateItem/></Content><Properties><RenderTexture>texture://Example/Pack/Stone</RenderTexture></Properties></Block>
        <Block>
          <Name>Grass</Name>
          <Content><Shape>shape:nobara.cube</Shape><CreateItem/></Content>
          <Properties>
            <RenderTexture>texture://Example/Pack/Dirt</RenderTexture>
            <RenderTextureTop>texture://Example/Pack/White</RenderTextureTop>
            <RenderTint>#7CBD6B</RenderTint>
          </Properties>
        </Block>
        <Block>
          <Name>Furnace</Name>
          <Content><Shape>shape:nobara.cube</Shape><Orientations>horizontal</Orientations><CreateItem/></Content>
          <Properties>
            <RenderTexture>texture://Example/Pack/Stone</RenderTexture>
            <RenderTextureNorth>texture://Example/Pack/Apple</RenderTextureNorth>
          </Properties>
        </Block>
        <Block><Name>Glass</Name><Content><Shape>shape:nobara.cube</Shape><Opacity>translucent</Opacity><CreateItem/></Content><Properties><RenderTexture>texture://Example/Pack/Glass</RenderTexture></Properties></Block>
        <Block><Name>Leaves</Name><Content><Shape>shape:nobara.cube</Shape><Opacity>cutout</Opacity><CreateItem/></Content><Properties><RenderTexture>texture://Example/Pack/Leaves</RenderTexture></Properties></Block>
        """;

    private readonly List<string> _folders = [];

    /// <summary>Gets the values that the distribution gives to configuration keys.</summary>
    public Dictionary<string, string> Settings { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets or sets the items and the blocks of the test game.</summary>
    public string Content { get; set; } = StandardContent;

    /// <summary>Gets the images of the textures of the test game, by the name of their file; a test may change them before a reload.</summary>
    public Dictionary<string, byte[]> Images { get; } = new(StringComparer.Ordinal)
    {
        ["apple"] = Png.Image(8, 8, Apple),
        ["empty"] = Png.Solid(8, 8, 255, 255, 255, 20),
        ["stone"] = Png.Image(16, 16, (x, y) => ((x / 4) + (y / 4)) % 2 == 0 ? ((byte)140, (byte)140, (byte)140, (byte)255) : ((byte)100, (byte)100, (byte)110, (byte)255)),
        ["dirt"] = Png.Solid(16, 16, 200, 140, 90, 255),
        ["white"] = Png.Solid(16, 16, 255, 255, 255, 255),
        ["glass"] = Png.Image(16, 16, (x, y) => x is 0 or 15 || y is 0 or 15 ? ((byte)220, (byte)240, (byte)255, (byte)255) : ((byte)150, (byte)200, (byte)255, (byte)90)),
        ["leaves"] = Png.Image(16, 16, (x, y) => ((x / 2) + (y / 2)) % 2 == 0 ? ((byte)40, (byte)160, (byte)40, (byte)255) : ((byte)0, (byte)0, (byte)0, (byte)0)),
        ["metal"] = Png.Image(16, 16, (_, y) => y < 8 ? ((byte)190, (byte)190, (byte)210, (byte)255) : ((byte)120, (byte)70, (byte)30, (byte)255)),
    };

    /// <summary>Gets or sets the mesh of the hammer.</summary>
    public byte[] Hammer { get; set; } = Glb.Box(new Vector3(-0.2f, 0, -0.1f), new Vector3(0.2f, 1.2f, 0.1f));

    /// <summary>Gets or sets whether nVoxel.Renderer is in the distribution.</summary>
    public bool WithVoxelRenderer { get; set; } = true;

    /// <summary>Gets or sets whether nDebug is in the distribution.</summary>
    public bool WithDebug { get; set; }

    public bool DevelopmentMode { get; set; } = true;

    /// <summary>Gets or sets what the engine does when the test game fails.</summary>
    public F.Policy Policy { get; set; } = F.Policy.Stop;

    /// <summary>Gets or sets the color of the material of the hammer.</summary>
    public string HammerColor { get; set; } = "1 0.9 0.8 1";

    public MemoryLogSink Log { get; } = new();

    public FakeGraphicsBackend Backend { get; } = new("fake");

    public FakeWindowBackend Windows { get; } = new();

    public ManualClock Clock { get; } = new();

    public PackProbe Probe { get; private set; } = null!;

    public ItemsRendererModule Module { get; private set; } = null!;

    public Engine Engine { get; private set; } = null!;

    public ModuleContext Context => Probe.Context;

    public IItemVisuals Visuals => Context.Resolve<IItemVisuals>();

    public IRenderer Render => Context.Resolve<IRenderer>();

    public IRenderResources Resources => Context.Resolve<IRenderResources>();

    public GraphicsDevice Device => Context.Resolve<IGraphicsSystem>().Device;

    public IEnumerable<string> Warnings => Log.Entries.Where(e => e.Level >= LogLevel.Warning).Select(e => e.Message);

    /// <summary>The image of the apple: a red ring with a hole, a green corner texel, and one texel at half its alpha.</summary>
    public static (byte R, byte G, byte B, byte A) Apple(int x, int y) => (x, y) switch
    {
        (0, 0) => (0, 200, 0, 255),
        (7, 7) => (255, 255, 0, 100),
        (3 or 4, 3 or 4) => (0, 0, 0, 0),
        ( >= 1 and <= 6, >= 1 and <= 6) => (220, 30, 30, 255),
        _ => (0, 0, 0, 0),
    };

    public ItemType Item(string name) => Context.Resolve<IItemRegistry>().Get("item:example.pack." + name);

    public ItemsRendererHarness Start()
    {
        (byte[] bundle, Dictionary<string, ReadOnlyMemory<byte>> files) = Compile();
        var distribution = new F.DistributionManifest
        {
            Format = 1,
            Id = "example",
            Name = "Example",
            Version = "0.1.0",
            ErrorPolicy = new F.ErrorPolicy { DefaultPolicy = Policy },
            Loop = Loop(),
            States = new F.InitialStates { Client = PlayState },
        };
        foreach ((string key, string value) in Settings)
        {
            distribution.Settings.Add(new F.SettingValue { Key = key, Operation = F.SettingValue.Types.Operation.Set, Value = value });
        }

        if (gpu)
        {
            distribution.Settings.Add(new F.SettingValue { Key = GraphicsSettings.VSync, Operation = F.SettingValue.Types.Operation.Default, Value = "off" });
        }

        foreach (string id in ModuleIds())
        {
            distribution.Modules.Add(new F.DistributionModule { Id = id, Version = "1.0.0", Hash = ByteString.CopyFrom(new byte[32]) });
        }

        Engine = Engine.Load(new EngineOptions
        {
            Side = Side.Client,
            DistributionManifest = distribution.ToByteArray(),
            ModuleSource = new Source(this, bundle, files),
            Paths = EnginePaths.At(Folder("data")),
            TimeProvider = Clock,
            FramePacing = FramePacing.Free,
            DevelopmentMode = DevelopmentMode,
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

    /// <summary>Compiles the test game again, and hands it to the engine as the watcher of a development build does; the next frame applies it.</summary>
    public void Reload()
    {
        (byte[] bundle, Dictionary<string, ReadOnlyMemory<byte>> files) = Compile();
        Engine.ReloadResources(Game, bundle, files);
        Frame();
    }

    public void Frame(int count = 1)
    {
        for (int i = 0; i < count; i++)
        {
            Clock.Advance(TimeSpan.FromSeconds(1.0 / 30));
            Engine.MainContext.RunFrame();
        }
    }

    /// <summary>Asks for the icon of an item, and runs frames until it is ready.</summary>
    public ItemIcon ReadyIcon(string name)
    {
        ItemIcon icon = Visuals.GetIcon(Item(name));
        for (int i = 0; i < 100 && !icon.IsReady; i++)
        {
            Frame();
        }

        Assert.True(icon.IsReady);
        return icon;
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

    private string WindowId => gpu ? "nobara.frames.sdl2" : "example.window";

    private string GraphicsId => gpu ? "nobara.graphics.opengl" : "example.graphics";

    private IEnumerable<string> ModuleIds() =>
    [
        "nobara.game", "nobara.context", "nobara.entity", "nobara.items", "nobara.blocks", "nobara.voxel",
        "nobara.frames", WindowId, "nobara.graphics", GraphicsId, RendererModule.ModuleId, UngpModule.ModuleId,
        .. WithVoxelRenderer ? [VoxelRendererModule.ModuleId] : Array.Empty<string>(),
        .. WithDebug ? [InputModule.ModuleId, DebugModule.ModuleId] : Array.Empty<string>(),
        ItemsRendererModule.ModuleId, Game,
    ];

    private static F.Loop Loop()
    {
        var loop = new F.Loop { TickRate = 30 };
        loop.Phases.Add(new F.Phase { Name = "Input" });
        loop.Phases.Add(new F.Phase { Name = "Simulation", Fixed = true });
        loop.Phases.Add(new F.Phase { Name = "PostSimulation" });
        loop.Phases.Add(new F.Phase { Name = "Render" });
        return loop;
    }

    private (byte[] Bundle, Dictionary<string, ReadOnlyMemory<byte>> Files) Compile()
    {
        string resources = Folder("resources");
        Directory.CreateDirectory(Path.Combine(resources, "Textures"));
        Directory.CreateDirectory(Path.Combine(resources, "Meshes"));
        File.WriteAllBytes(Path.Combine(resources, "Meshes", "hammer.glb"), Hammer);
        foreach ((string name, byte[] image) in Images)
        {
            File.WriteAllBytes(Path.Combine(resources, "Textures", name + ".png"), image);
        }

        string textures = string.Join('\n', Images.Keys.Select(name =>
            $"<Texture><Name>{char.ToUpperInvariant(name[0])}{name[1..]}</Name><Content><File>Textures/{name}.png</File></Content></Texture>"));
        File.WriteAllText(Path.Combine(resources, "pack.nof"), $"""
            <Nobara version="1.0.0" namespace="Example/Pack">
              {textures}
              <Material>
                <Name>Hammer</Name>
                <Content>
                  <Shader>shader:nobara.ungp.standard</Shader>
                  <Texture name="Albedo" texture="texture:example.pack.metal" />
                  <Parameter name="Color" value="{HammerColor}" />
                </Content>
              </Material>
              <Mesh><Name>Hammer</Name><Content><File>Meshes/hammer.glb</File><Material slot="default" material="material:example.pack.hammer" /></Content></Mesh>
              {Content}
            </Nobara>
            """);
        var compiler = new ResourceCompiler.ResourceCompiler(new ResourceCompilerOptions
        {
            ModuleId = Game,
            ResourcesDirectory = resources,
            Dependencies =
            [
                CompiledModule.FromAssembly(typeof(ItemsModule).Assembly.Location)!,
                CompiledModule.FromAssembly(typeof(BlocksModule).Assembly.Location)!,
                CompiledModule.FromAssembly(typeof(RendererModule).Assembly.Location)!,
                CompiledModule.FromAssembly(typeof(UngpModule).Assembly.Location)!,
            ],
            Plugins = [new ItemPlugin(), new BlockPlugin(), new RendererPlugin()],
        });
        CompilationResult result = compiler.Compile(Directory.EnumerateFiles(resources, "*.nof"));
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        return (result.Bundle!.ToByteArray(), result.Files.ToDictionary(f => f.Path, f => (ReadOnlyMemory<byte>)(f.Content?.ToArray() ?? File.ReadAllBytes(f.SourcePath)), StringComparer.Ordinal));
    }

    private string Folder(string name)
    {
        string folder = Path.Combine(Path.GetTempPath(), "nobara-items-renderer-tests", Guid.NewGuid().ToString("N"), name);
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

    private static byte[] BackendManifest(string id, string of)
    {
        var manifest = new F.ModuleManifest { Format = 1, Id = id, Version = "1.0.0", Level = F.Level.Platform, Side = F.Side.Client, BackendOf = of };
        manifest.Dependencies.Add(new F.Dependency { Id = of, Range = "^1.0" });
        if (of == "nobara.graphics")
        {
            manifest.Dependencies.Add(new F.Dependency { Id = "nobara.frames", Range = "^1.0" });
        }

        return manifest.ToByteArray();
    }

    private byte[] GameManifest()
    {
        var manifest = new F.ModuleManifest { Format = 1, Id = Game, Version = "1.0.0", Level = F.Level.Game, Side = F.Side.Client };
        string[] debug = WithDebug ? [DebugModule.ModuleId] : [];
        foreach (string dependency in (string[])["nobara.game", "nobara.context", "nobara.items", "nobara.blocks", "nobara.graphics", RendererModule.ModuleId, UngpModule.ModuleId, ItemsRendererModule.ModuleId, .. debug])
        {
            manifest.Dependencies.Add(new F.Dependency { Id = dependency, Range = "^1.0" });
        }

        manifest.States.Add(new F.StateDeclaration { Id = PlayState });
        return manifest.ToByteArray();
    }

    /// <summary>The real modules, by identifier.</summary>
    private static readonly Dictionary<string, (Type Type, Func<IModule> Create)> s_modules = new()
    {
        ["nobara.game"] = (typeof(GameModule), () => new GameModule()),
        ["nobara.context"] = (typeof(ContextModule), () => new ContextModule()),
        ["nobara.entity"] = (typeof(EntityModule), () => new EntityModule()),
        ["nobara.items"] = (typeof(ItemsModule), () => new ItemsModule()),
        ["nobara.blocks"] = (typeof(BlocksModule), () => new BlocksModule()),
        ["nobara.voxel"] = (typeof(VoxelModule), () => new VoxelModule()),
        ["nobara.frames"] = (typeof(FramesModule), () => new FramesModule()),
        ["nobara.frames.sdl2"] = (typeof(Sdl2Module), () => new Sdl2Module()),
        ["nobara.graphics"] = (typeof(GraphicsModule), () => new GraphicsModule()),
        ["nobara.graphics.opengl"] = (typeof(OpenGLModule), () => new OpenGLModule()),
        [RendererModule.ModuleId] = (typeof(RendererModule), () => new RendererModule()),
        [UngpModule.ModuleId] = (typeof(UngpModule), () => new UngpModule()),
        [VoxelRendererModule.ModuleId] = (typeof(VoxelRendererModule), () => new VoxelRendererModule()),
        [InputModule.ModuleId] = (typeof(InputModule), () => new InputModule()),
        [DebugModule.ModuleId] = (typeof(DebugModule), () => new DebugModule()),
        [ItemsRendererModule.ModuleId] = (typeof(ItemsRendererModule), () => new ItemsRendererModule()),
    };

    private sealed class Source(ItemsRendererHarness harness, byte[] bundle, Dictionary<string, ReadOnlyMemory<byte>> files) : IModuleSource
    {
        public ModuleImage Discover(ExpectedModule module) => new(module.Id, "memory:" + module.Id, module.Id switch
        {
            "example.window" => BackendManifest("example.window", "nobara.frames"),
            "example.graphics" => BackendManifest("example.graphics", "nobara.graphics"),
            Game => harness.GameManifest(),
            _ => Embedded(s_modules[module.Id].Type),
        });

        public LoadedModule Load(ModuleImage image) => image.Id switch
        {
            "example.window" => new LoadedModule(null, () => new WindowBackendModule(harness.Windows)),
            "example.graphics" => new LoadedModule(null, () => new GraphicsBackendModule(harness.Backend)),
            Game => new LoadedModule(null, () => harness.Probe = new PackProbe(), Open),
            ItemsRendererModule.ModuleId => new LoadedModule(typeof(ItemsRendererModule).Assembly, () => harness.Module = new ItemsRendererModule()),
            _ => new LoadedModule(s_modules[image.Id].Type.Assembly, s_modules[image.Id].Create),
        };

        private Stream? Open(string name)
        {
            if (name == "nobara/resources.pb")
            {
                return new MemoryStream(bundle, writable: false);
            }

            const string Prefix = "nobara/files/";
            return name.StartsWith(Prefix, StringComparison.Ordinal) && files.TryGetValue(name[Prefix.Length..], out ReadOnlyMemory<byte> file) ? new MemoryStream(file.ToArray(), writable: false) : null;
        }
    }

    private sealed class WindowBackendModule(FakeWindowBackend backend) : IModule
    {
        public void Initialize(ModuleContext context) => context.Resolve<IWindowBackends>().Register(context, backend);
    }

    private sealed class GraphicsBackendModule(FakeGraphicsBackend backend) : IModule
    {
        public void Initialize(ModuleContext context) => context.Resolve<IGraphicsBackends>().Register(context, backend);
    }
}

/// <summary>The test game: it gives its context, and stays in an empty state.</summary>
internal sealed class PackProbe : IModule
{
    public ModuleContext Context { get; private set; } = null!;

    public void Register(ModuleContext context) => Context = context;

    public void Initialize(ModuleContext context) => context.Resolve<IStateStack>().Register(context, "state:example.pack.play", () => new PlayState());

    private sealed class PlayState : ApplicationState
    {
    }
}

internal sealed class ManualClock : TimeProvider
{
    private long _ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => _ticks;

    public void Advance(TimeSpan by) => _ticks += by.Ticks;
}
