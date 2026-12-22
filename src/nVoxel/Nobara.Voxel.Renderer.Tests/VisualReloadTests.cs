// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Logging;
using Nobara.Renderer;
using Nobara.Voxel.Renderer.Tests.Support;

namespace Nobara.Voxel.Renderer.Tests;

/// <summary>The look of blocks after a hot reload.</summary>
public sealed class VisualReloadTests : IDisposable
{
    private readonly MeshingHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    private IReadOnlyList<BlockGeometryPart> Mesh(string block) => _harness.Meshing.MeshBlock(_harness.State(block));

    private TextureLocation Texture(string name) => _harness.Probe.Context.Resolve<IRenderResources>().GetTexture("texture:example.world." + name).Location;

    [Fact]
    public void AReloadedBlockChangesItsGeometryAndRemeshesTheChunks()
    {
        _harness.Start();
        _harness.Settle();
        var applied = new List<ChunkCoordinate>();
        _harness.Remesher.Applied = (_, chunk, _) => applied.Add(chunk);
        const string Before = "<Block><Name>Stone</Name><Content><Shape>shape:nobara.cube</Shape></Content><Properties><RenderTexture>texture://Example/World/Stone</RenderTexture>";

        _harness.Reload(MeshingHarness.StandardBlocks.Replace(Before, Before.Replace("World/Stone</R", "World/Dirt</R", StringComparison.Ordinal), StringComparison.Ordinal));
        _harness.Settle();

        Assert.Equal(1, _harness.Meshing.VisualVersion);
        Assert.Equal(Texture("dirt"), Assert.Single(Mesh("block:example.world.stone")).Texture);
        Assert.Contains(new ChunkCoordinate(0, -1, 0), applied);

        // Nothing changed since: nothing is built again.
        _harness.Frame(3);
        Assert.Equal(1, _harness.Meshing.VisualVersion);
    }

    [Fact]
    public void AReloadedModelChangesTheBlocksThatShowIt()
    {
        _harness.Start();
        float before = Widest();

        _harness.SignWidth = 3;
        _harness.Reload(MeshingHarness.StandardBlocks);

        Assert.Equal(1, _harness.Meshing.VisualVersion);
        Assert.True(Widest() > before);

        float Widest() => Mesh("block:example.world.sign").SelectMany(p => p.Positions.ToArray()).Max(p => Math.Max(Math.Abs(p.X), Math.Abs(p.Z)));
    }

    [Theory]
    [InlineData("#7CBD6B</RenderTint>", "green</RenderTint>")]
    [InlineData("<Orientations>horizontal</Orientations><Opacity>translucent", "<Orientations>horizontal</Orientations><Variants><Variant when=\"orientation=north\"><Properties><RenderTexture>Stone</RenderTexture></Properties></Variant></Variants><Opacity>translucent")]
    public void AReloadedBlockThatCannotBeShownKeepsItsLook(string text, string replacement)
    {
        _harness.Blocks = MeshingHarness.StandardBlocks.Replace("<Opacity>translucent", "<Orientations>horizontal</Orientations><Opacity>translucent", StringComparison.Ordinal);
        _harness.Start();

        _harness.Reload(_harness.Blocks.Replace(text, replacement, StringComparison.Ordinal));
        _harness.Frame(2);

        Assert.Equal(0, _harness.Meshing.VisualVersion);
        Assert.Single(_harness.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("blocks keep their previous look", StringComparison.Ordinal));
        Assert.NotEmpty(Mesh("block:example.world.grass"));
    }
}
