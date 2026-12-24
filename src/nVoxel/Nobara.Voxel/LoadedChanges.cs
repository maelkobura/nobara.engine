// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections;
using Nobara.Core;

namespace Nobara.Voxel;

/// <summary>
/// The changes of a chunk that took the content of a provider, read from the
/// buffers of its production instead of a list of up to 32,768 changes. The
/// buffers serve another chunk once every handler was told: the list is then
/// closed, and only its count can be read.
/// </summary>
internal sealed class LoadedChanges : IReadOnlyList<VoxelBlockChange>
{
    private readonly uint[]? _states;
    private PreparedChunk? _prepared;
    private List<VoxelBlockChange>? _changes;

    /// <summary>Lists the blocks of a chunk that was not in memory.</summary>
    public LoadedChanges(PreparedChunk prepared, uint[] states)
    {
        (_prepared, _states) = (prepared, states);
        Count = prepared.Cells.Length;
    }

    /// <summary>Lists the cells that a new content changed in a chunk in memory.</summary>
    public LoadedChanges(List<VoxelBlockChange> changes)
    {
        _changes = changes;
        Count = changes.Count;
    }

    public int Count { [HotPath] get; }

    public VoxelBlockChange this[int index]
    {
        [HotPath]
        get
        {
            if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
            if (_changes is { } changes) return changes[index];
            if (_prepared is not { } prepared) throw new InvalidOperationException("The changes of a chunk that a provider filled are read while the handler runs: copy those to keep.");
            int cell = prepared.Cells[index];
            return new VoxelBlockChange(cell, 0, _states![cell], false, null);
        }
    }

    /// <summary>Gets the states of the blocks of a chunk that was not in memory, each once, air included; empty when they are not known.</summary>
    public ReadOnlySpan<uint> NewStates => _prepared is { } prepared ? prepared.Entries : default;

    /// <summary>Ends the reading, before the buffers serve another chunk.</summary>
    public void Close()
    {
        _prepared = null;
        _changes = null;
    }

    public IEnumerator<VoxelBlockChange> GetEnumerator()
    {
        for (int i = 0; i < Count; i++) yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
