// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.CompilerServices;
using Nobara.Game;

// The events and the dimension identifier moved to the contract assembly of
// nGame, with the same names: modules built against an earlier version find
// them there.
[assembly: TypeForwardedTo(typeof(DimensionId))]
[assembly: TypeForwardedTo(typeof(GamePauseChanged))]
[assembly: TypeForwardedTo(typeof(TimeScaleChanged))]
[assembly: TypeForwardedTo(typeof(TickRateChanged))]
[assembly: TypeForwardedTo(typeof(DimensionClockJumped))]
[assembly: TypeForwardedTo(typeof(DimensionFreezeChanged))]
