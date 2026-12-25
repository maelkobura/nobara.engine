// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.Fluid;

/// <summary>
/// The volumes that blocks pushed out of their cells in the terrain, which
/// wait for the next pass to find room in the cells around: beside the cell,
/// then on the surface of the fluid that it touches.
/// </summary>
internal sealed class DisplacedVolumes(FluidLayer layer)
{
    /// <summary>The most cells of fluid that one volume goes through to find room.</summary>
    public const int MaximumCells = 1024;

    private readonly List<Pending> _pending = [];
    private readonly HashSet<BlockCoordinate> _seen = [];

    // The cells that the volumes left: those of one batch of blocks are gone through, or the middle of a large one would find no way out.
    private readonly HashSet<(Grid Grid, BlockCoordinate Cell)> _left = [];

    // The way up goes first: a volume put under water comes out at the surface.
    private readonly Stack<BlockCoordinate> _up = [];
    private readonly Queue<BlockCoordinate> _around = [];

    /// <summary>Gets the number of volumes to place in the next pass.</summary>
    public int ActiveCount => _pending.Count - WaitingCount;

    /// <summary>Gets the number of volumes that wait for a chunk that is not in memory.</summary>
    public int WaitingCount { get; private set; }

    private static ReadOnlySpan<BlockFace> Order { [HotPath] get => [BlockFace.Down, BlockFace.North, BlockFace.East, BlockFace.South, BlockFace.West, BlockFace.Up]; }

    public void Add(Grid grid, Chunk chunk, DisplacedFluid volume)
    {
        BlockCoordinate origin = FluidLayer.ToGrid(chunk, volume.LocalIndex);
        _pending.Add(new Pending(grid, chunk, origin, volume, IsWaiting: false));
        _left.Add((grid, origin));
    }

    public void Clear()
    {
        _pending.Clear();
        _left.Clear();
        WaitingCount = 0;
    }

    /// <summary>Tries again the volumes that wait: a chunk has come into memory.</summary>
    public void Resume()
    {
        for (int i = 0; WaitingCount > 0; i++)
        {
            if (!_pending[i].IsWaiting) continue;
            _pending[i] = _pending[i] with { IsWaiting = false };
            WaitingCount--;
        }
    }

    /// <summary>Gives up the volumes of a chunk that leaves memory.</summary>
    /// <returns>What is lost.</returns>
    public long Forget(Chunk chunk)
    {
        long lost = 0;
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            if (!ReferenceEquals(_pending[i].Chunk, chunk)) continue;
            lost += _pending[i].Volume.Amount;
            if (_pending[i].IsWaiting) WaitingCount--;
            _pending.RemoveAt(i);
        }

        if (_pending.Count == 0) _left.Clear();
        return lost;
    }

    /// <summary>Puts the volumes into cells, in order. One that finds no room is lost, and told with the changes of the tick, unless a missing chunk may have some.</summary>
    /// <param name="budget">The cells to go through, after which the other volumes wait for the next pass.</param>
    /// <returns>What was lost and what reservoirs took, and the cells gone through.</returns>
    public (FluidBalance Balance, long Operations) Place(long budget)
    {
        FluidBalance balance = default;
        long operations = 0;
        int kept = 0;
        for (int i = 0; i < _pending.Count; i++)
        {
            Pending item = _pending[i];
            if (!item.IsWaiting && operations < budget)
            {
                Search search = Place(item);
                operations += search.Cells;
                balance = balance with { ToReservoirs = balance.ToReservoirs + search.Absorbed };
                if (search.Left == 0) continue;
                item = item with { Volume = item.Volume with { Amount = search.Left }, IsWaiting = search.IsAtEdge };
                if (!search.IsAtEdge)
                {
                    balance = balance with { Lost = balance.Lost + search.Left };
                    layer.TellLost(item.Grid, item.Chunk, item.Volume);
                    continue;
                }

                WaitingCount++;
            }

            _pending[kept++] = item;
        }

        _pending.RemoveRange(kept, _pending.Count - kept);
        if (_pending.Count == 0) _left.Clear();
        return (balance, operations);
    }

    private Search Place(in Pending item)
    {
        (Grid grid, Fluid fluid, int left) = (item.Grid, item.Volume.Fluid, item.Volume.Amount);
        if (grid.IsDestroyed) return new Search(left, 0, 0, false);
        _seen.Clear();
        _up.Clear();
        _around.Clear();
        _seen.Add(item.Origin);
        _around.Enqueue(item.Origin);
        bool isAtEdge = false;
        int read = 0;
        for (; read < MaximumCells && (_up.TryPop(out BlockCoordinate at) || _around.TryDequeue(out at)); read++)
        {
            // A block that pushed fluid out may close every face of its cell.
            FluidCapacity capacity = layer.GetCapacity(grid, at);
            bool isFilled = capacity.Amount == 0;
            foreach (BlockFace face in Order)
            {
                BlockCoordinate next = Behind(at, face);
                if (_seen.Contains(next)) continue;
                if (!grid.Storage.TryGetChunk(VoxelCoordinates.ToChunk(next), out _))
                {
                    isAtEdge |= grid.Bounds?.Contains(next) != false;
                    continue;
                }

                FluidCapacity nextCapacity = layer.GetCapacity(grid, next);

                // No fluid enters a block that it destroys before the hooks agreed.
                if (nextCapacity.IsDestroyedByFluids) continue;
                bool passes = nextCapacity.Amount == 0
                    ? _left.Contains((grid, next))
                    : isFilled ? nextCapacity.GetOpenings(Opposite(face)) != 0 : capacity.IsOpenTo(face, nextCapacity);
                if (!passes) continue;
                if (nextCapacity.Amount > 0)
                {
                    FluidCell cell = layer.Get(grid, next);
                    if (!cell.IsEmpty && !cell.Holds(fluid)) continue;
                    if (cell.IsReservoir) return new Search(0, left, read + 1, false);
                    left -= layer.Fill(grid, next, fluid, left);
                    if (left == 0) return new Search(0, 0, read + 1, false);
                }

                _seen.Add(next);
                if (face == BlockFace.Up) _up.Push(next);
                else _around.Enqueue(next);
            }
        }

        return new Search(left, 0, read, isAtEdge);
    }

    private static BlockCoordinate Behind(BlockCoordinate at, BlockFace face) => face switch
    {
        BlockFace.North => new BlockCoordinate(at.X, at.Y, at.Z - 1),
        BlockFace.East => new BlockCoordinate(at.X + 1, at.Y, at.Z),
        BlockFace.South => new BlockCoordinate(at.X, at.Y, at.Z + 1),
        BlockFace.West => new BlockCoordinate(at.X - 1, at.Y, at.Z),
        BlockFace.Up => new BlockCoordinate(at.X, at.Y + 1, at.Z),
        _ => new BlockCoordinate(at.X, at.Y - 1, at.Z),
    };

    private static BlockFace Opposite(BlockFace face) => face switch
    {
        BlockFace.North => BlockFace.South,
        BlockFace.East => BlockFace.West,
        BlockFace.South => BlockFace.North,
        BlockFace.West => BlockFace.East,
        BlockFace.Up => BlockFace.Down,
        _ => BlockFace.Up,
    };

    private readonly record struct Pending(Grid Grid, Chunk Chunk, BlockCoordinate Origin, DisplacedFluid Volume, bool IsWaiting);

    /// <summary>What the search for room gave.</summary>
    /// <param name="Left">The amount without a cell.</param>
    /// <param name="Absorbed">The amount that a reservoir took.</param>
    /// <param name="Cells">The cells gone through.</param>
    /// <param name="IsAtEdge">Whether the search met a chunk that is not in memory.</param>
    private readonly record struct Search(int Left, int Absorbed, int Cells, bool IsAtEdge);
}
