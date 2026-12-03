// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Network;

namespace Nobara.Blocks;

/// <summary>
/// The only place where the module uses nNetwork, its optional dependency:
/// it registers the session index table of the block states, by their state index, each written as its block and the values of its properties, so that
/// a client decodes the indices a server sends.
/// </summary>
[UsesOptionalDependency("nobara.network")]
internal static class NetworkTable
{
    /// <summary>The name of the table.</summary>
    public const string Name = "blocks.states";

    /// <summary>Registers the table. Call it during initialization, only when nNetwork is active.</summary>
    /// <param name="context">The context of the module.</param>
    /// <param name="identifiers">Reads the identifiers, in the order of the indices, at each handshake.</param>
    /// <returns>The registration, or <see langword="null"/> when the network is absent.</returns>
    public static IDisposable? Register(ModuleContext context, Func<IReadOnlyList<string>> identifiers) =>
        context.TryResolve(out INetwork? network) ? network.SessionTables.Register(context, Name, identifiers) : null;
}
