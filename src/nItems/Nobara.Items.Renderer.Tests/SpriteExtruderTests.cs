// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Items.Renderer;

namespace Nobara.Items.Renderer.Tests;

/// <summary>The extrusion of sprites: which sides there are, and where.</summary>
public sealed class SpriteExtruderTests
{
    private static ExtrudedSprite? Extrude(params string[] rows)
    {
        byte[] texels = [.. rows.SelectMany(r => r).SelectMany(c => new byte[] { 255, 255, 255, c switch { '#' => 255, '+' => 128, '-' => 127, _ => 0 } })];
        return SpriteExtruder.Extrude(texels, rows[0].Length, rows.Length, 0.5f, 0.25f);
    }

    private static int Quads(ExtrudedSprite sprite) => sprite.Indices.Length / 6;

    private static int Sides(ExtrudedSprite sprite, Vector3 normal) => sprite.Normals.Count(n => n == normal) / 4;

    [Fact]
    public void AFullImageHasAFrontABackAndFourSides()
    {
        ExtrudedSprite sprite = Extrude("##", "##")!;

        Assert.Equal(6, Quads(sprite));
        Assert.Equal((-0.5f, 0.5f), (sprite.Positions.Min(p => p.X), sprite.Positions.Max(p => p.X)));
        Assert.Equal((-0.5f, 0.5f), (sprite.Positions.Min(p => p.Y), sprite.Positions.Max(p => p.Y)));
        Assert.Equal((-0.125f, 0.125f), (sprite.Positions.Min(p => p.Z), sprite.Positions.Max(p => p.Z)));
    }

    [Fact]
    public void AHoleHasFourSidesOfItsOwn()
    {
        ExtrudedSprite sprite = Extrude("###", "#.#", "###")!;

        Assert.Equal(2 + 4 + 4, Quads(sprite));
        Assert.All((Vector3[])[Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY], n => Assert.Equal(2, Sides(sprite, n)));
    }

    [Fact]
    public void SeparatedTexelsOfOneColumnHaveTheirOwnSides()
    {
        ExtrudedSprite sprite = Extrude("#.", "..", "#.")!;

        Assert.Equal(2 + 8, Quads(sprite));
    }

    [Fact]
    public void TouchingByACornerOnlyKeepsEverySide()
    {
        Assert.Equal(2 + 8, Quads(Extrude("#.", ".#")!));
    }

    [Fact]
    public void TheThresholdSeparatesOpaqueTexelsFromTransparentOnes()
    {
        Assert.Equal(6, Quads(Extrude("+-")!));
        Assert.Null(Extrude("--", ".."));
    }

    [Fact]
    public void AnImageThatIsNotSquareKeepsItsProportions()
    {
        ExtrudedSprite sprite = Extrude("####", "####")!;

        Assert.Equal(0.5f, sprite.Positions.Max(p => p.X));
        Assert.Equal(0.25f, sprite.Positions.Max(p => p.Y));
    }

    [Fact]
    public void EveryTriangleTurnsAroundItsNormalAndSidesSampleTheirTexel()
    {
        ExtrudedSprite sprite = Extrude("#..", ".#.", "...")!;
        for (int i = 0; i < sprite.Indices.Length; i += 3)
        {
            Vector3 a = sprite.Positions[sprite.Indices[i]], b = sprite.Positions[sprite.Indices[i + 1]], c = sprite.Positions[sprite.Indices[i + 2]];
            Vector3 normal = sprite.Normals[sprite.Indices[i]];
            Assert.True(Vector3.Dot(Vector3.Cross(b - a, c - a), normal) > 0);
        }

        // The left side of the first texel, at the top left of the image.
        int left = Array.FindIndex(sprite.Normals, n => n == -Vector3.UnitX);
        Assert.All(Enumerable.Range(left, 4), i =>
        {
            Assert.Equal(-0.5f, sprite.Positions[i].X);
            Assert.InRange(sprite.Positions[i].Y, 0.16f, 0.5f);
            Assert.Equal(1 / 6f, sprite.TextureCoordinates[i].X, 4);
            Assert.Equal(sprite.Positions[i].Y > 0.3f ? 0 : 1 / 3f, sprite.TextureCoordinates[i].Y, 4);
        });
    }
}
