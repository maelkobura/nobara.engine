// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Voxel;

namespace Nobara.Network.Voxel;

/// <summary>
/// Shrinks the view of the clients of a server when its chunks approach the
/// limit of nVoxel, and widens it back when the load falls.
/// </summary>
/// <remarks>
/// <para>
/// Every <see cref="Interval"/> ticks of the streamer, in the next frame and
/// before its simulation, the reducer compares the chunks the tickets hold,
/// those in memory and those still to load (<see cref="IChunkLoading.LoadedChunks"/>
/// and <see cref="IChunkLoading.PendingChunks"/>), with
/// <see cref="IChunkLoading.ChunkLimit"/>: a server that loads more slowly
/// than its clients ask still shrinks the views before the chunks are in
/// memory, instead of loading and unloading in turn below the limit. From
/// <see cref="ReduceAt"/> of it, it lowers by one cell the cap
/// (<see cref="InterestArea.LimitView"/>) of the most isolated areas: those
/// with the fewest other areas of their dimension whose center lies closer
/// than two view radii, horizontally, since a chunk they share costs nothing
/// more. It never takes an area below one cell beyond its simulation radius,
/// nor below two cells. Up to <see cref="RestoreAt"/> of the limit, it raises
/// by one cell the cap of the most reduced areas, and lifts it once it meets
/// the view the client wants. Each step touches one area in ten, at least one.
/// </para>
/// <para>
/// A cap shrinks the view ticket of the area, so that the server unloads the
/// chunks beyond it, and the cells that leave the area, beyond its margin,
/// make the client forget their chunks.
/// </para>
/// </remarks>
internal sealed class ViewReducer
{
    /// <summary>The interval, in ticks, between two looks at the load.</summary>
    public const int Interval = 30;

    /// <summary>The share of the limit of chunks from which views shrink.</summary>
    public const double ReduceAt = 0.9;

    /// <summary>The share of the limit of chunks up to which views widen back.</summary>
    public const double RestoreAt = 0.75;

    private readonly IInterestAreas _areas;
    private readonly IChunkLoading _loading;
    private readonly Logger _logger;
    private readonly List<Candidate> _candidates = [];
    private readonly Comparison<Candidate> _mostIsolated = CompareIsolation;
    private readonly Comparison<Candidate> _mostReduced = CompareReduction;
    private bool _due;

    /// <summary>Creates the reducer of a server.</summary>
    /// <param name="areas">The areas of interest of the server.</param>
    /// <param name="loading">The loading of chunks, which gives the load and the limit.</param>
    /// <param name="logger">The logger of the extension, which records each step.</param>
    public ViewReducer(IInterestAreas areas, IChunkLoading loading, Logger logger)
    {
        _areas = areas;
        _loading = loading;
        _logger = logger;
    }

    /// <summary>Counts a tick of the streamer: every <see cref="Interval"/> ticks, the next <see cref="Update"/> looks at the load.</summary>
    /// <param name="tick">The number of the tick.</param>
    [HotPath]
    public void Tick(ulong tick)
    {
        if (tick % Interval == 0)
        {
            _due = true;
        }
    }

    /// <summary>
    /// Looks at the load when <see cref="Tick"/> asked for it, and takes a
    /// step when it is out of the band between <see cref="RestoreAt"/> and
    /// <see cref="ReduceAt"/>. Runs on the loop thread, out of any tick
    /// system: a cap moves tickets, and the chunks they release unload with
    /// the handlers of other modules, which read what they need.
    /// </summary>
    [HotPath]
    public void Update()
    {
        if (!_due)
        {
            return;
        }

        _due = false;
        if (_areas.Areas.Count == 0)
        {
            return;
        }

        int limit = _loading.ChunkLimit;
        if (limit <= 0)
        {
            return;
        }

        int loaded = _loading.LoadedChunks;
        int waiting = _loading.PendingChunks;
        double load = ((double)loaded + waiting) / limit;
        if (load >= ReduceAt)
        {
            Reduce(loaded, waiting, limit);
        }
        else if (load <= RestoreAt)
        {
            Restore(loaded, waiting, limit);
        }
    }

    /// <summary>The smallest view radius the reducer leaves an area: one cell beyond its simulation radius, and at least two.</summary>
    [HotPath]
    private static int Floor(InterestArea area) => Math.Max(area.Simulation.Radius + 1, 2);

    /// <summary>Orders the candidates to shrink: the fewest neighbors first, then the widest view, then the order of the areas.</summary>
    [HotPath]
    private static int CompareIsolation(Candidate left, Candidate right)
    {
        int order = left.Score.CompareTo(right.Score);
        if (order == 0)
        {
            order = right.Radius.CompareTo(left.Radius);
        }

        return order != 0 ? order : left.Index.CompareTo(right.Index);
    }

    /// <summary>Orders the candidates to widen: the largest cut from the wanted view first, then the order of the areas.</summary>
    [HotPath]
    private static int CompareReduction(Candidate left, Candidate right)
    {
        int order = right.Score.CompareTo(left.Score);
        return order != 0 ? order : left.Index.CompareTo(right.Index);
    }

    /// <summary>Counts the other areas of the dimension of an area whose center lies closer than two of its view radii, horizontally.</summary>
    [HotPath]
    private static int Neighbors(InterestArea area, IReadOnlyList<InterestArea> areas)
    {
        long reach = 2L * area.View.Radius;
        long reachSquared = reach * reach;
        AreaCell center = area.Center;
        int count = 0;
        for (int i = 0; i < areas.Count; i++)
        {
            InterestArea other = areas[i];
            if (ReferenceEquals(other, area) || other.Dimension != area.Dimension)
            {
                continue;
            }

            long dx = (long)other.Center.X - center.X;
            long dz = (long)other.Center.Z - center.Z;
            if ((dx * dx) + (dz * dz) < reachSquared)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>Lowers by one cell the cap of the most isolated areas above their floor.</summary>
    [HotPath]
    private void Reduce(int loaded, int waiting, int limit)
    {
        IReadOnlyList<InterestArea> areas = _areas.Areas;
        _candidates.Clear();
        for (int i = 0; i < areas.Count; i++)
        {
            InterestArea area = areas[i];
            int radius = area.EffectiveView.Radius;
            if (radius > Floor(area))
            {
                _candidates.Add(new Candidate(area, Neighbors(area, areas), radius, i));
            }
        }

        if (_candidates.Count == 0)
        {
            return;
        }

        _candidates.Sort(_mostIsolated);
        int count = Math.Min(Math.Max(1, areas.Count / 10), _candidates.Count);
        int lowest = int.MaxValue;
        for (int i = 0; i < count; i++)
        {
            Candidate candidate = _candidates[i];
            int cap = candidate.Radius - 1;
            candidate.Area.LimitView(cap);
            lowest = Math.Min(lowest, cap);
        }

        _candidates.Clear();
        _logger.Info($"The server holds {loaded} chunks and waits for {waiting}, of a limit of {limit}: the view radius of {count} area(s) lost one cell, down to {lowest} at the lowest.");
    }

    /// <summary>Raises by one cell the cap of the most reduced areas, and lifts it where it meets the wanted view.</summary>
    [HotPath]
    private void Restore(int loaded, int waiting, int limit)
    {
        IReadOnlyList<InterestArea> areas = _areas.Areas;
        _candidates.Clear();
        for (int i = 0; i < areas.Count; i++)
        {
            InterestArea area = areas[i];
            if (area.ViewLimit is int cap)
            {
                _candidates.Add(new Candidate(area, area.View.Radius - area.EffectiveView.Radius, cap, i));
            }
        }

        if (_candidates.Count == 0)
        {
            return;
        }

        _candidates.Sort(_mostReduced);
        int count = Math.Min(Math.Max(1, areas.Count / 10), _candidates.Count);
        int lifted = 0;
        for (int i = 0; i < count; i++)
        {
            Candidate candidate = _candidates[i];
            int cap = candidate.Radius + 1;
            if (cap >= candidate.Area.View.Radius)
            {
                candidate.Area.LimitView(null);
                lifted++;
            }
            else
            {
                candidate.Area.LimitView(cap);
            }
        }

        int capped = _candidates.Count - lifted;
        _candidates.Clear();
        _logger.Info($"The server holds {loaded} chunks and waits for {waiting}, of a limit of {limit}: the view radius of {count} area(s) gained one cell; {capped} area(s) remain capped.");
    }

    /// <summary>An area that a step may change: its score (neighbors when shrinking, the cut from its wanted view when widening), its view radius or cap, and its index among the areas.</summary>
    [HotPath]
    private readonly record struct Candidate(InterestArea Area, int Score, int Radius, int Index);
}
