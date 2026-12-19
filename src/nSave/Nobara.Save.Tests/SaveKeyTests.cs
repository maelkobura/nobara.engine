// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Game;
using Nobara.Save.Records;
using Nobara.Voxel;

namespace Nobara.Save.Tests;

/// <summary>Where each record of a world is stored.</summary>
public sealed class SaveKeyTests
{
    [Fact]
    public void TheMetadataOfAWorldAndOfADimensionHaveNamedSlots()
    {
        Assert.Equal("world:world", SaveKeys.WorldMetadata.ToString());
        Assert.Equal("dimensions/3:dimension", SaveKeys.DimensionMetadata(new DimensionId(3)).ToString());
        Assert.False(SaveKeys.Dimension(new DimensionId(3)).IsIndexed);
    }

    [Theory]
    [InlineData(0, 0, 0, "dimensions/0/terrain/0.0.0", 0)]
    [InlineData(7, 7, 7, "dimensions/0/terrain/0.0.0", 511)]
    [InlineData(9, 2, 17, "dimensions/0/terrain/1.0.2", 1 + 16 + 64)]
    [InlineData(-1, -8, -9, "dimensions/0/terrain/-1.-1.-2", 7 + 0 + (64 * 7))]
    [InlineData(int.MinValue, int.MaxValue, 0, "dimensions/0/terrain/-268435456.268435455.0", 0 + 56)]
    public void AChunkOfTheTerrainIsASlotOfItsRegion(int x, int y, int z, string region, int slot)
    {
        StorageKey key = SaveKeys.TerrainChunk(DimensionId.Default, new ChunkCoordinate(x, y, z));

        Assert.Equal(region, key.Group.Path);
        Assert.Equal(SaveKeys.RegionSlots, key.Group.SlotCount);
        Assert.Equal(slot, key.Index);
    }

    [Fact]
    public void AllTheChunksOfARegionHaveTheirOwnSlot()
    {
        var slots = new HashSet<int>();
        for (int x = 8; x < 16; x++)
        {
            for (int y = -8; y < 0; y++)
            {
                for (int z = 0; z < 8; z++)
                {
                    StorageKey key = SaveKeys.TerrainChunk(DimensionId.Default, new ChunkCoordinate(x, y, z));
                    Assert.Equal("dimensions/0/terrain/1.-1.0", key.Group.Path);
                    Assert.True(slots.Add(key.Index));
                }
            }
        }

        Assert.Equal(SaveKeys.RegionSlots, slots.Count);
    }

    [Fact]
    public void AGridHasARecordInItsDimensionAndChunksInThePackOrInItsRegions()
    {
        var dimension = new DimensionId(2);
        var chunk = new ChunkCoordinate(-1, 2, 9);
        Assert.Equal("dimensions/2:grid/18446744073709551615", SaveKeys.Grid(dimension, ulong.MaxValue).ToString());
        Assert.Equal("dimensions/2/grids:12/-1.2.9", SaveKeys.PackedGridChunk(dimension, 12, chunk).ToString());
        StorageKey key = SaveKeys.GridRegionChunk(dimension, 12, chunk);
        Assert.Equal(("dimensions/2/grids/12/-1.0.1", SaveKeys.RegionSlots, 7 + 16 + 64), (key.Group.Path, key.Group.SlotCount, key.Index));
    }

    [Theory]
    [InlineData(GridStorageMode.Unspecified, 8, GridStorageMode.Pack)]
    [InlineData(GridStorageMode.Pack, 8, GridStorageMode.Pack)]
    [InlineData(GridStorageMode.Pack, 9, GridStorageMode.Regions)]
    [InlineData(GridStorageMode.Regions, 5, GridStorageMode.Regions)]
    [InlineData(GridStorageMode.Regions, 4, GridStorageMode.Pack)]
    public void AGridLeavesThePackBeyondARegionAndReturnsAtHalfOfOne(GridStorageMode current, int length, GridStorageMode expected)
    {
        // Its place does not count: these chunks are in two regions of a terrain.
        ChunkCoordinate[] chunks = [new(5, 0, 0), new(4 + length, 0, 0)];
        Assert.Equal(expected, GridRecords.ChooseStorage(current, chunks));
    }

    [Fact]
    public void APlayerIsAGroupNamedByItsUuid()
    {
        var player = new Guid("C0FFEE00-1234-4ABC-8DEF-0123456789AB");

        Assert.Equal("players/c0ffee00-1234-4abc-8def-0123456789ab:player", SaveKeys.PlayerRecord(player).ToString());
    }

    [Fact]
    public void ASectionSlotNamesItsModuleAndItsName()
    {
        string slot = SaveKeys.SectionSlot("example.weather", "clouds");

        Assert.Equal("section/example.weather/clouds", slot);
        Assert.True(SaveKeys.TryParseSectionSlot(slot, out string module, out string name));
        Assert.Equal(("example.weather", "clouds"), (module, name));
        Assert.False(SaveKeys.TryParseSectionSlot(SaveKeys.WorldSlot, out _, out _));
        Assert.False(SaveKeys.TryParseSectionSlot("section/example.weather/", out _, out _));
        Assert.False(SaveKeys.TryParseSectionSlot("section/a/b/c", out _, out _));
        Assert.Throws<ArgumentException>(() => SaveKeys.SectionSlot("example/weather", "clouds"));
        Assert.Throws<ArgumentException>(() => SaveKeys.SectionSlot("example.weather", ""));
    }
}
