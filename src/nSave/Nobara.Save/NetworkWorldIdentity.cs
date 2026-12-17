// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Network;

namespace Nobara.Save;

/// <summary>
/// The only place where nSave uses nNetwork, its optional dependency: it
/// gives the server the UUID of the world it hosts, which the server sends to
/// each client in its handshake. nNetwork knows nothing of nSave.
/// </summary>
[UsesOptionalDependency("nobara.network")]
internal static class NetworkWorldIdentity
{
    /// <summary>Gives the server the UUID of its world. Call it only when nNetwork is active.</summary>
    /// <param name="context">The context of nSave.</param>
    /// <param name="world">The UUID of the world.</param>
    /// <returns>The registration, to dispose when the world closes; <see langword="null"/> when the network is absent.</returns>
    public static IDisposable? Publish(ModuleContext context, Guid world) =>
        context.TryResolve(out INetwork? network) ? network.Players.SetWorldId(context, world) : null;
}
