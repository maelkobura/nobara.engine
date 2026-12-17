// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;
using Nobara.Core;
using Nobara.Core.Loading;
using Nobara.Core.Logging;
using F = Nobara.Formats;

namespace Nobara.Save.Tests.Support;

/// <summary>
/// Starts an engine with nSave, a test module that registers
/// <see cref="Backends"/>, and the real modules of <see cref="Modules"/>, such
/// as a backend extension, in a temporary folder.
/// </summary>
public sealed class SaveHarness : IDisposable
{
    /// <summary>The identifier of the test module, which registers <see cref="Backends"/> and holds the probe.</summary>
    public const string TestModuleId = "example.save";

    private readonly List<F.SettingValue> _settings = [];

    /// <summary>Initializes a new instance of the <see cref="SaveHarness"/> class.</summary>
    public SaveHarness()
    {
        Root = Path.Combine(Path.GetTempPath(), "nobara-save-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    /// <summary>Gets the root of the engine paths.</summary>
    public string Root { get; }

    /// <summary>Gets the journal.</summary>
    public MemoryLogSink Log { get; } = new();

    /// <summary>Gets the backends that the test module registers, in order.</summary>
    public List<IStorageBackend> Backends { get; } = [];

    /// <summary>Gets the real modules to load besides nSave, by identifier and module type.</summary>
    public List<(string Id, Type Module)> Modules { get; } = [];

    /// <summary>Gets the context of the test module once the engine is loaded.</summary>
    public ModuleContext Context { get; private set; } = null!;

    /// <summary>Sets a distribution value of a configuration key.</summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    /// <returns>The harness.</returns>
    public SaveHarness Setting(string key, string value)
    {
        _settings.Add(new F.SettingValue { Key = key, Operation = F.SettingValue.Types.Operation.Set, Value = value });
        return this;
    }

    /// <summary>Loads and starts a server engine.</summary>
    /// <returns>The engine.</returns>
    public Engine Start()
    {
        var distribution = new F.DistributionManifest
        {
            Format = 1,
            Id = "example",
            Name = "Example",
            Version = "0.1.0",
            ErrorPolicy = new F.ErrorPolicy { DefaultPolicy = F.Policy.Stop },
        };
        distribution.Settings.AddRange(_settings);
        foreach (string id in new[] { SaveModule.ModuleId }.Concat(Modules.Select(m => m.Id)).Append(TestModuleId))
        {
            distribution.Modules.Add(new F.DistributionModule { Id = id, Version = "1.0.0", Hash = ByteString.CopyFrom(new byte[32]) });
        }

        Engine engine = Engine.Load(new EngineOptions
        {
            Side = Side.Server,
            DistributionManifest = distribution.ToByteArray(),
            ModuleSource = new Source(this),
            Paths = EnginePaths.At(Root),
            FramePacing = FramePacing.Free,
            LogToConsole = false,
            LogToFile = false,
            LogSinks = [Log],
            MinimumLogLevel = LogLevel.Debug,
        });
        try
        {
            engine.MainContext.Start();
        }
        catch
        {
            engine.Dispose();
            throw;
        }

        return engine;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A file still open; the temporary folder is left behind.
        }
    }

    private static byte[] Embedded(Type module)
    {
        using Stream stream = module.Assembly.GetManifestResourceStream(AssemblyModuleSource.ManifestResource)!;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static byte[] TestManifest()
    {
        var manifest = new F.ModuleManifest { Format = 1, Id = TestModuleId, Version = "1.0.0", Level = F.Level.Platform, Side = F.Side.Server, BackendOf = SaveModule.ModuleId };
        manifest.Dependencies.Add(new F.Dependency { Id = SaveModule.ModuleId, Range = "^1.0" });
        return manifest.ToByteArray();
    }

    private sealed class Source(SaveHarness harness) : IModuleSource
    {
        public ModuleImage Discover(ExpectedModule module)
        {
            Type? real = module.Id == SaveModule.ModuleId ? typeof(SaveModule) : harness.Modules.FirstOrDefault(m => m.Id == module.Id).Module;
            byte[] manifest = real is null ? TestManifest() : Embedded(real);
            return new ModuleImage(module.Id, "memory:" + module.Id, manifest);
        }

        public LoadedModule Load(ModuleImage image)
        {
            Type? real = image.Id == SaveModule.ModuleId ? typeof(SaveModule) : harness.Modules.FirstOrDefault(m => m.Id == image.Id).Module;
            return real is null
                ? new LoadedModule(typeof(SaveHarness).Assembly, () => new TestModule(harness))
                : new LoadedModule(real.Assembly, () => (IModule)Activator.CreateInstance(real)!);
        }
    }

    private sealed class TestModule(SaveHarness harness) : IModule
    {
        public void Register(ModuleContext context) => harness.Context = context;

        public void Initialize(ModuleContext context)
        {
            foreach (IStorageBackend backend in harness.Backends)
            {
                context.Resolve<IStorageBackends>().Register(context, backend);
            }
        }
    }
}

/// <summary>A journal sink that keeps its entries in memory.</summary>
public sealed class MemoryLogSink : ILogSink
{
    private readonly List<LogEntry> _entries = [];

    /// <summary>Gets the entries written so far.</summary>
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

    /// <inheritdoc/>
    public void Write(in LogEntry entry)
    {
        lock (_entries)
        {
            _entries.Add(entry);
        }
    }

    /// <inheritdoc/>
    public void Flush()
    {
    }
}
