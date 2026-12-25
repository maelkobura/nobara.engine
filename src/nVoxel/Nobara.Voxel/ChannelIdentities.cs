// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Voxel;

/// <summary>
/// The names behind the indices that a dense channel holds in the low bits of
/// its values, such as the type of a fluid: an index changes from one context
/// to another, so that a save and the network write its name instead. The
/// module that declares the channel gives them
/// (<see cref="DenseChannelDefinition.Identities"/>).
/// </summary>
/// <remarks>Chunks are read and written in jobs: any thread may call it, at the same time as others.</remarks>
public interface IChannelIdentities
{
    /// <summary>Gets the number of low bits of a value that hold the index, from 1 to 16. The index 0 stands for nothing, and has no name.</summary>
    int Bits { [HotPath] get; }

    /// <summary>Gets the name of an index, in UTF-8.</summary>
    /// <param name="identity">The index, from 1 on.</param>
    /// <returns>The name: the same bytes each time, of 256 at most.</returns>
    [HotPath]
    ReadOnlySpan<byte> GetName(uint identity);

    /// <summary>Gives the index of a name that a chunk was written with.</summary>
    /// <param name="name">The name, which comes from a save or from a server: check it.</param>
    /// <param name="identity">Receives the index, or 0.</param>
    /// <returns>
    /// <see langword="false"/> to refuse the chunk. A module that must keep
    /// what it does not know, such as the content of a mod that was removed,
    /// gives an index to the name instead.
    /// </returns>
    bool TryGetIdentity(string name, out uint identity);
}

/// <summary>
/// The table of names that goes with written values of a channel whose
/// definition has <see cref="DenseChannelDefinition.Identities"/>: each index
/// met gets a position, from 1 on, in the order they come. The chunk
/// serialization uses it; so does a module that writes the values of cells
/// itself, such as the network.
/// </summary>
/// <remarks>It belongs to one thread at a time, and allocates nothing once created.</remarks>
public sealed class ChannelIdentityTable
{
    private readonly IChannelIdentities _identities;
    private readonly ushort[] _positions;
    private readonly ushort[] _used;
    private readonly uint _mask;

    /// <summary>Creates an empty table.</summary>
    /// <param name="identities">The names of the channel.</param>
    public ChannelIdentityTable(IChannelIdentities identities)
    {
        ArgumentNullException.ThrowIfNull(identities);
        _identities = identities;
        _positions = new ushort[1 << identities.Bits];
        _used = new ushort[1 << identities.Bits];
        _mask = (1u << identities.Bits) - 1;
    }

    /// <summary>Gets the number of names.</summary>
    public int Count { [HotPath] get; private set; }

    /// <summary>Forgets every name.</summary>
    [HotPath]
    public void Clear()
    {
        for (int i = 0; i < Count; i++) _positions[_used[i]] = 0;
        Count = 0;
    }

    /// <summary>Gives the value to write: the one of a cell, with the position of the name in place of the index.</summary>
    /// <param name="value">The value of the cell.</param>
    /// <returns>The value to write.</returns>
    [HotPath]
    public uint ToStored(uint value)
    {
        uint identity = value & _mask;
        if (identity == 0) return value;
        ushort position = _positions[identity];
        if (position == 0)
        {
            _used[Count++] = (ushort)identity;
            _positions[identity] = position = (ushort)Count;
        }

        return (value & ~_mask) | position;
    }

    /// <summary>Gets a name, in UTF-8.</summary>
    /// <param name="index">The index of the name in the table, from 0 on; its position in the values is one more.</param>
    /// <returns>The name.</returns>
    [HotPath]
    public ReadOnlySpan<byte> GetName(int index)
    {
        if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
        return _identities.GetName(_used[index]);
    }
}

/// <summary>The names of a channel that no module declares: kept as they were read, so that a chunk is written again with them.</summary>
internal sealed class UnknownIdentities(int bits) : IChannelIdentities
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, uint> _identities = new(StringComparer.Ordinal);
    private byte[][] _names = [];

    public int Bits { [HotPath] get; } = bits;

    [HotPath]
    public ReadOnlySpan<byte> GetName(uint identity) => Volatile.Read(ref _names)[identity - 1];

    public bool TryGetIdentity(string name, out uint identity)
    {
        lock (_lock)
        {
            if (_identities.TryGetValue(name, out identity)) return true;
            if (_names.Length >= (1 << Bits) - 1) return false;
            Volatile.Write(ref _names, [.. _names, System.Text.Encoding.UTF8.GetBytes(name)]);
            identity = (uint)_names.Length;
            _identities.Add(name, identity);
            return true;
        }
    }
}
