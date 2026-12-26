// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.Fluid.Renderer;

/// <summary>
/// How high each amount of fluid stands beside a block, from the room that its
/// collision boxes leave at each height. Heights are in <see cref="One"/> per
/// block, whole numbers, so that two chunks that compute the same edge find the same value.
/// </summary>
internal sealed class FluidProfile
{
    /// <summary>The height of a cell, the steps of the position of a <see cref="Nobara.Renderer.ChunkVertex"/>.</summary>
    public const int One = 1024;

    private readonly ushort[] _heights;

    private FluidProfile(FluidCapacity capacity, int floor, int ceiling, ushort[] heights) => (Capacity, Floor, Ceiling, _heights) = (capacity, floor, ceiling, heights);

    /// <summary>Gets what the block leaves.</summary>
    public FluidCapacity Capacity { [HotPath] get; }

    /// <summary>Gets the height of the lowest place that holds fluid.</summary>
    public int Floor { [HotPath] get; }

    /// <summary>Gets the height of the highest place that holds fluid.</summary>
    public int Ceiling { [HotPath] get; }

    /// <summary>Gets the height of the surface for an amount.</summary>
    /// <param name="amount">The amount, from 1 to 255.</param>
    [HotPath]
    public int GetHeight(int amount) => _heights[amount];

    /// <summary>Computes the profile of a block.</summary>
    /// <param name="capacity">What the block leaves. A block that leaves nothing, or that says so from its data, counts as air.</param>
    /// <param name="shape">Its collision boxes.</param>
    public static FluidProfile Create(in FluidCapacity capacity, CollisionShape shape)
    {
        // Between two levels, the boxes that a horizontal cut meets are the same.
        var levels = new SortedSet<float> { 0, 1 };
        for (int i = 0; i < shape.Count; i++)
        {
            levels.Add(shape[i].Minimum.Y);
            levels.Add(shape[i].Maximum.Y);
        }

        float[] y = [.. levels];
        float[] room = [.. y.Zip(y.Skip(1), (low, high) => (high - low) * FreeArea(shape, (low + high) / 2))];
        float total = room.Sum();
        const float Nothing = 1e-5f;
        if (capacity.Amount == 0 || total <= Nothing)
        {
            (y, room, total) = ([0, 1], [1], 1);
        }

        int first = Array.FindIndex(room, r => r > Nothing);
        int last = Array.FindLastIndex(room, r => r > Nothing);
        (int floor, int ceiling) = (ToSteps(y[first]), ToSteps(y[last + 1]));
        int full = capacity.Amount == 0 ? FluidCell.Full : capacity.Amount;
        ushort[] heights = new ushort[FluidCell.Full + 1];
        for (int amount = 1; amount < heights.Length; amount++)
        {
            float left = Math.Min(1f, amount / (float)full) * total;
            int part = first;
            while (part < last && left > room[part]) left -= room[part++];
            float height = room[part] <= Nothing ? y[part] : y[part] + ((y[part + 1] - y[part]) * Math.Min(1f, left / room[part]));
            heights[amount] = (ushort)(amount >= full ? ceiling : Math.Clamp(ToSteps(height), Math.Min(floor + 1, ceiling), ceiling));
        }

        return new FluidProfile(capacity, floor, ceiling, heights);
    }

    private static int ToSteps(float height) => (int)MathF.Round(height * One);

    // The part of a horizontal cut that no box covers, overlaps counted once.
    private static float FreeArea(CollisionShape shape, float height)
    {
        var boxes = new List<CollisionBox>();
        for (int i = 0; i < shape.Count; i++)
        {
            if (shape[i].Minimum.Y < height && shape[i].Maximum.Y > height) boxes.Add(shape[i]);
        }

        if (boxes.Count == 0) return 1;
        float[] x = [.. boxes.SelectMany(b => new[] { b.Minimum.X, b.Maximum.X }).Distinct().Order()];
        float[] z = [.. boxes.SelectMany(b => new[] { b.Minimum.Z, b.Maximum.Z }).Distinct().Order()];
        float covered = 0;
        for (int i = 0; i + 1 < x.Length; i++)
        {
            for (int j = 0; j + 1 < z.Length; j++)
            {
                (float cx, float cz) = ((x[i] + x[i + 1]) / 2, (z[j] + z[j + 1]) / 2);
                if (boxes.Exists(b => b.Minimum.X < cx && b.Maximum.X > cx && b.Minimum.Z < cz && b.Maximum.Z > cz)) covered += (x[i + 1] - x[i]) * (z[j + 1] - z[j]);
            }
        }

        return 1 - covered;
    }
}

/// <summary>The profile of every block state of a context, computed once the shapes and the capacities are known.</summary>
internal sealed class FluidProfiles
{
    private readonly FluidProfile[] _states;

    /// <summary>Computes the profiles.</summary>
    /// <param name="blocks">The blocks.</param>
    /// <param name="shapes">The shapes, frozen.</param>
    /// <param name="layer">The fluid layer, started.</param>
    public FluidProfiles(IBlockRegistry blocks, IShapeRegistry shapes, IFluidLayer layer)
    {
        _states = new FluidProfile[blocks.StateCount];
        var known = new Dictionary<(CollisionShape, int, (ushort, ushort, ushort, ushort, ushort, ushort)), FluidProfile>();
        for (uint state = 0; state < (uint)_states.Length; state++)
        {
            FluidCapacity capacity = layer.GetCapacity(state);
            CollisionShape shape = state == 0 || capacity.Amount == 0 ? CollisionShape.Empty : shapes.Get(state, BlockDataView.Empty).Collision;
            if (shape.Count == 0) shape = CollisionShape.Empty;
            var key = (shape, capacity.Amount, (capacity.GetOpenings(BlockFace.North), capacity.GetOpenings(BlockFace.East), capacity.GetOpenings(BlockFace.South), capacity.GetOpenings(BlockFace.West), capacity.GetOpenings(BlockFace.Up), capacity.GetOpenings(BlockFace.Down)));
            if (!known.TryGetValue(key, out FluidProfile? profile)) known[key] = profile = FluidProfile.Create(capacity, shape);
            _states[state] = profile;
        }
    }

    /// <summary>Gets the profile of a state.</summary>
    [HotPath]
    public FluidProfile this[uint state] => _states[state];

    /// <summary>Tells whether fluid crosses a face between two cells.</summary>
    /// <param name="state">The state of the cell.</param>
    /// <param name="face">Its face.</param>
    /// <param name="neighbor">The state of the cell behind it, or <see cref="Nobara.Voxel.Renderer.LayerMeshContext.NotLoaded"/>.</param>
    [HotPath]
    public bool AreOpen(uint state, BlockFace face, uint neighbor) =>
        (state | neighbor) == 0 || (state < (uint)_states.Length && neighbor < (uint)_states.Length && _states[state].Capacity.IsOpenTo(face, _states[neighbor].Capacity));
}
