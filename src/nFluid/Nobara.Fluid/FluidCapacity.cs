// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Resources;
using Nobara.Voxel;

namespace Nobara.Fluid;

/// <summary>
/// What a block leaves to fluids in its cell: how much fits beside it, and
/// where the fluid crosses each face.
/// </summary>
public readonly struct FluidCapacity
{
    private readonly ContactMasks _closed;

    /// <summary>Tells whether two blocks leave the same room and the same openings, and hold on in a fluid alike.</summary>
    [HotPath]
    internal bool IsSame(in FluidCapacity other) => Amount == other.Amount && IsDestroyedByFluids == other.IsDestroyedByFluids && _closed.Equals(other._closed);

    [HotPath]
    internal FluidCapacity(int amount, ContactMasks closed, bool isDestroyed)
    {
        Amount = amount;
        _closed = closed;
        IsDestroyedByFluids = isDestroyed;
    }

    /// <summary>Gets the capacity of air: a full cell, open on its six faces.</summary>
    public static FluidCapacity Air { [HotPath] get => new(FluidCell.Full, ContactMasks.Empty, false); }

    /// <summary>Gets the largest amount that the cell holds, from 0 to <see cref="FluidCell.Full"/>.</summary>
    public int Amount { [HotPath] get; }

    /// <summary>
    /// Gets whether a fluid that flows destroys the block
    /// (<c>&lt;DestroyedByFluids&gt;</c>), such as a torch. The fluid enters the
    /// cell once the block is broken.
    /// </summary>
    public bool IsDestroyedByFluids { [HotPath] get; }

    /// <summary>
    /// Gets where a face lets fluid through, as 4 × 4 cells laid out as those
    /// of <see cref="ContactMasks"/>: a set bit is open.
    /// </summary>
    /// <param name="face">The face.</param>
    /// <returns>The openings; 0 for a cell that holds no fluid.</returns>
    [HotPath]
    public ushort GetOpenings(BlockFace face) => Amount == 0 ? (ushort)0 : (ushort)~_closed[face];

    /// <summary>Tells whether fluid crosses from this cell to the one behind a face: both leave an opening at the same place.</summary>
    /// <param name="face">The face of this cell.</param>
    /// <param name="neighbor">The capacity of the cell behind that face.</param>
    /// <returns><see langword="true"/> when fluid crosses, in either direction.</returns>
    [HotPath]
    public bool IsOpenTo(BlockFace face, in FluidCapacity neighbor)
    {
        // Seen from the other cell, the horizontal axis of a side to the east or west is reversed, and so is the vertical axis of a top or a bottom.
        ushort openings = GetOpenings(face);
        return face switch
        {
            BlockFace.North => (openings & neighbor.GetOpenings(BlockFace.South)) != 0,
            BlockFace.South => (openings & neighbor.GetOpenings(BlockFace.North)) != 0,
            BlockFace.East => (openings & MirrorColumns(neighbor.GetOpenings(BlockFace.West))) != 0,
            BlockFace.West => (openings & MirrorColumns(neighbor.GetOpenings(BlockFace.East))) != 0,
            BlockFace.Up => (openings & MirrorRows(neighbor.GetOpenings(BlockFace.Down))) != 0,
            BlockFace.Down => (openings & MirrorRows(neighbor.GetOpenings(BlockFace.Up))) != 0,
            _ => false,
        };
    }

    [HotPath]
    private static int MirrorColumns(int mask) => ((mask & 0x1111) << 3) | ((mask & 0x2222) << 1) | ((mask & 0x4444) >> 1) | ((mask & 0x8888) >> 3);

    [HotPath]
    private static int MirrorRows(int mask) => ((mask & 0x000F) << 12) | ((mask & 0x00F0) << 4) | ((mask & 0x0F00) >> 4) | ((mask & 0xF000) >> 12);
}

/// <summary>The capacity of every block state of a context, computed from the shapes once they are frozen.</summary>
internal sealed class CapacityTable
{
    private readonly FreeProperty _refuses;
    private readonly FreeProperty _destroyed;
    private FluidCapacity[] _states = [];
    private bool[] _instance = [];
    private IShapeRegistry? _shapes;

    public CapacityTable(ModuleContext context)
    {
        _refuses = context.Resources.DeclareProperty("RefusesFluids", PropertyType.Bool);
        _destroyed = context.Resources.DeclareProperty("DestroyedByFluids", PropertyType.Bool);
    }

    /// <summary>Builds the table, when nFluid starts: nVoxel froze its shapes as it started.</summary>
    public void Build(ModuleContext context, IBlockRegistry blocks, IShapeRegistry shapes)
    {
        GenericElement?[] refuses = blocks.ResolveProperty(context, _refuses);
        GenericElement?[] destroyed = blocks.ResolveProperty(context, _destroyed);
        var states = new FluidCapacity[blocks.StateCount];
        bool[] instance = new bool[states.Length];
        for (uint state = 0; state < (uint)states.Length; state++)
        {
            BlockType type = blocks.TypeOf(state);
            if (type.IsAir)
            {
                states[state] = FluidCapacity.Air;
                continue;
            }

            bool isDestroyed = IsTrue(destroyed[state]);
            if (IsTrue(refuses[state]))
            {
                states[state] = new FluidCapacity(0, ContactMasks.Full, isDestroyed);
                continue;
            }

            instance[state] = shapes.TryGet(type.Shape, out IBlockShape? shape) && shape!.IsInstanceDependent;
            states[state] = Compute(shapes.Get(state, BlockDataView.Empty), isDestroyed);
        }

        _states = states;
        _instance = instance;
        _shapes = shapes;
    }

    /// <summary>Gets the capacity of a cell of a chunk.</summary>
    [HotPath]
    public FluidCapacity Get(Chunk chunk, int index)
    {
        uint state = chunk.GetState(index);
        return _instance[state] ? Evaluate(chunk, index, state) : _states[state];
    }

    /// <summary>Gets the capacity of a cell whose block has a state and no data.</summary>
    [HotPath]
    public FluidCapacity Get(uint state) => state < (uint)_states.Length ? _states[state] : throw new ArgumentOutOfRangeException(nameof(state), "No block has the state, or nFluid has not started.");

    /// <summary>Tells whether a change of a block may change the capacity of its cell.</summary>
    [HotPath]
    public bool Differs(uint before, uint after, bool dataChanged) =>
        before == after ? dataChanged && _instance[after] : _instance[before] || _instance[after] || !_states[before].IsSame(_states[after]);

    /// <summary>Computes the capacity that a shape leaves.</summary>
    internal static FluidCapacity Compute(in ShapeEvaluation shape, bool isDestroyed)
    {
        // What the shape says wins; without it, the fluid takes what the boxes leave.
        float free = shape.FluidCapacity ?? 1 - Volume(shape.Collision);
        int amount = (int)MathF.Round(Math.Clamp(free, 0, 1) * FluidCell.Full);

        // The boxes close a face, not the contact masks, which say what a neighbor may hold on to.
        return new FluidCapacity(amount, ContactMasks.FromCollision(shape.Collision), isDestroyed);
    }

    /// <summary>Gets the volume of the cell that boxes take, those that overlap counted once.</summary>
    internal static float Volume(CollisionShape shape)
    {
        var boxes = new List<(Vector3 Minimum, Vector3 Maximum)>(shape.Count);
        for (int i = 0; i < shape.Count; i++)
        {
            (Vector3 minimum, Vector3 maximum) = (Vector3.Clamp(shape[i].Minimum, Vector3.Zero, Vector3.One), Vector3.Clamp(shape[i].Maximum, Vector3.Zero, Vector3.One));
            if (minimum.X < maximum.X && minimum.Y < maximum.Y && minimum.Z < maximum.Z) boxes.Add((minimum, maximum));
        }

        // Slices along X between the sides of the boxes, then along Y, then the intervals along Z.
        double volume = 0;
        float[] xs = [.. boxes.SelectMany(b => new[] { b.Minimum.X, b.Maximum.X }).Distinct().Order()];
        for (int x = 1; x < xs.Length; x++)
        {
            (Vector3 Minimum, Vector3 Maximum)[] slice = [.. boxes.Where(b => b.Minimum.X < xs[x] && b.Maximum.X > xs[x - 1]).OrderBy(b => b.Minimum.Z)];
            float[] ys = [.. slice.SelectMany(b => new[] { b.Minimum.Y, b.Maximum.Y }).Distinct().Order()];
            for (int y = 1; y < ys.Length; y++)
            {
                double depth = 0;
                float reached = 0;
                foreach ((Vector3 minimum, Vector3 maximum) in slice)
                {
                    if (minimum.Y >= ys[y] || maximum.Y <= ys[y - 1] || maximum.Z <= reached) continue;
                    depth += maximum.Z - Math.Max(minimum.Z, reached);
                    reached = maximum.Z;
                }

                volume += depth * (ys[y] - ys[y - 1]) * (xs[x] - xs[x - 1]);
            }
        }

        return (float)volume;
    }

    private static bool IsTrue(GenericElement? element) => element?.Value is { } value && value.TryGetBoolean(out bool isTrue) && isTrue;

    [AllocatingWork("A shape that depends on the data of its block is evaluated for each cell read.")]
    private FluidCapacity Evaluate(Chunk chunk, int index, uint state) =>
        Compute(_shapes!.Get(state, chunk.GetBlockDataView(index)), _states[state].IsDestroyedByFluids);
}
