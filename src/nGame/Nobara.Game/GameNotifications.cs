// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Game;

/// <summary>Where nGame sends the notifications of its levers; the event bus when it is present.</summary>
internal interface IGameNotifications
{
    void PauseChanged(bool paused);

    void TimeScaleChanged(double previous, double current);

    void TickRateChanged(double previous, double current);

    void ClockJumped(DimensionId dimension, ulong from, ulong to);

    void FreezeChanged(DimensionId dimension, bool frozen);
}
