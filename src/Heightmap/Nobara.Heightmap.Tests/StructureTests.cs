// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Heightmap.Tests.Support;
using Nobara.ResourceCompiler.Nof;
using Nobara.Voxel;
using Nobara.World;

namespace Nobara.Heightmap.Tests;

/// <summary>The structures stand on the ground that the terrain makes afterward.</summary>
public sealed class StructureTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1_000_000_000, -1_000_000_000)]
    [InlineData(-1_000_000_000, 1_000_000_000)]
    public void ARuinStandsOnTheGroundOfItsOrigin(int x, int z)
    {
        CompiledModule worlds = HeightmapWorld.Worlds(HeightmapWorld.NoCaves);
        using var plain = new HeightmapWorld(content: worlds);
        using var world = new HeightmapWorld(content: [worlds, HeightmapWorld.Ruins(worlds)]);
        IReadOnlyList<StructureLocation> ruins = world.Context.Resolve<IStructures>()
            .FindIn(DimensionId.Default, new BlockCoordinate(x, HeightmapWorld.MinY, z), new BlockCoordinate(x + 400, HeightmapWorld.MaxY, z + 400));
        Assert.True(ruins.Count >= 9);

        foreach (StructureLocation ruin in ruins.Take(6))
        {
            // Nothing of the terrain was generated to decide this.
            ChunkCoordinate column = VoxelCoordinates.ToChunk(ruin.Origin);
            Area ground = plain.LoadArea(column.X, column.Z, 1);
            int top = ground.Y + ground.Top(ruin.Origin.X - ground.X, ruin.Origin.Z - ground.Z);
            Assert.Equal(top, ruin.Origin.Y);

            // Its floor is there, from one corner to the other.
            Area area = world.LoadArea(column.X - 1, column.Z - 1, 3);
            for (int dz = 0; dz < 40; dz++)
            {
                for (int dx = 0; dx < 40; dx++) Assert.Equal(world.Block("worlds.stone"), area[ruin.Min.X + dx - area.X, ruin.Min.Y - area.Y, ruin.Min.Z + dz - area.Z]);
            }
        }
    }
}
