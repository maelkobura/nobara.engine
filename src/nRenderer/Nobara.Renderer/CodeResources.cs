// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;

namespace Nobara.Renderer;

/// <summary>The triangles of a mesh that a module computes, for <see cref="IRenderResources.CreateMesh"/>. nRenderer copies them.</summary>
public sealed class MeshDescription
{
    /// <summary>Gets the name, for messages and capture tools, such as <c>example.kites/red</c>; it becomes <see cref="RenderMesh.ObjectId"/>.</summary>
    public required string Name { get; init; }

    /// <summary>Gets the position of each vertex.</summary>
    public required ReadOnlyMemory<Vector3> Positions { get; init; }

    /// <summary>Gets the normal of each vertex, or nothing to compute them from the triangles.</summary>
    public ReadOnlyMemory<Vector3> Normals { get; init; }

    /// <summary>Gets the texture coordinates of each vertex, or nothing for (0, 0); (0, 0) is the first texel of the first row of the image.</summary>
    public ReadOnlyMemory<Vector2> TextureCoordinates { get; init; }

    /// <summary>Gets the indices, three per triangle, counterclockwise seen from the front.</summary>
    public required ReadOnlyMemory<uint> Indices { get; init; }

    /// <summary>Gets the parts, each drawn with one material.</summary>
    public required IReadOnlyList<MeshPartDescription> Parts { get; init; }
}

/// <summary>A part of a <see cref="MeshDescription"/>: whole triangles drawn with one material.</summary>
/// <param name="Slot">The name of the part.</param>
/// <param name="FirstIndex">The first index of the part.</param>
/// <param name="IndexCount">The number of indices.</param>
/// <param name="Material">The material, or <see langword="null"/> when the objects made of the mesh give it.</param>
public sealed record MeshPartDescription(string Slot, int FirstIndex, int IndexCount, RenderMaterial? Material);

/// <summary>A material that a module makes from code, for <see cref="IRenderResources.CreateMaterial"/>: what a <c>Material</c> resource declares.</summary>
public sealed class MaterialDescription
{
    /// <summary>Gets the name, for messages and capture tools; it becomes <see cref="RenderMaterial.ObjectId"/>.</summary>
    public required string Name { get; init; }

    /// <summary>Gets the shader.</summary>
    public required RenderShader Shader { get; init; }

    /// <summary>Gets the variant of the shader; empty for the shader as written.</summary>
    public string Variant { get; init; } = string.Empty;

    /// <summary>Gets the render mode; opaque by default.</summary>
    public MaterialMode Mode { get; init; }

    /// <summary>Gets the textures, by the names the shader declares.</summary>
    public IReadOnlyDictionary<string, RenderTexture> Textures { get; init; } = new Dictionary<string, RenderTexture>();

    /// <summary>Gets the values of parameters, by the names the shader declares; the others keep their default.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<float>> Parameters { get; init; } = new Dictionary<string, IReadOnlyList<float>>();
}
