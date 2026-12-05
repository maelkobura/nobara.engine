// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;

namespace Nobara.Motion.Tests;

public sealed class SmallGridShapeTests
{
    [Fact]
    public void Two_blocks_side_by_side_become_one_box()
    {
        var boxes = new List<(Vector3, Vector3)> { (Vector3.Zero, Vector3.One), (new Vector3(1, 0, 0), new Vector3(2, 1, 1)) };

        MotionSystem.MergeBoxes(boxes);

        Assert.Equal([(Vector3.Zero, new Vector3(2, 1, 1))], boxes);
    }

    [Fact]
    public void A_full_cube_of_eight_blocks_becomes_one_box()
    {
        var boxes = new List<(Vector3, Vector3)>();
        for (int i = 0; i < 8; i++)
        {
            var corner = new Vector3(i & 1, (i >> 1) & 1, (i >> 2) & 1);
            boxes.Add((corner, corner + Vector3.One));
        }

        MotionSystem.MergeBoxes(boxes);

        Assert.Equal([(Vector3.Zero, new Vector3(2, 2, 2))], boxes);
    }

    [Fact]
    public void An_l_shape_keeps_two_boxes()
    {
        var boxes = new List<(Vector3, Vector3)>
        {
            (Vector3.Zero, Vector3.One),
            (new Vector3(1, 0, 0), new Vector3(2, 1, 1)),
            (new Vector3(0, 0, 1), new Vector3(1, 1, 2)),
        };

        MotionSystem.MergeBoxes(boxes);

        Assert.Equal(2, boxes.Count);
        Assert.Equal(3f, boxes.Sum(b => (b.Item2 - b.Item1).X * (b.Item2 - b.Item1).Y * (b.Item2 - b.Item1).Z));
    }

    [Fact]
    public void Boxes_that_do_not_match_on_two_axes_stay_apart()
    {
        // A slab next to a full block, and a block that only touches another by an edge.
        var boxes = new List<(Vector3, Vector3)>
        {
            (Vector3.Zero, Vector3.One),
            (new Vector3(1, 0, 0), new Vector3(2, 0.5f, 1)),
            (new Vector3(5, 0, 0), new Vector3(6, 1, 1)),
            (new Vector3(6, 1, 0), new Vector3(7, 2, 1)),
        };

        MotionSystem.MergeBoxes(boxes);

        Assert.Equal(4, boxes.Count);
    }
}