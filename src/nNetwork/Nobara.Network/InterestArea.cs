// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;

namespace Nobara.Network;

/// <summary>
/// A cell of the grid that areas of interest are indexed on: the size of a
/// chunk, at the same coordinates as the chunk, so that a module finds the
/// clients that see a chunk, or an entity, without comparing each client
/// with each chunk.
/// </summary>
/// <param name="X">The coordinate along X, in chunks.</param>
/// <param name="Y">The coordinate along Y, in chunks.</param>
/// <param name="Z">The coordinate along Z, in chunks.</param>
[HotPath]
public readonly record struct AreaCell(int X, int Y, int Z)
{
    /// <summary>Gets the cell that holds a position: the chunk of the position.</summary>
    /// <param name="position">The position.</param>
    /// <returns>The cell.</returns>
    public static AreaCell Of(in WorldPosition position) => new(position.ChunkX, position.ChunkY, position.ChunkZ);
}

/// <summary>
/// The extent of an area of interest around its center cell: a vertical
/// cylinder, with a horizontal radius and a vertical half-height in cells.
/// </summary>
/// <param name="Radius">The horizontal radius: a cell is inside when its squared offsets along X and Z add up to at most the squared radius. From 0 to <see cref="Max"/> where an area takes it.</param>
/// <param name="Height">The vertical half-height: a cell is inside when its offset along Y is at most this. From 0 to <see cref="Max"/> where an area takes it.</param>
public readonly record struct AreaExtent(int Radius, int Height)
{
    /// <summary>The largest radius and half-height an area takes, in cells.</summary>
    public const int Max = 64;

    /// <summary>Gets the number of cells inside the extent.</summary>
    public int Count
    {
        get
        {
            int columns = 0;
            for (int x = -Radius; x <= Radius; x++)
            {
                for (int z = -Radius; z <= Radius; z++)
                {
                    if (Contains(x, 0, z))
                    {
                        columns++;
                    }
                }
            }

            return columns * ((2 * Height) + 1);
        }
    }

    /// <summary>Tells whether an offset in cells from the center is inside the extent.</summary>
    /// <param name="dx">The offset along X.</param>
    /// <param name="dy">The offset along Y.</param>
    /// <param name="dz">The offset along Z.</param>
    /// <returns><see langword="true"/> when the cell at that offset is inside.</returns>
    /// <remarks>Exact for any offset between two cells: the squares cannot overflow.</remarks>
    [HotPath]
    public bool Contains(long dx, long dy, long dz)
    {
        if (Radius < 0 || Height < 0 || Math.Abs(dx) > Radius || Math.Abs(dz) > Radius || Math.Abs(dy) > Height)
        {
            return false;
        }

        return (dx * dx) + (dz * dz) <= (long)Radius * Radius;
    }
}

/// <summary>What changed about an area of interest.</summary>
public enum AreaChange
{
    /// <summary>The area was created, when its player entered the world; its cells enter right after the handlers.</summary>
    Created,

    /// <summary>The center of the area moved to another cell, or to another dimension.</summary>
    Moved,

    /// <summary>The view, the simulation extent, or the limit of the view radius changed.</summary>
    Resized,

    /// <summary>The area was removed, when its connection closed; its cells are gone, without an event for each.</summary>
    Removed,
}

/// <summary>A handler of the changes of areas of interest, run on the loop thread.</summary>
/// <param name="area">The area.</param>
/// <param name="change">What changed.</param>
public delegate void AreaHandler(InterestArea area, AreaChange change);

/// <summary>A handler of the cells that enter or leave areas of interest, run on the loop thread during the change that causes them.</summary>
/// <param name="area">The area.</param>
/// <param name="cell">The cell, in the dimension of the area.</param>
/// <param name="entered"><see langword="true"/> when the cell entered the area; <see langword="false"/> when it left.</param>
public delegate void AreaCellHandler(InterestArea area, AreaCell cell, bool entered);

/// <summary>
/// The area of interest of a player on a server: the cells around the player
/// that the client sees, in one dimension at a time, and the smaller extent
/// that the server simulates for them. Created by nNetwork when the player
/// enters the world, removed when the connection closes; a module moves it
/// with the player.
/// </summary>
/// <remarks>
/// <para>
/// A cell enters when it comes inside <see cref="EffectiveView"/> around
/// <see cref="Center"/>. It leaves only once outside that extent grown by
/// <see cref="IInterestAreas.Margin"/> along the radius and the height, so a
/// player who walks back and forth over the edge of a cell does not make
/// cells leave and enter again.
/// </para>
/// <para>
/// Cells enter and leave during <see cref="Move"/>, <see cref="MoveTo"/>,
/// <see cref="SetView"/> and <see cref="LimitView"/>, before they return:
/// cells that leave first, then cells that enter. A handler of cells may not
/// change an area. Call every member on the loop thread of the context.
/// </para>
/// </remarks>
public sealed class InterestArea
{
    private readonly InterestAreaService _service;
    private readonly HashSet<AreaCell> _cells = [];

    internal InterestArea(InterestAreaService service, NetworkPlayer player, AreaExtent view, AreaExtent simulation)
    {
        _service = service;
        Player = player;
        Dimension = player.Entry.Dimension;
        Position = player.Entry.Position;
        Center = AreaCell.Of(player.Entry.Position);
        View = view;
        Simulation = simulation;
    }

    /// <summary>Gets the connection of the player.</summary>
    public NetworkConnection Connection => Player.Connection;

    /// <summary>Gets the player.</summary>
    public NetworkPlayer Player { get; }

    /// <summary>Gets the dimension the client sees.</summary>
    public DimensionId Dimension { get; private set; }

    /// <summary>Gets the position of the player, as last given.</summary>
    public WorldPosition Position { get; private set; }

    /// <summary>Gets the cell of <see cref="Position"/>, around which the area extends.</summary>
    public AreaCell Center { get; private set; }

    /// <summary>Gets the view the area asks for: the cells sent to the client.</summary>
    public AreaExtent View { get; private set; }

    /// <summary>Gets the extent that the server simulates around the player; it moves no cell in or out of the area.</summary>
    public AreaExtent Simulation { get; private set; }

    /// <summary>Gets the cap on the view radius set by <see cref="LimitView"/>, to lighten the server; <see langword="null"/> without one.</summary>
    public int? ViewLimit { get; private set; }

    /// <summary>Gets the view the area applies: <see cref="View"/> with its radius capped by <see cref="ViewLimit"/>.</summary>
    public AreaExtent EffectiveView => ViewLimit is int limit && limit < View.Radius ? View with { Radius = limit } : View;

    /// <summary>Gets the number of cells in the area.</summary>
    public int CellCount => _cells.Count;

    /// <summary>Gets whether the area was removed: its connection closed.</summary>
    internal bool IsRemoved { get; private set; }

    /// <summary>Gets the cells in the area, for the service.</summary>
    internal HashSet<AreaCell> Cells => _cells;

    /// <summary>Gets or sets whether the cells of the area entered: not while the handlers of <see cref="AreaChange.Created"/> run.</summary>
    internal bool IsPopulated { get; set; }

    /// <summary>Tells whether a cell is in the area, those kept by the margin included.</summary>
    /// <param name="cell">The cell, in <see cref="Dimension"/>.</param>
    /// <returns><see langword="true"/> when the cell is in the area.</returns>
    [HotPath]
    public bool Contains(AreaCell cell) => _cells.Contains(cell);

    /// <summary>
    /// Moves the area with its player, in the same dimension. Nothing else
    /// happens while the position stays in the same cell, and nothing is
    /// allocated; otherwise cells leave and enter, then the handlers hear
    /// <see cref="AreaChange.Moved"/>.
    /// </summary>
    /// <param name="position">The new position of the player.</param>
    /// <exception cref="InvalidOperationException">The area was removed, or a handler of cells is running.</exception>
    public void Move(in WorldPosition position)
    {
        RequireLive();
        AreaCell center = AreaCell.Of(position);
        Position = position;
        if (center == Center)
        {
            return;
        }

        _service.Update(this, Dimension, center);
        _service.Raise(this, AreaChange.Moved);
    }

    /// <summary>
    /// Moves the area to a position in another dimension: every cell leaves,
    /// then the cells around the new position enter, and the handlers hear
    /// <see cref="AreaChange.Moved"/>. In the same dimension, it does what
    /// <see cref="Move"/> does.
    /// </summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="position">The new position of the player.</param>
    /// <exception cref="InvalidOperationException">The area was removed, or a handler of cells is running.</exception>
    public void MoveTo(DimensionId dimension, in WorldPosition position)
    {
        if (dimension == Dimension)
        {
            Move(position);
            return;
        }

        RequireLive();
        Position = position;
        _service.Update(this, dimension, AreaCell.Of(position));
        _service.Raise(this, AreaChange.Moved);
    }

    /// <summary>Sets the view the area asks for. Cells leave and enter, then the handlers hear <see cref="AreaChange.Resized"/>; nothing happens when it does not change.</summary>
    /// <param name="view">The view, with a radius and a height from 0 to <see cref="AreaExtent.Max"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException">The radius or the height is out of range.</exception>
    /// <exception cref="InvalidOperationException">The area was removed, or a handler of cells is running.</exception>
    public void SetView(AreaExtent view)
    {
        InterestAreaService.RequireExtent(view, nameof(view));
        RequireLive();
        if (view == View)
        {
            return;
        }

        View = view;
        _service.Update(this, Dimension, Center);
        _service.Raise(this, AreaChange.Resized);
    }

    /// <summary>Sets the extent the server simulates around the player; the handlers hear <see cref="AreaChange.Resized"/> when it changes.</summary>
    /// <param name="simulation">The extent, with a radius and a height from 0 to <see cref="AreaExtent.Max"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException">The radius or the height is out of range.</exception>
    /// <exception cref="InvalidOperationException">The area was removed, or a handler of cells is running.</exception>
    public void SetSimulation(AreaExtent simulation)
    {
        InterestAreaService.RequireExtent(simulation, nameof(simulation));
        RequireLive();
        if (simulation == Simulation)
        {
            return;
        }

        Simulation = simulation;
        _service.Raise(this, AreaChange.Resized);
    }

    /// <summary>
    /// Caps the view radius, to lighten a loaded server, or lifts the cap.
    /// Cells leave and enter, then the handlers hear
    /// <see cref="AreaChange.Resized"/>; nothing happens when it does not change.
    /// </summary>
    /// <param name="radius">The cap, from 0 to the radius of <see cref="View"/>; <see langword="null"/> lifts it. A later <see cref="SetView"/> with a smaller radius makes the cap without effect.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="radius"/> is below 0 or above the radius of <see cref="View"/>.</exception>
    /// <exception cref="InvalidOperationException">The area was removed, or a handler of cells is running.</exception>
    public void LimitView(int? radius)
    {
        if (radius is int value && (value < 0 || value > View.Radius))
        {
            throw new ArgumentOutOfRangeException(nameof(radius), radius, $"The cap on the view radius goes from 0 to the radius of the view, {View.Radius}.");
        }

        RequireLive();
        if (radius == ViewLimit)
        {
            return;
        }

        ViewLimit = radius;
        _service.Update(this, Dimension, Center);
        _service.Raise(this, AreaChange.Resized);
    }

    /// <inheritdoc/>
    public override string ToString() => $"area of {Player} in {Dimension} around {Center}";

    /// <summary>Moves the center and the dimension, for the service.</summary>
    internal void Place(DimensionId dimension, AreaCell center)
    {
        Dimension = dimension;
        Center = center;
    }

    /// <summary>Marks the area removed, for the service.</summary>
    internal void MarkRemoved() => IsRemoved = true;

    private void RequireLive()
    {
        if (IsRemoved)
        {
            throw new InvalidOperationException($"The {this} was removed: its connection closed.");
        }

        _service.RequireNotDispatching();
    }
}

/// <summary>
/// The areas of interest of a server, one per player in the world, indexed
/// by cell: an extension that streams chunks, or replicates entities, finds
/// the clients that see a cell without comparing each client with each
/// chunk. Exposed by <see cref="INetwork.Areas"/>; empty on a client.
/// </summary>
/// <remarks>
/// <para>
/// When a client enters the world, nNetwork creates its area at the dimension
/// and the position of its <see cref="WorldEntry"/>, with
/// <see cref="DefaultView"/> and <see cref="DefaultSimulation"/>. The
/// handlers of <see cref="AreaChange.Created"/> run first, and may resize the
/// area without any cell moving; then its cells enter; then the handlers of
/// <see cref="INetwork.SubscribeConnections"/> hear that the connection is
/// connected, so they find the area. When the connection closes, the area is
/// removed before those handlers hear it.
/// </para>
/// <para>Call every member on the loop thread of the context.</para>
/// </remarks>
public interface IInterestAreas
{
    /// <summary>Gets the areas, in the order their players entered the world.</summary>
    IReadOnlyList<InterestArea> Areas { get; }

    /// <summary>Gets or sets the view of the areas created from now on: a radius of 8 cells and a half-height of 4 by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The radius or the height is below 0 or above <see cref="AreaExtent.Max"/>.</exception>
    AreaExtent DefaultView { get; set; }

    /// <summary>Gets or sets the simulation extent of the areas created from now on: a radius of 4 cells and a half-height of 2 by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The radius or the height is below 0 or above <see cref="AreaExtent.Max"/>.</exception>
    AreaExtent DefaultSimulation { get; set; }

    /// <summary>Gets how many cells beyond the view a cell stays in an area before it leaves: <c>network.areaMargin</c>, read at initialization.</summary>
    int Margin { get; }

    /// <summary>Finds the area of a connection.</summary>
    /// <param name="connection">The connection.</param>
    /// <param name="area">The area, when found.</param>
    /// <returns><see langword="true"/> when the connection has an area: a client in the world, on a server.</returns>
    bool TryGet(NetworkConnection connection, [NotNullWhen(true)] out InterestArea? area);

    /// <summary>Adds to a list the areas that hold a cell. Allocation-free once the list has grown to the result.</summary>
    /// <param name="dimension">The dimension of the cell.</param>
    /// <param name="cell">The cell.</param>
    /// <param name="results">The list, which keeps what it held.</param>
    void GetAreas(DimensionId dimension, AreaCell cell, List<InterestArea> results);

    /// <summary>Counts the areas that hold a cell.</summary>
    /// <param name="dimension">The dimension of the cell.</param>
    /// <param name="cell">The cell.</param>
    /// <returns>The number of areas.</returns>
    int CountAreas(DimensionId dimension, AreaCell cell);

    /// <summary>Subscribes a handler to the creation, the moves, the resizes and the removal of areas.</summary>
    /// <param name="module">The subscribing module: an exception of the handler is charged to it, and the other handlers still run.</param>
    /// <param name="handler">The handler. Handlers run in the order they subscribed.</param>
    /// <returns>The subscription; dispose it to remove the handler.</returns>
    NetworkSubscription SubscribeAreas(ModuleContext module, AreaHandler handler);

    /// <summary>Subscribes a handler to the cells that enter and leave areas.</summary>
    /// <param name="module">The subscribing module: an exception of the handler is charged to it, and the other handlers still run.</param>
    /// <param name="handler">The handler. Handlers run in the order they subscribed.</param>
    /// <returns>The subscription; dispose it to remove the handler.</returns>
    NetworkSubscription SubscribeCells(ModuleContext module, AreaCellHandler handler);
}
