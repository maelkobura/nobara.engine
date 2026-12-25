// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Voxel;
using Nobara.World.Tests.Support;

namespace Nobara.World.Tests;

/// <summary>Runs alone: it counts what every thread of the process allocates.</summary>
[CollectionDefinition(nameof(GenerationMemoryTests), DisableParallelization = true)]
public sealed class GenerationMemoryCollection;

/// <summary>What the generation of a chunk allocates once the pools are full.</summary>
[Collection(nameof(GenerationMemoryTests))]
public sealed class GenerationMemoryTests
{
    /// <summary>
    /// Half of the blocks of one chunk. Without the pools, a chunk allocates 1 MiB,
    /// with those around it that it needs; with them, only what each tick of the
    /// whole server allocates is left.
    /// </summary>
    private const long Limit = 64 * 1024;

    [Fact]
    public void TheMemoryOfTheChunksIsUsedAgain()
    {
        using var world = new GeneratedWorld();
        long least = long.MaxValue;

        // The first rounds fill the pools.
        for (int round = 0; round < 10 && least > Limit; round++)
        {
            ChunkCoordinate[] area = GeneratedWorld.Box(3, -2, 2, round * 20);
            long before = GC.GetTotalAllocatedBytes(precise: true);
            foreach (ChunkCoordinate chunk in area) world.Hold(chunk);
            world.RunUntil(() =>
            {
                // On a slow machine, ticks without a pause would count more than the chunks.
                Thread.Sleep(1);
                return world.Loading.PendingChunks == 0;
            });
            least = Math.Min(least, (GC.GetTotalAllocatedBytes(precise: true) - before) / area.Length);
            world.LetGo();
            world.Tick(2);
        }

        Assert.InRange(least, 0, Limit);
    }
}
