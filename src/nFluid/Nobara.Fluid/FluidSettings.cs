// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Fluid;

/// <summary>The configuration keys of nFluid.</summary>
public static class FluidSettings
{
    /// <summary>
    /// The operations that the simulation of fluids may do in a tick; a
    /// <c>distribution</c> key. An operation is the update of one cell. What is
    /// left waits for the next tick, the nearest chunks to the players first.
    /// </summary>
    public const string OperationsPerTick = "fluid.operationsPerTick";

    /// <summary>The times per second that a server sends the changes of the fluids to its clients; a <c>distribution</c> key.</summary>
    public const string UpdatesPerSecond = "fluid.updatesPerSecond";

    /// <summary>
    /// The change of amount, out of 255, from which a cell that still changes is
    /// sent again; a <c>distribution</c> key. A cell that stopped is always sent
    /// as it is. 1 sends every change.
    /// </summary>
    public const string UpdateThreshold = "fluid.updateThreshold";

    /// <summary>
    /// The rate of the changes of the fluids to a client, in KiB per second; a
    /// <c>distribution</c> key. What is left waits, the nearest chunks to the
    /// client first.
    /// </summary>
    public const string UpdateRate = "fluid.updateRate";
}
