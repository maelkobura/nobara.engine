// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;
using Nobara.Core;
using Nobara.Game;

namespace Nobara.Network;

/// <summary>
/// The areas of interest of a context, and their index by dimension and
/// cell: the lists of the index are reused once emptied, so that moving
/// areas around settles to no allocation.
/// </summary>
internal sealed class InterestAreaService : IInterestAreas
{
    /// <summary>The margin when <c>network.areaMargin</c> is not read: on a client.</summary>
    public const int DefaultMargin = 1;

    private readonly List<InterestArea> _areas = [];
    private readonly Dictionary<NetworkConnection, InterestArea> _byConnection = [];
    private readonly Dictionary<CellKey, List<InterestArea>> _index = [];
    private readonly Stack<List<InterestArea>> _spareLists = new();
    private readonly List<(AreaCell Cell, bool Entered)> _changes = [];
    private readonly HandlerList<AreaHandler> _areaHandlers = new();
    private readonly HandlerList<AreaCellHandler> _cellHandlers = new();
    private AreaExtent _defaultView = new(8, 4);
    private AreaExtent _defaultSimulation = new(4, 2);
    private bool _dispatching;

    public IReadOnlyList<InterestArea> Areas => _areas;

    public AreaExtent DefaultView
    {
        get => _defaultView;
        set
        {
            RequireExtent(value, nameof(value));
            _defaultView = value;
        }
    }

    public AreaExtent DefaultSimulation
    {
        get => _defaultSimulation;
        set
        {
            RequireExtent(value, nameof(value));
            _defaultSimulation = value;
        }
    }

    public int Margin { get; set; } = DefaultMargin;

    /// <summary>Gets the number of cells held by at least one area, for the tests.</summary>
    internal int IndexedCellCount => _index.Count;

    [HotPath]
    public bool TryGet(NetworkConnection connection, [NotNullWhen(true)] out InterestArea? area)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return _byConnection.TryGetValue(connection, out area);
    }

    [HotPath]
    public void GetAreas(DimensionId dimension, AreaCell cell, List<InterestArea> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        if (_index.TryGetValue(new CellKey(dimension, cell), out List<InterestArea>? areas))
        {
            for (int i = 0; i < areas.Count; i++)
            {
                results.Add(areas[i]);
            }
        }
    }

    [HotPath]
    public int CountAreas(DimensionId dimension, AreaCell cell) =>
        _index.TryGetValue(new CellKey(dimension, cell), out List<InterestArea>? areas) ? areas.Count : 0;

    public NetworkSubscription SubscribeAreas(ModuleContext module, AreaHandler handler)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(handler);
        return _areaHandlers.Add(module, handler);
    }

    public NetworkSubscription SubscribeCells(ModuleContext module, AreaCellHandler handler)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(handler);
        return _cellHandlers.Add(module, handler);
    }

    /// <summary>Throws when an extent is out of what an area takes.</summary>
    public static void RequireExtent(AreaExtent extent, string parameter)
    {
        if (extent.Radius is < 0 or > AreaExtent.Max || extent.Height is < 0 or > AreaExtent.Max)
        {
            throw new ArgumentOutOfRangeException(parameter, extent, $"The radius and the height of an area go from 0 to {AreaExtent.Max}.");
        }
    }

    /// <summary>Creates the area of a player who entered the world: the handlers of <see cref="AreaChange.Created"/> run, then its cells enter.</summary>
    public void Create(NetworkPlayer player)
    {
        var area = new InterestArea(this, player, _defaultView, _defaultSimulation);
        _areas.Add(area);
        _byConnection.Add(player.Connection, area);
        Raise(area, AreaChange.Created);
        if (area.IsRemoved)
        {
            return;
        }

        area.IsPopulated = true;
        _changes.Clear();
        EnterCells(area);
        Dispatch(area);
    }

    /// <summary>Removes the area of a connection that closed, if it has one.</summary>
    /// <param name="connection">The connection.</param>
    /// <param name="notify">Whether the handlers of <see cref="AreaChange.Removed"/> run; not while modules stop.</param>
    public void Remove(NetworkConnection connection, bool notify)
    {
        if (!_byConnection.Remove(connection, out InterestArea? area))
        {
            return;
        }

        _areas.Remove(area);
        area.MarkRemoved();
        foreach (AreaCell cell in area.Cells)
        {
            Unindex(area.Dimension, cell, area);
        }

        area.Cells.Clear();
        if (notify)
        {
            Raise(area, AreaChange.Removed);
        }
    }

    /// <summary>Places an area at a center, then makes the cells it no longer holds leave and those it now holds enter.</summary>
    public void Update(InterestArea area, DimensionId dimension, AreaCell center)
    {
        DimensionId previous = area.Dimension;
        area.Place(dimension, center);
        if (!area.IsPopulated)
        {
            return;
        }

        _changes.Clear();
        HashSet<AreaCell> cells = area.Cells;
        if (dimension != previous)
        {
            foreach (AreaCell cell in cells)
            {
                _changes.Add((cell, false));
                Unindex(previous, cell, area);
            }

            cells.Clear();
        }
        else
        {
            AreaExtent view = area.EffectiveView;
            var keep = new AreaExtent(view.Radius + Margin, view.Height + Margin);
            foreach (AreaCell cell in cells)
            {
                if (!keep.Contains((long)cell.X - center.X, (long)cell.Y - center.Y, (long)cell.Z - center.Z))
                {
                    _changes.Add((cell, false));
                }
            }

            for (int i = 0; i < _changes.Count; i++)
            {
                cells.Remove(_changes[i].Cell);
                Unindex(dimension, _changes[i].Cell, area);
            }
        }

        EnterCells(area);
        Dispatch(area);
    }

    /// <summary>Runs the handlers of the changes of areas.</summary>
    public void Raise(InterestArea area, AreaChange change)
    {
        HandlerList<AreaHandler>.Entry[] handlers = _areaHandlers.Current;
        for (int i = 0; i < handlers.Length; i++)
        {
            if (area.IsRemoved && change != AreaChange.Removed)
            {
                // A handler closed the connection: the others hear the removal, not a change that no longer holds.
                return;
            }

            HandlerList<AreaHandler>.Entry handler = handlers[i];
            if (!handler.IsCallable)
            {
                continue;
            }

            try
            {
                handler.Callback(area, change);
            }
            catch (Exception exception)
            {
                // The policy of the module of the handler applies; stop lets EngineStopException through.
                handler.Module.ReportFault(exception);
            }
        }
    }

    /// <summary>Throws while the handlers of cells run: the changes they hear would no longer hold.</summary>
    public void RequireNotDispatching()
    {
        if (_dispatching)
        {
            throw new InvalidOperationException("An area of interest cannot change while the handlers of cells run; change it from another handler, or later in the frame.");
        }
    }

    /// <summary>Adds the cells of the view of an area that it does not hold yet, and lists them as entered.</summary>
    private void EnterCells(InterestArea area)
    {
        AreaExtent view = area.EffectiveView;
        AreaCell center = area.Center;
        HashSet<AreaCell> cells = area.Cells;
        for (int dx = -view.Radius; dx <= view.Radius; dx++)
        {
            for (int dz = -view.Radius; dz <= view.Radius; dz++)
            {
                long x = (long)center.X + dx;
                long z = (long)center.Z + dz;
                if (!view.Contains(dx, 0, dz) || !FitsInt(x) || !FitsInt(z))
                {
                    continue;
                }

                for (int dy = -view.Height; dy <= view.Height; dy++)
                {
                    long y = (long)center.Y + dy;
                    if (!FitsInt(y))
                    {
                        continue;
                    }

                    var cell = new AreaCell((int)x, (int)y, (int)z);
                    if (cells.Add(cell))
                    {
                        Index(area.Dimension, cell, area);
                        _changes.Add((cell, true));
                    }
                }
            }
        }
    }

    /// <summary>Hands the listed changes of cells to their handlers, the cells that left first.</summary>
    private void Dispatch(InterestArea area)
    {
        HandlerList<AreaCellHandler>.Entry[] handlers = _cellHandlers.Current;
        if (handlers.Length == 0 || _changes.Count == 0)
        {
            _changes.Clear();
            return;
        }

        _dispatching = true;
        try
        {
            for (int c = 0; c < _changes.Count && !area.IsRemoved; c++)
            {
                (AreaCell cell, bool entered) = _changes[c];
                for (int i = 0; i < handlers.Length; i++)
                {
                    HandlerList<AreaCellHandler>.Entry handler = handlers[i];
                    if (!handler.IsCallable)
                    {
                        continue;
                    }

                    try
                    {
                        handler.Callback(area, cell, entered);
                    }
                    catch (Exception exception)
                    {
                        // The policy of the module of the handler applies; stop lets EngineStopException through.
                        handler.Module.ReportFault(exception);
                    }
                }
            }
        }
        finally
        {
            _dispatching = false;
            _changes.Clear();
        }
    }

    private void Index(DimensionId dimension, AreaCell cell, InterestArea area)
    {
        var key = new CellKey(dimension, cell);
        if (!_index.TryGetValue(key, out List<InterestArea>? areas))
        {
            areas = _spareLists.Count > 0 ? _spareLists.Pop() : [];
            _index.Add(key, areas);
        }

        areas.Add(area);
    }

    private void Unindex(DimensionId dimension, AreaCell cell, InterestArea area)
    {
        var key = new CellKey(dimension, cell);
        if (!_index.TryGetValue(key, out List<InterestArea>? areas))
        {
            return;
        }

        areas.Remove(area);
        if (areas.Count == 0)
        {
            _index.Remove(key);
            _spareLists.Push(areas);
        }
    }

    private static bool FitsInt(long value) => value is >= int.MinValue and <= int.MaxValue;

    /// <summary>A cell in a dimension: the key of the index.</summary>
    [HotPath]
    private readonly record struct CellKey(DimensionId Dimension, AreaCell Cell);
}
