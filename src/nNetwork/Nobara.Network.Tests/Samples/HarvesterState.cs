// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core.Mathematics;

namespace Nobara.Network.Tests.Samples;

/// <summary>The crops a harvester of a fictional farming game can cut.</summary>
internal enum Crop
{
    Wheat,
    Barley,
    Corn,
}

/// <summary>
/// The state of a harvester, as the guide "Make a type serializable" shows
/// it: a partial struct whose fields the network source generator writes and
/// reads.
/// </summary>
[NetSerializable]
internal partial struct HarvesterState
{
    // Where the harvester is: exact chunk, position in the chunk to 1/256 of a block.
    [NetQuantize(1f / 256f)]
    public WorldPosition Position;

    // Its heading, on 10 bits per component.
    [NetBits(10)]
    public Quaternion Heading;

    // Its speed, from -5 to 15 blocks per second, to 1/20 of a block per second.
    [NetQuantize(-5f, 15f, 0.05f)]
    public float Speed;

    // The crop it cuts, on the 2 bits that three values need.
    public Crop Crop;

    // The fill of its tank, from 0 to 1000.
    [NetRange(0, 1000)]
    public int Grain;

    public bool Unloading;

    // The animation of the reel, which each client computes itself.
    [NetIgnore]
    public float ReelAngle;
}

/// <summary>Writes and reads a <see cref="HarvesterState"/>, as the guide shows.</summary>
internal static class HarvesterSample
{
    public static HarvesterState WriteAndRead(NetworkBufferPool pool, HarvesterState state)
    {
        NetworkBuffer buffer = pool.Rent(NetSerializer.MaxBitCount<HarvesterState>() / 8 + 1);
        BitWriter writer = buffer.CreateWriter();
        NetSerializer.Write(ref writer, state);
        buffer.Length = writer.BytesWritten;

        BitReader reader = buffer.CreateReader();
        bool valid = NetSerializer.Read(ref reader, out HarvesterState received);
        buffer.Dispose();
        return valid ? received : default;
    }

    public static HarvesterState SendChanges(NetworkBufferPool pool, HarvesterState acknowledged, HarvesterState current)
    {
        NetworkBuffer buffer = pool.Rent(NetSerializer.MaxDeltaBitCount<HarvesterState>() / 8 + 1);
        BitWriter writer = buffer.CreateWriter();
        NetSerializer.WriteDelta(ref writer, acknowledged, current);
        buffer.Length = writer.BytesWritten;

        // The receiver holds the same acknowledged state, and applies the changes to it.
        BitReader reader = buffer.CreateReader();
        bool valid = NetSerializer.ReadDelta(ref reader, acknowledged, out HarvesterState received);
        buffer.Dispose();
        return valid ? received : acknowledged;
    }
}
