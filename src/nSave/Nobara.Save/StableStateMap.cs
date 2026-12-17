// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf.Collections;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.Save;

/// <summary>
/// The identity of block states in a chunk record: each value of the palette
/// is a position in the table of stable identifiers that the record carries
/// (<c>ChunkRecord.block_states</c>), such as
/// <c>block:example.blocks.lamp[lit=true]</c>. No runtime index reaches the
/// medium, so a world reads the same when modules add or remove blocks.
/// </summary>
/// <remarks>
/// One map writes the chunks of one thread, one at a time: <see cref="Begin"/>
/// starts a chunk, the serialization of nVoxel asks for each state of its
/// palette, then <see cref="CopyTo"/> gives the table. A map that reads is
/// built from the table of one record.
/// </remarks>
internal sealed class StableStateMap : IChunkStateMap
{
    private readonly IBlockRegistry _blocks;
    private readonly int[] _storedOf;
    private readonly List<uint> _states = [];
    private uint[] _local = [];
    private int _localCount;

    /// <summary>Creates a map for the states of a registry.</summary>
    /// <param name="blocks">The registry, frozen.</param>
    public StableStateMap(IBlockRegistry blocks)
    {
        _blocks = blocks;
        _storedOf = new int[blocks.StateCount];
        Array.Fill(_storedOf, -1);
    }

    /// <summary>Gets the number of states in the table of the chunk being written.</summary>
    public int Count => _states.Count;

    /// <summary>Starts the table of a chunk to write.</summary>
    public void Begin()
    {
        foreach (uint state in _states) _storedOf[state] = -1;
        _states.Clear();
    }

    /// <inheritdoc/>
    [HotPath]
    public uint ToStored(uint state)
    {
        int stored = _storedOf[state];
        if (stored < 0)
        {
            stored = _states.Count;
            _storedOf[state] = stored;
            _states.Add(state);
        }

        return (uint)stored;
    }

    /// <summary>Writes the stable identifier of each state of the table, in the order of their positions.</summary>
    /// <param name="table">The table of a record, emptied first.</param>
    public void CopyTo(RepeatedField<string> table)
    {
        table.Clear();
        foreach (uint state in _states) table.Add(_blocks.Describe(state));
    }

    /// <summary>Takes the table of a record to read, and finds the state of each identifier.</summary>
    /// <param name="table">The stable identifiers.</param>
    /// <param name="error">Why the table is refused, or <see langword="null"/>.</param>
    /// <returns><see langword="false"/> when an identifier names no state of this context.</returns>
    public bool TryLoad(IReadOnlyList<string> table, out string? error)
    {
        if (_local.Length < table.Count) _local = new uint[table.Count];
        _localCount = table.Count;
        for (int i = 0; i < table.Count; i++)
        {
            if (!_blocks.TryParseState(table[i], out _local[i]))
            {
                _localCount = 0;
                error = $"The block state '{table[i]}' is not known in this context.";
                return false;
            }
        }

        error = null;
        return true;
    }

    /// <inheritdoc/>
    public bool TryToLocal(uint stored, out uint state)
    {
        if (stored < (uint)_localCount)
        {
            state = _local[stored];
            return true;
        }

        state = 0;
        return false;
    }
}
