// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.Fluid;

/// <summary>
/// The blocks that fluids destroy (<c>&lt;DestroyedByFluids&gt;</c>): a pass
/// notes them, and the next tick breaks them as one action, whose hooks may
/// keep some of them. The fluid enters once the block is gone.
/// </summary>
internal sealed class SweptBlocks
{
    private readonly Dictionary<(Grid Grid, BlockCoordinate Cell), uint> _pending = [];
    private readonly HashSet<(Grid Grid, BlockCoordinate Cell)> _added = [];
    private IVoxelBatches _batches = null!;
    private IMultiBlockRegistry _multiBlocks = null!;

    /// <summary>Gets the number of blocks to break in the next tick.</summary>
    public int Count => _pending.Count;

    public void Initialize(IVoxelBatches batches, IMultiBlockRegistry multiBlocks) => (_batches, _multiBlocks) = (batches, multiBlocks);

    /// <summary>Takes the blocks that a chunk noted in a pass.</summary>
    public void Collect(FlowChunk work)
    {
        foreach (uint packed in work.Swept)
        {
            (int near, int index, _) = FlowChunk.Unpack(packed);
            Chunk chunk = work.Near[near]!;
            _pending[(work.Grid, FluidLayer.ToGrid(chunk, index))] = chunk.GetState(index);
        }

        work.Swept.Clear();
    }

    /// <summary>Leaves a block out: something else happens to it.</summary>
    public void Remove(Grid grid, BlockCoordinate cell) => _pending.Remove((grid, cell));

    public void Clear() => _pending.Clear();

    /// <summary>Submits the blocks that are still there, as one action of cause <see cref="BlockCause.Fluid"/>.</summary>
    public void Submit()
    {
        if (_pending.Count == 0) return;
        var batch = new BlockBatch(_pending.Count) { Cause = BlockCause.Fluid };
        ulong group = 0;
        foreach (((Grid grid, BlockCoordinate cell), uint state) in _pending)
        {
            if (grid.IsDestroyed || grid.GetBlock(cell) != state || _added.Contains((grid, cell))) continue;
            if (!_multiBlocks.IsMultiBlock(state))
            {
                batch.Add(new BlockChange(new BlockPosition(grid.Identifier, cell.X, cell.Y, cell.Z), state, 0));
                continue;
            }

            // A block of several cells breaks whole, and not while one of its chunks is not in memory.
            IReadOnlyList<BlockCell> footprint = _multiBlocks.GetFootprint(state);
            BlockCoordinate origin = _multiBlocks.GetOrigin(state, cell);
            if (!footprint.All(offset => IsPart(grid, At(origin, offset), state))) continue;
            group++;
            foreach (BlockCell offset in footprint)
            {
                BlockCoordinate part = At(origin, offset);
                _added.Add((grid, part));
                batch.Add(new BlockChange(new BlockPosition(grid.Identifier, part.X, part.Y, part.Z), grid.GetBlock(part), 0, group));
            }
        }

        _pending.Clear();
        _added.Clear();
        if (batch.Count > 0) _batches.Submit(batch);
    }

    private static BlockCoordinate At(BlockCoordinate origin, BlockCell offset) => new(origin.X + offset.X, origin.Y + offset.Y, origin.Z + offset.Z);

    // The parts of a block are states of one type.
    private bool IsPart(Grid grid, BlockCoordinate cell, uint state) =>
        grid.TryGetBlock(cell, out uint part) && _multiBlocks.IsMultiBlock(part) && ReferenceEquals(_multiBlocks.GetCell(part, cell).Type, _multiBlocks.GetCell(state, cell).Type);
}
