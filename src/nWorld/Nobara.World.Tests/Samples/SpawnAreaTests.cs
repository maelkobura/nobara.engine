// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Save.Tests.Support;
using Nobara.Voxel;
using Nobara.World.Tests.Support;

namespace Nobara.World.Tests.Samples;

public sealed class SpawnAreaTests
{
    [Fact]
    public async Task TheAreaIsGeneratedAndReported()
    {
        using var world = new GeneratedWorld(w => (w.Harness.Backend, w.World) = (new MemoryStorageBackend(), "Alpha"));
        using Pregeneration area = SpawnArea.Start(world.Context);
        world.RunUntil(() => area.HasEnded);
        SpawnArea.Report(world.Context, area);
        Assert.Contains(world.Harness.Log.Entries, e => e.Message.StartsWith($"Completed: 100 %, {area.Total} chunks generated", StringComparison.Ordinal));

        Task check = SpawnArea.CheckAsync(world.Context, new ChunkCoordinate(1, 0, 1));
        world.RunUntil(() => check.IsCompleted);
        await check;
        Assert.DoesNotContain(world.Harness.Log.Entries, e => e.Message.Contains("differs", StringComparison.Ordinal));
    }
}
