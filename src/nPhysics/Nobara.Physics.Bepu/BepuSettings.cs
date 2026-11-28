// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Physics.Bepu;

/// <summary>The names of the configuration keys of the BEPUphysics backend.</summary>
public static class BepuSettings
{
    /// <summary>
    /// The number of awake bodies from which a world spreads its step over the
    /// job system, from 1 to 1,000,000; 100 by default. Below it, the step runs
    /// on the loop thread alone, which costs less than waking the workers.
    /// Scope <c>distribution</c>; read when the module initializes.
    /// </summary>
    public const string SpreadThreshold = "physicsbepu.spreadThreshold";
}
