// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Heightmap.Tests.Support;
using Nobara.World;

namespace Nobara.Heightmap.Tests;

/// <summary>The tunnels, compared with the same world without them.</summary>
public sealed class CaveTests
{
    private const string Caves = "<Caves threshold=\"0.08\"/>";
    private const int Size = 6;

    [Fact]
    public void ATunnelGoesOnThroughTheChunks()
    {
        using var world = new HeightmapWorld();
        using var solid = new HeightmapWorld(content: HeightmapWorld.Worlds(HeightmapWorld.NoCaves));
        bool[] carved = Carved(world.LoadArea(-3, -3, Size), solid.LoadArea(-3, -3, Size), out Area area);

        // The largest cave, in blocks and in chunks.
        var seen = new bool[carved.Length];
        int blocks = 0;
        int chunks = 0;
        for (int start = 0; start < carved.Length; start++)
        {
            if (!carved[start] || seen[start]) continue;
            (int count, int crossed) = Follow(carved, seen, start, area);
            if (count <= blocks) continue;
            (blocks, chunks) = (count, crossed);
        }

        int total = carved.Count(c => c);
        Assert.InRange(total, carved.Length / 500, carved.Length / 10);
        Assert.True(chunks >= 20, $"The largest cave, {blocks} blocks of {total}, crosses {chunks} chunks.");
    }

    [Fact]
    public void TheLimitsOfTheCavesHold()
    {
        using var world = new HeightmapWorld(content: HeightmapWorld.Worlds((Caves, "<Caves threshold=\"0.3\" min=\"-20\" max=\"16\" cover=\"6\"/>")));
        using var solid = new HeightmapWorld(content: HeightmapWorld.Worlds(HeightmapWorld.NoCaves));
        Area ground = solid.LoadArea(-1, -1, 2);
        bool[] carved = Carved(world.LoadArea(-1, -1, 2), ground, out Area area);
        Assert.Contains(true, carved);
        ForEach(carved, area, (x, y, z) =>
        {
            Assert.InRange(area.Y + y, -20, 16);
            Assert.True(ground.Top(x, z) - y >= 6);
        });
    }

    [Fact]
    public void WideCavesOpenOnTheSkyAndNeverUnderTheBand()
    {
        using var world = new HeightmapWorld(content: HeightmapWorld.Worlds((Caves, "<Caves threshold=\"0.4\"/>")));
        using var solid = new HeightmapWorld(content: HeightmapWorld.Worlds(HeightmapWorld.NoCaves));
        Area ground = solid.LoadArea(-1, -1, 2);
        bool[] carved = Carved(world.LoadArea(-1, -1, 2), ground, out Area area);
        bool opens = false;
        ForEach(carved, area, (x, y, z) =>
        {
            opens |= y == ground.Top(x, z);
            Assert.True(y > 0);
        });
        Assert.True(opens);
    }

    [Fact]
    public void AModuleReplacesTheCaves()
    {
        using var world = new HeightmapWorld(
            initialize: context => context.Resolve<IGeneratorRegistry>().InsertStages(context, stages => stages.InsertAfter(HeightmapStages.Caves, "example.play.shaft", new StageOptions { Writes = [GenerationData.Blocks] }, _ => new Shaft())),
            content: HeightmapWorld.Worlds(("</Selector>", $"</Selector><Stage name=\"{HeightmapStages.Caves}\" enabled=\"false\"/>")));
        using var solid = new HeightmapWorld(content: HeightmapWorld.Worlds(HeightmapWorld.NoCaves));
        bool[] carved = Carved(world.LoadArea(0, 0, 2), solid.LoadArea(0, 0, 2), out Area area);
        Assert.Contains(true, carved);
        ForEach(carved, area, (x, _, z) => Assert.True(x % 32 == 3 && z % 32 == 3));
    }

    // The blocks that the caves took away. They put none.
    private static bool[] Carved(Area world, Area solid, out Area area)
    {
        area = world;
        var carved = new bool[world.Size * world.Size * world.Height];
        for (int i = 0; i < carved.Length; i++)
        {
            (int x, int y, int z) = At(i, world);
            carved[i] = world[x, y, z] != solid[x, y, z];
            if (carved[i]) Assert.Equal(0u, world[x, y, z]);
        }

        return carved;
    }

    private static (int X, int Y, int Z) At(int index, Area area) => (index % area.Size, index / (area.Size * area.Size), index / area.Size % area.Size);

    private static void ForEach(bool[] carved, Area area, Action<int, int, int> check)
    {
        for (int i = 0; i < carved.Length; i++)
        {
            if (!carved[i]) continue;
            (int x, int y, int z) = At(i, area);
            check(x, y, z);
        }
    }

    private static (int Blocks, int Chunks) Follow(bool[] carved, bool[] seen, int start, Area area)
    {
        var chunks = new HashSet<(int, int, int)>();
        var next = new Stack<int>([start]);
        seen[start] = true;
        int blocks = 0;
        while (next.TryPop(out int index))
        {
            blocks++;
            (int x, int y, int z) = At(index, area);
            chunks.Add((x >> 5, y >> 5, z >> 5));
            foreach ((int dx, int dy, int dz) in new[] { (1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1) })
            {
                (int nx, int ny, int nz) = (x + dx, y + dy, z + dz);
                if (nx < 0 || ny < 0 || nz < 0 || nx >= area.Size || ny >= area.Height || nz >= area.Size) continue;
                int neighbor = nx + (area.Size * (nz + (area.Size * ny)));
                if (!carved[neighbor] || seen[neighbor]) continue;
                seen[neighbor] = true;
                next.Push(neighbor);
            }
        }

        return (blocks, chunks.Count);
    }

    private sealed class Shaft : IGenerationStage
    {
        [HotPath]
        public void Run(in StageChunk chunk)
        {
            Span<uint> blocks = chunk.Blocks;
            for (int y = 0; y < 32; y++) blocks[3 + (32 * (3 + (32 * y)))] = 0;
        }
    }
}
