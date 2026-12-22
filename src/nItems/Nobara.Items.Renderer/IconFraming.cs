// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;

namespace Nobara.Items.Renderer;

/// <summary>
/// The fixed views of icons, without perspective: from the bounds of what is
/// shown to the matrix that places it in the icon. The first row of the target
/// is the top of the icon, and closer points have a greater depth.
/// </summary>
internal static class IconFraming
{
    /// <summary>The part of the icon that a block or a model fills.</summary>
    private const float Fill = 0.94f;

    // Blocks turn their front to -Z: it shows on the left, the brighter of the two sides, under the top.
    private static readonly Vector3 s_towardBlock = Direction(azimuth: 225, elevation: 30);

    // Models face +Z, as glTF files do.
    private static readonly Vector3 s_towardModel = Direction(azimuth: 30, elevation: 20);

    /// <summary>Frames an item.</summary>
    /// <param name="look">What the item is shown as.</param>
    /// <param name="min">The smallest corner of its bounds.</param>
    /// <param name="max">The largest corner of its bounds.</param>
    /// <returns>The transform to clip space, for row vectors.</returns>
    public static Matrix4x4 Frame(ItemLook look, Vector3 min, Vector3 max)
    {
        switch (look)
        {
            case ItemLook.Block:
                // The cell of the block at least, so that a slab is smaller than a cube.
                return Frame(s_towardBlock, Vector3.Min(min, new Vector3(-0.5f)), Vector3.Max(max, new Vector3(0.5f)), Fill);
            case ItemLook.Model:
                return Frame(s_towardModel, min, max, Fill);
            default:
                return Frame(Vector3.UnitZ, min, max, 1);
        }
    }

    private static Matrix4x4 Frame(Vector3 toward, Vector3 min, Vector3 max, float fill)
    {
        Vector3 right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, toward));
        Vector3 up = Vector3.Cross(toward, right);
        var low = new Vector3(float.MaxValue);
        var high = new Vector3(float.MinValue);
        for (int corner = 0; corner < 8; corner++)
        {
            var point = new Vector3((corner & 1) == 0 ? min.X : max.X, (corner & 2) == 0 ? min.Y : max.Y, (corner & 4) == 0 ? min.Z : max.Z);
            var seen = new Vector3(Vector3.Dot(point, right), Vector3.Dot(point, up), Vector3.Dot(point, toward));
            low = Vector3.Min(low, seen);
            high = Vector3.Max(high, seen);
        }

        Vector3 center = (low + high) / 2;
        float scale = 2 * fill / Math.Max(Math.Max(high.X - low.X, high.Y - low.Y), 1e-6f);

        // Depths from 0.05 to 0.95, whatever the depth of the item.
        float depth = 0.9f / Math.Max(high.Z - low.Z, 1e-6f);
        return new Matrix4x4(
            right.X * scale, -up.X * scale, toward.X * depth, 0,
            right.Y * scale, -up.Y * scale, toward.Y * depth, 0,
            right.Z * scale, -up.Z * scale, toward.Z * depth, 0,
            -center.X * scale, center.Y * scale, 0.5f - (center.Z * depth), 1);
    }

    // From an azimuth around Y, 0 toward +Z and 90 toward +X, and a height over the horizon.
    private static Vector3 Direction(float azimuth, float elevation)
    {
        (float sinA, float cosA) = MathF.SinCos(float.DegreesToRadians(azimuth));
        (float sinE, float cosE) = MathF.SinCos(float.DegreesToRadians(elevation));
        return new Vector3(sinA * cosE, sinE, cosA * cosE);
    }
}
