// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Network;

/// <summary>
/// Who a player is, as the server authenticated them: a stable identifier,
/// the key of the data kept for the player, and a name to show.
/// </summary>
/// <param name="Id">
/// The stable identifier, 1 to 64 characters, the same at each connection of
/// the player, such as <c>dev:Ada</c> without an authentication module.
/// </param>
/// <param name="Name">The name shown to other players, up to 64 characters.</param>
/// <remarks>Declared in the contract assembly of nNetwork, so that its events carry it.</remarks>
public readonly record struct PlayerIdentity(string Id, string Name)
{
    /// <summary>The longest identifier, and the longest name, in characters.</summary>
    public const int MaxLength = 64;

    /// <summary>Gets whether the identity has an identifier and a name of valid lengths.</summary>
    public bool IsValid => Id is { Length: > 0 and <= MaxLength } && Name is { Length: <= MaxLength };
}
