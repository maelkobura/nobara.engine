// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Network;

namespace Nobara.Items;

/// <summary>
/// Reads, from nNetwork, the optional dependency of the module, whether the
/// context is a client connected to a server: its item uses are then
/// predictions.
/// </summary>
[UsesOptionalDependency("nobara.network")]
internal static class NetworkState
{
    /// <summary>Makes the probe of a client: true while one of its connections is not closed.</summary>
    /// <param name="context">The context of the module.</param>
    /// <returns>The probe, or <see langword="null"/> on a server or without nNetwork.</returns>
    public static Func<bool>? CreateProbe(ModuleContext context)
    {
        if (context.Side != Side.Client || !context.TryResolve(out INetwork? network))
        {
            return null;
        }

        return () => IsConnected(network);
    }

    [HotPath]
    private static bool IsConnected(INetwork network)
    {
        IReadOnlyList<NetworkConnection> connections = network.Connections;
        for (int i = 0; i < connections.Count; i++)
        {
            if (connections[i].State != ConnectionState.Disconnected)
            {
                return true;
            }
        }

        return false;
    }
}
