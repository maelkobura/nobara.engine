// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;

namespace Nobara.Physics;

/// <summary>The medium at a point: the fluid a body is in, as a provider describes it.</summary>
/// <param name="Density">The density, in kilograms per cubic block; 0 in a vacuum.</param>
/// <param name="Drag">
/// How fast the medium takes what moves in it to its own velocity, per
/// second, from 0: the rate for a body that is wholly immersed and has the
/// density of the medium. A denser body slows down less, a lighter one more.
/// </param>
/// <param name="Current">The velocity of the medium, in blocks per second.</param>
[HotPath]
public readonly record struct MediumSample(float Density, float Drag, Vector3 Current);

/// <summary>The medium in a box: how much of the box it fills, and what it is there on average.</summary>
/// <param name="Fraction">The share of the volume of the box that the medium fills, from 0 to 1.</param>
/// <param name="Medium">The averages over the part that it fills.</param>
[HotPath]
public readonly record struct MediumBoxSample(float Fraction, MediumSample Medium);

/// <summary>
/// A provider of medium, such as a fluid module: it tells nPhysics what fills
/// a point or a box, without nPhysics depending on it.
/// </summary>
/// <remarks>
/// nPhysics asks it during the step, on the loop thread, and again when a
/// client replays the movement of its player: the answer depends on the place
/// only, and is the same on both sides for the same medium.
/// </remarks>
public interface IMediumProvider
{
    /// <summary>Describes the medium at a point.</summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="position">The point.</param>
    /// <param name="sample">The medium, when the provider has one there.</param>
    /// <returns><see langword="true"/> when the provider describes this point.</returns>
    [HotPath]
    bool TrySample(DimensionId dimension, in WorldPosition position, out MediumSample sample);

    /// <summary>
    /// Describes the medium in a box along the axes of the world. By default,
    /// it asks <see cref="TrySample"/> along the vertical through the center of
    /// the box: 3 points, and 6 more for each surface between two of them. A
    /// provider that knows its cells answers better and faster: how much of
    /// the volume of the box they fill.
    /// </summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="center">The center of the box.</param>
    /// <param name="halfSize">Half the size of the box, in blocks.</param>
    /// <param name="sample">The medium, when it fills a part of the box.</param>
    /// <returns><see langword="true"/> when the medium of the provider fills a part of the box.</returns>
    [HotPath]
    bool TrySampleBox(DimensionId dimension, in WorldPosition center, Vector3 halfSize, out MediumBoxSample sample) =>
        MediumColumn.TrySample(this, dimension, center, halfSize.Y, out sample);
}

/// <summary>What a provider that describes points only finds in a box: the medium along the vertical through its center.</summary>
internal static class MediumColumn
{
    /// <summary>The halvings that place a surface between two points: within a hundredth of the height of the box.</summary>
    private const int Halvings = 6;

    [HotPath]
    public static bool TrySample(IMediumProvider provider, DimensionId dimension, in WorldPosition center, float halfHeight, out MediumBoxSample sample)
    {
        MediumBoxSample sum = default;
        bool inLower = At(provider, dimension, center, -halfHeight, out MediumSample lower);
        for (int half = 0; half < 2; half++)
        {
            float bottom = (half - 1) * halfHeight;
            bool inUpper = At(provider, dimension, center, bottom + halfHeight, out MediumSample upper);
            if (inLower && inUpper)
            {
                Add(ref sum, lower, 0.5f);
                Add(ref sum, upper, 0.5f);
            }
            else if (inLower != inUpper)
            {
                float low = 0;
                float high = 1;
                for (int i = 0; i < Halvings; i++)
                {
                    float middle = (low + high) / 2;
                    if (At(provider, dimension, center, bottom + (middle * halfHeight), out _) == inLower)
                    {
                        low = middle;
                    }
                    else
                    {
                        high = middle;
                    }
                }

                float surface = (low + high) / 2;
                Add(ref sum, inLower ? lower : upper, inLower ? surface : 1 - surface);
            }

            inLower = inUpper;
            lower = upper;
        }

        float filled = sum.Fraction;
        sample = filled > 0 ? new MediumBoxSample(filled / 2, new MediumSample(sum.Medium.Density / filled, sum.Medium.Drag / filled, sum.Medium.Current / filled)) : default;
        return filled > 0;
    }

    /// <summary>Adds a part of the column to a sum weighted by the length of the parts.</summary>
    [HotPath]
    private static void Add(ref MediumBoxSample sum, in MediumSample medium, float part) =>
        sum = new MediumBoxSample(sum.Fraction + part, new MediumSample(sum.Medium.Density + (medium.Density * part), sum.Medium.Drag + (medium.Drag * part), sum.Medium.Current + (medium.Current * part)));

    [HotPath]
    private static bool At(IMediumProvider provider, DimensionId dimension, in WorldPosition center, float height, out MediumSample sample) =>
        provider.TrySample(dimension, center.Offset(new Vector3(0, height, 0)), out sample) && sample.Density > 0;
}

/// <summary>The registration of a provider of medium; dispose it to remove the provider.</summary>
public sealed class MediumProviderHandle : IDisposable
{
    private Action<MediumProviderHandle>? _remove;

    internal MediumProviderHandle(ModuleContext module, IMediumProvider provider, Action<MediumProviderHandle> remove) => (Module, Provider, _remove) = (module, provider, remove);

    internal IMediumProvider Provider { get; }

    internal ModuleContext Module { get; }

    /// <summary>Removes the provider.</summary>
    public void Dispose()
    {
        _remove?.Invoke(this);
        _remove = null;
    }
}
