// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.Fluid;

/// <summary>A cell that a reaction changes, as a job notes it.</summary>
/// <param name="Cell">The cell, packed by <see cref="FlowChunk.Pack"/> without a wave.</param>
/// <param name="Rank">The rank of the reaction.</param>
/// <param name="Role">What the cell is in it.</param>
[method: HotPath]
internal readonly record struct ReactionHit(uint Cell, int Rank, ReactionRole Role);

/// <summary>What a cell is in a reaction.</summary>
internal enum ReactionRole
{
    /// <summary>It holds the fluid of the conditions.</summary>
    Fluid,

    /// <summary>It holds the other fluid.</summary>
    OtherFluid,

    /// <summary>It is the block.</summary>
    Block,
}

/// <summary>
/// The reactions that happen. An update of a cell looks at the six cells
/// around it, while nothing changes; a cell that several contacts change gets
/// the result of the first reaction in rank, whatever the order of the
/// updates. The next tick applies the results together, on the cells that are
/// still as they were: the blocks as one batch, then the fluids.
/// </summary>
internal sealed class FluidReactor(FluidLayer layer, CapacityTable capacities, IFluidRegistry fluids)
{
    private readonly Dictionary<(Chunk Chunk, int Index), Planned> _planned = [];
    private readonly List<Made> _made = [];
    private IVoxelBatches _batches = null!;

    /// <summary>Gets the reactions of the context.</summary>
    public ReactionTable Table { [HotPath] get; private set; } = null!;

    /// <summary>Gets the number of cells that change in the next tick.</summary>
    public int Count => _planned.Count;

    // By BlockFace: the step to the cell behind.
    private static ReadOnlySpan<sbyte> StepX { [HotPath] get => [0, 1, 0, -1, 0, 0]; }

    private static ReadOnlySpan<sbyte> StepY { [HotPath] get => [0, 0, 0, 0, 1, -1]; }

    private static ReadOnlySpan<sbyte> StepZ { [HotPath] get => [-1, 0, 1, 0, 0, 0]; }

    public void Initialize(IVoxelBatches batches) => _batches = batches;

    public void Start(ReactionTable table) => Table = table;

    /// <summary>Finds the reactions of a cell with those around it, and notes the cells that they change.</summary>
    /// <returns>Whether the cell itself changes: nothing else happens to it in this pass.</returns>
    [HotPath]
    public bool Examine(FlowChunk work, int index, FluidCell cell)
    {
        int blockClass = Table.HasBlocks ? Table.ClassOf(work.Chunk.GetState(index)) : 0;
        bool reacts = Table.Reacts(cell);
        if (!reacts && blockClass == 0) return false;
        uint state = work.Chunk.GetState(index);
        FluidCapacity capacity = capacities.Get(work.Chunk, index);
        (int x, int y, int z) = (index & 31, index >> 10, (index >> 5) & 31);
        bool changes = false;
        for (int face = 0; face < 6; face++)
        {
            (int ox, int oy, int oz) = (x + StepX[face], y + StepY[face], z + StepZ[face]);
            int near = FlowChunk.NearIndex(ox, oy, oz);
            if (work.Near[near] is not { } chunk || (work.Grid.Bounds is { } bounds && !bounds.Contains(FlowRule.ToGrid(work, ox, oy, oz)))) continue;
            int otherIndex = FlowChunk.LocalIndex(ox, oy, oz);
            FluidCell other = work.HasFluid[near] ? layer.Get(chunk, otherIndex) : default;
            int otherClass = reacts && Table.HasBlocks ? Table.ClassOf(chunk.GetState(otherIndex)) : 0;
            bool areFluids = reacts && Table.MayReact(cell, other);
            bool isWithBlock = reacts && Table.MayReact(cell, otherClass);
            bool isBlock = Table.MayReact(other, blockClass);
            if (!areFluids && !isWithBlock && !isBlock) continue;
            uint otherState = chunk.GetState(otherIndex);
            FluidCapacity otherCapacity = capacities.Get(chunk, otherIndex);
            uint self = FlowChunk.Pack(FlowChunk.Center, index, 0);
            uint neighbor = FlowChunk.Pack(near, otherIndex, 0);
            (ContactPlace place, ContactPlace otherPlace) = PlaceOf((BlockFace)face);
            if (areFluids && capacity.IsOpenTo((BlockFace)face, otherCapacity) && Table.Find(cell, other, place, out bool isWith) is >= 0 and var fluidRank)
            {
                changes |= Note(work, self, fluidRank, isWith ? ReactionRole.OtherFluid : ReactionRole.Fluid, state, cell);
                Note(work, neighbor, fluidRank, isWith ? ReactionRole.Fluid : ReactionRole.OtherFluid, otherState, other);
            }

            if (isWithBlock && capacity.GetOpenings((BlockFace)face) != 0 && Table.Find(cell, otherClass, place) is >= 0 and var ownRank)
            {
                changes |= Note(work, self, ownRank, ReactionRole.Fluid, state, cell);
                Note(work, neighbor, ownRank, ReactionRole.Block, otherState, other);
            }

            if (isBlock && otherCapacity.GetOpenings(Opposite((BlockFace)face)) != 0 && Table.Find(other, blockClass, otherPlace) is >= 0 and var otherRank)
            {
                changes |= Note(work, self, otherRank, ReactionRole.Block, state, cell);
                Note(work, neighbor, otherRank, ReactionRole.Fluid, otherState, other);
            }
        }

        return changes;
    }

    /// <summary>Wakes the cells of a chunk that has just come into memory and that may react: a save, or a generator, may leave a contact there.</summary>
    [HotPath]
    public void Scan(FlowChunk work, ReadOnlySpan<FluidCell> cells)
    {
        if (work.HasFluid[FlowChunk.Center]) ScanInside(work, cells);
        for (int i = 0; i < 32; i++)
        {
            for (int j = 0; j < 32; j++)
            {
                ScanAcross(work, cells, i, j, 0, 0, 0, -1);
                ScanAcross(work, cells, 31, i, j, 1, 0, 0);
                ScanAcross(work, cells, i, j, 31, 0, 0, 1);
                ScanAcross(work, cells, 0, i, j, -1, 0, 0);
                ScanAcross(work, cells, i, 31, j, 0, 1, 0);
                ScanAcross(work, cells, i, 0, j, 0, -1, 0);
            }
        }
    }

    /// <summary>Tells whether a cell that gets a fluid has to be looked at for the one above it, which the flow does not wake.</summary>
    [HotPath]
    public bool MayReactAbove(FlowChunk work, int index, FluidCell next)
    {
        if (!Table.Reacts(next) || layer.Get(work.Chunk, index).FluidIndex == next.FluidIndex) return false;

        // Another job may be writing the chunk above: the cell is looked at whatever is there.
        int above = index + 1024;
        return above >= Chunk.Volume || Table.MayReact(next, layer.Get(work.Chunk, above)) || (Table.HasBlocks && Table.MayReact(next, Table.ClassOf(work.Chunk.GetState(above))));
    }

    /// <summary>Takes the cells that a chunk noted in a pass. The first reaction in rank wins a cell.</summary>
    public void Collect(FlowChunk work)
    {
        foreach (ReactionHit hit in work.Hits)
        {
            (int near, int index, _) = FlowChunk.Unpack(hit.Cell);
            Chunk chunk = work.Near[near]!;
            if (_planned.TryGetValue((chunk, index), out Planned planned) && (planned.Rank, planned.Role).CompareTo((hit.Rank, hit.Role)) <= 0) continue;
            _planned[(chunk, index)] = new Planned(work.Grid, hit.Rank, hit.Role, layer.Get(chunk, index), chunk.GetState(index));
        }

        work.Hits.Clear();
    }

    /// <summary>Submits the blocks that the last pass decided, as one technical batch of cause <see cref="BlockCause.Fluid"/>, and keeps the fluids for <see cref="Make"/>.</summary>
    /// <param name="swept">The blocks that fluids destroy: one that reacts does not break as well.</param>
    public void Submit(SweptBlocks swept)
    {
        if (_planned.Count == 0) return;
        BlockBatch? batch = null;
        foreach (((Chunk chunk, int index), Planned planned) in _planned)
        {
            // Another module may have changed the cell since, or the chunk may have left memory.
            Grid grid = planned.Grid;
            if (grid.IsDestroyed || !grid.Storage.TryGetChunk(chunk.Coordinate, out Chunk? current) || !ReferenceEquals(current, chunk) || chunk.GetState(index) != planned.State) continue;
            FluidCell cell = layer.Get(chunk, index);
            if (planned.Role != ReactionRole.Block && (cell.FluidIndex != planned.Cell.FluidIndex || cell.IsSource != planned.Cell.IsSource)) continue;
            FluidReactionResult result = ResultOf(planned.Rank, planned.Role);
            BlockCoordinate at = FluidLayer.ToGrid(chunk, index);
            swept.Remove(grid, at);
            uint state = result.Kind == FluidReactionResultKind.Block ? result.BlockState : planned.Role == ReactionRole.Block ? 0 : planned.State;
            if (state != planned.State)
            {
                (batch ??= new BlockBatch(_planned.Count) { Cause = BlockCause.Fluid }).Add(new BlockChange(new BlockPosition(grid.Identifier, at.X, at.Y, at.Z), planned.State, state));
                if (planned.Role != ReactionRole.Block) layer.Consume(chunk, index);
            }

            if (result.Kind == FluidReactionResultKind.Fluid || (result.Kind == FluidReactionResultKind.Empty && planned.Role != ReactionRole.Block)) _made.Add(new Made(grid, at, result.Fluid, result.IsSource, IsFull: result.IsSource || planned.Role == ReactionRole.Block));
        }

        _planned.Clear();
        if (batch is not null) _batches.SubmitTechnical(batch);
    }

    /// <summary>Writes the fluids that the reactions make, once the blocks of the tick are applied.</summary>
    /// <returns>The volumes that reactions took and gave.</returns>
    public FluidBalance Make()
    {
        FluidBalance balance = new(0, 0, 0, 0, FromReactions: 0, ToReactions: layer.EndConsuming());
        foreach (Made made in _made)
        {
            if (made.Grid.IsDestroyed) continue;
            FluidCell before = layer.Get(made.Grid, made.Cell);
            int capacity = layer.GetCapacity(made.Grid, made.Cell).Amount;
            int amount = made.Fluid is null ? 0 : made.IsFull ? capacity : Math.Min(before.Amount, capacity);
            FluidCell after = amount == 0 ? FluidCell.Empty : new FluidCell(made.Fluid!, amount, made.IsSource);
            if (!layer.Set(made.Grid, made.Cell, after)) continue;
            balance = balance with { FromReactions = balance.FromReactions + VolumeOf(after), ToReactions = balance.ToReactions + VolumeOf(before) };
        }

        _made.Clear();
        return balance;
    }

    public void Clear()
    {
        _planned.Clear();
        _made.Clear();
        layer.EndConsuming();
    }

    [HotPath]
    private static (ContactPlace Place, ContactPlace Other) PlaceOf(BlockFace face) => face switch
    {
        BlockFace.Up => (ContactPlace.Below, ContactPlace.Above),
        BlockFace.Down => (ContactPlace.Above, ContactPlace.Below),
        _ => (ContactPlace.Beside, ContactPlace.Beside),
    };

    [HotPath]
    private static BlockFace Opposite(BlockFace face) => face switch
    {
        BlockFace.North => BlockFace.South,
        BlockFace.East => BlockFace.West,
        BlockFace.South => BlockFace.North,
        BlockFace.West => BlockFace.East,
        BlockFace.Up => BlockFace.Down,
        _ => BlockFace.Up,
    };

    // The volume of a cell that the balance counts.
    private long VolumeOf(FluidCell cell) => !cell.IsReservoir && fluids.Get(cell) is { Mode: FluidMode.Volume } ? cell.Amount : 0;

    [HotPath]
    private FluidReactionResult ResultOf(int rank, ReactionRole role) => role == ReactionRole.Fluid ? Table.Get(rank).Result : Table.Get(rank).WithResult;

    // Notes a cell, when the reaction changes it.
    [HotPath]
    private bool Note(FlowChunk work, uint cell, int rank, ReactionRole role, uint state, FluidCell content)
    {
        FluidReactionResult result = ResultOf(rank, role);
        bool changes = result.Kind switch
        {
            FluidReactionResultKind.Unchanged => false,

            // A fluid does not turn into a block where there is one already, such as a slab: both stay.
            FluidReactionResultKind.Block => role == ReactionRole.Block ? result.BlockState != state : state == 0,
            FluidReactionResultKind.Fluid => role == ReactionRole.Block || content.FluidIndex != result.Fluid!.Index || content.IsSource != result.IsSource,
            _ => true,
        };
        if (changes) work.Hits.Add(new ReactionHit(cell, rank, role));
        return changes;
    }

    [HotPath]
    private void ScanInside(FlowChunk work, ReadOnlySpan<FluidCell> cells)
    {
        if (Table.HasFluids)
        {
            // Each pair once: the update of one of its cells sees the other.
            for (int index = 0; index < cells.Length; index++)
            {
                FluidCell cell = cells[index];
                if (!Table.Reacts(cell)) continue;
                if (((index & 31) < 31 && Table.MayReact(cell, cells[index + 1]))
                    || ((index & 1023) < 992 && Table.MayReact(cell, cells[index + 32]))
                    || (index < Chunk.Volume - 1024 && Table.MayReact(cell, cells[index + 1024])))
                {
                    work.Wake(index, 0);
                }
            }
        }

        if (!Table.HasBlocks) return;
        for (int index = 0; index < cells.Length; index++)
        {
            int blockClass = Table.ClassOf(work.Chunk.GetState(index));
            if (blockClass == 0) continue;
            (int x, int y, int z) = (index & 31, index >> 10, (index >> 5) & 31);
            for (int face = 0; face < 6; face++)
            {
                (int ox, int oy, int oz) = (x + StepX[face], y + StepY[face], z + StepZ[face]);
                if (((ox | oy | oz) & ~31) == 0 && Table.MayReact(cells[FlowChunk.LocalIndex(ox, oy, oz)], blockClass)) work.Wake(index, 0);
            }
        }
    }

    // A pair of cells across a face of the chunk: the one inside wakes.
    [HotPath]
    private void ScanAcross(FlowChunk work, ReadOnlySpan<FluidCell> cells, int x, int y, int z, int stepX, int stepY, int stepZ)
    {
        int near = FlowChunk.NearIndex(x + stepX, y + stepY, z + stepZ);
        if (work.Near[near] is not { } chunk) return;
        (int index, int otherIndex) = (FlowChunk.LocalIndex(x, y, z), FlowChunk.LocalIndex(x + stepX, y + stepY, z + stepZ));
        FluidCell inside = cells[index];
        FluidCell outside = work.HasFluid[near] ? layer.Get(chunk, otherIndex) : default;
        if (inside.IsEmpty && outside.IsEmpty) return;
        bool reacts = Table.MayReact(inside, outside);
        if (!reacts && Table.HasBlocks) reacts = Table.MayReact(inside, Table.ClassOf(chunk.GetState(otherIndex))) || Table.MayReact(outside, Table.ClassOf(work.Chunk.GetState(index)));
        if (reacts) work.Wake(index, 0);
    }

    /// <summary>What happens to a cell in the next tick, and what it held when that was decided.</summary>
    private readonly record struct Planned(Grid Grid, int Rank, ReactionRole Role, FluidCell Cell, uint State);

    /// <summary>A fluid to write; none empties the cell.</summary>
    private readonly record struct Made(Grid Grid, BlockCoordinate Cell, Fluid? Fluid, bool IsSource, bool IsFull);
}
