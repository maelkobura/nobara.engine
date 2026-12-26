// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using Nobara.ResourceCompiler;

namespace Nobara.Cli;

/// <summary>Turns the PNG icon of a game into an <c>.ico</c> file, which holds the PNG as it is.</summary>
internal static class IconFile
{
    /// <summary>Wraps a PNG image in an icon file.</summary>
    /// <param name="png">The bytes of the PNG file.</param>
    /// <param name="error">Why the image cannot be used, when it cannot.</param>
    /// <returns>The icon file, or <see langword="null"/>.</returns>
    public static byte[]? FromPng(byte[] png, out string? error)
    {
        if (!PngHeader.TryReadSize(png, out int width, out int height))
        {
            error = "it is not a PNG image";
            return null;
        }

        if (width is < 1 or > 256 || height is < 1 or > 256)
        {
            error = $"it is {width}x{height} pixels; an icon is at most 256x256";
            return null;
        }

        // ICONDIR (6 bytes), one ICONDIRENTRY (16 bytes), then the image.
        var icon = new byte[22 + png.Length];
        Span<byte> span = icon;
        BinaryPrimitives.WriteUInt16LittleEndian(span[2..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(span[4..], 1);
        span[6] = (byte)(width == 256 ? 0 : width);
        span[7] = (byte)(height == 256 ? 0 : height);
        BinaryPrimitives.WriteUInt16LittleEndian(span[10..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(span[12..], 32);
        BinaryPrimitives.WriteUInt32LittleEndian(span[14..], (uint)png.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(span[18..], 22);
        png.CopyTo(span[22..]);
        error = null;
        return icon;
    }
}
