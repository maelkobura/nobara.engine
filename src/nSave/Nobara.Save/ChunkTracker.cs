// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.InteropServices;
using Nobara.Voxel;

namespace Nobara.Save;

/// <summary>
/// The chunks of the terrains in memory, and the state in which the save
/// holds each: the one it had when it loaded, then the one of the last
/// capture. A chunk that a generator made and that nothing changed is never
/// saved: the generator makes it again.
/// </summary>
internal sealed class ChunkTracker(IBlockTicks ticks)
{
    private readonly Dictionary<Grid, Dictionary<ChunkCoordinate, TrackedChunk>> _grids = new(ReferenceEqualityComparer.Instance);

    /// <summary>Follows a chunk that enters or leaves memory.</summary>
    public void OnResidencyChanged(ChunkResidencyChange change)
    {
        if (!change.Grid.IsTerrain) return;
        if (change.Kind == ChunkResidencyKind.Unloading)
        {
            if (_grids.TryGetValue(change.Grid, out Dictionary<ChunkCoordinate, TrackedChunk>? known))
            {
                known.Remove(change.Chunk);
                if (known.Count == 0) _grids.Remove(change.Grid);
            }

            return;
        }

        if (!change.Grid.Storage.TryGetChunk(change.Chunk, out Chunk? chunk)) return;
        ref Dictionary<ChunkCoordinate, TrackedChunk>? chunks = ref CollectionsMarshal.GetValueRefOrAddDefault(_grids, change.Grid, out _);
        (chunks ??= [])[change.Chunk] = new TrackedChunk(chunk!, chunk!.Version, ticks.GetScheduledVersion(change.Grid, change.Chunk));
    }

    /// <summary>Adds the chunks of a terrain that changed since the save holds them, and takes their state as the one that the next save holds.</summary>
    public void TakeChanged(Grid terrain, HashSet<ChunkCoordinate> changed)
    {
        if (!_grids.TryGetValue(terrain, out Dictionary<ChunkCoordinate, TrackedChunk>? chunks)) return;
        foreach (ChunkCoordinate coordinate in chunks.Keys)
        {
            ref TrackedChunk tracked = ref CollectionsMarshal.GetValueRefOrNullRef(chunks, coordinate);
            uint version = tracked.Chunk.Version;
            uint scheduled = ticks.GetScheduledVersion(terrain, coordinate);
            if (tracked.Version == version && tracked.Scheduled == scheduled) continue;
            tracked = tracked with { Version = version, Scheduled = scheduled };
            changed.Add(coordinate);
        }
    }

    private readonly record struct TrackedChunk(Chunk Chunk, uint Version, uint Scheduled);
}
