// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Voxel;

namespace Nobara.Fluid.Renderer.Tests;

/// <summary>The height of a fluid beside the boxes of a block.</summary>
public sealed class FluidProfileTests
{
    [Fact]
    public void InAirTheHeightIsTheAmount()
    {
        FluidProfile air = FluidProfile.Create(FluidCapacity.Air, CollisionShape.Empty);

        Assert.Equal((0, FluidProfile.One), (air.Floor, air.Ceiling));
        Assert.Equal(FluidProfile.One, air.GetHeight(255));
        Assert.All(Enumerable.Range(1, 254), a => Assert.True(air.GetHeight(a) < air.GetHeight(a + 1)));
        Assert.Equal(128 * 1024 / 255f, air.GetHeight(128), 1f);
    }

    [Fact]
    public void BesideStairsTheFluidRisesFasterWhereThereIsLessRoom()
    {
        // Free: nothing in the lower half, a half of the area in the upper one.
        FluidProfile stairs = Create(64, new CollisionBox(Vector3.Zero, new Vector3(1, 0.5f, 1)), new CollisionBox(Vector3.Zero, new Vector3(1, 1, 0.5f)));
        Assert.Equal((512, 1024), (stairs.Floor, stairs.Ceiling));
        Assert.Equal(768, stairs.GetHeight(32));

        // A post takes a quarter of the lower half only: 3/8 of the room is there, and 4/8 above it.
        FluidProfile post = Create(224, new CollisionBox(Vector3.Zero, new Vector3(0.5f, 0.5f, 0.5f)));
        Assert.Equal(512, post.GetHeight(96));
        Assert.Equal(768, post.GetHeight(160));
        Assert.Equal(1024, post.GetHeight(224));
    }

    [Fact]
    public void AnAmountAboveTheCapacityOrABlockThatLeavesNothingStaysInTheCell()
    {
        FluidProfile slab = Create(128, new CollisionBox(Vector3.Zero, new Vector3(1, 0.5f, 1)));
        Assert.Equal(1024, slab.GetHeight(255));
        Assert.Equal(513, FluidProfileMinimum(slab), 4f);

        FluidProfile full = Create(0, new CollisionBox(Vector3.Zero, Vector3.One));
        Assert.Equal((0, 1024), (full.Floor, full.Ceiling));
        Assert.Equal(1024, full.GetHeight(255));
    }

    private static float FluidProfileMinimum(FluidProfile profile) => profile.GetHeight(1);

    private static FluidProfile Create(int amount, params CollisionBox[] boxes)
    {
        var shape = new CollisionShape(boxes);
        return FluidProfile.Create(new FluidCapacity(amount, ContactMasks.FromCollision(shape), false), shape);
    }
}
