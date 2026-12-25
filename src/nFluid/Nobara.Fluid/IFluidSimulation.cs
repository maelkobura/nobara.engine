// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.Fluid;

/// <summary>The cells that the simulation follows.</summary>
/// <param name="Chunks">The chunks that have work: cells to update, or a change or a load to look at in the next tick. 0 when every fluid is at rest.</param>
/// <param name="ActiveCells">The cells to update, at this step of their fluid or at the next one. A cell just written is counted from the next tick.</param>
/// <param name="WaitingCells">The cells that wait for a chunk that is not in memory, on which they depend. They cost nothing until it loads.</param>
public readonly record struct FluidActivity(int Chunks, long ActiveCells, long WaitingCells);

/// <summary>How late the simulation is.</summary>
/// <param name="Chunks">The chunks whose step is not finished, or that loaded and were not looked at yet.</param>
/// <param name="Cells">The cells that should be updated already.</param>
/// <param name="OldestTicks">The number of ticks since the oldest of these chunks has been late; 0 when nothing is.</param>
/// <param name="Budget">The operations allowed per tick (<see cref="FluidSettings.OperationsPerTick"/>).</param>
/// <param name="LastTickOperations">The operations of the last tick.</param>
/// <param name="LastTickDuration">The time that the last tick took, jobs included.</param>
public readonly record struct FluidBacklog(int Chunks, long Cells, ulong OldestTicks, long Budget, long LastTickOperations, TimeSpan LastTickDuration);

/// <summary>
/// The volume that the simulation took out of the cells or brought in since the
/// world was opened, for the fluids whose mode is <see cref="FluidMode.Volume"/>.
/// All the rest stays in the cells, to the unit.
/// </summary>
/// <param name="Residue">What went away because too little of it was left alone in a cell.</param>
/// <param name="Lost">What blocks pushed out of their cells and that found no room around (<see cref="FluidChanges.Displaced"/>).</param>
/// <param name="FromReservoirs">What reservoirs gave.</param>
/// <param name="ToReservoirs">What reservoirs took.</param>
/// <param name="FromReactions">What reactions made.</param>
/// <param name="ToReactions">What reactions turned into something else.</param>
[method: HotPath]
public readonly record struct FluidBalance(long Residue, long Lost, long FromReservoirs, long ToReservoirs, long FromReactions = 0, long ToReactions = 0);

/// <summary>
/// The simulation of the fluids of the terrain, on the server. Resolve it with
/// <c>context.Resolve&lt;IFluidSimulation&gt;()</c>.
/// </summary>
/// <remarks>
/// <para>
/// It moves the fluids of both modes, in the
/// stage <see cref="Nobara.Game.TickStages.World"/>, in the chunks that a ticket
/// makes active. Only the cells that may change cost something: a change of a
/// block or of the <see cref="IFluidLayer">fluid layer</see> wakes the cells
/// around, and a cell whose update changes nothing sleeps again.
/// </para>
/// <para>On a client, nothing runs and every value is zero.</para>
/// </remarks>
public interface IFluidSimulation
{
    /// <summary>Gets the cells that the simulation follows now. It goes through the active chunks.</summary>
    FluidActivity Activity { get; }

    /// <summary>Gets how late the simulation is. It goes through the active chunks.</summary>
    FluidBacklog Backlog { get; }

    /// <summary>Gets the volume that left the cells, or that entered them, other than by a write to the layer.</summary>
    FluidBalance Balance { get; }

    /// <summary>
    /// Gets the directions in which the fluid of a cell runs, from what is in
    /// memory now: a bit per <see cref="BlockFace"/>, the least significant one
    /// for <see cref="BlockFace.North"/>.
    /// </summary>
    /// <param name="grid">The grid.</param>
    /// <param name="position">The cell.</param>
    /// <returns>The directions; 0 for a cell that holds no fluid of the mode <see cref="FluidMode.Levels"/>, or that depends on a chunk that is not in memory.</returns>
    /// <remarks>It also works on a client, on the copy of the layer. It is meant for tools: it computes the directions at each call.</remarks>
    int GetDirections(Grid grid, BlockCoordinate position);
}
