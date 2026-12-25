// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Voxel;

/// <summary>The configuration keys of nVoxel.</summary>
public static class VoxelSettings
{
    /// <summary>The horizontal radius of the view area, in chunks; a <c>user</c> key.</summary>
    public const string ViewRadius = "voxel.viewRadius";

    /// <summary>The vertical half-height of the view area, in chunks; a <c>user</c> key.</summary>
    public const string ViewHeight = "voxel.viewHeight";

    /// <summary>The horizontal radius of the simulation area, in chunks; a <c>distribution</c> key.</summary>
    public const string SimulationRadius = "voxel.simulationRadius";

    /// <summary>The vertical half-height of the simulation area, in chunks; a <c>distribution</c> key.</summary>
    public const string SimulationHeight = "voxel.simulationHeight";

    /// <summary>The number of cells drawn for random ticks in each active chunk at each tick; a <c>distribution</c> key.</summary>
    public const string RandomTicksPerChunk = "voxel.randomTicksPerChunk";

    /// <summary>The number of ticks between two block-tick passes of a chunk held at reduced frequency; a <c>distribution</c> key.</summary>
    public const string ReducedTickInterval = "voxel.reducedTickInterval";

    /// <summary>The number of ticks a chunk without a ticket stays loaded, at least; a <c>distribution</c> key.</summary>
    public const string UnloadDelay = "voxel.unloadDelay";

    /// <summary>The number of chunks that enter the world in one tick at most, produced by a provider or of air because none took them; a <c>distribution</c> key.</summary>
    public const string ChunksPerTick = "voxel.chunksPerTick";

    /// <summary>The number of chunks that leave memory in one tick at most, once no ticket held them for <see cref="UnloadDelay"/>; a <c>distribution</c> key.</summary>
    public const string UnloadsPerTick = "voxel.unloadsPerTick";

    /// <summary>Whether nVoxel freezes the clock of a dimension that has no active chunk; a <c>distribution</c> key.</summary>
    public const string FreezeInactiveDimensions = "voxel.freezeInactiveDimensions";

    /// <summary>
    /// The number of chunks in memory that a server aims to stay under, in
    /// every grid of its context; a <c>distribution</c> key. nVoxel does not
    /// refuse a chunk beyond it: the modules that place tickets for players,
    /// such as the network, hold fewer as the count approaches it.
    /// </summary>
    public const string ChunkLimit = "voxel.chunkLimit";
}
