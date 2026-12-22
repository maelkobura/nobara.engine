// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Renderer;
using Nobara.Voxel.Renderer.Tests.Support;

namespace Nobara.Voxel.Renderer.Tests;

/// <summary>The geometry of one block alone.</summary>
public sealed class SingleBlockTests : IDisposable
{
    private const string Pillar = """
        <Block>
          <Name>Pillar</Name>
          <Content><Shape>shape:nobara.cube</Shape><Footprint><Cell y="1"/></Footprint></Content>
          <Properties><RenderTexture>texture://Example/World/Stone</RenderTexture></Properties>
        </Block>
        """;

    private readonly MeshingHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    private IReadOnlyList<BlockGeometryPart> Mesh(string block) => _harness.Meshing.MeshBlock(_harness.State(block));

    private TextureLocation Texture(string name) => _harness.Probe.Context.Resolve<IRenderResources>().GetTexture("texture:example.world." + name).Location;

    [Fact]
    public void ACubeAloneHasItsSixFacesInItsCell()
    {
        _harness.Start();

        BlockGeometryPart part = Assert.Single(Mesh("block:example.world.stone"));

        Assert.Equal(Texture("stone"), part.Texture);
        Assert.Equal(ChunkCategory.Opaque, part.Category);
        Assert.Equal(Vector3.One, part.Tint);
        Assert.Equal((24, 36), (part.Positions.Length, part.Indices.Length));
        Assert.Equal(6, part.Normals.ToArray().Distinct().Count());
        Assert.All(part.Positions.ToArray(), p => Assert.True(p.X is 0 or 1 && p.Y is 0 or 1 && p.Z is 0 or 1, p.ToString()));

        // Each triangle turns counterclockwise around its normal.
        for (int i = 0; i < part.Indices.Length; i += 3)
        {
            (int a, int b, int c) = ((int)part.Indices.Span[i], (int)part.Indices.Span[i + 1], (int)part.Indices.Span[i + 2]);
            ReadOnlySpan<Vector3> p = part.Positions.Span;
            Assert.True(Vector3.Dot(Vector3.Cross(p[b] - p[a], p[c] - p[a]), part.Normals.Span[a]) > 0);
        }
    }

    [Fact]
    public void ABlockWithSeveralTexturesHasOnePartForEachWithItsTint()
    {
        _harness.Start();

        IReadOnlyList<BlockGeometryPart> parts = Mesh("block:example.world.grass");

        Assert.Equal([Texture("dirt"), Texture("grass")], parts.Select(p => p.Texture).OrderBy(t => t.Layer));
        Assert.Equal(6, parts.Single(p => p.Texture == Texture("grass")).Indices.Length);
        Assert.Equal(30, parts.Single(p => p.Texture == Texture("dirt")).Indices.Length);
        Assert.All(parts, p => Assert.NotEqual(Vector3.One, p.Tint));
    }

    [Theory]
    [InlineData("glass", ChunkCategory.Transparent, 36)]
    [InlineData("leaves", ChunkCategory.Cutout, 36)]
    [InlineData("sign", ChunkCategory.Cutout, 6)]
    [InlineData("bench", ChunkCategory.Opaque, 6)]
    public void TheCategoryFollowsTheOpacityAndModelsArePlaced(string block, ChunkCategory category, int indices)
    {
        _harness.Start();

        BlockGeometryPart part = Assert.Single(Mesh("block:example.world." + block));

        Assert.Equal((category, indices), (part.Category, part.Indices.Length));
        Assert.All(part.Normals.ToArray(), n => Assert.Equal(1, n.Length(), 3));
    }

    [Fact]
    public void AMultiBlockShowsEveryCellFromItsOriginAndOneCellFromAnother()
    {
        _harness.Blocks = MeshingHarness.StandardBlocks + Pillar;
        _harness.Start();
        uint origin = _harness.State("block:example.world.pillar");
        uint top = _harness.Probe.Blocks.With(origin, _harness.Probe.Blocks.TypeOf(origin).GetProperty("part"), 1);

        Assert.Equal(2, Highest(_harness.Meshing.MeshBlock(origin)));
        Assert.Equal(1, Highest(_harness.Meshing.MeshBlock(top)));

        static float Highest(IReadOnlyList<BlockGeometryPart> parts) => parts.SelectMany(p => p.Positions.ToArray()).Max(p => p.Y);
    }

    [Fact]
    public void AirHasNoGeometryAndAnUnknownStateIsRefused()
    {
        _harness.Start();

        Assert.Empty(_harness.Meshing.MeshBlock(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => _harness.Meshing.MeshBlock((uint)_harness.Probe.Blocks.StateCount));
    }
}
