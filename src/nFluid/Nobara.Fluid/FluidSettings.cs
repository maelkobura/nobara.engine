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
}
