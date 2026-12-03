// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core.Mathematics;

namespace Nobara.Network.Tests.Support;

internal enum Gait
{
    Idle = 0,
    Walk = 1,
    Run = 2,
    Swim = 5,
}

[Flags]
internal enum Tools : byte
{
    None = 0,
    Hoe = 1,
    Sickle = 2,
    Can = 8,
}

internal enum Weather : sbyte
{
    Frost = -3,
    Mild = 0,
    Heat = 4,
}

/// <summary>Every supported field type with its default encoding.</summary>
[NetSerializable]
internal partial struct AllDefaults
{
    public bool Flag;
    public byte U8;
    public sbyte S8;
    public ushort U16;
    public short S16;
    public uint U32;
    public int S32;
    public ulong U64;
    public long S64;
    public float Single;
    public double Double;
    public Vector2 Flat;
    public Vector3 Velocity;
    public Quaternion Rotation;
    public WorldPosition Position;
    public Gait Gait;
    public Tools Tools;
    public Weather Weather;
}

/// <summary>Every encoding attribute.</summary>
[NetSerializable]
internal partial struct Encoded
{
    [NetBits(5)]
    public byte Small;

    [NetBits(40)]
    public ulong Wide;

    [NetRange(-100, 100)]
    public int Ranged;

    [NetRange(1000, 1003)]
    public long Offset;

    [NetVarInt]
    public int VarSigned;

    [NetVarInt]
    public ulong VarUnsigned;

    [NetVarInt]
    public short VarShort;

    [NetVarInt]
    public byte VarByte;

    [NetQuantize(-10f, 10f, 0.01f)]
    public float Speed;

    [NetQuantize(0f, 1f, 0.001f)]
    public Vector2 Uv;

    [NetQuantize(-64f, 64f, 1f / 256f)]
    public Vector3 Offset3;

    [NetBits(16)]
    public Quaternion Fine;

    [NetQuantize(1f / 512f)]
    public WorldPosition Feet;

    [NetIgnore]
    public int LocalOnly;
}

/// <summary>A struct that holds other serializable structs.</summary>
[NetSerializable]
internal partial struct Outer
{
    public int Id;
    public Encoded Inner;
    public Nested.Leaf Leaf;
}

internal static partial class Nested
{
    /// <summary>A struct nested in a static class, with a keyword as a field name.</summary>
    [NetSerializable]
    internal partial struct Leaf
    {
        public int @event;

        [NetQuantize(0f, 100f, 0.5f)]
        public float Health;
    }
}

/// <summary>A struct with no serialized field.</summary>
[NetSerializable]
internal partial struct Empty
{
    [NetIgnore]
    public int Ignored;
}
