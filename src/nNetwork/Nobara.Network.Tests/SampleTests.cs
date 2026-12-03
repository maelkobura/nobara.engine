// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core.Mathematics;
using Nobara.Network.Tests.Samples;

namespace Nobara.Network.Tests;

public sealed class SampleTests
{
    private static HarvesterState State() => new()
    {
        Position = WorldPosition.FromBlocks(1_000_000_000.5, 70.25, -42.75),
        Heading = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.8f),
        Speed = 4.2f,
        Crop = Crop.Barley,
        Grain = 640,
        Unloading = true,
        ReelAngle = 1.5f,
    };

    [Fact]
    public void The_harvester_of_the_guide_reads_back()
    {
        HarvesterState state = State();
        HarvesterState received = HarvesterSample.WriteAndRead(new NetworkBufferPool(), state);

        Assert.Equal(state.Position, received.Position);
        Assert.InRange(MathF.Abs(received.Speed - state.Speed), 0f, 0.026f);
        Assert.Equal(Crop.Barley, received.Crop);
        Assert.Equal(640, received.Grain);
        Assert.True(received.Unloading);
        Assert.Equal(0f, received.ReelAngle);
    }

    [Fact]
    public void The_harvester_of_the_guide_sends_its_changes()
    {
        HarvesterState acknowledged = State();
        HarvesterState current = acknowledged;
        current.Grain = 700;

        HarvesterState received = HarvesterSample.SendChanges(new NetworkBufferPool(), acknowledged, current);

        Assert.Equal(700, received.Grain);
        Assert.Equal(acknowledged.Position, received.Position);
        Assert.Equal(1.5f, received.ReelAngle);
    }

    [Fact]
    public void A_fuller_tank_takes_the_bits_the_guide_announces()
    {
        HarvesterState acknowledged = State();
        HarvesterState current = acknowledged;
        current.Grain = 700;

        var writer = new BitWriter(stackalloc byte[64]);
        NetSerializer.WriteDelta(ref writer, acknowledged, current);

        Assert.Equal(6 + 10, writer.BitPosition);
    }
}
