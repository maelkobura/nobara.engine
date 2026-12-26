// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.Fluid;

/// <summary>A volume that a block pushed out of its cell, or that found no cell in a merge of grids, for a fluid whose mode is <see cref="FluidMode.Volume"/>.</summary>
/// <param name="LocalIndex">The local index of the cell.</param>
/// <param name="Fluid">The fluid.</param>
/// <param name="Amount">The amount that no longer fits in the cell.</param>
[method: HotPath]
public readonly record struct DisplacedFluid(int LocalIndex, Fluid Fluid, int Amount);

/// <summary>Handles the changes of the fluid layer in a chunk.</summary>
/// <param name="changes">The changes, which the handler reads before it returns.</param>
public delegate void FluidChangesHandler(in FluidChanges changes);

/// <summary>
/// The cells of a chunk whose fluid changed during a tick. Enumerate it to get
/// their local indices, in increasing order; read what they hold now with
/// <see cref="IFluidLayer.Get(Chunk, int)"/>.
/// </summary>
public readonly ref struct FluidChanges
{
    private readonly ReadOnlySpan<ulong> _cells;

    [HotPath]
    internal FluidChanges(Grid grid, Chunk chunk, ReadOnlySpan<ulong> cells, ReadOnlySpan<DisplacedFluid> displaced)
    {
        Grid = grid;
        Chunk = chunk;
        _cells = cells;
        Displaced = displaced;
    }

    /// <summary>Gets the grid.</summary>
    public Grid Grid { [HotPath] get; }

    /// <summary>Gets the chunk.</summary>
    public Chunk Chunk { [HotPath] get; }

    /// <summary>Gets a bit per cell, by local index.</summary>
    internal ReadOnlySpan<ulong> Words { [HotPath] get => _cells; }

    /// <summary>
    /// Gets what blocks pushed out of their cells, and what a merge of grids
    /// found no room for: these volumes are in no cell any more, and are lost
    /// unless the handler puts them elsewhere. In the terrain, the simulation
    /// looks for room first, and only what found none is here. A cell may come
    /// more than once.
    /// </summary>
    public ReadOnlySpan<DisplacedFluid> Displaced { [HotPath] get; }

    /// <summary>Counts the cells that changed.</summary>
    /// <returns>The number of cells.</returns>
    [HotPath]
    public int Count()
    {
        int count = 0;
        foreach (ulong word in _cells) count += BitOperations.PopCount(word);
        return count;
    }

    /// <summary>Tells whether a cell changed.</summary>
    /// <param name="localIndex">The local index of the cell.</param>
    /// <returns><see langword="true"/> when it did.</returns>
    [HotPath]
    public bool Contains(int localIndex) => (_cells[localIndex >> 6] >> (localIndex & 63) & 1) != 0;

    /// <summary>Enumerates the local indices of the cells that changed.</summary>
    /// <returns>The enumerator.</returns>
    [HotPath]
    public Enumerator GetEnumerator() => new(_cells);

    /// <summary>Enumerates the cells that changed.</summary>
    public ref struct Enumerator
    {
        private readonly ReadOnlySpan<ulong> _cells;
        private ulong _word;
        private int _next;

        [HotPath]
        internal Enumerator(ReadOnlySpan<ulong> cells)
        {
            _cells = cells;
            _word = 0;
            _next = 0;
            Current = -1;
        }

        /// <summary>Gets the local index of the cell.</summary>
        public int Current { [HotPath] readonly get; private set; }

        /// <summary>Goes to the next cell.</summary>
        /// <returns><see langword="false"/> after the last one.</returns>
        [HotPath]
        public bool MoveNext()
        {
            while (_word == 0)
            {
                if (_next == _cells.Length) return false;
                _word = _cells[_next++];
            }

            Current = ((_next - 1) << 6) + BitOperations.TrailingZeroCount(_word);
            _word &= _word - 1;
            return true;
        }
    }
}
