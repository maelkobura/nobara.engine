// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Game;

// The events nGame emits on the event bus when its levers are used, in the
// contract assembly of nGame: a module listens to them without depending on
// nGame. They do not depend on the bus: a module that listens to them depends
// on it.

/// <summary>The simulation was paused or resumed with <c>IGameTime.Paused</c>.</summary>
/// <param name="Paused">Whether the simulation is paused now.</param>
public readonly record struct GamePauseChanged(bool Paused);

/// <summary>The time scale changed with <c>IGameTime.TimeScale</c>.</summary>
/// <param name="Previous">The scale before the change.</param>
/// <param name="Current">The scale now.</param>
public readonly record struct TimeScaleChanged(double Previous, double Current);

/// <summary>The tick rate changed with <c>IGameTime.TickRate</c>.</summary>
/// <param name="Previous">The rate before the change, in ticks per second.</param>
/// <param name="Current">The rate now, in ticks per second.</param>
public readonly record struct TickRateChanged(double Previous, double Current);

/// <summary>The clock of a dimension jumped forward with <c>IGameTime.Jump</c>, without simulating the ticks between.</summary>
/// <param name="Dimension">The dimension.</param>
/// <param name="From">The clock before the jump.</param>
/// <param name="To">The clock after the jump.</param>
public readonly record struct DimensionClockJumped(DimensionId Dimension, ulong From, ulong To);

/// <summary>The clock of a dimension was frozen or released with <c>IGameTime.SetFrozen</c>.</summary>
/// <param name="Dimension">The dimension.</param>
/// <param name="Frozen">Whether its clock is frozen now.</param>
public readonly record struct DimensionFreezeChanged(DimensionId Dimension, bool Frozen);
