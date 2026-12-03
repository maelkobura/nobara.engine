// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Network;

/// <summary>
/// The quantization of a value between two bounds: the value is written as a
/// whole number of steps from <see cref="Min"/>, so it takes
/// <see cref="BitCount"/> bits instead of 32.
/// </summary>
/// <remarks>
/// <para>
/// The interval from <see cref="Min"/> to <see cref="Max"/> is cut into
/// <see cref="Steps"/> equal steps, the smallest number of steps no wider than
/// the precision, give or take one part in a million so that a decimal
/// precision such as 0.01 gives a round count of steps. When the precision
/// divides the interval, the steps are the precision, so its multiples come
/// back exactly, up to the rounding of single precision. A value is rounded to the nearest step, so a value within
/// the bounds comes back with an error of at most <see cref="MaxError"/>, half
/// a step, plus the rounding of single precision. A value out of the bounds
/// is clamped to them first.
/// </para>
/// <para>
/// The network source generator computes the same steps from the arguments of
/// <see cref="NetQuantizeAttribute"/>.
/// </para>
/// </remarks>
[HotPath]
public readonly struct QuantizedFloat
{
    /// <summary>The largest number of bits of a quantized value.</summary>
    public const int MaxBitCount = 32;

    /// <summary>Initializes a quantization.</summary>
    /// <param name="min">The smallest value; finite.</param>
    /// <param name="max">The largest value; finite and greater than <paramref name="min"/>.</param>
    /// <param name="precision">The largest step; finite and greater than zero.</param>
    /// <exception cref="ArgumentOutOfRangeException">The bounds or the precision are not valid, or the quantization takes more than <see cref="MaxBitCount"/> bits.</exception>
    public QuantizedFloat(float min, float max, float precision)
    {
        if (!float.IsFinite(min) || !float.IsFinite(max) || !(max > min))
        {
            throw new ArgumentOutOfRangeException(nameof(max), max, "The bounds must be finite, and the largest value greater than the smallest.");
        }

        if (!float.IsFinite(precision) || !(precision > 0f))
        {
            throw new ArgumentOutOfRangeException(nameof(precision), precision, "The precision must be finite and greater than zero.");
        }

        double needed = ComputeSteps(min, max, precision);
        if (needed > uint.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(precision), precision, "The quantization takes more than 32 bits.");
        }

        Min = min;
        Max = max;
        Precision = precision;
        Steps = (uint)needed;
        BitCount = BitsFor(Steps);
        Step = ((double)max - min) / Steps;
    }

    /// <summary>Gets the smallest value.</summary>
    public float Min { get; }

    /// <summary>Gets the largest value.</summary>
    public float Max { get; }

    /// <summary>Gets the precision asked for: the largest step.</summary>
    public float Precision { get; }

    /// <summary>Gets the number of steps between the bounds; a written code goes from 0 to this number, and a larger code is malformed.</summary>
    public uint Steps { get; }

    /// <summary>Gets the number of bits of a written code.</summary>
    public int BitCount { get; }

    /// <summary>Gets the width of a step, no wider than <see cref="Precision"/> give or take one part in a million.</summary>
    public double Step { get; }

    /// <summary>Gets the largest error on a value within the bounds, before the rounding of single precision: half a step.</summary>
    public double MaxError => Step / 2;

    /// <summary>Gets the code of a value: its number of steps from <see cref="Min"/>.</summary>
    /// <param name="value">The value; clamped to the bounds. Not a number gives the code of <see cref="Min"/>.</param>
    /// <returns>The code, from 0 to <see cref="Steps"/>.</returns>
    public uint Quantize(float value)
    {
        if (!(value > Min))
        {
            return 0;
        }

        if (value >= Max)
        {
            return Steps;
        }

        double code = Math.Round(((double)value - Min) / Step, MidpointRounding.AwayFromZero);
        return code >= Steps ? Steps : (uint)code;
    }

    /// <summary>Gets the value of a code.</summary>
    /// <param name="code">The code, from 0 to <see cref="Steps"/>; larger codes give <see cref="Max"/>.</param>
    /// <returns>The value.</returns>
    public float Dequantize(uint code) => code >= Steps ? Max : (float)(Min + (code * Step));

    /// <summary>Gets the number of steps of a quantization, as the network source generator computes it.</summary>
    internal static double ComputeSteps(float min, float max, float precision)
    {
        // A precision such as 0.01 is slightly smaller in single precision: the tolerance of one part in a
        // million keeps its count of steps round, 2000 from -10 to 10, instead of adding one.
        double ratio = ((double)max - min) / precision;
        return Math.Max(1d, Math.Ceiling(ratio * (1d - 1e-6)));
    }

    /// <summary>Gets the number of bits that hold the values from 0 to a value.</summary>
    /// <param name="max">The largest value.</param>
    /// <returns>The number of bits, 0 for 0.</returns>
    internal static int BitsFor(ulong max) => 64 - System.Numerics.BitOperations.LeadingZeroCount(max);
}
