// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;

namespace Nobara.Physics;

/// <summary>
/// The providers of medium, and what nPhysics asks them: a point, or a box
/// along the axes of the world.
/// </summary>
internal sealed partial class PhysicsSimulation
{
    private readonly List<MediumProviderHandle> _mediums = [];

    public MediumProviderHandle AddMediumProvider(ModuleContext module, IMediumProvider provider)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(provider);
        var handle = new MediumProviderHandle(provider, RemoveMediumProvider);
        _mediums.Add(handle);
        return handle;
    }

    [HotPath]
    public bool TrySampleMedium(DimensionId dimension, in WorldPosition position, out MediumSample sample)
    {
        for (int i = 0; i < _mediums.Count; i++)
        {
            if (_mediums[i].Provider.TrySample(dimension, position, out sample))
            {
                return true;
            }
        }

        sample = default;
        return false;
    }

    [HotPath]
    public bool TrySampleMediumBox(DimensionId dimension, in WorldPosition center, Vector3 halfSize, out MediumBoxSample sample)
    {
        for (int i = 0; i < _mediums.Count; i++)
        {
            if (_mediums[i].Provider.TrySampleBox(dimension, center, halfSize, out sample) && Usable(ref sample))
            {
                return true;
            }
        }

        sample = default;
        return false;
    }

    private void RemoveMediumProvider(MediumProviderHandle handle) => _mediums.Remove(handle);

    /// <summary>Tells whether an answer of a provider fills a part of the box with something, and brings its values into their ranges.</summary>
    [HotPath]
    private static bool Usable(ref MediumBoxSample sample)
    {
        MediumSample medium = sample.Medium;
        if (!(sample.Fraction > 0) || !(medium.Density > 0) || !float.IsFinite(medium.Density))
        {
            return false;
        }

        sample = new MediumBoxSample(
            MathF.Min(sample.Fraction, 1f),
            new MediumSample(medium.Density, medium.Drag > 0 && float.IsFinite(medium.Drag) ? medium.Drag : 0f, IsFinite(medium.Current) ? medium.Current : Vector3.Zero));
        return true;
    }
}
