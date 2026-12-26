// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Blocks;
using Nobara.Renderer;

namespace Nobara.Voxel.Renderer;

/// <summary>The triangles of a block that share a texture, a category, and a tint, from <see cref="IVoxelMeshing.MeshBlock"/>.</summary>
public sealed class BlockGeometryPart
{
    internal BlockGeometryPart(TextureLocation texture, ChunkCategory category, Vector3 tint, Vector3[] positions, Vector3[] normals, Vector2[] textureCoordinates, uint[] indices)
    {
        Texture = texture;
        Category = category;
        Tint = tint;
        Positions = positions;
        Normals = normals;
        TextureCoordinates = textureCoordinates;
        Indices = indices;
    }

    /// <summary>Gets the texture.</summary>
    public TextureLocation Texture { get; }

    /// <summary>Gets the category: opaque, cut out, or transparent.</summary>
    public ChunkCategory Category { get; }

    /// <summary>Gets the tint, a linear color that multiplies the texture; white without a tint.</summary>
    public Vector3 Tint { get; }

    /// <summary>Gets the positions, in the coordinates of the cell.</summary>
    public ReadOnlyMemory<Vector3> Positions { get; }

    /// <summary>Gets the normals, of length 1.</summary>
    public ReadOnlyMemory<Vector3> Normals { get; }

    /// <summary>Gets the texture coordinates, in units of the texture.</summary>
    public ReadOnlyMemory<Vector2> TextureCoordinates { get; }

    /// <summary>Gets the indices, three per triangle, counterclockwise seen from the front.</summary>
    public ReadOnlyMemory<uint> Indices { get; }
}

/// <summary>Meshes one block alone, with the mesher of chunks: a copy of a chunk that holds nothing else.</summary>
internal static class SingleBlockMesher
{
    // The block is in the middle of the chunk, so that the cells of a multi-block fit around it.
    private const int Center = VoxelCoordinates.ChunkSize / 2;

    public static IReadOnlyList<BlockGeometryPart> Mesh(MeshWork work, BlockVisuals visuals, IBlockRegistry blocks, IMultiBlockRegistry multiBlocks, uint state)
    {
        MeshInput input = work.Input;
        Array.Clear(input.States);
        input.Instances.Clear();
        input.HasLight = false;
        input.Tints = null;
        if (multiBlocks.IsMultiBlock(state) && multiBlocks.IsOrigin(state))
        {
            StateProperty part = blocks.TypeOf(state).GetProperty("part");
            IReadOnlyList<BlockCell> cells = multiBlocks.GetFootprint(state);
            for (int i = 0; i < cells.Count; i++)
            {
                Place(input, visuals, cells[i], blocks.With(state, part, i));
            }
        }
        else
        {
            Place(input, visuals, default, state);
        }

        work.Mesher.Mesh(input, visuals, work.Output);
        input.Instances.Clear();
        return Split(work.Output, visuals);
    }

    private static void Place(MeshInput input, BlockVisuals visuals, BlockCell offset, uint state)
    {
        int x = Center + offset.X, y = Center + offset.Y, z = Center + offset.Z;
        if ((uint)x >= VoxelCoordinates.ChunkSize || (uint)y >= VoxelCoordinates.ChunkSize || (uint)z >= VoxelCoordinates.ChunkSize)
        {
            return;
        }

        int cell = MeshInput.Index(x, y, z);
        input.States[cell] = state;
        if ((visuals.Occludes(state) & BlockVisuals.InstanceBit) != 0)
        {
            input.Instances.Add(new InstanceCell(cell, 0, BlockDataView.Empty));
        }
    }

    // The vertices of a chunk carry their texture and tint: the triangles are sorted into one part for each.
    private static List<BlockGeometryPart> Split(MeshOutput output, BlockVisuals visuals)
    {
        ReadOnlySpan<ChunkVertex> vertices = output.Vertices;
        var parts = new Dictionary<(TextureLocation Texture, ChunkCategory Category, int Tint), PartBuilder>();
        var order = new List<PartBuilder>();
        foreach (ChunkCategory category in (ReadOnlySpan<ChunkCategory>)[ChunkCategory.Opaque, ChunkCategory.Cutout, ChunkCategory.Transparent])
        {
            foreach (uint index in output.Indices(category))
            {
                ref readonly ChunkVertex vertex = ref vertices[(int)index];
                var key = (vertex.Texture, category, vertex.Tint);
                if (!parts.TryGetValue(key, out PartBuilder? part))
                {
                    part = new PartBuilder(vertex.Texture, category, visuals.Tints[vertex.Tint]);
                    parts.Add(key, part);
                    order.Add(part);
                }

                part.Add(index, vertex);
            }
        }

        return [.. order.Select(p => p.Build())];
    }

    private sealed class PartBuilder(TextureLocation texture, ChunkCategory category, Vector3 tint)
    {
        private readonly Dictionary<uint, uint> _placed = [];
        private readonly List<Vector3> _positions = [];
        private readonly List<Vector3> _normals = [];
        private readonly List<Vector2> _textureCoordinates = [];
        private readonly List<uint> _indices = [];

        public void Add(uint source, in ChunkVertex vertex)
        {
            if (!_placed.TryGetValue(source, out uint index))
            {
                index = (uint)_positions.Count;
                _placed.Add(source, index);
                _positions.Add(vertex.Position - new Vector3(Center));
                _normals.Add(vertex.Normal == ChunkNormal.None ? Vector3.Zero : BlockVisuals.Normal((int)vertex.Normal));
                _textureCoordinates.Add(vertex.TextureCoordinates);
            }

            _indices.Add(index);
        }

        public BlockGeometryPart Build()
        {
            // A chunk vertex keeps the normals along an axis only: the others come from the triangles.
            var computed = new Vector3[_normals.Count];
            for (int i = 0; i < _indices.Count; i += 3)
            {
                int a = (int)_indices[i], b = (int)_indices[i + 1], c = (int)_indices[i + 2];
                Vector3 face = Vector3.Cross(_positions[b] - _positions[a], _positions[c] - _positions[a]);
                computed[a] += face;
                computed[b] += face;
                computed[c] += face;
            }

            for (int i = 0; i < computed.Length; i++)
            {
                if (_normals[i] != Vector3.Zero)
                {
                    computed[i] = _normals[i];
                }
                else
                {
                    computed[i] = computed[i] == Vector3.Zero ? Vector3.UnitY : Vector3.Normalize(computed[i]);
                }
            }

            return new BlockGeometryPart(texture, category, tint, [.. _positions], computed, [.. _textureCoordinates], [.. _indices]);
        }
    }
}
