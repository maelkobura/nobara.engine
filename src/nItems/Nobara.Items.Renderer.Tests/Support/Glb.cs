// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace Nobara.Items.Renderer.Tests.Support;

/// <summary>Writes the GLB files of the test game.</summary>
internal static class Glb
{
    /// <summary>A box, without material: its one slot is <c>default</c>. The texture covers each face once.</summary>
    /// <param name="min">The smallest corner.</param>
    /// <param name="max">The largest corner.</param>
    public static byte[] Box(Vector3 min, Vector3 max)
    {
        var positions = new List<float>();
        var normals = new List<float>();
        var texCoords = new List<float>();
        var indices = new List<ushort>();
        Vector3 center = (min + max) / 2, half = (max - min) / 2;
        foreach (Vector3 normal in (Vector3[])[Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ])
        {
            Vector3 up = normal.Y != 0 ? -Vector3.UnitZ : Vector3.UnitY;
            Vector3 right = Vector3.Cross(up, normal);
            ushort first = (ushort)(positions.Count / 3);
            foreach ((int x, int y) in ((int, int)[])[(-1, -1), (1, -1), (1, 1), (-1, 1)])
            {
                Vector3 point = center + (((normal + (right * x)) + (up * y)) * half);
                positions.AddRange([point.X, point.Y, point.Z]);
                normals.AddRange([normal.X, normal.Y, normal.Z]);
                texCoords.AddRange([(x + 1) / 2f, (1 - y) / 2f]);
            }

            indices.AddRange([first, (ushort)(first + 1), (ushort)(first + 2), first, (ushort)(first + 2), (ushort)(first + 3)]);
        }

        using var binary = new MemoryStream();
        foreach (float value in positions.Concat(normals).Concat(texCoords))
        {
            binary.Write(BitConverter.GetBytes(value));
        }

        foreach (ushort index in indices)
        {
            binary.Write(BitConverter.GetBytes(index));
        }

        string json = $$"""
            {"asset":{"version":"2.0"},"scene":0,"scenes":[{"nodes":[0]}],"nodes":[{"mesh":0}],
            "meshes":[{"primitives":[{"attributes":{"POSITION":0,"NORMAL":1,"TEXCOORD_0":2},"indices":3}]}],
            "buffers":[{"byteLength":840}],
            "bufferViews":[{"buffer":0,"byteOffset":0,"byteLength":288},{"buffer":0,"byteOffset":288,"byteLength":288},
            {"buffer":0,"byteOffset":576,"byteLength":192},{"buffer":0,"byteOffset":768,"byteLength":72}],
            "accessors":[{"bufferView":0,"componentType":5126,"count":24,"type":"VEC3","min":[{{Text(min)}}],"max":[{{Text(max)}}]},
            {"bufferView":1,"componentType":5126,"count":24,"type":"VEC3"},
            {"bufferView":2,"componentType":5126,"count":24,"type":"VEC2"},
            {"bufferView":3,"componentType":5123,"count":36,"type":"SCALAR"}]}
            """;
        return Pack(Encoding.UTF8.GetBytes(json), binary.ToArray());

        static string Text(Vector3 v) => string.Create(CultureInfo.InvariantCulture, $"{v.X},{v.Y},{v.Z}");
    }

    private static byte[] Pack(byte[] json, byte[] binary)
    {
        byte[] jsonChunk = Padded(json, (byte)' ');
        byte[] binaryChunk = Padded(binary, 0);
        using var glb = new MemoryStream();
        Write(glb, 0x46546C67u);
        Write(glb, 2u);
        Write(glb, (uint)(12 + 8 + jsonChunk.Length + 8 + binaryChunk.Length));
        Write(glb, (uint)jsonChunk.Length);
        Write(glb, 0x4E4F534Au);
        glb.Write(jsonChunk);
        Write(glb, (uint)binaryChunk.Length);
        Write(glb, 0x004E4942u);
        glb.Write(binaryChunk);
        return glb.ToArray();
    }

    private static byte[] Padded(byte[] bytes, byte padding)
    {
        var padded = new byte[(bytes.Length + 3) & ~3];
        Array.Fill(padded, padding);
        bytes.CopyTo(padded, 0);
        return padded;
    }

    private static void Write(Stream stream, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        stream.Write(bytes);
    }
}
