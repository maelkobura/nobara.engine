// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Core.Tests.Support;

/// <summary>
/// The tests that run contexts in real time on several loop threads: they run
/// alone, so that other tests of the assembly do not take the processors and
/// the timers they count on.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RealTimeCollection
{
    /// <summary>The name of the collection.</summary>
    public const string Name = "RealTime";
}
