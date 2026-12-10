// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Network.Voxel;

/// <summary>Tells a client to forget a chunk it received: the chunk left its area of interest.</summary>
[NetSerializable]
internal partial struct ChunkUnloadMessage
{
    /// <summary>The coordinate of the chunk along X.</summary>
    [NetVarInt]
    public int X;

    /// <summary>The coordinate of the chunk along Y.</summary>
    [NetVarInt]
    public int Y;

    /// <summary>The coordinate of the chunk along Z.</summary>
    [NetVarInt]
    public int Z;
}

/// <summary>The area of interest of a client, as its server keeps it.</summary>
[NetSerializable]
internal partial struct AreaMessage
{
    /// <summary>The number of the dimension of the area (<c>DimensionId.Value</c>).</summary>
    [NetVarInt]
    public uint Dimension;

    /// <summary>The chunk at the center of the area, along X.</summary>
    [NetVarInt]
    public int CenterX;

    /// <summary>The chunk at the center of the area, along Y.</summary>
    [NetVarInt]
    public int CenterY;

    /// <summary>The chunk at the center of the area, along Z.</summary>
    [NetVarInt]
    public int CenterZ;

    /// <summary>The radius of the view the server applies, in chunks.</summary>
    [NetRange(0, 64)]
    public int ViewRadius;

    /// <summary>The height of the view the server applies, in chunks.</summary>
    [NetRange(0, 64)]
    public int ViewHeight;

    /// <summary>The radius of the simulation, in chunks.</summary>
    [NetRange(0, 64)]
    public int SimulationRadius;

    /// <summary>The height of the simulation, in chunks.</summary>
    [NetRange(0, 64)]
    public int SimulationHeight;

    /// <summary>Whether the server sent every chunk of the simulation around the center.</summary>
    public bool SimulationSent;
}

/// <summary>The view a client asks for; the server never grants more than its own.</summary>
[NetSerializable]
internal partial struct ViewRequestMessage
{
    /// <summary>The radius of the view, in chunks.</summary>
    [NetRange(0, 64)]
    public int Radius;

    /// <summary>The height of the view, in chunks.</summary>
    [NetRange(0, 64)]
    public int Height;
}

/// <summary>Asks a server for a chunk again, whole: the client held a difference it could not apply.</summary>
[NetSerializable]
internal partial struct ChunkResendMessage
{
    /// <summary>The coordinate of the chunk along X.</summary>
    [NetVarInt]
    public int X;

    /// <summary>The coordinate of the chunk along Y.</summary>
    [NetVarInt]
    public int Y;

    /// <summary>The coordinate of the chunk along Z.</summary>
    [NetVarInt]
    public int Z;

    /// <summary>The network identifier of the replicated grid of the chunk, its index shifted by 16 bits then its generation, or zero for the terrain.</summary>
    [NetVarInt]
    public ulong Grid;
}

[NetSerializable]
internal partial struct SettleMessage
{
    /// <summary>The number of the request of the client that the server settled.</summary>
    [NetVarInt]
    public uint Request;

    /// <summary>Whether the server applied the request, if only in part; a refused request changed nothing.</summary>
    public bool Accepted;
}
