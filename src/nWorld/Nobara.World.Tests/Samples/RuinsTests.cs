// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Mathematics;
using Nobara.Voxel;
using Nobara.World.Tests.Support;

namespace Nobara.World.Tests.Samples;

public sealed class RuinsTests
{
    // The resource of the guide.
    private const string Ruin = """
        <Structure>
          <Name>Ruin</Name>
          <Content>
            <Placement spacing="384" separation="96" chance="0.5"/>
            <Surface offset="-1"/>
            <Piece x="-8" z="-6">
              <Template file="Structures/ruin.nbst">
                <Marker name="example.ruins.chest" x="3" y="1" z="2"/>
              </Template>
            </Piece>
            <Generator>generator:example.worlds.hills</Generator>
          </Content>
        </Structure>
        """;

    [Fact]
    public async Task TheChestOfTheNearestRuinHasItsCoins()
    {
        byte[] file = StructureWorlds.Write(new TestTemplate(16, 4, 12, (_, y, _) => y == 0 ? StructureWorlds.Stone : StructureWorlds.Log));
        using GeneratedWorld world = StructureWorlds.Start(
            Ruin,
            new Dictionary<string, byte[]> { ["Structures/ruin.nbst"] = file },
            w => w.Harness.OnPlayInitialize = context => Ruins.Initialize(context),
            id: "example.ruins");

        Task<StructureLocation?> search = Ruins.FindNearestAsync(world.Context, new BlockCoordinate(100, 30, 100));
        world.RunUntil(() => search.IsCompleted);
        StructureLocation ruin = Assert.IsType<StructureLocation>(await search);
        StructureWorlds.Load(world, ruin);

        BlockCoordinate[] chests = [.. from z in Enumerable.Range(ruin.Min.Z, 16) from x in Enumerable.Range(ruin.Min.X, 16) let block = new BlockCoordinate(x, ruin.Min.Y + 1, z) where Has(block) select block];
        Assert.Single(chests);

        bool Has(BlockCoordinate block) =>
            world.Terrain.Storage.TryGetChunk(VoxelCoordinates.ToChunk(block), out Chunk? chunk)
            && chunk!.TryGetBlockDataValue(Ruins.Coins, VoxelCoordinates.ToIndex(block), out object? coins)
            && coins is >= 5 and < 20;
    }
}
