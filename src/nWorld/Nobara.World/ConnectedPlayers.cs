// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Network;

namespace Nobara.World;

/// <summary>Tells whether a player is connected to the server, or connects. Used only when nNetwork is active.</summary>
[UsesOptionalDependency(TemplateExportLink.NetworkModuleId)]
internal static class ConnectedPlayers
{
    /// <summary>Follows the connections of a server.</summary>
    /// <param name="context">The context of nWorld, which initializes.</param>
    /// <returns>What tells it, on the loop thread; <see langword="null"/> without the service of nNetwork.</returns>
    public static Func<bool>? Follow(ModuleContext context) =>
        context.TryResolve(out INetwork? network) ? () => network.Connections.Count > 0 : null;
}
