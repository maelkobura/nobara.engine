// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.HotReload;
using Nobara.Renderer.Tests.Support;

namespace Nobara.Renderer.Tests;

/// <summary>Meshes and materials that a module makes from code, and the texels it reads on the CPU.</summary>
public sealed class CodeResourceTests : IDisposable
{
    private readonly RendererHarness _harness = new() { DevelopmentMode = true };
    private readonly string _folder;
    private readonly Engine _engine;

    public CodeResourceTests()
    {
        _folder = _harness.CopyResources();
        _engine = _harness.WithGame(RendererHarness.Compiled(_folder)).Start();
    }

    private IRenderResources Resources => _harness.Resources;

    public void Dispose()
    {
        _engine.Dispose();
        _harness.Dispose();
    }

    private static MeshDescription Square(RenderMaterial? material = null, float size = 1) => new()
    {
        Name = "example.kites/square",
        Positions = new Vector3[] { new(0, 0, 0), new(size, 0, 0), new(size, size, 0), new(0, size, 0) },
        TextureCoordinates = new Vector2[] { new(0, 1), new(1, 1), new(1, 0), new(0, 0) },
        Indices = new uint[] { 0, 1, 2, 0, 2, 3 },
        Parts = [new MeshPartDescription("sail", 0, 6, material)],
    };

    private MaterialDescription Leaves(float cutoff = 0.25f) => new()
    {
        Name = "example.kites/leaves",
        Shader = Resources.GetShader("shader:example.render.lit"),
        Variant = "Cutout",
        Mode = MaterialMode.Cutout,
        Textures = new Dictionary<string, RenderTexture> { ["Albedo"] = Resources.GetTexture("texture:example.render.leaves") },
        Parameters = new Dictionary<string, IReadOnlyList<float>> { ["AlphaCutoff"] = [cutoff] },
    };

    [Fact]
    public void AMeshMadeFromCodeHasItsBuffersItsPartsAndComputedNormalsAndTangents()
    {
        RenderMaterial dirt = Resources.GetMaterial("material:example.render.dirt");
        RenderMesh mesh = Resources.CreateMesh(Square(dirt));

        Assert.True(mesh.IsCreatedByCode);
        Assert.Equal("example.kites/square", mesh.ObjectId);
        Assert.Equal((4, 6), (mesh.VertexCount, mesh.IndexCount));
        Assert.Equal(4 * RenderMesh.VertexSize, mesh.VertexBuffer.Size);
        Assert.Equal((Vector3.Zero, new Vector3(1, 1, 0)), (mesh.BoundsMin, mesh.BoundsMax));
        Submesh part = Assert.Single(mesh.Submeshes);
        Assert.Equal(("sail", 0, 6), (part.Slot, part.FirstIndex, part.IndexCount));
        Assert.Same(dirt, part.Material);
        Assert.All(mesh.Geometry.Normals.ToArray(), n => Assert.Equal(Vector3.UnitZ, n));
        Assert.DoesNotContain(mesh, Resources.Meshes);
        Assert.False(Resources.TryGetMesh(mesh.ObjectId, out _));
    }

    [Fact]
    public void AnUpdatedMeshKeepsItsIdentityAndADestroyedOneIsRefused()
    {
        RenderMesh mesh = Resources.CreateMesh(Square());
        Graphics.GpuBuffer before = mesh.VertexBuffer;

        Resources.UpdateMesh(mesh, Square(size: 3));
        Assert.Equal(1, mesh.Version);
        Assert.Equal(new Vector3(3, 3, 0), mesh.BoundsMax);
        Assert.True(before.IsDisposed);

        Resources.DestroyMesh(mesh);
        Assert.True(mesh.VertexBuffer.IsDisposed);
        Assert.Throws<ArgumentException>(() => Resources.DestroyMesh(mesh));
        Assert.Throws<ArgumentException>(() => Resources.UpdateMesh(mesh, Square()));
        Assert.Throws<ArgumentException>(() => Resources.DestroyMesh(Resources.GetMesh("mesh:example.render.crate")));
    }

    [Fact]
    public void ADescriptionThatDoesNotFormTrianglesIsRefused()
    {
        MeshDescription With(uint[] indices, MeshPartDescription? part = null, Vector3[]? normals = null) => new()
        {
            Name = "wrong",
            Positions = new Vector3[3],
            Normals = normals,
            Indices = indices,
            Parts = [part ?? new MeshPartDescription("all", 0, indices.Length, null)],
        };

        Assert.Throws<ArgumentException>(() => Resources.CreateMesh(With([])));
        Assert.Throws<ArgumentException>(() => Resources.CreateMesh(With([0, 1])));
        Assert.Throws<ArgumentException>(() => Resources.CreateMesh(With([0, 1, 3])));
        Assert.Throws<ArgumentException>(() => Resources.CreateMesh(With([0, 1, 2], new MeshPartDescription("over", 0, 6, null))));
        Assert.Throws<ArgumentException>(() => Resources.CreateMesh(With([0, 1, 2], normals: new Vector3[2])));
    }

    [Fact]
    public void AMaterialMadeFromCodeBindsWhatAResourceWould()
    {
        RenderMaterial expected = Resources.GetMaterial("material:example.render.leaves");
        RenderMaterial material = Resources.CreateMaterial(Leaves());

        Assert.True(material.IsCreatedByCode);
        Assert.Same(expected.Shader, material.Shader);
        Assert.Same(expected.Program, material.Program);
        Assert.Equal(MaterialMode.Cutout, material.Mode);
        Assert.Equal(expected.ParameterData.ToArray(), material.ParameterData.ToArray());
        Assert.DoesNotContain(material, Resources.Materials);

        Resources.DestroyMaterial(material);
        Assert.True(material.ResourceSet!.IsDisposed);
        Assert.Throws<ArgumentException>(() => Resources.DestroyMaterial(material));
        Assert.Throws<ArgumentException>(() => Resources.DestroyMaterial(expected));
    }

    [Fact]
    public void AMaterialThatDoesNotFitItsShaderIsRefusedWithItsName()
    {
        var wrong = new MaterialDescription { Name = "example.kites/bare", Shader = Resources.GetShader("shader:example.render.lit") };

        RenderResourceException exception = Assert.Throws<RenderResourceException>(() => Resources.CreateMaterial(wrong));

        Assert.StartsWith("example.kites/bare: ", Assert.Single(exception.Problems), StringComparison.Ordinal);
    }

    [Fact]
    public void AReloadedShaderBuildsTheMaterialsMadeFromCodeAgain()
    {
        using ResourceWatcher watcher = _harness.Watcher(_engine, _folder);
        RenderMaterial material = Resources.CreateMaterial(Leaves());
        string source = Path.Combine(_folder, "Shaders", "lit.frag");
        File.WriteAllText(source, File.ReadAllText(source).Replace("0.5 + 0.5 * normal.z", "0.25 + 0.75 * normal.z", StringComparison.Ordinal));

        Assert.True(watcher.Compile(RendererHarness.Game));
        _engine.MainContext.RunFrame();

        Assert.Equal(1, material.Version);
        Assert.False(material.ResourceSet!.IsDisposed);
        Assert.Same(material.Shader.MaterialLayout, material.ResourceSet.Layout);
    }
}
