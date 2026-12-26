// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using System.Numerics;
using Nobara.Core.Logging;
using Nobara.Renderer;
using Nobara.Voxel.Renderer.Tests.Support;

namespace Nobara.Voxel.Renderer.Tests;

/// <summary>The palette of tints that blocks and modules share, and the tints that depend on the position.</summary>
public sealed class TintTests : IDisposable
{
    private readonly MeshingHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void TwoModulesThatAskForTheSameColorShareItsIndex()
    {
        var palette = new TintPalette();
        ITintPalette first = palette.For("example.first");
        ITintPalette second = palette.For("example.second");

        Assert.Equal(0, first.Request(255, 255, 255, "white"));
        Assert.Equal(1, first.Request(10, 20, 30, "a"));
        Assert.Equal(2, first.Request(0, 0, 0, "b"));
        Assert.Equal(1, second.Request(10, 20, 30, "c"));
        Assert.Equal(3, second.Request(40, 50, 60, "d"));
        Assert.Empty(palette.GetProblems());
        Assert.Equal((4, Vector3.One, Vector3.Zero), (palette.ToLinear().Length, palette.ToLinear()[0], palette.ToLinear()[2]));
    }

    [Fact]
    public void AFullPaletteNamesEveryRequester()
    {
        var palette = new TintPalette();
        for (int i = 0; i < 127; i++) Assert.Equal(i + 1, palette.For("example.first").Request((byte)i, 0, 0, "block:example.b" + (i % 2)));
        Assert.Empty(palette.GetProblems());

        Assert.Equal(5, palette.For("example.second").Request(4, 0, 0, "biome:example.shared"));
        Assert.Empty(palette.GetProblems());
        palette.For("example.second").Request(0, 1, 0, "biome:example.one");

        string problem = Assert.Single(palette.GetProblems());
        Assert.Contains("128 tints", problem, StringComparison.Ordinal);
        Assert.Contains("example.first asks for 127, for block:example.b0, block:example.b1", problem, StringComparison.Ordinal);
        Assert.Contains("example.second asks for 2, for biome:example.one, biome:example.shared", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void APaletteMadeAgainKeepsTheIndicesAndTheColorsThatWaitForARemesh()
    {
        var before = new TintPalette();
        for (byte i = 1; i <= 100; i++) before.For("example").Request(i, 0, 0, "a");

        var after = new TintPalette(before);
        Assert.Equal(101, after.For("example").Request(0, 9, 0, "a"));
        Assert.Equal(50, after.For("example").Request(50, 0, 0, "a"));
        Assert.Equal(before.ToLinear(), after.ToLinear()[..101]);

        // Without room, the colors that nothing asks for give their place.
        var full = new TintPalette(after);
        int[] indices = [.. Enumerable.Range(1, 127).Select(i => full.For("example").Request(0, 0, (byte)i, "a"))];
        Assert.Empty(full.GetProblems());
        Assert.Equal(Enumerable.Range(1, 127), indices.Order());
        Assert.Equal(128, full.ToLinear().Length);

        // A color that comes back finds its place, two palettes later.
        var back = new TintPalette(new TintPalette(before));
        Assert.Equal(7, back.For("example").Request(7, 0, 0, "a"));
    }

    [Fact]
    public void TooManyTintsStopTheStartAndNameTheModules()
    {
        var user = new User(Enumerable.Range(0, 128).Select(i => (byte)i));
        _harness.Configure = probe => _harness.Meshing.RegisterTints(probe.Context, user);

        Exception? error = Assert.ThrowsAny<Exception>(() => _harness.Start());
        while (error is not null and not BlockVisualException) error = error.InnerException;

        string problem = Assert.Single(Assert.IsType<BlockVisualException>(error).Problems);
        Assert.Contains("nobara.voxel.renderer asks for 1, for block:example.world.grass", problem, StringComparison.Ordinal);
        Assert.Contains("example.world asks for 128, for fluid:example.0", problem, StringComparison.Ordinal);
        Assert.Equal(0, user.Applied);
    }

    [Fact]
    public void ANewColorInAFullPaletteTakesThePlaceOfAColorThatNothingAsksForAnyMore()
    {
        // With the color of the grass, which is not one of these, the palette is full.
        byte[] colors = [.. Enumerable.Range(0, 127).Where(i => i != 0x7C).Select(i => (byte)i)];
        var user = new User(colors);
        TintRegistration registration = null!;
        _harness.Configure = probe => registration = _harness.Meshing.RegisterTints(probe.Context, user);
        _harness.Start();
        _harness.Settle();
        int[] before = user.Indices;
        Assert.Equal(Enumerable.Range(2, 126), before);

        // The new color is asked for first, and the last one is gone.
        user.Colors = [200, .. colors[..^1]];
        registration.Refresh();
        _harness.Frame();

        Assert.Equal([before[^1], .. before[..^1]], user.Indices);
        Assert.Equal(1, _harness.Meshing.VisualVersion);
    }

    [Fact]
    public void AModuleSharesThePaletteOfTheBlocksAndMayChangeItsColors()
    {
        // The first is the color of the grass, #7CBD6B.
        var user = new User([0x7C, 1]);
        TintRegistration registration = null!;
        _harness.Configure = probe => registration = _harness.Meshing.RegisterTints(probe.Context, user);
        _harness.Start();
        _harness.Settle();

        Assert.Equal((1, 1), (_harness.Meshing.GetVisual(_harness.State("block:example.world.grass")).Tint, user.Indices[0]));
        Assert.Equal((2, 1), (user.Indices[1], user.Applied));
        Vector3 old = _harness.Chunks.Tints[2];
        Assert.NotEqual(Vector3.One, old);

        user.Colors = [2];
        registration.Refresh();
        _harness.Frame();
        Assert.Equal([3], user.Indices);
        Assert.Equal((2, 1), (user.Applied, _harness.Meshing.VisualVersion));
        Assert.Equal(old, _harness.Chunks.Tints[2]);
        Assert.NotEqual(Vector3.One, _harness.Chunks.Tints[3]);

        // More than the palette holds: the previous one stays.
        user.Colors = [.. Enumerable.Range(0, 200).Select(i => (byte)i)];
        registration.Refresh();
        _harness.Frame(3);
        Assert.Equal((2, 1), (user.Applied, _harness.Meshing.VisualVersion));
        Assert.Single(_harness.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("example.world asks for 200", StringComparison.Ordinal));
        Assert.Throws<InvalidOperationException>(() => _harness.Meshing.RegisterTints(_harness.Probe.Context, user));
    }

    [Fact]
    public void ABlockTakesItsTintByPositionInTheWorldAndItsOwnOutOfIt()
    {
        var source = new Source();
        TintRegistration registration = null!;
        _harness.Configure = probe =>
        {
            Assert.Throws<ArgumentException>(() => _harness.Meshing.RegisterTints(probe.Context, source));
            registration = _harness.Meshing.RegisterBlockTints(probe.Context, source);
            Assert.Throws<ArgumentException>(() => _harness.Meshing.RegisterBlockTints(probe.Context, new Source()));
        };
        _harness.Start();
        source.State = _harness.State("block:example.world.grass");
        registration.Refresh();
        _harness.Settle();
        var tints = new List<int>();
        _harness.Remesher.Applied = (_, _, output) => tints.AddRange(output.Vertices.ToArray().Select(v => v.Tint));
        var chunk = new ChunkCoordinate(0, 0, 0);

        _harness.Place(_harness.Terrain, (new BlockCoordinate(5, 5, 5), source.State));
        _harness.RunUntil(() => tints.Contains(source.Index));
        Assert.DoesNotContain(1, tints);
        Assert.Equal(1, _harness.Meshing.GetVisual(source.State).Tint);
        Assert.All(_harness.Meshing.MeshBlock(source.State), p => Assert.Equal(_harness.Chunks.Tints[1], p.Tint));

        // The source gives nothing any more in this chunk, and says so.
        _harness.Settle();
        (tints, source.Gives) = ([], false);
        registration.MarkChanged(_harness.Terrain, chunk);
        registration.MarkChanged(_harness.Terrain, new ChunkCoordinate(1000, 0, 0));
        _harness.RunUntil(() => tints.Count > 0);
        Assert.All(tints, t => Assert.Equal(1, t));

        // Without the source, the blocks have their own tint again.
        _harness.Settle();
        source.Gives = true;
        registration.MarkChanged(_harness.Terrain, chunk);
        _harness.RunUntil(() => tints.Contains(source.Index));
        _harness.Settle();
        tints.Clear();
        registration.Dispose();
        registration.Dispose();
        _harness.Settle();
        Assert.Contains(1, tints);
        Assert.DoesNotContain(source.Index, tints);
    }

    [Fact]
    public void ABlockThatAsksForAColorOfItsBiomeKeepsItsTintWithoutTheModuleOfBiomes()
    {
        _harness.Blocks = MeshingHarness.StandardBlocks.Replace("<RenderTint>#7CBD6B</RenderTint>", "<RenderTint>#7CBD6B</RenderTint><RenderBiomeTint>grass</RenderBiomeTint>", StringComparison.Ordinal);
        _harness.Start();
        _harness.Settle();
        var tints = new List<int>();
        _harness.Remesher.Applied = (_, chunk, output) => tints.AddRange(output.Vertices.ToArray().Select(v => v.Tint));

        _harness.Place(_harness.Terrain, (new BlockCoordinate(5, 5, 5), _harness.State("block:example.world.grass")));
        _harness.RunUntil(() => tints.Count > 0);

        Assert.All(tints, t => Assert.Equal(1, t));
        Assert.DoesNotContain(_harness.Log.Entries, e => e.Level >= LogLevel.Warning);
    }

    private sealed class User(IEnumerable<byte> colors) : ITintUser
    {
        private int[] _requested = [];

        public byte[] Colors { get; set; } = [.. colors];

        public int[] Indices { get; private set; } = [];

        public int Applied { get; private set; }

        public void RequestTints(ITintPalette palette) => _requested =
            [.. Colors.Select((c, i) => palette.Request(c, 0xBD, 0x6B, "fluid:example." + i.ToString(CultureInfo.InvariantCulture)))];

        public void ApplyTints() => (Indices, Applied) = (_requested, Applied + 1);
    }

    private sealed class Source : IBlockTintSource
    {
        public uint State { get; set; } = uint.MaxValue;

        public bool Gives { get; set; } = true;

        public int Index { get; private set; }

        public void RequestTints(ITintPalette palette) => Index = palette.Request(1, 2, 3, "example");

        public void ApplyTints()
        {
        }

        public bool DependsOnPosition(uint state) => state == State;

        public ChunkTints CreateChunkTints() => new Same();

        public bool TryFreeze(Grid grid, ChunkCoordinate chunk, ChunkTints tints)
        {
            ((Same)tints).Tint = Index;
            return Gives;
        }

        private sealed class Same : ChunkTints
        {
            public int Tint { get; set; }

            [Nobara.Core.HotPath]
            public override int GetTint(uint state, LocalBlockCoordinate cell) => Tint;
        }
    }
}
