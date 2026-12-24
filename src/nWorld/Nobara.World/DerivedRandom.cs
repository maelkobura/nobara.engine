// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.CompilerServices;
using Nobara.Core;

namespace Nobara.World;

/// <summary>
/// A small random number generator for the code that generates the world: the
/// same seed gives the same draws on every machine.
/// </summary>
/// <remarks>
/// <para>
/// This is a mutable <c>struct</c> of 8 bytes: each draw changes it. Keep it in
/// a local variable, pass it by <c>ref</c>, and never store it in a
/// <c>readonly</c> field, where each draw would be made on a copy.
/// </para>
/// <para>
/// The draws allocate nothing. The algorithm is SplitMix64. It is not suited to
/// secrets: its state is easy to deduce from a draw.
/// </para>
/// </remarks>
[HotPath]
public struct DerivedRandom
{
    private ulong _state;

    /// <summary>Creates the generator of a seed.</summary>
    /// <param name="seed">The seed, derived for this use only.</param>
    public DerivedRandom(GenerationSeed seed) => _state = seed.Value;

    /// <summary>Draws 64 random bits.</summary>
    /// <returns>Any value, each as likely as the others.</returns>
    public ulong NextUInt64()
    {
        _state += 0x9E3779B97F4A7C15;
        return GenerationSeed.Mix(_state);
    }

    /// <summary>Draws an integer from 0 to a limit, without bias.</summary>
    /// <param name="maxExclusive">The limit, never drawn, at least 1.</param>
    /// <returns>An integer from 0 to <paramref name="maxExclusive"/> - 1.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxExclusive"/> is less than 1.</exception>
    public int NextInt32(int maxExclusive)
    {
        if (maxExclusive < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxExclusive), maxExclusive, "The limit must be at least 1.");
        }

        return (int)NextBelow((uint)maxExclusive);
    }

    /// <summary>Draws an integer between two limits, without bias.</summary>
    /// <param name="minInclusive">The smallest integer that can be drawn.</param>
    /// <param name="maxExclusive">The upper limit, never drawn, greater than <paramref name="minInclusive"/>.</param>
    /// <returns>An integer from <paramref name="minInclusive"/> to <paramref name="maxExclusive"/> - 1.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxExclusive"/> is not greater than <paramref name="minInclusive"/>.</exception>
    public int NextInt32(int minInclusive, int maxExclusive)
    {
        if (maxExclusive <= minInclusive)
        {
            throw new ArgumentOutOfRangeException(nameof(maxExclusive), maxExclusive, "The upper limit must be greater than the lower one.");
        }

        return unchecked(minInclusive + (int)NextBelow((uint)(maxExclusive - minInclusive)));
    }

    /// <summary>Draws a real number from 0 to 1.</summary>
    /// <returns>A multiple of 2⁻⁵³, from 0 included to 1 excluded.</returns>
    public double NextDouble() => (NextUInt64() >> 11) * (1.0 / 9007199254740992);

    /// <summary>Draws a real number from 0 to 1.</summary>
    /// <returns>A multiple of 2⁻²⁴, from 0 included to 1 excluded.</returns>
    public float NextSingle() => (NextUInt64() >> 40) * (1.0f / 16777216);

    /// <summary>Draws <see langword="true"/> with a given probability. It always makes one draw.</summary>
    /// <param name="probability">The probability: never at 0 or less, always at 1 or more.</param>
    /// <returns>The draw.</returns>
    public bool NextBoolean(double probability) => NextDouble() < probability;

    /// <summary>Draws an index of a list of weights: an index is drawn as often as its share of the total weight.</summary>
    /// <param name="weights">The weights, finite and not negative, with at least one above 0.</param>
    /// <returns>An index of <paramref name="weights"/>, never that of a weight of 0.</returns>
    /// <exception cref="ArgumentException">A weight is negative, infinite, or <c>NaN</c>, or none is above 0.</exception>
    public int NextWeighted(ReadOnlySpan<float> weights)
    {
        double total = 0;
        int last = -1;
        for (int i = 0; i < weights.Length; i++)
        {
            if (!(weights[i] >= 0) || float.IsInfinity(weights[i]))
            {
                throw new ArgumentException("A weight is negative, infinite, or not a number.", nameof(weights));
            }

            if (weights[i] > 0)
            {
                total += weights[i];
                last = i;
            }
        }

        if (last < 0)
        {
            throw new ArgumentException("No weight is above 0.", nameof(weights));
        }

        double draw = NextDouble() * total;
        double sum = 0;
        for (int i = 0; i < last; i++)
        {
            sum += weights[i];
            if (draw < sum)
            {
                return i;
            }
        }

        return last;
    }

    /// <summary>Puts elements in a random order, each order as likely as the others.</summary>
    /// <typeparam name="T">The type of the elements.</typeparam>
    /// <param name="values">The elements, moved in place.</param>
    public void Shuffle<T>(Span<T> values)
    {
        for (int i = values.Length - 1; i > 0; i--)
        {
            int other = (int)NextBelow((uint)i + 1);
            (values[i], values[other]) = (values[other], values[i]);
        }
    }

    /// <summary>Draws below a limit by a multiplication, and draws again in the rare cases that would favor some values (Lemire).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private uint NextBelow(uint limit)
    {
        ulong product = (NextUInt64() >> 32) * limit;
        if ((uint)product < limit)
        {
            uint threshold = (0 - limit) % limit;
            while ((uint)product < threshold)
            {
                product = (NextUInt64() >> 32) * limit;
            }
        }

        return (uint)(product >> 32);
    }
}
