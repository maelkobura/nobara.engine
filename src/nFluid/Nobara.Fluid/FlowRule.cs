// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.Fluid;

/// <summary>What the update of a cell gives.</summary>
internal enum FlowResult
{
    /// <summary>The content of the cell is known.</summary>
    Known,

    /// <summary>The content depends on a chunk that is not in memory: the cell keeps its own until the chunk loads.</summary>
    Unknown,
}

/// <summary>
/// The rule of the mode <see cref="FluidMode.Levels"/>: what a cell holds,
/// from the cells around it. A cell under fluid is full; another one takes the
/// highest level of the cells that run toward it, less one; one between two
/// sources, on a floor, becomes a source; without any of these, it is empty.
/// </summary>
/// <remarks>
/// <para>
/// The rule reads the content of the neighbors, and never that of the cell,
/// unless it is fixed. A level goes down with each cell and never comes back
/// up, so no set of cells feeds itself: the rule has one solution for given
/// blocks and sources, which the updates reach in any order. That is what lets
/// the budget split a flow over several ticks.
/// </para>
/// <para>
/// The directions in which a cell runs depend on the blocks and on the fixed
/// cells only, so that they do not change while the fluid runs.
/// </para>
/// </remarks>
internal sealed class FlowRule
{
    /// <summary>The farthest drop that a fluid looks for, in blocks.</summary>
    public const int MaximumReach = 4;

    private const int Side = (2 * MaximumReach) + 1;
    private const int ReachableCells = (2 * MaximumReach * (MaximumReach + 1)) + 1;
    private const int UnknownDirections = -1;
    private const ushort Computed = 1 << 15;
    private const int FixedKey = 1 << 14;

    private readonly CapacityTable _capacities;
    private readonly FluidLayer _layer;

    // By fluid index; the first element, and the fluids that no module defines, do not flow.
    private readonly Flow[] _flows;

    public FlowRule(IReadOnlyList<Fluid> fluids, CapacityTable capacities, FluidLayer layer)
    {
        _capacities = capacities;
        _layer = layer;
        Fluid[] levels = [.. fluids.Where(f => f.Mode == FluidMode.Levels)];
        Viscosities = [.. fluids.Select(f => f.Viscosity).Distinct().Order()];

        // Between two fluids that reach a cell with the same level, the denser one wins, then the first identifier.
        Fluid[] ranked = [.. levels.OrderByDescending(f => f.Density).ThenBy(f => f.ObjectId, StringComparer.Ordinal)];
        _flows = new Flow[fluids.Count + 1];
        foreach (Fluid fluid in levels)
        {
            _flows[fluid.Index] = new Flow(fluid, fluid.FlowDistance + 1, ReachOf(fluid), Array.IndexOf(Viscosities, fluid.Viscosity), Array.IndexOf(ranked, fluid));
            Reach = Math.Max(Reach, ReachOf(fluid));
        }
    }

    /// <summary>Gets the viscosities of the fluids of both modes, the most fluid first: one wave each.</summary>
    public int[] Viscosities { get; }

    /// <summary>Gets the farthest drop that a fluid of the context looks for.</summary>
    public int Reach { get; }

    // Faces as directions: 0 to 3 are north, east, south, and west.
    private static ReadOnlySpan<sbyte> StepX { [HotPath] get => [0, 1, 0, -1]; }

    private static ReadOnlySpan<sbyte> StepZ { [HotPath] get => [-1, 0, 1, 0]; }

    /// <summary>Gets the distance at which a fluid sees a drop: half its flow distance, 4 blocks at most.</summary>
    public static int ReachOf(Fluid fluid) => Math.Min((fluid.FlowDistance + 1) / 2, MaximumReach);

    /// <summary>Tells whether a cell is empty or holds a fluid that runs, and is not fixed: the simulation may write it.</summary>
    [HotPath]
    public bool IsFree(FluidCell cell) => cell.IsEmpty || (Flows(cell) && !IsFixed(cell));

    /// <summary>Tells whether a cell holds a fluid of the mode <see cref="FluidMode.Levels"/> that a module defines.</summary>
    [HotPath]
    public bool Flows(FluidCell cell) => cell.FluidIndex < _flows.Length && _flows[cell.FluidIndex].Fluid is not null;

    /// <summary>Gets the wave of a fluid that flows.</summary>
    [HotPath]
    public int WaveOf(FluidCell cell) => _flows[cell.FluidIndex].Wave;

    /// <summary>Computes what a free cell of the chunk holds, from the cells around it.</summary>
    [HotPath]
    public FlowResult Evaluate(FlowChunk work, int index, FluidCell current, out FluidCell next)
    {
        next = current;
        if (!IsFree(current)) return FlowResult.Known;
        (int x, int y, int z) = (index & 31, index >> 10, (index >> 5) & 31);
        Site site = Look(work, x, y, z);
        next = FluidCell.Empty;
        if (site.Capacity.Amount == 0) return FlowResult.Known;

        Site above = Look(work, x, y + 1, z);
        bool isUnder = above.IsKnown && Flows(above.Cell) && site.Capacity.IsOpenTo(BlockFace.Up, above.Capacity);
        bool isUnknown = !above.IsKnown;
        int unknownLevel = 0;
        (int bestLevel, int bestFluid) = (0, 0);
        Span<int> sources = stackalloc int[4];
        int sourceCount = 0;
        for (int d = 0; d < 4; d++)
        {
            (int sx, int sz) = (x + StepX[d], z + StepZ[d]);
            Site side = Look(work, sx, y, sz);
            if (!side.IsKnown)
            {
                isUnknown = true;
                continue;
            }

            if (!Flows(side.Cell) || !site.Capacity.IsOpenTo((BlockFace)d, side.Capacity)) continue;
            int fluid = side.Cell.FluidIndex;
            if (side.Cell.IsSource) sources[sourceCount++] = fluid;

            // What falls into the cell fills it: the levels beside do not matter.
            if (isUnder) continue;
            int level = LevelOf(side) - 1;
            if (level <= 0 || !IsBetter(level, fluid, bestLevel, bestFluid)) continue;
            int directions = GetDirections(work, sx, y, sz, side);
            if (directions == UnknownDirections) unknownLevel = Math.Max(unknownLevel, level);
            else if ((directions & (1 << Opposite(d))) != 0) (bestLevel, bestFluid) = (level, fluid);
        }

        if (sourceCount >= 2 && FindSource(sources[..sourceCount]) is var source and > 0)
        {
            Site below = Look(work, x, y - 1, z);
            if (!below.IsKnown) return Wait(current, out next);
            if (!site.Capacity.IsOpenTo(BlockFace.Down, below.Capacity) || (below.Cell.IsSource && below.Cell.FluidIndex == source))
            {
                next = new FluidCell(_flows[source].Fluid!, site.Capacity.Amount, isSource: true);
                return FlowResult.Known;
            }
        }

        if (isUnder)
        {
            next = new FluidCell(_flows[above.Cell.FluidIndex].Fluid!, site.Capacity.Amount);
            return FlowResult.Known;
        }

        // An empty cell that nothing known feeds does not wait: the search of the chunk that loads wakes it when a fluid is there.
        if (isUnknown && current.IsEmpty && bestLevel == 0 && unknownLevel == 0) return FlowResult.Known;

        // A side that may not run here matters only when it would win.
        if (isUnknown || (unknownLevel > 0 && unknownLevel >= bestLevel)) return Wait(current, out next);
        if (bestLevel == 0) return FlowResult.Known;
        ref readonly Flow flow = ref _flows[bestFluid];
        int amount = AmountOf(bestLevel, flow.Levels, site.Capacity.Amount);
        if (amount > 0) next = new FluidCell(flow.Fluid!, amount);
        return FlowResult.Known;
    }

    /// <summary>Wakes the cells of a chunk that may flow, and those of the chunks around that touch its fluid: it has just come into memory.</summary>
    /// <param name="work">The chunk.</param>
    /// <param name="cells">What it holds.</param>
    /// <returns>Whether the chunk holds a fluid of the mode.</returns>
    /// <remarks>A mass of sources, whose cells are fixed, wakes none of its own.</remarks>
    [HotPath]
    public bool Scan(FlowChunk work, ReadOnlySpan<FluidCell> cells)
    {
        bool holdsLevels = false;
        for (int index = 0; index < cells.Length; index++)
        {
            FluidCell cell = cells[index];
            if (cell.IsEmpty || !Flows(cell)) continue;
            holdsLevels = true;
            (int x, int y, int z) = (index & 31, index >> 10, (index >> 5) & 31);
            if (!IsFixed(cell)) work.Wake(index, 0);
            WakeFree(work, cells, x, y - 1, z);
            for (int d = 0; d < 4; d++) WakeFree(work, cells, x + StepX[d], y, z + StepZ[d]);
        }

        // The fluid of the chunks beside and above enters this one. The flows on the other side of a face may also come from what this chunk held before.
        for (int i = 0; i < 32; i++)
        {
            for (int j = 0; j < 32; j++)
            {
                WakeAcross(work, i, j, -1, 0, 0, 1);
                WakeAcross(work, i, j, 32, 0, 0, -1);
                WakeAcross(work, -1, i, j, 1, 0, 0);
                WakeAcross(work, 32, i, j, -1, 0, 0);
                WakeAcross(work, i, 32, j, 0, -1, 0);
                WakeAcross(work, i, -1, j, 0, 0, 0);
            }
        }

        return holdsLevels;
    }

    /// <summary>Gets the directions in which the fluid of a cell of the chunk runs, a bit per <see cref="BlockFace"/>.</summary>
    public int GetDirections(FlowChunk work, int index)
    {
        (int x, int y, int z) = (index & 31, index >> 10, (index >> 5) & 31);
        Site site = Look(work, x, y, z);
        if (site.Cell.IsEmpty || !Flows(site.Cell) || site.Capacity.Amount == 0) return 0;
        int directions = LevelOf(site) > 1 ? ComputeDirections(work, x, y, z, site) : 0;
        if (directions == UnknownDirections) return 0;
        return FindDrop(work, x, y, z, site, site.Cell.FluidIndex) is true ? directions | (1 << (int)BlockFace.Down) : directions;
    }

    [HotPath]
    private static bool IsFixed(FluidCell cell) => cell.IsSource || cell.IsReservoir;

    [HotPath]
    private static int Opposite(int direction) => (direction + 2) & 3;

    [HotPath]
    private static FlowResult Wait(FluidCell current, out FluidCell next)
    {
        next = current;
        return FlowResult.Unknown;
    }

    // Both round so that a level read back is never above the one written, even in a cell too small to tell the levels apart.
    [HotPath]
    private static int AmountOf(int level, int levels, int capacity) => level * capacity / levels;

    [HotPath]
    private int LevelOf(in Site site)
    {
        int levels = _flows[site.Cell.FluidIndex].Levels;
        if (site.Cell.IsSource) return levels;
        int capacity = site.Capacity.Amount;
        return Math.Min(levels, ((site.Cell.Amount * levels) + capacity - 1) / capacity);
    }

    [HotPath]
    private bool IsBetter(int level, int fluid, int otherLevel, int otherFluid) =>
        level != otherLevel ? level > otherLevel : fluid != otherFluid && _flows[fluid].Rank < _flows[otherFluid].Rank;

    // The fluid of which two of the sources are, and which forms new ones; 0 without.
    [HotPath]
    private int FindSource(ReadOnlySpan<int> sources)
    {
        int found = 0;
        for (int i = 1; i < sources.Length; i++)
        {
            int fluid = sources[i];
            if (!_flows[fluid].Fluid!.FormsSources || sources[..i].IndexOf(fluid) < 0) continue;
            if (found == 0 || _flows[fluid].Rank < _flows[found].Rank) found = fluid;
        }

        return found;
    }

    // A cell that another fluid holds for good stops this one as a block does.
    [HotPath]
    private bool Stops(FluidCell cell, int fluid) => cell.FluidIndex != fluid && !IsFree(cell);

    // The directions in which a cell runs, one bit each: toward the nearest drops, or all those open when it sees none.
    [HotPath]
    private int GetDirections(FlowChunk work, int x, int y, int z, in Site site)
    {
        // Only the chunk itself keeps them: another job may work on the next one.
        int near = FlowChunk.NearIndex(x, y, z);
        if (near != FlowChunk.Center) return ComputeDirections(work, x, y, z, site);
        ref ushort known = ref work.Directions[FlowChunk.LocalIndex(x, y, z)];
        int key = Computed | (IsFixed(site.Cell) ? FixedKey : 0) | (site.Cell.FluidIndex << 4);
        if ((known & ~15) == key) return known & 15;
        int directions = ComputeDirections(work, x, y, z, site);
        if (directions != UnknownDirections) known = (ushort)(key | directions);
        return directions;
    }

    [HotPath]
    private int ComputeDirections(FlowChunk work, int x, int y, int z, in Site site)
    {
        int fluid = site.Cell.FluidIndex;
        switch (FindDrop(work, x, y, z, site, fluid))
        {
            case null: return UnknownDirections;

            // What falls does not run aside; a source does both.
            case true when !IsFixed(site.Cell): return 0;
        }

        // Rings of cells around, each with the first steps of the shortest ways to it.
        int reach = _flows[fluid].Reach;
        Span<byte> places = stackalloc byte[Side * Side];
        places.Clear();
        Span<sbyte> cellX = stackalloc sbyte[ReachableCells];
        Span<sbyte> cellZ = stackalloc sbyte[ReachableCells];
        Span<byte> firstSteps = stackalloc byte[ReachableCells];
        Span<FluidCapacity> capacities = stackalloc FluidCapacity[ReachableCells];
        capacities[0] = site.Capacity;
        (cellX[0], cellZ[0], firstSteps[0]) = (0, 0, 0);
        places[PlaceOf(0, 0)] = 1;
        (int ringStart, int count, int open) = (0, 1, 0);
        for (int distance = 1; distance <= reach; distance++)
        {
            int ringEnd = count;
            for (int from = ringStart; from < ringEnd; from++)
            {
                for (int d = 0; d < 4; d++)
                {
                    (int dx, int dz) = (cellX[from] + StepX[d], cellZ[from] + StepZ[d]);
                    ref byte place = ref places[PlaceOf(dx, dz)];
                    if (place != 0 && place <= ringEnd) continue;
                    byte steps = distance == 1 ? (byte)(1 << d) : firstSteps[from];
                    if (place != 0)
                    {
                        if (capacities[from].IsOpenTo((BlockFace)d, capacities[place - 1])) firstSteps[place - 1] |= steps;
                        continue;
                    }

                    Site next = Look(work, x + dx, y, z + dz);
                    if (!next.IsKnown) return UnknownDirections;
                    if (!capacities[from].IsOpenTo((BlockFace)d, next.Capacity) || Stops(next.Cell, fluid)) continue;
                    (cellX[count], cellZ[count], firstSteps[count], capacities[count]) = ((sbyte)dx, (sbyte)dz, steps, next.Capacity);
                    place = (byte)++count;
                    if (distance == 1) open |= steps;
                }
            }

            int nearest = 0;
            for (int i = ringEnd; i < count; i++)
            {
                switch (FindDrop(work, x + cellX[i], y, z + cellZ[i], new Site(true, default, capacities[i]), fluid))
                {
                    case null: return UnknownDirections;
                    case true:
                        nearest |= firstSteps[i];
                        break;
                }
            }

            if (nearest != 0) return nearest;
            if (count == ringEnd) break;
            ringStart = ringEnd;
        }

        return open;
    }

    [HotPath]
    private static int PlaceOf(int dx, int dz) => dx + MaximumReach + (Side * (dz + MaximumReach));

    // Whether a fluid falls from a cell; null when the cell under it is not in memory. A block to destroy holds it until it breaks, if it does.
    [HotPath]
    private bool? FindDrop(FlowChunk work, int x, int y, int z, in Site site, int fluid)
    {
        Site below = Look(work, x, y - 1, z);
        return !below.IsKnown ? null : site.Capacity.IsOpenTo(BlockFace.Down, below.Capacity) && !below.Capacity.IsDestroyedByFluids && !Stops(below.Cell, fluid);
    }

    // The cell at coordinates of the chunk that go a little beyond it.
    [HotPath]
    private Site Look(FlowChunk work, int x, int y, int z)
    {
        int near = FlowChunk.NearIndex(x, y, z);
        if (work.Grid.Bounds is { } bounds && !bounds.Contains(ToGrid(work, x, y, z))) return new Site(true, default, default);
        if (work.Near[near] is not { } chunk) return default;
        int index = FlowChunk.LocalIndex(x, y, z);
        return new Site(true, work.HasFluid[near] ? _layer.Get(chunk, index) : default, _capacities.Get(chunk, index));
    }

    [HotPath]
    internal static BlockCoordinate ToGrid(FlowChunk work, int x, int y, int z)
    {
        ChunkCoordinate chunk = work.Chunk.Coordinate;
        return new BlockCoordinate((chunk.X * 32) + x, (chunk.Y * 32) + y, (chunk.Z * 32) + z);
    }

    [HotPath]
    private void WakeFree(FlowChunk work, ReadOnlySpan<FluidCell> cells, int x, int y, int z)
    {
        // The other side of a face is looked at from there, below.
        if (((x | y | z) & ~31) != 0) return;
        int index = FlowChunk.LocalIndex(x, y, z);
        if (IsFree(cells[index]) && _capacities.Get(work.Chunk, index).Amount > 0) work.Wake(index, 0);
    }

    // One pair of cells across a face: outside, and the step to the inside; no step for the face below, through which nothing enters.
    [HotPath]
    private void WakeAcross(FlowChunk work, int x, int y, int z, int stepX, int stepY, int stepZ)
    {
        int near = FlowChunk.NearIndex(x, y, z);
        if (work.Near[near] is not { } chunk) return;
        bool isBelow = (stepX | stepY | stepZ) == 0;
        (int ix, int iy, int iz) = isBelow ? (x, y + 1, z) : (x + stepX, y + stepY, z + stepZ);
        (int outsideIndex, int insideIndex) = (FlowChunk.LocalIndex(x, y, z), FlowChunk.LocalIndex(ix, iy, iz));
        FluidCell outside = work.HasFluid[near] ? _layer.Get(chunk, outsideIndex) : default;
        FluidCell inside = work.HasFluid[FlowChunk.Center] ? _layer.Get(work.Chunk, insideIndex) : default;
        if (outside.IsEmpty && inside.IsEmpty) return;

        // From the inside out: below and beside, not above. A flow outside is looked at again, whatever it touches.
        bool leaves = !inside.IsEmpty && Flows(inside) && stepY == 0;
        // A full block has no room for a flow, and stays asleep.
        if (IsFree(outside) && (!outside.IsEmpty || (leaves && _capacities.Get(chunk, outsideIndex).Amount > 0))) work.WakeAt(x, y, z, 0);
        if (!isBelow && !outside.IsEmpty && Flows(outside) && IsFree(inside) && (!inside.IsEmpty || _capacities.Get(work.Chunk, insideIndex).Amount > 0)) work.WakeAt(ix, iy, iz, 0);
    }

    /// <summary>A cell with what its block leaves to fluids.</summary>
    private readonly struct Site
    {
        public readonly FluidCapacity Capacity;
        public readonly FluidCell Cell;
        public readonly bool IsKnown;

        [HotPath]
        public Site(bool isKnown, FluidCell cell, FluidCapacity capacity) => (IsKnown, Cell, Capacity) = (isKnown, cell, capacity);
    }

    /// <summary>What the rule reads of a fluid.</summary>
    /// <param name="Fluid">The fluid, or <see langword="null"/> when it does not flow.</param>
    /// <param name="Levels">The levels of a cell, from 1 to that of a source: one more than the flow distance.</param>
    /// <param name="Reach">The distance at which it sees a drop.</param>
    /// <param name="Wave">The index of its viscosity.</param>
    /// <param name="Rank">Its place among the fluids, the first one winning a cell at equal levels.</param>
    private readonly record struct Flow(Fluid? Fluid, int Levels, int Reach, int Wave, int Rank);
}
