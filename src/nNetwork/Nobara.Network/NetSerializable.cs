// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Network;

/// <summary>
/// A struct that the network source generator serializes: in full, or as a
/// difference from a baseline that the reader already has. Mark the struct
/// with <see cref="NetSerializableAttribute"/>; never implement this
/// interface by hand.
/// </summary>
/// <typeparam name="TSelf">The struct itself.</typeparam>
/// <remarks>
/// The members are implemented explicitly; call them through
/// <see cref="NetSerializer"/>. They allocate nothing and may run on any
/// thread.
/// </remarks>
public interface INetSerializable<TSelf>
    where TSelf : unmanaged, INetSerializable<TSelf>
{
    /// <summary>Gets the largest number of bits of a full write.</summary>
    [HotPath]
    static abstract int MaxBitCount { get; }

    /// <summary>Gets the largest number of bits of a write of a difference.</summary>
    [HotPath]
    static abstract int MaxDeltaBitCount { get; }

    /// <summary>Writes every serialized field.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="value">The value.</param>
    [HotPath]
    static abstract void Write(ref BitWriter writer, in TSelf value);

    /// <summary>Reads every serialized field.</summary>
    /// <param name="reader">The reader.</param>
    /// <param name="value">Receives the value; fields left off the wire are default.</param>
    /// <returns><see langword="true"/> when the reader has no error after the read.</returns>
    [HotPath]
    static abstract bool Read(ref BitReader reader, out TSelf value);

    /// <summary>Gets a value indicating whether a value differs from a baseline once written: a field that would be written identically does not count.</summary>
    /// <param name="baseline">The baseline.</param>
    /// <param name="value">The value.</param>
    /// <returns><see langword="true"/> when at least one serialized field differs.</returns>
    [HotPath]
    static abstract bool HasChanges(in TSelf baseline, in TSelf value);

    /// <summary>Writes the difference from a baseline: one bit per serialized field, followed by the field when it changed.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="baseline">The baseline, which the reader has.</param>
    /// <param name="value">The value.</param>
    [HotPath]
    static abstract void WriteDelta(ref BitWriter writer, in TSelf baseline, in TSelf value);

    /// <summary>Reads a difference from a baseline.</summary>
    /// <param name="reader">The reader.</param>
    /// <param name="baseline">The baseline the difference was written from.</param>
    /// <param name="value">Receives the value: the baseline with the changed fields read; it may be the same variable as <paramref name="baseline"/>.</param>
    /// <returns><see langword="true"/> when the reader has no error after the read.</returns>
    [HotPath]
    static abstract bool ReadDelta(ref BitReader reader, in TSelf baseline, out TSelf value);
}

/// <summary>
/// Calls the members of the serializable structs that the network source
/// generator implements.
/// </summary>
[HotPath]
public static class NetSerializer
{
    /// <summary>Gets the largest number of bits of a full write of a type.</summary>
    /// <typeparam name="T">The serializable struct.</typeparam>
    /// <returns>The number of bits.</returns>
    public static int MaxBitCount<T>()
        where T : unmanaged, INetSerializable<T> => T.MaxBitCount;

    /// <summary>Gets the largest number of bits of a write of a difference of a type.</summary>
    /// <typeparam name="T">The serializable struct.</typeparam>
    /// <returns>The number of bits.</returns>
    public static int MaxDeltaBitCount<T>()
        where T : unmanaged, INetSerializable<T> => T.MaxDeltaBitCount;

    /// <inheritdoc cref="INetSerializable{TSelf}.Write"/>
    /// <typeparam name="T">The serializable struct.</typeparam>
    public static void Write<T>(ref BitWriter writer, in T value)
        where T : unmanaged, INetSerializable<T> => T.Write(ref writer, value);

    /// <inheritdoc cref="INetSerializable{TSelf}.Read"/>
    /// <typeparam name="T">The serializable struct.</typeparam>
    public static bool Read<T>(ref BitReader reader, out T value)
        where T : unmanaged, INetSerializable<T> => T.Read(ref reader, out value);

    /// <inheritdoc cref="INetSerializable{TSelf}.HasChanges"/>
    /// <typeparam name="T">The serializable struct.</typeparam>
    public static bool HasChanges<T>(in T baseline, in T value)
        where T : unmanaged, INetSerializable<T> => T.HasChanges(baseline, value);

    /// <inheritdoc cref="INetSerializable{TSelf}.WriteDelta"/>
    /// <typeparam name="T">The serializable struct.</typeparam>
    public static void WriteDelta<T>(ref BitWriter writer, in T baseline, in T value)
        where T : unmanaged, INetSerializable<T> => T.WriteDelta(ref writer, baseline, value);

    /// <inheritdoc cref="INetSerializable{TSelf}.ReadDelta"/>
    /// <typeparam name="T">The serializable struct.</typeparam>
    public static bool ReadDelta<T>(ref BitReader reader, in T baseline, out T value)
        where T : unmanaged, INetSerializable<T> => T.ReadDelta(ref reader, baseline, out value);
}
