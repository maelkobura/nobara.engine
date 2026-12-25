// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core.Mathematics;
using Nobara.Game;

namespace Nobara.Physics.Tests.Support;

/// <summary>A provider of medium that describes points only: a box of water.</summary>
internal sealed class Pool(WorldPosition corner, Vector3 size) : IMediumProvider
{
    /// <summary>Gets or sets the size of the water from its lowest corner, in blocks.</summary>
    public Vector3 Size { get; set; } = size;

    public MediumSample Water { get; set; } = new(1000, 2, Vector3.Zero);

    public bool TrySample(DimensionId dimension, in WorldPosition position, out MediumSample sample)
    {
        sample = Water;
        Vector3 at = position.RelativeTo(corner);
        return at.X >= 0 && at.Y >= 0 && at.Z >= 0 && at.X < Size.X && at.Y < Size.Y && at.Z < Size.Z;
    }
}
