// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;

namespace Nobara.ResourceCompiler;

/// <summary>Reads what a PNG image says about itself, without decoding it.</summary>
internal static class PngHeader
{
    private static ReadOnlySpan<byte> Signature => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Reads the size of a PNG image.</summary>
    /// <param name="file">The bytes of the file, or at least its first 24 bytes.</param>
    /// <param name="width">The width as the file gives it, in pixels; a malformed file may give a number below 1.</param>
    /// <param name="height">The height, in the same way.</param>
    /// <returns><see langword="false"/> when the bytes are not those of a PNG image.</returns>
    public static bool TryReadSize(ReadOnlySpan<byte> file, out int width, out int height)
    {
        // Signature, then the IHDR chunk: length, type, width, height.
        if (file.Length < 24 || !file[..8].SequenceEqual(Signature) || !file.Slice(12, 4).SequenceEqual("IHDR"u8))
        {
            width = 0;
            height = 0;
            return false;
        }

        width = BinaryPrimitives.ReadInt32BigEndian(file.Slice(16, 4));
        height = BinaryPrimitives.ReadInt32BigEndian(file.Slice(20, 4));
        return true;
    }
}
