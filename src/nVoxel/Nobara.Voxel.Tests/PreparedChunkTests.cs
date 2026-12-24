// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Voxel.Tests;

public sealed class PreparedChunkTests
{
    // The state after air is opaque, the next one is not, and so on.
    private static readonly byte[] Opacity = [.. Enumerable.Range(0, 1 << 16).Select(state => state % 2 == 1 ? HeightMaps.Opaque : HeightMaps.Clear)];

    /// <summary>The number of different states of a chunk, air left out, and how many cells in ten hold one.</summary>
    public static TheoryData<int, int> Contents => new()
    {
        { 1, 0 }, { 1, 5 }, { 1, 10 }, { 2, 10 }, { 3, 5 }, { 4, 10 }, { 15, 5 }, { 16, 10 }, { 17, 5 }, { 255, 5 }, { 256, 5 }, { 3000, 7 }, { 32768, 10 },
    };

    [Theory]
    [MemberData(nameof(Contents))]
    public void APreparedChunkIsTheOneWrittenCellByCell(int states, int density)
    {
        uint[] content = Content(states, density, seed: 1);
        var prepared = new PreparedChunk();
        prepared.Prepare(Content(40, 5, seed: 2), Opacity);
        prepared.Prepare(content, Opacity);

        using var expected = new Chunk(default);
        var changes = new List<VoxelBlockChange>();
        expected.Fill(content, changes);
        using var chunk = new Chunk(default);
        chunk.Take(prepared);

        AssertSame(expected.Palette, chunk.Palette);
        Assert.Equal(expected.Version, chunk.Version);
        for (int cell = 0; cell < Chunk.Volume; cell++) Assert.Equal(content[cell], chunk.GetState(cell));
        Assert.Equal(changes, new LoadedChanges(prepared, content));
    }

    [Theory]
    [MemberData(nameof(Contents))]
    public void TheTopsAreTheHighestOpaqueLayers(int states, int density)
    {
        uint[] content = Content(states, density, seed: 3);
        var prepared = new PreparedChunk();
        prepared.Prepare(content, Opacity);

        Assert.True(prepared.HasTops);
        for (int column = 0; column < 1024; column++)
        {
            int top = 31;
            while (top >= 0 && content[column + (1024 * top)] % 2 == 0) top--;
            Assert.Equal(top, prepared.Tops[column]);
        }
    }

    [Fact]
    public void ABlockWhoseDataTellsItsOpacityLeavesTheTopsToTheLoopThread()
    {
        uint[] content = Content(3, 5, seed: 4);
        byte[] opacity = [HeightMaps.Clear, HeightMaps.Opaque, HeightMaps.Instance, HeightMaps.Clear];
        var prepared = new PreparedChunk();
        prepared.Prepare(content, opacity);
        Assert.False(prepared.HasTops);
    }

    [Theory]
    [MemberData(nameof(Contents))]
    public void ReplacingAChunkReportsTheCellsThatDiffer(int states, int density)
    {
        uint[] before = Content(20, 5, seed: 5);
        uint[] after = Content(states, density, seed: 6);
        var prepared = new PreparedChunk();
        using var expected = new Chunk(default);
        expected.Fill(before, null);
        var expectedChanges = new List<VoxelBlockChange>();
        expected.Fill(after, expectedChanges);

        using var chunk = new Chunk(default);
        chunk.Fill(before, null);
        var changes = new List<VoxelBlockChange>();
        uint[] previous = new uint[Chunk.Volume];
        prepared.Prepare(after, Opacity);
        chunk.Replace(prepared, after, previous, changes);
        Assert.Equal(before, previous);
        Assert.Equal(expectedChanges, changes);
        Assert.Equal(expected.Version, chunk.Version);
        for (int cell = 0; cell < Chunk.Volume; cell++) Assert.Equal(after[cell], chunk.GetState(cell));

        // The same content again changes nothing.
        changes.Clear();
        chunk.Replace(prepared, after, previous, changes);
        Assert.Empty(changes);
        Assert.Equal(expected.Version, chunk.Version);
    }

    [Fact]
    public void PreparingAllocatesNothingOnceWarm()
    {
        uint[] content = Content(300, 5, seed: 7);
        var prepared = new PreparedChunk();
        prepared.Prepare(content, Opacity);
        long allocated = -1;

        // The runtime may allocate now and then on this thread: a round without allocation must come.
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            prepared.Prepare(content, Opacity);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);
    }

    [Fact]
    public void TheChangesOfALoadedChunkAreReadWhileTheHandlersRun()
    {
        uint[] content = Content(3, 5, seed: 8);
        var prepared = new PreparedChunk();
        prepared.Prepare(content, Opacity);
        var changes = new LoadedChanges(prepared, content);
        int count = changes.Count;
        Assert.Equal(content.Count(state => state != 0), count);
        Assert.NotEqual(0u, changes[count - 1].NewState);
        Assert.Throws<ArgumentOutOfRangeException>(() => changes[count]);

        changes.Close();
        Assert.Equal(count, changes.Count);
        Assert.Throws<InvalidOperationException>(() => changes[0]);
    }

    private static void AssertSame(Palette expected, Palette actual)
    {
        Assert.Equal(expected.IsUniform, actual.IsUniform);
        Assert.Equal(expected.Count, actual.Count);
        Assert.Equal(expected.BitsPerIndex, actual.BitsPerIndex);
        for (int entry = 0; entry < expected.Count; entry++) Assert.Equal(expected.GetEntry(entry), actual.GetEntry(entry));
        Assert.Equal(expected.IndexWords, actual.IndexWords);
    }

    private static uint[] Content(int states, int density, int seed)
    {
        var random = new Random(seed);
        uint[] content = new uint[Chunk.Volume];
        for (int cell = 0; cell < content.Length; cell++)
        {
            if (random.Next(10) < density) content[cell] = states == Chunk.Volume ? (uint)cell + 1 : (uint)random.Next(states) + 1;
        }

        return content;
    }
}
