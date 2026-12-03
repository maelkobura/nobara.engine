// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Network;

/// <summary>
/// Marks a struct whose fields the network source generator serializes: the
/// generator implements <see cref="INetSerializable{TSelf}"/> for it, in full
/// and as a difference from a baseline.
/// </summary>
/// <remarks>
/// <para>
/// The struct is <see langword="partial"/>, not generic, unmanaged, and every
/// type that contains it is <see langword="partial"/> too. Every instance
/// field is serialized in declaration order, except the fields marked
/// <see cref="NetIgnoreAttribute"/>; fields are not <see langword="readonly"/>
/// and the struct has no auto-implemented instance property.
/// </para>
/// <para>
/// Supported field types: <see cref="bool"/>, the integer types, enumerations,
/// <see cref="float"/>, <see cref="double"/>,
/// <see cref="System.Numerics.Vector2"/>, <see cref="System.Numerics.Vector3"/>,
/// <see cref="System.Numerics.Quaternion"/>,
/// <see cref="Nobara.Core.Mathematics.WorldPosition"/>, and other serializable
/// structs. The other attributes of this namespace choose the encoding of a
/// field.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class NetSerializableAttribute : Attribute
{
}

/// <summary>
/// Leaves a field of a serializable struct off the wire. A full read sets it to
/// its default value; a read of a difference keeps the value of the baseline.
/// </summary>
[AttributeUsage(AttributeTargets.Field, Inherited = false)]
public sealed class NetIgnoreAttribute : Attribute
{
}

/// <summary>
/// Gives the number of bits of a field: for an unsigned integer, its value is
/// written on that many bits; for a <see cref="System.Numerics.Quaternion"/>,
/// each of its three written components is.
/// </summary>
/// <remarks>
/// An unsigned integer takes 1 bit to the width of its type, and a value that
/// does not fit is an error of the writer. A quaternion takes 2 to 20 bits per
/// component; without this attribute it takes
/// <see cref="CompressedQuaternion.DefaultBitsPerComponent"/>.
/// </remarks>
[AttributeUsage(AttributeTargets.Field, Inherited = false)]
public sealed class NetBitsAttribute : Attribute
{
    /// <summary>Initializes the attribute.</summary>
    /// <param name="bits">The number of bits.</param>
    public NetBitsAttribute(int bits) => Bits = bits;

    /// <summary>Gets the number of bits.</summary>
    public int Bits { get; }
}

/// <summary>
/// Bounds an integer field: its value is written as its offset from
/// <see cref="Min"/>, on the bits that <see cref="Max"/> minus
/// <see cref="Min"/> needs. A value out of the bounds is an error of the
/// writer, and one read out of the bounds fails the read.
/// </summary>
[AttributeUsage(AttributeTargets.Field, Inherited = false)]
public sealed class NetRangeAttribute : Attribute
{
    /// <summary>Initializes the attribute.</summary>
    /// <param name="min">The smallest value, included.</param>
    /// <param name="max">The largest value, included; not smaller than <paramref name="min"/>.</param>
    public NetRangeAttribute(long min, long max)
    {
        Min = min;
        Max = max;
    }

    /// <summary>Gets the smallest value, included.</summary>
    public long Min { get; }

    /// <summary>Gets the largest value, included.</summary>
    public long Max { get; }
}

/// <summary>
/// Writes an integer field as a variable-length integer: 8 bits for each group
/// of 7 bits of the value, so small values take less room. Signed values are
/// zigzag-encoded first, so small negative values are small too.
/// </summary>
[AttributeUsage(AttributeTargets.Field, Inherited = false)]
public sealed class NetVarIntAttribute : Attribute
{
}

/// <summary>
/// Quantizes a <see cref="float"/>, <see cref="System.Numerics.Vector2"/>,
/// <see cref="System.Numerics.Vector3"/>, or
/// <see cref="Nobara.Core.Mathematics.WorldPosition"/> field: each component
/// is written as a whole number of steps between two bounds (see
/// <see cref="QuantizedFloat"/>).
/// </summary>
/// <remarks>
/// A float or a vector takes both bounds. A world position takes only the
/// precision: its chunk coordinates stay exact and the bounds of its position
/// in the chunk are 0 and <see cref="Nobara.Core.Mathematics.WorldPosition.ChunkSize"/>.
/// </remarks>
[AttributeUsage(AttributeTargets.Field, Inherited = false)]
public sealed class NetQuantizeAttribute : Attribute
{
    /// <summary>Initializes the attribute with bounds.</summary>
    /// <param name="min">The smallest value of each component.</param>
    /// <param name="max">The largest value of each component; greater than <paramref name="min"/>.</param>
    /// <param name="precision">The largest step between two written values; greater than zero.</param>
    public NetQuantizeAttribute(float min, float max, float precision)
    {
        Min = min;
        Max = max;
        Precision = precision;
        HasBounds = true;
    }

    /// <summary>Initializes the attribute without bounds, for a world position.</summary>
    /// <param name="precision">The largest step between two written values; greater than zero.</param>
    public NetQuantizeAttribute(float precision) => Precision = precision;

    /// <summary>Gets the smallest value of each component.</summary>
    public float Min { get; }

    /// <summary>Gets the largest value of each component.</summary>
    public float Max { get; }

    /// <summary>Gets the largest step between two written values.</summary>
    public float Precision { get; }

    /// <summary>Gets a value indicating whether the bounds were given.</summary>
    public bool HasBounds { get; }
}
