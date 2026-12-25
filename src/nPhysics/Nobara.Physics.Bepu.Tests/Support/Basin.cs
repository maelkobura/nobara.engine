// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core.Mathematics;
using Nobara.Game;

namespace Nobara.Physics.Bepu.Tests.Support;

/// <summary>A provider of medium that describes points only: still or flowing water everywhere below a surface.</summary>
internal sealed class Basin(double surface) : IMediumProvider
{
    /// <summary>Gets or sets the height of the surface, in blocks above y = 0.</summary>
    public double Surface { get; set; } = surface;

    /// <summary>Gets or sets what fills the basin.</summary>
    public MediumSample Water { get; set; } = new(1000, 2, Vector3.Zero);

    /// <summary>Gets the number of points asked.</summary>
    public long Asked { get; private set; }

    public bool TrySample(DimensionId dimension, in WorldPosition position, out MediumSample sample)
    {
        Asked++;
        sample = Water;
        return (position.ChunkY * (double)WorldPosition.ChunkSize) + position.Local.Y < Surface;
    }
}
