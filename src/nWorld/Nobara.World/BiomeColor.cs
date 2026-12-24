// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;

namespace Nobara.World;

/// <summary>A color of a biome, in sRGB, 8 bits per channel. It multiplies the color of a texture.</summary>
/// <param name="R">The red channel.</param>
/// <param name="G">The green channel.</param>
/// <param name="B">The blue channel.</param>
public readonly record struct BiomeColor(byte R, byte G, byte B)
{
    /// <summary>Gets white, which leaves a texture as it is.</summary>
    public static BiomeColor White => new(255, 255, 255);

    /// <summary>Reads a color.</summary>
    /// <param name="text">The text: <c>#79C05A</c>, in uppercase or lowercase.</param>
    /// <param name="color">The color, or white when the text is not a color.</param>
    /// <returns><see langword="true"/> when the text is a color.</returns>
    public static bool TryParse(string? text, out BiomeColor color)
    {
        color = White;
        if (text is not { Length: 7 } || text[0] != '#' || !uint.TryParse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint value))
        {
            return false;
        }

        color = new BiomeColor((byte)(value >> 16), (byte)(value >> 8), (byte)value);
        return true;
    }

    /// <summary>Returns the color as a resource writes it.</summary>
    /// <returns>For example <c>#79C05A</c>.</returns>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"#{R:X2}{G:X2}{B:X2}");
}
