// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;

namespace Nobara.Network;

/// <summary>
/// The compression of a rotation into three components: the index of the
/// largest component on 2 bits, then the three others, each quantized on the
/// same number of bits. The largest component is computed back from the
/// others when the rotation is read.
/// </summary>
/// <remarks>
/// A unit quaternion and its opposite are the same rotation, so the
/// quaternion is negated when its largest component is negative: the
/// computed component is then always positive. The three written components
/// lie between minus and plus the inverse of the square root of two.
/// </remarks>
[HotPath]
public static class CompressedQuaternion
{
    /// <summary>The number of bits per component when a field does not give it.</summary>
    public const int DefaultBitsPerComponent = 12;

    /// <summary>The smallest number of bits per component.</summary>
    public const int MinBitsPerComponent = 2;

    /// <summary>The largest number of bits per component.</summary>
    public const int MaxBitsPerComponent = 20;

    private const float Bound = 0.70710677f;

    /// <summary>Gets the number of bits of a compressed rotation.</summary>
    /// <param name="bitsPerComponent">The number of bits per component, from <see cref="MinBitsPerComponent"/> to <see cref="MaxBitsPerComponent"/>.</param>
    /// <returns>Two bits more than three components.</returns>
    public static int BitCount(int bitsPerComponent) => 2 + (3 * bitsPerComponent);

    /// <summary>Gets the largest error on each of the three written components, before the rounding of single precision: half a step.</summary>
    /// <param name="bitsPerComponent">The number of bits per component.</param>
    /// <returns>The error. The computed component and the renormalization add an error of the same order.</returns>
    public static float MaxComponentError(int bitsPerComponent) => Bound / Steps(bitsPerComponent);

    /// <summary>Compresses a rotation.</summary>
    /// <param name="rotation">The rotation; any length but zero, normalized first.</param>
    /// <param name="bitsPerComponent">The number of bits per component.</param>
    /// <returns>The code, on <see cref="BitCount"/> bits: the index in its 2 lowest bits, then the components in the order X, Y, Z, W without the largest.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bitsPerComponent"/> is out of range.</exception>
    public static ulong Encode(Quaternion rotation, int bitsPerComponent)
    {
        CheckBits(bitsPerComponent);
        Quaternion q = Quaternion.Normalize(rotation);
        int largest = 0;
        float largestValue = MathF.Abs(q.X);
        for (int i = 1; i < 4; i++)
        {
            float value = MathF.Abs(q[i]);
            if (value > largestValue)
            {
                largest = i;
                largestValue = value;
            }
        }

        if (q[largest] < 0)
        {
            q = Quaternion.Negate(q);
        }

        uint steps = Steps(bitsPerComponent);
        ulong code = (ulong)largest;
        int shift = 2;
        for (int i = 0; i < 4; i++)
        {
            if (i == largest)
            {
                continue;
            }

            code |= (ulong)QuantizeComponent(q[i], steps) << shift;
            shift += bitsPerComponent;
        }

        return code;
    }

    /// <summary>Decompresses a rotation.</summary>
    /// <param name="code">The code; bits above <see cref="BitCount"/> are ignored.</param>
    /// <param name="bitsPerComponent">The number of bits per component.</param>
    /// <returns>A unit quaternion.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bitsPerComponent"/> is out of range.</exception>
    public static Quaternion Decode(ulong code, int bitsPerComponent)
    {
        CheckBits(bitsPerComponent);
        uint steps = Steps(bitsPerComponent);
        uint mask = (1u << bitsPerComponent) - 1;
        int largest = (int)(code & 3);
        int shift = 2;
        Quaternion q = default;
        float sum = 0;
        for (int i = 0; i < 4; i++)
        {
            if (i == largest)
            {
                continue;
            }

            float value = DequantizeComponent((uint)(code >> shift) & mask, steps);
            q[i] = value;
            sum += value * value;
            shift += bitsPerComponent;
        }

        q[largest] = MathF.Sqrt(MathF.Max(0f, 1f - sum));
        return Quaternion.Normalize(q);
    }

    // An even number of steps puts a code exactly on zero.
    private static uint Steps(int bitsPerComponent) => (1u << bitsPerComponent) - 2;

    private static uint QuantizeComponent(float value, uint steps)
    {
        float scaled = (Math.Clamp(value, -Bound, Bound) + Bound) / (2 * Bound) * steps;
        return Math.Min(steps, (uint)MathF.Round(scaled, MidpointRounding.AwayFromZero));
    }

    private static float DequantizeComponent(uint code, uint steps) => (code * (2 * Bound) / steps) - Bound;

    private static void CheckBits(int bitsPerComponent)
    {
        if (bitsPerComponent < MinBitsPerComponent || bitsPerComponent > MaxBitsPerComponent)
        {
            throw new ArgumentOutOfRangeException(nameof(bitsPerComponent), bitsPerComponent, "A compressed quaternion takes 2 to 20 bits per component.");
        }
    }
}
