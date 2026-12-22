// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;

namespace Nobara.Items.Renderer;

/// <summary>The triangles of an extruded sprite: the front and the back first, then the sides.</summary>
internal sealed record ExtrudedSprite(Vector3[] Positions, Vector3[] Normals, Vector2[] TextureCoordinates, uint[] Indices);

/// <summary>
/// Gives thickness to a sprite: its image on the front and on the back, cut
/// out by the shader, and a side along each edge between an opaque texel and a
/// transparent one, holes included.
/// </summary>
internal static class SpriteExtruder
{
    /// <summary>Extrudes an image.</summary>
    /// <param name="texels">The texels, 4 bytes each, first row at the top.</param>
    /// <param name="width">The width of the image.</param>
    /// <param name="height">The height of the image.</param>
    /// <param name="threshold">The alpha, from 0 to 1, from which a texel is opaque.</param>
    /// <param name="thickness">The thickness, where the longest side of the image measures 1.</param>
    /// <returns>The sprite centered on the origin, facing +Z; <see langword="null"/> when no texel is opaque.</returns>
    public static ExtrudedSprite? Extrude(ReadOnlySpan<byte> texels, int width, int height, float threshold, float thickness)
    {
        var opaque = new bool[width * height];
        bool any = false;
        for (int i = 0; i < opaque.Length; i++)
        {
            opaque[i] = texels[(i * 4) + 3] >= threshold * 255;
            any |= opaque[i];
        }

        if (!any)
        {
            return null;
        }

        var builder = new Builder(width, height, thickness);
        builder.AddFaces();

        // Along each column, the runs of texels whose left or right neighbor is transparent, then along each row.
        for (int x = 0; x < width; x++)
        {
            foreach (int side in (ReadOnlySpan<int>)[-1, 1])
            {
                for (int y = 0; y < height; y++)
                {
                    int start = y;
                    while (y < height && IsEdge(x, y, side, 0))
                    {
                        y++;
                    }

                    if (y > start)
                    {
                        builder.AddVertical(x, side, start, y);
                    }
                }
            }
        }

        for (int y = 0; y < height; y++)
        {
            foreach (int side in (ReadOnlySpan<int>)[-1, 1])
            {
                for (int x = 0; x < width; x++)
                {
                    int start = x;
                    while (x < width && IsEdge(x, y, 0, side))
                    {
                        x++;
                    }

                    if (x > start)
                    {
                        builder.AddHorizontal(y, side, start, x);
                    }
                }
            }
        }

        return builder.Build();

        bool IsOpaque(int x, int y) => (uint)x < (uint)width && (uint)y < (uint)height && opaque[(y * width) + x];

        bool IsEdge(int x, int y, int dx, int dy) => IsOpaque(x, y) && !IsOpaque(x + dx, y + dy);
    }

    private sealed class Builder(int width, int height, float thickness)
    {
        private readonly float _texel = 1f / Math.Max(width, height);
        private readonly float _depth = thickness / 2;
        private readonly List<Vector3> _positions = [];
        private readonly List<Vector3> _normals = [];
        private readonly List<Vector2> _textureCoordinates = [];
        private readonly List<uint> _indices = [];

        public void AddFaces()
        {
            Vector2 topLeft = At(0, 0), bottomRight = At(width, height);
            Quad(
                Vector3.UnitZ,
                new Vector3(topLeft.X, bottomRight.Y, _depth), new Vector3(bottomRight.X, bottomRight.Y, _depth),
                new Vector3(bottomRight.X, topLeft.Y, _depth), new Vector3(topLeft.X, topLeft.Y, _depth),
                new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0), new Vector2(0, 0));
            Quad(
                -Vector3.UnitZ,
                new Vector3(bottomRight.X, bottomRight.Y, -_depth), new Vector3(topLeft.X, bottomRight.Y, -_depth),
                new Vector3(topLeft.X, topLeft.Y, -_depth), new Vector3(bottomRight.X, topLeft.Y, -_depth),
                new Vector2(1, 1), new Vector2(0, 1), new Vector2(0, 0), new Vector2(1, 0));
        }

        // A side samples the middle of its texels across the edge, so that no filter reaches the transparent ones.
        public void AddVertical(int x, int side, int from, int to)
        {
            Vector2 top = At(side < 0 ? x : x + 1, from), bottom = At(side < 0 ? x : x + 1, to);
            float u = (x + 0.5f) / width, v0 = (float)from / height, v1 = (float)to / height;
            float near = side * _depth;
            Quad(
                new Vector3(side, 0, 0),
                new Vector3(bottom, near), new Vector3(bottom, -near), new Vector3(top, -near), new Vector3(top, near),
                new Vector2(u, v1), new Vector2(u, v1), new Vector2(u, v0), new Vector2(u, v0));
        }

        public void AddHorizontal(int y, int side, int from, int to)
        {
            Vector2 left = At(from, side < 0 ? y : y + 1), right = At(to, side < 0 ? y : y + 1);
            float v = (y + 0.5f) / height, u0 = (float)from / width, u1 = (float)to / width;
            float near = -side * _depth;
            Quad(
                new Vector3(0, -side, 0),
                new Vector3(left, near), new Vector3(right, near), new Vector3(right, -near), new Vector3(left, -near),
                new Vector2(u0, v), new Vector2(u1, v), new Vector2(u1, v), new Vector2(u0, v));
        }

        public ExtrudedSprite Build() => new([.. _positions], [.. _normals], [.. _textureCoordinates], [.. _indices]);

        // From texels, rows down, to the space of the mesh, Y up.
        private Vector2 At(int x, int y) => new((x - (width / 2f)) * _texel, ((height / 2f) - y) * _texel);

        private void Quad(Vector3 normal, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector2 ta, Vector2 tb, Vector2 tc, Vector2 td)
        {
            uint first = (uint)_positions.Count;
            _positions.AddRange([a, b, c, d]);
            _normals.AddRange([normal, normal, normal, normal]);
            _textureCoordinates.AddRange([ta, tb, tc, td]);
            _indices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
        }
    }
}
