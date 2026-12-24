// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.CompilerServices;
using Nobara.Core;

namespace Nobara.World;

/// <summary>
/// Mathematical functions that give the same bits on every processor, for the
/// code that generates the world.
/// </summary>
/// <remarks>
/// The functions use only the basic operations of IEEE 754 and integers. In
/// <c>double</c>, the error of <c>Sin</c>, <c>Cos</c>, <c>Exp</c>, <c>Log</c>,
/// and <c>Pow</c> is below one unit in the last place; in <c>float</c>, they are
/// calculated in <c>double</c> then rounded, which is off by at most 0.5001 unit.
/// The interpolations state their own error. The functions allocate nothing and
/// may be called from any thread.
/// </remarks>
[HotPath]
public static class DeterministicMath
{
    private const double InverseLn2 = 1.4426950408889634;

    // ln 2 in two parts: the first has 42 bits, so that its product by an exponent is exact.
    private const double Ln2High = 0.6931471805598903;
    private const double Ln2Low = 5.497923018708371e-14;

    private const double HalfPiHigh = 1.5707963267948966;
    private const double HalfPiLow = 6.123233995736766e-17;
    private const double QuarterPi = HalfPiHigh / 2;

    private const double ThirdHigh = 0.3333333333333333;
    private const double ThirdLow = 1.850371707708594e-17;

    private const double FifthHigh = 0.2;
    private const double FifthLow = -1.1102230246251566e-17;

    /// <summary>The bits of 2/π after the binary point, after 64 zeros: enough for the largest <c>double</c>.</summary>
    private static readonly ImmutableArray<ulong> TwoOverPi =
    [
        0x0, 0xA2F9836E4E441529, 0xFC2757D1F534DDC0, 0xDB6295993C439041, 0xFE5163ABDEBBC561, 0xB7246E3A424DD2E0, 0x06492EEA09D1921C,
        0xFE1DEB1CB129A73E, 0xE88235F52EBB4484, 0xE99C7026B45F7E41, 0x3991D639835339F4, 0x9C845F8BBDF9283B, 0x1FF897FFDE05980F,
        0xEF2F118B5A0A6D1F, 0x6D367ECF27CB09B7, 0x4F463F669E5FEA2D, 0x7527BAC7EBE5F17B, 0x3D0739F78A5292EA, 0x6BFB5FB11F8D5D08,
        0x56033046FC7B6BAB, 0xF0CFBC209AF4361D,
    ];

    /// <summary>Returns the sine of an angle.</summary>
    /// <param name="x">The angle, in radians, of any size.</param>
    /// <returns>A value from -1 to 1, or <c>NaN</c> when the angle is infinite or <c>NaN</c>.</returns>
    public static double Sin(double x)
    {
        if (!double.IsFinite(x))
        {
            return double.NaN;
        }

        int quadrant = ReduceAngle(x, out double high, out double low);
        double value = (quadrant & 1) == 0 ? SinNearZero(high, low) : CosNearZero(high, low);
        return (quadrant & 2) == 0 ? value : -value;
    }

    /// <summary>Returns the cosine of an angle.</summary>
    /// <param name="x">The angle, in radians, of any size.</param>
    /// <returns>A value from -1 to 1, or <c>NaN</c> when the angle is infinite or <c>NaN</c>.</returns>
    public static double Cos(double x)
    {
        if (!double.IsFinite(x))
        {
            return double.NaN;
        }

        int quadrant = ReduceAngle(x, out double high, out double low);
        double value = (quadrant & 1) == 0 ? CosNearZero(high, low) : SinNearZero(high, low);
        return ((quadrant + 1) & 2) == 0 ? value : -value;
    }

    /// <summary>Returns e raised to a power.</summary>
    /// <param name="x">The power.</param>
    /// <returns>A value from 0 to infinity: infinity above about 709.78, 0 below about -745.13. <c>NaN</c> gives <c>NaN</c>.</returns>
    public static double Exp(double x) => double.IsNaN(x) ? double.NaN : ExpOfSum(x, 0);

    /// <summary>Returns the natural logarithm of a number.</summary>
    /// <param name="x">The number.</param>
    /// <returns>The logarithm, negative infinity for 0, or <c>NaN</c> when the number is negative or <c>NaN</c>.</returns>
    public static double Log(double x)
    {
        if (double.IsNaN(x) || x < 0)
        {
            return double.NaN;
        }

        if (x == 0)
        {
            return double.NegativeInfinity;
        }

        if (double.IsPositiveInfinity(x))
        {
            return x;
        }

        LogAsSum(x, out double high, out double low);
        return high + low;
    }

    /// <summary>Returns a number raised to a power.</summary>
    /// <param name="x">The number.</param>
    /// <param name="y">The power.</param>
    /// <returns>
    /// The power, with the special cases of IEEE 754: 1 when <paramref name="y"/>
    /// is 0 or <paramref name="x"/> is 1, and <c>NaN</c> when <paramref name="x"/>
    /// is negative and finite and <paramref name="y"/> is finite and not an integer.
    /// </returns>
    public static double Pow(double x, double y)
    {
        if (y == 0 || x == 1)
        {
            return 1;
        }

        if (double.IsNaN(x) || double.IsNaN(y))
        {
            return double.NaN;
        }

        double magnitude = Math.Abs(x);
        if (double.IsInfinity(y))
        {
            return magnitude == 1 ? 1 : (magnitude > 1) == (y > 0) ? double.PositiveInfinity : 0;
        }

        bool isInteger = Math.Floor(y) == y;
        bool isOdd = isInteger && Math.Abs(y) < 9007199254740992 && ((long)y & 1) != 0;
        double sign = double.IsNegative(x) && isOdd ? -1 : 1;
        if (magnitude == 0 || double.IsInfinity(magnitude))
        {
            return sign * ((magnitude == 0) == (y > 0) ? 0 : double.PositiveInfinity);
        }

        if (x < 0 && !isInteger)
        {
            return double.NaN;
        }

        return magnitude == 1 ? sign : sign * PowOfPositive(magnitude, y);
    }

    /// <summary>Returns the sine of an angle.</summary>
    /// <param name="x">The angle, in radians, of any size.</param>
    /// <returns>A value from -1 to 1, or <c>NaN</c> when the angle is infinite or <c>NaN</c>.</returns>
    public static float Sin(float x) => (float)Sin((double)x);

    /// <summary>Returns the cosine of an angle.</summary>
    /// <param name="x">The angle, in radians, of any size.</param>
    /// <returns>A value from -1 to 1, or <c>NaN</c> when the angle is infinite or <c>NaN</c>.</returns>
    public static float Cos(float x) => (float)Cos((double)x);

    /// <summary>Returns e raised to a power.</summary>
    /// <param name="x">The power.</param>
    /// <returns>A value from 0 to infinity: infinity above about 88.72, 0 below about -103.97. <c>NaN</c> gives <c>NaN</c>.</returns>
    public static float Exp(float x) => (float)Exp((double)x);

    /// <summary>Returns the natural logarithm of a number.</summary>
    /// <param name="x">The number.</param>
    /// <returns>The logarithm, negative infinity for 0, or <c>NaN</c> when the number is negative or <c>NaN</c>.</returns>
    public static float Log(float x) => (float)Log((double)x);

    /// <summary>Returns a number raised to a power.</summary>
    /// <param name="x">The number.</param>
    /// <param name="y">The power.</param>
    /// <returns>The power, with the same special cases as <see cref="Pow(double, double)"/>.</returns>
    public static float Pow(float x, float y) => (float)Pow((double)x, (double)y);

    /// <summary>Returns the value at a point between two values, on a straight line.</summary>
    /// <param name="start">The value at 0, returned exactly there.</param>
    /// <param name="end">The value at 1, returned exactly there.</param>
    /// <param name="amount">The point. Outside 0 to 1, the line goes on.</param>
    /// <returns>The value, with one rounding for each of its three operations and for <c>1 - amount</c>.</returns>
    public static double Lerp(double start, double end, double amount) => (start * (1 - amount)) + (end * amount);

    /// <inheritdoc cref="Lerp(double, double, double)"/>
    public static float Lerp(float start, float end, float amount) => (start * (1 - amount)) + (end * amount);

    /// <summary>
    /// Returns a smooth step from 0 to 1, whose slope is 0 at both ends:
    /// <c>3t² - 2t³</c>. Give it to <see cref="Lerp(double, double, double)"/>
    /// to go smoothly from one value to another.
    /// </summary>
    /// <param name="amount">The point, clamped from 0 to 1.</param>
    /// <returns>A value from 0 to 1, off by less than 4e-16.</returns>
    public static double SmoothStep(double amount)
    {
        double t = Math.Clamp(amount, 0, 1);
        return t * t * (3 - (2 * t));
    }

    /// <summary><inheritdoc cref="SmoothStep(double)" path="/summary/node()"/></summary>
    /// <param name="amount">The point, clamped from 0 to 1.</param>
    /// <returns>A value from 0 to 1, off by at most 0.5001 unit in the last place.</returns>
    public static float SmoothStep(float amount) => (float)SmoothStep((double)amount);

    /// <summary>
    /// Returns a smoother step from 0 to 1, whose slope and curvature are 0 at
    /// both ends: <c>6t⁵ - 15t⁴ + 10t³</c>.
    /// </summary>
    /// <param name="amount">The point, clamped from 0 to 1.</param>
    /// <returns>A value from 0 to 1, off by less than 2e-15.</returns>
    public static double SmootherStep(double amount) => Fade(Math.Clamp(amount, 0, 1));

    /// <summary><inheritdoc cref="SmootherStep(double)" path="/summary/node()"/></summary>
    /// <param name="amount">The point, clamped from 0 to 1.</param>
    /// <returns>A value from 0 to 1, off by at most 0.5001 unit in the last place.</returns>
    public static float SmootherStep(float amount) => (float)SmootherStep((double)amount);

    /// <summary>The curve of <see cref="SmootherStep(double)"/>, for a point known to be from 0 to 1.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double Fade(double t) => Math.Min(t * t * t * ((t * ((t * 6) - 15)) + 10), 1);

    /// <summary>
    /// Subtracts from an angle its nearest multiple of π/2. The rest, from -π/4
    /// to π/4, is the sum of two numbers; the result is the multiple, modulo 4.
    /// </summary>
    /// <remarks>
    /// The angle is an integer of 53 bits times a power of two. Its product by
    /// 2/π is calculated on 192 bits, from the first bit of 2/π that does not
    /// give a multiple of 4: the rest is as precise for a large angle.
    /// </remarks>
    private static int ReduceAngle(double x, out double high, out double low)
    {
        double magnitude = Math.Abs(x);
        if (magnitude <= QuarterPi)
        {
            (high, low) = (x, 0);
            return 0;
        }

        long bits = BitConverter.DoubleToInt64Bits(magnitude);
        ulong mantissa = ((ulong)bits & 0xFFFFFFFFFFFFF) | 0x10000000000000;
        int exponent = (int)(bits >> 52) - 1075;

        int start = exponent + 62;
        ulong w2 = BitsOfTwoOverPi(start);
        ulong w1 = BitsOfTwoOverPi(start + 64);
        ulong w0 = BitsOfTwoOverPi(start + 128);
        ulong carry = Math.BigMul(mantissa, w0, out ulong p0);
        ulong p2 = Math.BigMul(mantissa, w1, out ulong p1);
        p1 += carry;
        p2 += p1 < carry ? 1UL : 0;
        p2 += mantissa * w2;

        // Two bits of quadrant, then the fraction of a quadrant.
        int quadrant = (int)(p2 >> 62);
        ulong f2 = (p2 << 2) | (p1 >> 62);
        ulong f1 = (p1 << 2) | (p0 >> 62);
        ulong f0 = p0 << 2;
        bool negative = f2 >> 63 != 0;
        if (negative)
        {
            quadrant++;
            f0 = ~f0 + 1;
            f1 = ~f1 + (f0 == 0 ? 1UL : 0);
            f2 = ~f2 + (f0 == 0 && f1 == 0 ? 1UL : 0);
        }

        int shift = 0;
        if (f2 == 0)
        {
            (f2, f1, f0, shift) = (f1, f0, 0, 64);
        }

        int zeros = BitOperations.LeadingZeroCount(f2);
        if (zeros != 0)
        {
            f2 = (f2 << zeros) | (f1 >> (64 - zeros));
            f1 = (f1 << zeros) | (f0 >> (64 - zeros));
            shift += zeros;
        }

        double fractionHigh = Math.ScaleB((double)(f2 >> 11), -53 - shift);
        double fractionLow = Math.ScaleB((double)(((f2 & 0x7FF) << 42) | (f1 >> 22)), -106 - shift);
        MultiplyExact(fractionHigh, HalfPiHigh, out double product, out double error);
        error += (fractionHigh * HalfPiLow) + (fractionLow * HalfPiHigh);
        high = product + error;
        low = product - high + error;
        if (negative != (x < 0))
        {
            (high, low) = (-high, -low);
        }

        return (x < 0 ? -quadrant : quadrant) & 3;
    }

    private static ulong BitsOfTwoOverPi(int start)
    {
        ImmutableArray<ulong> words = TwoOverPi;
        int word = start >> 6;
        int shift = start & 63;
        return shift == 0 ? words[word] : (words[word] << shift) | (words[word + 1] >> (64 - shift));
    }

    /// <summary>The sine of <c>high + low</c>, from -π/4 to π/4, by its Taylor series.</summary>
    private static double SinNearZero(double high, double low)
    {
        double z = high * high;
        double series = (1.0 / 120) + (z * ((-1.0 / 5040) + (z * ((1.0 / 362880) + (z * ((-1.0 / 39916800) + (z * ((1.0 / 6227020800)
            + (z * ((-1.0 / 1307674368000) + (z * ((1.0 / 355687428096000) + (z * (-1.0 / 121645100408832000))))))))))))));
        double cube = z * high;
        return high - (((z * ((0.5 * low) - (cube * series))) - low) + (cube * (1.0 / 6)));
    }

    /// <summary>The cosine of <c>high + low</c>, from -π/4 to π/4, by its Taylor series.</summary>
    private static double CosNearZero(double high, double low)
    {
        double z = high * high;
        double series = (1.0 / 24) + (z * ((-1.0 / 720) + (z * ((1.0 / 40320) + (z * ((-1.0 / 3628800) + (z * ((1.0 / 479001600)
            + (z * ((-1.0 / 87178291200) + (z * ((1.0 / 20922789888000) + (z * (-1.0 / 6402373705728000))))))))))))));
        double half = 0.5 * z;
        double sum = 1 - half;
        return sum + ((1 - sum - half) + ((z * z * series) - (high * low)));
    }

    /// <summary>The exponential of <c>high + low</c>, where <c>low</c> is far smaller.</summary>
    private static double ExpOfSum(double high, double low)
    {
        if (high > 710)
        {
            return double.PositiveInfinity;
        }

        if (high < -746)
        {
            return 0;
        }

        // e^x = 2^k * e^r, with r from -ln(2)/2 to ln(2)/2.
        double k = Math.Floor((high * InverseLn2) + 0.5);
        double large = high - (k * Ln2High);
        double small = low - (k * Ln2Low);
        double r = large + small;
        double error = large - r + small;
        double series = (1.0 / 6) + (r * ((1.0 / 24) + (r * ((1.0 / 120) + (r * ((1.0 / 720) + (r * ((1.0 / 5040) + (r * ((1.0 / 40320)
            + (r * ((1.0 / 362880) + (r * ((1.0 / 3628800) + (r * ((1.0 / 39916800) + (r * ((1.0 / 479001600) + (r * (1.0 / 6227020800))))))))))))))))))));
        double square = r * r;
        double tail = (error * (1 + r)) + ((0.5 * square) + (square * r * series));
        double sum = 1 + r;
        return Math.ScaleB(sum + (1 - sum + r + tail), (int)k);
    }

    private static double PowOfPositive(double x, double y)
    {
        LogAsSum(x, out double high, out double low);
        double product = y * high;
        if (Math.Abs(product) > 1000)
        {
            return product > 0 ? double.PositiveInfinity : 0;
        }

        if (Math.Abs(product) < 1e-17)
        {
            return 1;
        }

        MultiplyExact(y, high, out product, out double error);
        return ExpOfSum(product, error + (y * low));
    }

    /// <summary>
    /// The logarithm of a positive finite number, as the sum of two numbers with
    /// more than 64 significant bits.
    /// </summary>
    private static void LogAsSum(double x, out double high, out double low)
    {
        int exponent = 0;
        if (x < 2.2250738585072014e-308)
        {
            x *= 18014398509481984;
            exponent = -54;
        }

        // x = 2^exponent * m, with m from about √½ to √2.
        long bits = BitConverter.DoubleToInt64Bits(x);
        long offset = bits - 0x3FE6A09E667F3BCD;
        exponent += (int)(offset >> 52);
        double m = BitConverter.Int64BitsToDouble((offset & 0xFFFFFFFFFFFFF) + 0x3FE6A09E667F3BCD);

        // ln m = 2 (s + s³/3 + s⁵/5 + ...), with s = (m - 1) / (m + 1).
        double numerator = m - 1;
        double denominator = m + 1;
        double denominatorError = m < 1 ? m - (denominator - 1) : 1 - (denominator - m);
        double s = numerator / denominator;
        MultiplyExact(s, denominator, out double back, out double backError);
        double sLow = (numerator - back - backError - (s * denominatorError)) / denominator;

        MultiplyExact(s, s, out double z, out double zLow);
        zLow += 2 * s * sLow;
        double series = (1.0 / 7) + (z * ((1.0 / 9) + (z * ((1.0 / 11) + (z * ((1.0 / 13) + (z * ((1.0 / 15) + (z * ((1.0 / 17)
            + (z * ((1.0 / 19) + (z * ((1.0 / 21) + (z * ((1.0 / 23) + (z * (1.0 / 25))))))))))))))))));

        // The first terms weigh the most: they are added in two parts, as is the product by z.
        double rest = z * series;
        double inner = FifthHigh + rest;
        double innerLow = FifthHigh - inner + rest + FifthLow;
        MultiplyExact(z, inner, out rest, out double restLow);
        restLow += (z * innerLow) + (zLow * inner);
        double factor = ThirdHigh + rest;
        double factorLow = ThirdHigh - factor + rest + (ThirdLow + restLow);

        MultiplyExact(z, factor, out double t, out double tLow);
        tLow += (z * factorLow) + (zLow * factor);
        MultiplyExact(s, t, out double u, out double uLow);
        uLow += (s * tLow) + (sLow * t);
        double sum = s + u;
        double sumLow = s - sum + u + (uLow + sLow);

        double whole = exponent * Ln2High;
        double doubled = 2 * sum;
        double total = whole + doubled;
        double part = total - whole;
        double totalLow = whole - (total - part) + (doubled - part) + ((2 * sumLow) + (exponent * Ln2Low));
        high = total + totalLow;
        low = total - high + totalLow;
    }

    /// <summary>
    /// Multiplies two numbers without error, as the sum of the rounded product
    /// and of its error, by cutting each number in two halves (Dekker).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void MultiplyExact(double a, double b, out double product, out double error)
    {
        const double splitter = 134217729;
        double cut = splitter * a;
        double aHigh = cut - (cut - a);
        double aLow = a - aHigh;
        cut = splitter * b;
        double bHigh = cut - (cut - b);
        double bLow = b - bHigh;
        product = a * b;
        error = (aHigh * bHigh) - product + (aHigh * bLow) + (aLow * bHigh) + (aLow * bLow);
    }
}
