// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Save.Tests;

/// <summary>Groups, keys, and world names.</summary>
public sealed class KeyTests
{
    [Theory]
    [InlineData("world")]
    [InlineData("dimensions/nobara.overworld/terrain/-1.0.12")]
    [InlineData("players/7f3c1a52-1d7e-4a51-9a61-3c2f9f1b8d10")]
    [InlineData("grids/a_b")]
    public void AcceptsPortablePaths(string path) => Assert.True(StorageGroup.IsValidPath(path));

    [Theory]
    [InlineData("")]
    [InlineData("/world")]
    [InlineData("world/")]
    [InlineData("a//b")]
    [InlineData("World")]
    [InlineData("a/.hidden")]
    [InlineData("..")]
    [InlineData("a\\b")]
    [InlineData("a:b")]
    [InlineData("a b")]
    public void RefusesOtherPaths(string path)
    {
        Assert.False(StorageGroup.IsValidPath(path));
        Assert.Throws<ArgumentException>(() => StorageGroup.Named(path));
    }

    [Fact]
    public void BoundsPathsAndSegments()
    {
        Assert.True(StorageGroup.IsValidPath(new string('a', StorageGroup.MaxSegmentLength)));
        Assert.False(StorageGroup.IsValidPath(new string('a', StorageGroup.MaxSegmentLength + 1)));
        string longPath = string.Join('/', Enumerable.Repeat(new string('a', 40), 6));
        Assert.True(longPath.Length > StorageGroup.MaxPathLength);
        Assert.False(StorageGroup.IsValidPath(longPath));
    }

    [Fact]
    public void TellsNamedAndIndexedGroupsApart()
    {
        StorageGroup named = StorageGroup.Named("world");
        StorageGroup indexed = StorageGroup.Indexed("world", 512);

        Assert.False(named.IsIndexed);
        Assert.True(indexed.IsIndexed);
        Assert.NotEqual(named, indexed);
        Assert.NotEqual(indexed, StorageGroup.Indexed("world", 64));
        Assert.Equal(indexed, StorageGroup.Indexed("world", 512));
        Assert.False(default(StorageGroup).IsValid);
        Assert.Throws<ArgumentOutOfRangeException>(() => StorageGroup.Indexed("world", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => StorageGroup.Indexed("world", StorageGroup.MaxSlotCount + 1));
    }

    [Fact]
    public void BuildsKeysOfTheKindOfTheirGroup()
    {
        StorageGroup named = StorageGroup.Named("players");
        StorageGroup indexed = StorageGroup.Indexed("terrain/0.0.0", 8);

        Assert.Equal("players:Ann", StorageKey.Named(named, "Ann").ToString());
        Assert.Equal("terrain/0.0.0#7", StorageKey.Indexed(indexed, 7).ToString());
        Assert.NotEqual(StorageKey.Named(named, "a"), StorageKey.Named(named, "A"));
        Assert.Throws<ArgumentException>(() => StorageKey.Named(indexed, "a"));
        Assert.Throws<ArgumentException>(() => StorageKey.Indexed(named, 0));
        Assert.Throws<ArgumentException>(() => StorageKey.Named(default, "a"));
        Assert.Throws<ArgumentOutOfRangeException>(() => StorageKey.Indexed(indexed, 8));
        Assert.Throws<ArgumentOutOfRangeException>(() => StorageKey.Indexed(indexed, -1));
        Assert.Throws<ArgumentException>(() => StorageKey.Named(named, ""));
        Assert.Throws<ArgumentException>(() => StorageKey.Named(named, "a\nb"));
        Assert.Throws<ArgumentException>(() => StorageKey.Named(named, new string('a', StorageKey.MaxNameLength + 1)));
        Assert.Equal("grid 3 / chunk 1,2,3", StorageKey.Named(named, "grid 3 / chunk 1,2,3").Name);
    }

    [Theory]
    [InlineData("My World", true)]
    [InlineData("world_2.backup-1", true)]
    [InlineData("COM10", true)]
    [InlineData("console", true)]
    [InlineData("com1", false)]
    [InlineData("Lpt9.old", false)]
    [InlineData("aux", false)]
    [InlineData(".world", false)]
    [InlineData("world ", false)]
    [InlineData("a/b", false)]
    [InlineData("monde été", false)]
    public void ChecksWorldNames(string name, bool valid)
    {
        Assert.Equal(valid, WorldNames.IsValid(name));
        if (!valid)
        {
            Assert.Equal(StorageFailure.InvalidWorldName, Assert.Throws<StorageException>(() => WorldNames.Check(name)).Reason);
        }
    }
}
