// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Core.Mathematics;

namespace Nobara.Network;

/// <summary>
/// Tells whether two values would be written identically, for the
/// differences that the network source generator writes: a field is sent
/// only when it would not be.
/// </summary>
/// <remarks>
/// Full floats are compared bit for bit; quantized ones by their codes, so a
/// change smaller than the precision is not sent.
/// </remarks>
[HotPath]
public static class NetComparison
{
    /// <summary>Compares two floats written on 32 bits.</summary>
    /// <param name="a">The first value.</param>
    /// <param name="b">The second value.</param>
    /// <returns><see langword="true"/> when both are written identically.</returns>
    public static bool Same(float a, float b) => BitConverter.SingleToUInt32Bits(a) == BitConverter.SingleToUInt32Bits(b);

    /// <summary>Compares two quantized floats.</summary>
    /// <param name="a">The first value.</param>
    /// <param name="b">The second value.</param>
    /// <param name="quantization">The quantization of both.</param>
    /// <returns><see langword="true"/> when both are written identically.</returns>
    public static bool Same(float a, float b, in QuantizedFloat quantization) => quantization.Quantize(a) == quantization.Quantize(b);

    /// <summary>Compares two doubles written on 64 bits.</summary>
    /// <param name="a">The first value.</param>
    /// <param name="b">The second value.</param>
    /// <returns><see langword="true"/> when both are written identically.</returns>
    public static bool Same(double a, double b) => BitConverter.DoubleToUInt64Bits(a) == BitConverter.DoubleToUInt64Bits(b);

    /// <summary>Compares two vectors written on 64 bits.</summary>
    /// <param name="a">The first value.</param>
    /// <param name="b">The second value.</param>
    /// <returns><see langword="true"/> when both are written identically.</returns>
    public static bool Same(Vector2 a, Vector2 b) => Same(a.X, b.X) && Same(a.Y, b.Y);

    /// <summary>Compares two quantized vectors.</summary>
    /// <param name="a">The first value.</param>
    /// <param name="b">The second value.</param>
    /// <param name="quantization">The quantization of each component.</param>
    /// <returns><see langword="true"/> when both are written identically.</returns>
    public static bool Same(Vector2 a, Vector2 b, in QuantizedFloat quantization) => Same(a.X, b.X, quantization) && Same(a.Y, b.Y, quantization);

    /// <summary>Compares two vectors written on 96 bits.</summary>
    /// <param name="a">The first value.</param>
    /// <param name="b">The second value.</param>
    /// <returns><see langword="true"/> when both are written identically.</returns>
    public static bool Same(Vector3 a, Vector3 b) => Same(a.X, b.X) && Same(a.Y, b.Y) && Same(a.Z, b.Z);

    /// <summary>Compares two quantized vectors.</summary>
    /// <param name="a">The first value.</param>
    /// <param name="b">The second value.</param>
    /// <param name="quantization">The quantization of each component.</param>
    /// <returns><see langword="true"/> when both are written identically.</returns>
    public static bool Same(Vector3 a, Vector3 b, in QuantizedFloat quantization)
        => Same(a.X, b.X, quantization) && Same(a.Y, b.Y, quantization) && Same(a.Z, b.Z, quantization);

    /// <summary>Compares two compressed rotations.</summary>
    /// <param name="a">The first value.</param>
    /// <param name="b">The second value.</param>
    /// <param name="bitsPerComponent">The number of bits per component of both.</param>
    /// <returns><see langword="true"/> when both are written identically.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bitsPerComponent"/> is out of range.</exception>
    public static bool Same(Quaternion a, Quaternion b, int bitsPerComponent)
        => CompressedQuaternion.Encode(AsWritten(a), bitsPerComponent) == CompressedQuaternion.Encode(AsWritten(b), bitsPerComponent);

    /// <summary>Compares two positions written without loss.</summary>
    /// <param name="a">The first value.</param>
    /// <param name="b">The second value.</param>
    /// <returns><see langword="true"/> when both are written identically.</returns>
    public static bool Same(WorldPosition a, WorldPosition b)
        => SameChunk(a, b) && Same(a.Local, b.Local);

    /// <summary>Compares two positions with their positions in the chunk quantized.</summary>
    /// <param name="a">The first value.</param>
    /// <param name="b">The second value.</param>
    /// <param name="local">The quantization of the position in the chunk of both.</param>
    /// <returns><see langword="true"/> when both are written identically.</returns>
    public static bool Same(WorldPosition a, WorldPosition b, in QuantizedFloat local)
        => SameChunk(a, b) && Same(a.Local, b.Local, local);

    // The writer writes the zero quaternion as the identity.
    private static Quaternion AsWritten(Quaternion value) => value.LengthSquared() < 1e-12f ? Quaternion.Identity : value;

    private static bool SameChunk(WorldPosition a, WorldPosition b)
        => a.ChunkX == b.ChunkX && a.ChunkY == b.ChunkY && a.ChunkZ == b.ChunkZ;
}
