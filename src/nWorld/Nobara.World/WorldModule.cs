// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

[assembly: ModuleEntry(typeof(Nobara.World.WorldModule))]
[assembly: DeterministicGeneration]

namespace Nobara.World;

/// <summary>
/// The module of world generation: it provides the calculations that a
/// generator is written with. It registers no service, on the client or on
/// the server.
/// </summary>
public sealed class WorldModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.world";
}
