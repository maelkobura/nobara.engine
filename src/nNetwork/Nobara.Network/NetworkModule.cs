// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

[assembly: ModuleEntry(typeof(Nobara.Network.NetworkModule))]

namespace Nobara.Network;

/// <summary>
/// The entry of the network module. It registers nothing yet: the module
/// provides the bit serialization types and the source generator that other
/// modules use directly.
/// </summary>
public sealed class NetworkModule : IModule
{
}
