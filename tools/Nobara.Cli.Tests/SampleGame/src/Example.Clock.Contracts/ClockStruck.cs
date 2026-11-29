// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Example.Clock;

/// <summary>The event of the clock module, in its contract assembly: modules use it without the clock.</summary>
/// <param name="Hour">The hour the clock strikes.</param>
public readonly record struct ClockStruck(int Hour);
