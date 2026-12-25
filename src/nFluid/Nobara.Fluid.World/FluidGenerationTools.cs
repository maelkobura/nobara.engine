// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.World;

namespace Nobara.Fluid.World;

/// <summary>Creates the tools, which all read the same table of block states.</summary>
internal sealed class FluidGenerationTools : IFluidGeneration
{
    private IFluidLayer _layer = null!;
    private IBlockRegistry _blocks = null!;
    private RoomTable? _rooms;

    public void Initialize(IFluidLayer layer, IBlockRegistry blocks) => (_layer, _blocks) = (layer, blocks);

    public FluidFill CreateFill(DimensionGeneration dimension, Fluid fluid, bool isReservoir = false)
    {
        ArgumentNullException.ThrowIfNull(dimension);
        ArgumentNullException.ThrowIfNull(fluid);
        if (fluid.IsUnknown) throw new ArgumentException($"No module defines the fluid '{fluid}' any longer.", nameof(fluid));
        return new FluidFill(dimension, Rooms, fluid, isReservoir);
    }

    public FluidPools CreatePools(DimensionGeneration dimension, IReadOnlyList<FluidPool> pools, GenerationData<int>? heights = null)
    {
        ArgumentNullException.ThrowIfNull(dimension);
        ArgumentNullException.ThrowIfNull(pools);
        FluidPools.Check(pools, heights);
        return new FluidPools(dimension, Rooms, [.. pools.Select(p => (p, CreateFill(dimension, p.Fluid, p.IsReservoir)))], heights);
    }

    // Built at the first stage: nFluid knows the capacities once it has started.
    private RoomTable Rooms => _rooms ??= new RoomTable(_layer, _blocks);
}

/// <summary>What the state of each block leaves to a fluid that is there from the start.</summary>
internal sealed class RoomTable
{
    private readonly FluidCapacity[] _capacities;
    private readonly bool[] _isSwept;
    private readonly bool[] _isFragile;

    public RoomTable(IFluidLayer layer, IBlockRegistry blocks)
    {
        _capacities = new FluidCapacity[blocks.StateCount];
        _isSwept = new bool[_capacities.Length];
        _isFragile = new bool[_capacities.Length];
        for (uint state = 0; state < (uint)_capacities.Length; state++)
        {
            FluidCapacity capacity = layer.GetCapacity(state);
            bool isDestroyed = capacity is { IsDestroyedByFluids: true, Amount: > 0 };
            _isFragile[state] = isDestroyed && blocks.TypeOf(state).Footprint.Count > 1;
            _isSwept[state] = isDestroyed && !_isFragile[state];

            // The fluid takes the whole cell of a block that it destroys.
            _capacities[state] = _isSwept[state] ? FluidCapacity.Air : capacity;
        }
    }

    [HotPath]
    public FluidCapacity Get(uint state) => _capacities[state];

    /// <summary>Tells whether a fluid takes the place of a block, such as a flower: nothing is left for it to destroy.</summary>
    [HotPath]
    public bool IsSwept(uint state) => _isSwept[state];

    /// <summary>Tells whether a fluid destroys a block of several cells, of which a stage may not hold them all.</summary>
    [HotPath]
    public bool IsFragile(uint state) => _isFragile[state];
}
