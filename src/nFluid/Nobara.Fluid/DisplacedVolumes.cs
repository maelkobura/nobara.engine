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

    private readonly List<(Grid Grid, Chunk Chunk, DisplacedFluid Volume)> _pending = [];
    private readonly HashSet<BlockCoordinate> _seen = [];

    // The way up goes first: a volume put under water comes out at the surface.
    private readonly Stack<BlockCoordinate> _up = [];
    private readonly Queue<BlockCoordinate> _around = [];

    private static ReadOnlySpan<BlockFace> Order { [HotPath] get => [BlockFace.Down, BlockFace.North, BlockFace.East, BlockFace.South, BlockFace.West, BlockFace.Up]; }

    public void Add(Grid grid, Chunk chunk, DisplacedFluid volume) => _pending.Add((grid, chunk, volume));

    public void Clear() => _pending.Clear();

    /// <summary>Puts every volume that waits into cells. What finds no room is lost, and told with the changes of the tick.</summary>
    /// <returns>What was lost, and what reservoirs took.</returns>
    public FluidBalance Place()
    {
        FluidBalance balance = default;
        for (int i = 0; i < _pending.Count; i++)
        {
            (Grid grid, Chunk chunk, DisplacedFluid volume) = _pending[i];
            (int left, int absorbed) = grid.IsDestroyed ? (volume.Amount, 0) : Place(grid, VoxelCoordinates.ToBlock(chunk.Coordinate, new LocalBlockCoordinate(volume.LocalIndex & 31, volume.LocalIndex >> 10, (volume.LocalIndex >> 5) & 31)), volume);
            balance = balance with { Lost = balance.Lost + left, ToReservoirs = balance.ToReservoirs + absorbed };
            if (left > 0) layer.TellLost(grid, chunk, volume with { Amount = left });
        }

        _pending.Clear();
        return balance;
    }

    private (int Left, int Absorbed) Place(Grid grid, BlockCoordinate origin, DisplacedFluid volume)
    {
        int left = volume.Amount;
        _seen.Clear();
        _up.Clear();
        _around.Clear();
        _seen.Add(origin);
        _around.Enqueue(origin);
        for (int read = 0; read < MaximumCells && (_up.TryPop(out BlockCoordinate at) || _around.TryDequeue(out at)); read++)
        {
            // The block that pushed the fluid out may close every face of its cell.
            FluidCapacity capacity = layer.GetCapacity(grid, at);
            bool isOpen = at == origin && capacity.Amount == 0;
            foreach (BlockFace face in Order)
            {
                BlockCoordinate next = Behind(at, face);
                if (_seen.Contains(next)) continue;
                FluidCapacity nextCapacity = layer.GetCapacity(grid, next);
                if (isOpen ? nextCapacity.GetOpenings(Opposite(face)) == 0 : !capacity.IsOpenTo(face, nextCapacity)) continue;
                FluidCell cell = layer.Get(grid, next);
                if (!cell.IsEmpty && !cell.Holds(volume.Fluid)) continue;
                if (cell.IsReservoir) return (0, left);
                left -= layer.Fill(grid, next, volume.Fluid, left);
                if (left == 0) return (0, 0);
                _seen.Add(next);
                if (face == BlockFace.Up) _up.Push(next);
                else _around.Enqueue(next);
            }
        }

        return (left, 0);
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
}
