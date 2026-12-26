// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;

namespace Nobara.Voxel.Renderer.Tests;

/// <summary>The palette of tints that blocks and modules share.</summary>
public sealed class TintTests
{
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
}
