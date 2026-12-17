// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Save.Tests.Support;

namespace Nobara.Save.Tests;

/// <summary>The module nSave: the registry of backends, the choice of the backend, and the compression level.</summary>
public sealed class ModuleTests : IDisposable
{
    private readonly SaveHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void TakesTheFirstBackendRegisteredByDefault()
    {
        _harness.Backends.Add(new MemoryStorageBackend());
        _harness.Backends.Add(new NamedBackend("other"));
        using Engine engine = _harness.Start();

        IStorageBackends backends = _harness.Context.Resolve<IStorageBackends>();
        Assert.Equal("memory", backends.Active.Name);
        Assert.Equal(["memory", "other"], backends.Registered.Select(b => b.Name));
        Assert.Contains(_harness.Log.Entries, e => e.Level == LogLevel.Information && e.Message.Contains("backend 'memory'"));
    }

    [Fact]
    public void TakesTheBackendTheKeyNamesWithoutCase()
    {
        _harness.Backends.Add(new MemoryStorageBackend());
        _harness.Backends.Add(new NamedBackend("other"));
        _harness.Setting(SaveSettings.Backend, "OTHER");
        using Engine engine = _harness.Start();

        Assert.Equal("other", _harness.Context.Resolve<IStorageBackends>().Active.Name);
    }

    [Fact]
    public void FallsBackToTheFirstBackendWithAWarningForAnUnknownName()
    {
        _harness.Backends.Add(new MemoryStorageBackend());
        _harness.Setting(SaveSettings.Backend, "cloud");
        using Engine engine = _harness.Start();

        Assert.Equal("memory", _harness.Context.Resolve<IStorageBackends>().Active.Name);
        Assert.Contains(_harness.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("'cloud'"));
    }

    [Fact]
    public void RefusesTwoBackendsOfTheSameName()
    {
        _harness.Backends.Add(new MemoryStorageBackend());
        _harness.Backends.Add(new NamedBackend("MEMORY"));

        EngineStopException stop = Assert.Throws<EngineStopException>(() => _harness.Start());

        Assert.Contains("both register a storage backend named 'MEMORY'", stop.ToString());
    }

    [Fact]
    public void RefusesToStartWithoutBackend()
    {
        EngineStopException stop = Assert.Throws<EngineStopException>(() => _harness.Start());

        Assert.Contains("No storage backend is registered", stop.ToString());
    }

    [Fact]
    public void PublishesTheCompressionAtTheLevelOfTheDistribution()
    {
        _harness.Backends.Add(new MemoryStorageBackend());
        _harness.Setting(SaveSettings.CompressionLevel, "7");
        using Engine engine = _harness.Start();

        Assert.Equal(7, _harness.Context.Resolve<SaveCompression>().Level);
    }

    private sealed class NamedBackend(string name) : IStorageBackend
    {
        public string Name => name;

        public IReadOnlyList<string> ListWorlds() => [];

        public bool WorldExists(string name) => false;

        public IStorageWorld CreateWorld(string name) => throw new NotSupportedException();

        public IStorageWorld OpenWorld(string name) => throw new NotSupportedException();

        public void DeleteWorld(string name) => throw new NotSupportedException();
    }
}
