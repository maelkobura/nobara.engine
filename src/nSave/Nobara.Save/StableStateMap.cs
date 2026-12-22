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
/// A state that the context lacks becomes the closest state of its block, or
/// the placeholder when the block itself is absent, and keeps its identifier
/// as an original state (<see cref="IOriginalStates"/>).
/// </summary>
/// <remarks>
/// One map writes the chunks of one thread, one at a time: <see cref="Begin"/>
/// starts a chunk, the serialization of nVoxel asks for each state of its
/// palette, then <see cref="CopyTo"/> gives the table. A map that reads is
/// built from the table of one record.
/// </remarks>
internal sealed class StableStateMap : IChunkStateMap
{
    private const string Prefix = "block:";

    private readonly IBlockRegistry _blocks;
    private readonly IOriginalStates _originals;
    private readonly int[] _storedOf;

    // The table being written: a state, or the number of an original state when the second value is not 0.
    private readonly List<(uint State, uint Original)> _states = [];
    private readonly Dictionary<uint, uint> _storedOriginals = [];
    private uint[] _local = [];
    private uint[] _localOriginals = [];
    private int _localCount;

    /// <summary>Creates a map for the states of a registry.</summary>
    /// <param name="blocks">The registry, frozen.</param>
    /// <param name="originals">The original states of the context.</param>
    public StableStateMap(IBlockRegistry blocks, IOriginalStates originals)
    {
        _blocks = blocks;
        _originals = originals;
        _storedOf = new int[blocks.StateCount];
        Array.Fill(_storedOf, -1);
    }

    /// <summary>Gets the number of states in the table of the chunk being written.</summary>
    public int Count => _states.Count;

    /// <summary>Starts the table of a chunk to write.</summary>
    public void Begin()
    {
        foreach ((uint state, uint original) in _states)
        {
            if (original == 0) _storedOf[state] = -1;
        }

        _states.Clear();
        _storedOriginals.Clear();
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
            _states.Add((state, 0));
        }

        return (uint)stored;
    }

    /// <inheritdoc/>
    [HotPath]
    public uint ToStoredOriginal(uint original, uint state)
    {
        if (_storedOriginals.TryGetValue(original, out uint stored)) return stored;
        stored = (uint)_states.Count;
        _storedOriginals.Add(original, stored);
        _states.Add((state, original));
        return stored;
    }

    /// <summary>Writes the stable identifier of each state of the table, in the order of their positions.</summary>
    /// <param name="table">The table of a record, emptied first.</param>
    public void CopyTo(RepeatedField<string> table)
    {
        table.Clear();
        foreach ((uint state, uint original) in _states) table.Add(original == 0 ? _blocks.Describe(state) : _originals.GetIdentifier(original));
    }

    /// <summary>Takes the table of a record to read, and finds the state of each identifier.</summary>
    /// <param name="table">The stable identifiers.</param>
    /// <param name="error">Why the table is refused, or <see langword="null"/>.</param>
    /// <returns><see langword="false"/> when an identifier is malformed, or when the context cannot number one more original state.</returns>
    public bool TryLoad(IReadOnlyList<string> table, out string? error)
    {
        if (_local.Length < table.Count) (_local, _localOriginals) = (new uint[table.Count], new uint[table.Count]);
        _localCount = table.Count;
        for (int i = 0; i < table.Count; i++)
        {
            _localOriginals[i] = 0;
            if (_blocks.TryParseState(table[i], out _local[i])) continue;
            if (!IsWellFormed(table[i]))
            {
                _localCount = 0;
                error = $"'{table[i]}' is not the identifier of a block state.";
                return false;
            }

            if (!_originals.TryAdd(table[i], out _localOriginals[i]))
            {
                _localCount = 0;
                error = $"The block state '{table[i]}' is not known in this context, which holds too many unknown states already.";
                return false;
            }

            if (!_blocks.TryParseClosestState(table[i], out _local[i])) _local[i] = _blocks.Placeholder.DefaultState;
        }

        error = null;
        return true;
    }

    /// <summary>Gets the identifier of the block of a state: what comes before its properties.</summary>
    public static string BlockOf(string state)
    {
        int open = state.IndexOf('[', StringComparison.Ordinal);
        return open < 0 ? state : state[..open];
    }

    private static bool IsWellFormed(string state)
    {
        string block = BlockOf(state);
        return block.Length > Prefix.Length && block.StartsWith(Prefix, StringComparison.Ordinal) && (block.Length == state.Length || state.EndsWith(']'));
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

    /// <inheritdoc/>
    public uint GetOriginal(uint stored) => stored < (uint)_localCount ? _localOriginals[stored] : 0;
}
