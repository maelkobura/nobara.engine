// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;
using Nobara.Core;
using Nobara.Save.Tests.Support;

namespace Nobara.Save.Disk.Tests;

/// <summary>The module nSave.Disk in an engine: the backend it registers and where it keeps worlds.</summary>
public sealed class ModuleTests : IDisposable
{
    private readonly SaveHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void RegistersTheDiskBackendWhichKeepsWorldsInTheWorldsFolder()
    {
        _harness.Modules.Add((DiskModule.ModuleId, typeof(DiskModule)));
        using Engine engine = _harness.Start();

        IStorageBackend backend = _harness.Context.Resolve<IStorageBackends>().Active;
        Assert.Equal("disk", backend.Name);
        StorageGroup region = StorageGroup.Indexed("dimensions/overworld/terrain/0.-1.2", 512);
        using (IStorageWorld world = backend.CreateWorld("My World"))
        {
            using IStorageBatch batch = world.OpenBatch();
            batch.Write(StorageKey.Named(StorageGroup.Named("world"), "meta"), [1, 2, 3]);
            batch.Write(StorageKey.Indexed(region, 5), [4]);
            batch.Commit();
            Assert.Equal(StorageReadStatus.Found, world.Read(StorageKey.Indexed(region, 5), new ArrayBufferWriter<byte>()).Status);
        }

        string folder = Path.Combine(_harness.Context.Paths.Worlds, "My World");
        Assert.True(File.Exists(Path.Combine(folder, "world.nbw")));
        Assert.True(File.Exists(Path.Combine(folder, "dimensions", "overworld", "terrain", "0.-1.2.nbr")));
    }
}
