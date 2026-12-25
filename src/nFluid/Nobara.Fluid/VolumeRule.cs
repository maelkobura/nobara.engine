// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.Fluid;

/// <summary>
/// The rule of the mode <see cref="FluidMode.Volume"/>: a cell gives what it
/// holds to the cell below, up to its room, then levels the rest with the
/// cells beside it that are less full. What leaves a cell enters another one.
/// </summary>
/// <remarks>
/// <para>
/// A cell is updated in place: it writes its own chunk and the chunks that its
/// faces touch, which no other job may use meanwhile (<see cref="ColorOf"/>).
/// Each gift thus sees what the ones before it did, so that no volume is given
/// twice and none has to come back.
/// </para>
/// <para>
/// Why it ends: take, for each cell, the square of its amount over its
/// capacity, and a constant cost for each cell that holds fluid. A fall lowers
/// the volume; every other move leaves the heights as they are and lowers this
/// sum (<see cref="Compare"/>). So no set of cells exchanges the same volume
/// forever. One move is the exception, toward a cell above a drop, which falls
/// next. Reservoirs are outside of this: between two of them at different levels,
/// a volume runs without end.
/// </para>
/// </remarks>
internal sealed class VolumeRule
{
    /// <summary>The share of a cell, out of <see cref="FluidCell.Full"/>, under which a fluid is residue.</summary>
    public const int Thin = 8;

    /// <summary>The number of colors of <see cref="ColorOf"/>.</summary>
    public const int Colors = 5;

    // Between the sums that two cells of air with Thin - 1 and with Thin keep below: from Thin on, both keep their fluid.
    private const long WetCost = (2 * Thin * Thin) - 1;

    private readonly CapacityTable _capacities;
    private readonly FluidLayer _layer;

    // The wave of each fluid of the mode, by index; -1 for the others.
    private readonly int[] _waves;

    public VolumeRule(IReadOnlyList<Fluid> fluids, int[] viscosities, CapacityTable capacities, FluidLayer layer)
    {
        _capacities = capacities;
        _layer = layer;
        _waves = new int[fluids.Count + 1];
        Array.Fill(_waves, -1);
        foreach (Fluid fluid in fluids)
        {
            if (fluid.Mode != FluidMode.Volume) continue;
            _waves[fluid.Index] = Array.IndexOf(viscosities, fluid.Viscosity);
            HasFluids = true;
        }
    }

    /// <summary>Gets whether the context has a fluid of the mode.</summary>
    public bool HasFluids { [HotPath] get; }

    private static ReadOnlySpan<sbyte> StepX { [HotPath] get => [0, 1, 0, -1]; }

    private static ReadOnlySpan<sbyte> StepZ { [HotPath] get => [-1, 0, 1, 0]; }

    /// <summary>
    /// Gets the color of a chunk among those of its layer of chunks. Two chunks
    /// of the same color and layer share no neighbor, and none is above another,
    /// so their cells may be updated at the same time.
    /// </summary>
    [HotPath]
    public static int ColorOf(ChunkCoordinate chunk) => (int)((((chunk.X + (2L * chunk.Z)) % Colors) + Colors) % Colors);

    /// <summary>Gets the wave of a fluid of the mode, or -1 for an empty cell and for another fluid.</summary>
    [HotPath]
    public int WaveOf(FluidCell cell) => cell.FluidIndex < _waves.Length ? _waves[cell.FluidIndex] : -1;

    /// <summary>
    /// Updates the cells of <see cref="FlowChunk.Volume"/>, from the lowest
    /// layer up, so that a column falls as one. In a layer, the cells of one
    /// color of a checkerboard go first, in turn, so that no side is favored.
    /// </summary>
    [HotPath]
    public void Update(FlowChunk work)
    {
        const ulong Even = 0xAAAA_AAAA_5555_5555;
        ulong first = (work.Rounds++ & 1) == 0 ? Even : ~Even;
        for (int layer = 0; layer < work.Volume.Length; layer += 16)
        {
            if (work.Volume.AsSpan(layer, 16).IndexOfAnyExcept(0UL) < 0) continue;
            for (int half = 0; half < 2; half++)
            {
                ulong color = half == 0 ? first : ~first;
                for (int word = layer; word < layer + 16; word++)
                {
                    ulong due = work.Volume[word] & color;
                    for (; due != 0; due &= due - 1) Update(work, (word << 6) + BitOperations.TrailingZeroCount(due));
                }
            }
        }

        Array.Clear(work.Volume);
        work.VolumeCount = 0;
    }

    /// <summary>Wakes the cells of a chunk that has just come into memory whose volume may move, and those of the chunks around that may give to it or take from it.</summary>
    /// <param name="work">The chunk.</param>
    /// <param name="cells">What it holds.</param>
    /// <remarks>A mass at rest wakes no cell, apart from those along a thin edge.</remarks>
    [HotPath]
    public void Scan(FlowChunk work, ReadOnlySpan<FluidCell> cells)
    {
        for (int index = 0; index < cells.Length; index++)
        {
            FluidCell cell = cells[index];
            int wave = WaveOf(cell);
            if (wave < 0) continue;
            (int x, int y, int z) = (index & 31, index >> 10, (index >> 5) & 31);
            bool moves = (cell.Amount < Thin && IsThin(cell.Amount, _capacities.Get(work.Chunk, index).Amount)) || (y > 0 && MayMove(work.Chunk, index, cell, work.Chunk, index - 1024, cells[index - 1024], BlockFace.Down));
            for (int d = 0; d < 4 && !moves; d++)
            {
                (int sx, int sz) = (x + StepX[d], z + StepZ[d]);
                if (((sx | sz) & ~31) != 0) continue;
                int side = FlowChunk.LocalIndex(sx, y, sz);
                moves = MayMove(work.Chunk, index, cell, work.Chunk, side, cells[side], (BlockFace)d);
            }

            if (moves) work.Wake(index, wave);
        }

        for (int i = 0; i < 32; i++)
        {
            for (int j = 0; j < 32; j++)
            {
                for (int d = 0; d < 4; d++)
                {
                    (int x, int z) = d switch { 0 => (i, 0), 1 => (31, i), 2 => (i, 31), _ => (0, i) };
                    ScanAcross(work, cells, x, j, z, x + StepX[d], j, z + StepZ[d], (BlockFace)d, (BlockFace)((d + 2) & 3));
                }

                ScanAcross(work, cells, i, 0, j, i, -1, j, BlockFace.Down, BlockFace.Up);
                ScanAcross(work, cells, i, 31, j, i, 32, j, BlockFace.Up, BlockFace.Down);
            }
        }
    }

    /// <summary>Tells whether an amount is residue in a cell of that capacity.</summary>
    [HotPath]
    internal static bool IsThin(int amount, int capacity) => amount * FluidCell.Full < Thin * capacity;

    /// <summary>
    /// Compares two ways to hold the same volume: an amount in a cell of its
    /// own beside another cell, or all of it in that other cell.
    /// </summary>
    /// <param name="own">The amount in its own cell.</param>
    /// <param name="ownCapacity">The capacity of this cell.</param>
    /// <param name="other">The amount in the other cell.</param>
    /// <param name="otherCapacity">The capacity of the other cell.</param>
    /// <returns>Above 0 when two cells are better, under 0 when one is. A fluid spreads in the first case only and gathers in the second only, so it never does both in turn.</returns>
    [HotPath]
    internal static int Compare(int own, int ownCapacity, int other, int otherCapacity)
    {
        const long Scale = FluidCell.Full * FluidCell.Full;
        long gathered = Scale * (((long)own * ((2 * other) + own) * ownCapacity) - ((long)own * own * otherCapacity));
        return gathered.CompareTo(WetCost * ownCapacity * ownCapacity * otherCapacity);
    }

    // What levels two cells when one gives it to the other: the shares get closer and never cross. 0 or less when nothing should move.
    [HotPath]
    private static int Leveling(int from, int fromCapacity, int to, int toCapacity) => ((from * toCapacity) - (to * fromCapacity)) / (fromCapacity + toCapacity);

    // A cell takes the fluid that it holds, or any when it is empty.
    [HotPath]
    private static bool Accepts(FluidCell to, FluidCell from) => to.IsEmpty || to.FluidIndex == from.FluidIndex;

    [HotPath]
    private static bool MayFall(FluidCell from, in FluidCapacity capacity, in Site below) =>
        Accepts(below.Cell, from) && (below.Cell.IsReservoir ? !from.IsReservoir : below.Room > 0) && capacity.IsOpenTo(BlockFace.Down, below.Capacity);

    [HotPath]
    private void Update(FlowChunk work, int index)
    {
        FluidCell cell = _layer.Get(work.Chunk, index);
        int wave = WaveOf(cell);
        if (work.HasBlocked) work.Release(index);
        if (wave < 0) return;
        (int x, int y, int z) = (index & 31, index >> 10, (index >> 5) & 31);
        FluidCapacity capacity = _capacities.Get(work.Chunk, index);
        if (capacity.Amount == 0) return;
        Site below = Look(work, x, y - 1, z);
        if (!below.IsKnown)
        {
            // It may have to fall: nothing goes aside before that is known.
            work.Block(index);
            return;
        }

        if (cell.IsReservoir)
        {
            Refill(work, index, cell, capacity, below, wave);
            return;
        }

        int left = cell.Amount;
        if (MayFall(cell, capacity, below) && !Sweeps(work, below))
        {
            int fall = below.Cell.IsReservoir ? left : Math.Min(left, below.Room);
            Give(work, below, cell, fall, wave);
            left -= fall;
        }

        if (left > 0) left = Level(work, index, cell, capacity, left, isFalling: left != cell.Amount, wave);
        if (left == cell.Amount) return;
        Write(work, new Site(x, y, z, cell, capacity), cell.WithAmount(left));
        if (left > 0) work.Wake(index, wave);
        WakeAbove(work, x, y + 1, z, wave);
        for (int d = 0; d < 4; d++) WakeWet(work, x + StepX[d], y, z + StepZ[d], wave);
    }

    // The part of the rule that goes aside, once the cell below takes nothing more. Gives what the cell keeps.
    [HotPath]
    private int Level(FlowChunk work, int index, FluidCell cell, in FluidCapacity capacity, int left, bool isFalling, int wave)
    {
        (int x, int y, int z) = (index & 31, index >> 10, (index >> 5) & 31);
        int own = capacity.Amount;
        Span<Site> sides = stackalloc Site[4];
        Span<bool> drops = stackalloc bool[4];
        int count = 0;
        bool isUnknown = false;
        bool hasReservoir = false;
        int before = left;

        // The first side changes, so that what cannot be shared does not always go the same way.
        int turn = x + (2 * z) + y + work.Rounds;
        for (int i = 0; i < 4; i++)
        {
            int d = (turn + i) & 3;
            Site side = Look(work, x + StepX[d], y, z + StepZ[d]);
            if (!side.IsKnown)
            {
                isUnknown = true;
                continue;
            }

            if (!Accepts(side.Cell, cell) || !capacity.IsOpenTo((BlockFace)d, side.Capacity)) continue;
            if (side.Capacity.IsDestroyedByFluids)
            {
                // The fluid enters once the block is gone, if it would enter now.
                int entering = Leveling(left, own, side.Cell.Amount, side.Capacity.Amount);
                if (entering > 0 && (!side.Cell.IsEmpty || Compare(entering, side.Capacity.Amount, left - entering, own) > 0)) Sweeps(work, side);
                continue;
            }

            if (side.Cell.IsReservoir)
            {
                // A reservoir takes what stands above its own level.
                hasReservoir = true;
                int level = ((side.Cell.Amount * own) + side.Capacity.Amount - 1) / side.Capacity.Amount;
                if (left <= level) continue;
                Give(work, side, cell, left - level, wave);
                left = level;
                continue;
            }

            if (side.Cell.IsEmpty)
            {
                Site under = Look(work, x + StepX[d], y - 1, z + StepZ[d]);

                // A block that the fluid destroys may also stay: until it is gone, there is no drop.
                drops[count] = under.IsKnown && !under.Capacity.IsDestroyedByFluids && MayFall(cell, side.Capacity, under);
            }

            sides[count++] = side;
        }

        if (isUnknown) work.Block(index);

        // The last film at the edge of a drop goes down with the rest.
        if (left * FluidCell.Full < 2 * Thin * own)
        {
            for (int i = 0; i < count && left > 0; i++)
            {
                if (!drops[i]) continue;
                int given = Math.Min(left, sides[i].Room);
                Give(work, sides[i], cell, given, wave);
                left -= given;
                sides[i] = sides[i].With(cell, given);
            }

            if (left != before) return left;
        }

        // One level for the cell and for the sides below it. A side leaves when it is above that level, or when it would hold too little.
        int taking = (1 << count) - 1;
        while (taking != 0)
        {
            (int volume, int room) = (left, own);
            for (int i = 0; i < count; i++)
            {
                if ((taking & (1 << i)) == 0) continue;
                volume += sides[i].Cell.Amount;
                room += sides[i].Capacity.Amount;
            }

            int full = 0;
            int dry = 0;
            for (int i = 0; i < count; i++)
            {
                if ((taking & (1 << i)) == 0) continue;
                int target = volume * sides[i].Capacity.Amount / room;
                if (!sides[i].Cell.IsEmpty) full |= target <= sides[i].Cell.Amount ? 1 << i : 0;
                else if (target == 0 || (!drops[i] && Compare(target, sides[i].Capacity.Amount, volume * own / room, own) <= 0)) dry = 1 << i;
            }

            if ((full | dry) == 0)
            {
                for (int i = 0; i < count; i++)
                {
                    if ((taking & (1 << i)) == 0) continue;
                    left -= Raise(work, ref sides[i], cell, (volume * sides[i].Capacity.Amount / room) - sides[i].Cell.Amount, wave);
                }

                break;
            }

            taking &= ~(full != 0 ? full : dry);
        }

        // The units that the division left, one side after the other.
        for (int i = 0; i < count; i++)
        {
            int more = Math.Min(Leveling(left, own, sides[i].Cell.Amount, sides[i].Capacity.Amount), sides[i].Room);
            if (more <= 0 || (sides[i].Cell.IsEmpty && !drops[i] && Compare(more, sides[i].Capacity.Amount, left - more, own) <= 0)) continue;
            left -= Raise(work, ref sides[i], cell, more, wave);
        }

        if (left != before || isFalling || isUnknown || hasReservoir) return left;
        return Gather(work, cell, own, left, sides[..count], wave);
    }

    // What is left once nothing moves: a small amount joins a cell beside it, and residue that touches no other cell goes away.
    [HotPath]
    private int Gather(FlowChunk work, FluidCell cell, int own, int left, ReadOnlySpan<Site> sides, int wave)
    {
        int best = -1;
        bool isAlone = true;
        for (int i = 0; i < sides.Length; i++)
        {
            FluidCell side = sides[i].Cell;
            if (side.IsEmpty) continue;
            isAlone = false;
            if (sides[i].Room < left || Compare(left, own, side.Amount, sides[i].Capacity.Amount) >= 0) continue;
            if (best < 0 || side.Amount > sides[best].Cell.Amount) best = i;
        }

        if (best >= 0)
        {
            Give(work, sides[best], cell, left, wave);
            return 0;
        }

        if (!isAlone || !IsThin(left, own)) return left;
        work.Balance = work.Balance with { Residue = work.Balance.Residue + left };
        return 0;
    }

    // A cell of a reservoir fills what it touches up to its own level, and keeps what it holds: the cells of the reservoir around it have nothing to do.
    [HotPath]
    private void Refill(FlowChunk work, int index, FluidCell cell, in FluidCapacity capacity, in Site below, int wave)
    {
        (int x, int y, int z) = (index & 31, index >> 10, (index >> 5) & 31);
        if (MayFall(cell, capacity, below) && !Sweeps(work, below)) Give(work, below, cell, below.Room, wave);
        bool isUnknown = false;
        for (int d = 0; d < 4; d++)
        {
            Site side = Look(work, x + StepX[d], y, z + StepZ[d]);
            isUnknown |= !side.IsKnown;
            if (!side.IsKnown || side.Cell.IsReservoir || !Accepts(side.Cell, cell) || !capacity.IsOpenTo((BlockFace)d, side.Capacity)) continue;
            int level = Math.Min(cell.Amount * side.Capacity.Amount / capacity.Amount, side.Capacity.Amount);
            if (level > side.Cell.Amount && !IsThin(level, side.Capacity.Amount) && !Sweeps(work, side)) Give(work, side, cell, level - side.Cell.Amount, wave);
        }

        if (isUnknown) work.Block(index);
    }

    // Tells whether the block of a cell keeps the fluid out until it is broken, which the pass then asks for.
    [HotPath]
    private static bool Sweeps(FlowChunk work, in Site site)
    {
        if (!site.Capacity.IsDestroyedByFluids) return false;
        work.Sweep(site.X, site.Y, site.Z);
        return true;
    }

    [HotPath]
    private int Raise(FlowChunk work, ref Site side, FluidCell from, int amount, int wave)
    {
        int given = Math.Min(amount, side.Room);
        if (given <= 0) return 0;
        Give(work, side, from, given, wave);
        side = side.With(from, given);
        return given;
    }

    // Adds to a cell, and wakes it. The volume that enters or leaves a reservoir is counted, since the reservoir does not change.
    [HotPath]
    private void Give(FlowChunk work, in Site to, FluidCell from, int amount, int wave)
    {
        FluidBalance balance = work.Balance;
        if (to.Cell.IsReservoir)
        {
            work.Balance = balance with { ToReservoirs = balance.ToReservoirs + amount };
            return;
        }

        if (from.IsReservoir) work.Balance = balance with { FromReservoirs = balance.FromReservoirs + amount };
        Write(work, to, to.With(from, amount).Cell);
        work.WakeAt(to.X, to.Y, to.Z, wave);
        if (!to.Cell.IsEmpty) return;

        // The cells beside it had a dry cell there, where they may not spread; they level with a wet one.
        for (int d = 0; d < 4; d++) WakeWet(work, to.X + StepX[d], to.Y, to.Z + StepZ[d], wave);
    }

    [HotPath]
    private void Write(FlowChunk work, in Site at, FluidCell next)
    {
        int near = FlowChunk.NearIndex(at.X, at.Y, at.Z);
        int index = FlowChunk.LocalIndex(at.X, at.Y, at.Z);
        _layer.Writer.Set(work.Near[near]!, index, next.Raw);
        work.Note(near, index, turned: at.Cell.IsEmpty != next.IsEmpty, emptied: next.IsEmpty);
    }

    /// <summary>Wakes the volumes that may enter a cell that got room: the one above, or those beside it, for which it is now above a drop.</summary>
    [HotPath]
    public void WakeAbove(FlowChunk work, int x, int y, int z, int wave)
    {
        WakeWet(work, x, y, z, wave);
        if (FlowChunk.NearIndex(x, y, z) == FlowChunk.Center && !_layer.Get(work.Chunk, FlowChunk.LocalIndex(x, y, z)).IsEmpty) return;
        for (int d = 0; d < 4; d++) WakeWet(work, x + StepX[d], y, z + StepZ[d], wave);
    }

    // A cell of another chunk is not read here, since another job may be writing it.
    [HotPath]
    private void WakeWet(FlowChunk work, int x, int y, int z, int wave)
    {
        if (FlowChunk.NearIndex(x, y, z) == FlowChunk.Center && WaveOf(_layer.Get(work.Chunk, FlowChunk.LocalIndex(x, y, z))) < 0) return;
        work.WakeAt(x, y, z, wave);
    }

    // What the chunks hold now: the flags of FlowChunk.HasFluid were taken before the pass.
    [HotPath]
    private Site Look(FlowChunk work, int x, int y, int z)
    {
        if (work.Grid.Bounds is { } bounds && !bounds.Contains(FlowRule.ToGrid(work, x, y, z))) return new Site(x, y, z, default, default);
        if (work.Near[FlowChunk.NearIndex(x, y, z)] is not { } chunk) return default;
        int index = FlowChunk.LocalIndex(x, y, z);
        return new Site(x, y, z, _layer.Get(chunk, index), _capacities.Get(chunk, index));
    }

    // Whether a cell may give to another one. It may say yes for a cell at rest. It leaves out two cells of different capacities that could gather, which changes nothing that shows.
    [HotPath]
    private bool MayMove(Chunk fromChunk, int fromIndex, FluidCell from, Chunk toChunk, int toIndex, FluidCell to, BlockFace face)
    {
        // The inside of a mass.
        if (to == from && from.Amount == FluidCell.Full) return false;
        if (!Accepts(to, from) || (from.IsReservoir && to.IsReservoir)) return false;
        FluidCapacity toCapacity = _capacities.Get(toChunk, toIndex);
        if (toCapacity.Amount == 0) return false;
        FluidCapacity fromCapacity = _capacities.Get(fromChunk, fromIndex);
        if (!fromCapacity.IsOpenTo(face, toCapacity)) return false;
        if (face == BlockFace.Down) return to.IsReservoir || to.Amount < toCapacity.Amount;
        return to.IsEmpty || Leveling(from.Amount, fromCapacity.Amount, to.Amount, toCapacity.Amount) > 0
            || ((from.IsReservoir || to.IsReservoir) && from.Amount * toCapacity.Amount > to.Amount * fromCapacity.Amount);
    }

    // One pair of cells across a face of the chunk: each may give to the other.
    [HotPath]
    private void ScanAcross(FlowChunk work, ReadOnlySpan<FluidCell> cells, int x, int y, int z, int ox, int oy, int oz, BlockFace outward, BlockFace inward)
    {
        int near = FlowChunk.NearIndex(ox, oy, oz);
        if (work.Near[near] is not { } chunk) return;
        (int index, int other) = (FlowChunk.LocalIndex(x, y, z), FlowChunk.LocalIndex(ox, oy, oz));
        FluidCell inside = cells[index];
        FluidCell outside = work.HasFluid[near] ? _layer.Get(chunk, other) : default;
        (int insideWave, int outsideWave) = (WaveOf(inside), WaveOf(outside));
        if (insideWave >= 0 && outward != BlockFace.Up && MayMove(work.Chunk, index, inside, chunk, other, outside, outward)) work.Wake(index, insideWave);
        if (outsideWave >= 0 && inward != BlockFace.Up && MayMove(chunk, other, outside, work.Chunk, index, inside, inward)) work.WakeAt(ox, oy, oz, outsideWave);
    }

    /// <summary>A cell, from coordinates in the chunk that go a little beyond it, with what it holds and what its block leaves.</summary>
    private readonly struct Site
    {
        public readonly FluidCapacity Capacity;
        public readonly FluidCell Cell;
        public readonly int X;
        public readonly int Y;
        public readonly int Z;
        public readonly bool IsKnown;

        [HotPath]
        public Site(int x, int y, int z, FluidCell cell, FluidCapacity capacity) => (X, Y, Z, Cell, Capacity, IsKnown) = (x, y, z, cell, capacity, true);

        public int Room { [HotPath] get => Math.Max(0, Capacity.Amount - Cell.Amount); }

        /// <summary>Gives the cell once it received an amount of a fluid, as an ordinary cell.</summary>
        [HotPath]
        public Site With(FluidCell from, int amount) =>
            new(X, Y, Z, Cell.IsEmpty ? from.WithReservoir(false).WithAmount(amount) : Cell.WithAmount(Cell.Amount + amount), Capacity);
    }
}
