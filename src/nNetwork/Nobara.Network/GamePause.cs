// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Game;

namespace Nobara.Network;

/// <summary>
/// The only place where nNetwork uses the game time of its optional
/// dependency nGame: a server open to the network forbids the pause.
/// </summary>
[UsesOptionalDependency("nobara.game")]
internal static class GamePause
{
    /// <summary>Forbids the pause of the context. Call it only when the game module is active.</summary>
    /// <returns>The block, to dispose when the server closes; <see langword="null"/> when the game time is absent.</returns>
    public static IDisposable? Block(ModuleContext context, string reason) =>
        context.TryResolve(out IGameTime? time) ? time.BlockPause(reason) : null;
}
