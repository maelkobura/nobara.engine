// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Network;

/// <summary>
/// Who a player is, as the server authenticated them: a UUID, stable from one
/// connection to the next and the key of the data kept for the player, and a
/// name to show.
/// </summary>
/// <remarks>
/// Two identities are equal when their UUIDs are: the name is what the player
/// shows, and may change without making them another player. Declared in the
/// contract assembly of nNetwork, so that its events carry it.
/// </remarks>
/// <param name="Uuid">
/// The UUID: given by the authentication module of the server, or derived
/// from the name without one. Never empty.
/// </param>
/// <param name="Name">The name shown to other players, 1 to 64 characters.</param>
public readonly record struct PlayerIdentity(Guid Uuid, string Name)
{
    /// <summary>The longest name, in characters.</summary>
    public const int MaxNameLength = 64;

    /// <summary>Gets whether the identity has a UUID and a name of a valid length.</summary>
    public bool IsValid => Uuid != Guid.Empty && Name is { Length: > 0 and <= MaxNameLength };

    /// <summary>Tells whether two identities have the same UUID.</summary>
    /// <param name="other">The other identity.</param>
    /// <returns><see langword="true"/> when the UUIDs are equal, whatever the names.</returns>
    public bool Equals(PlayerIdentity other) => Uuid == other.Uuid;

    /// <inheritdoc/>
    public override int GetHashCode() => Uuid.GetHashCode();

    /// <summary>Gets the name and the UUID, such as <c>Ada (0b6c7a3e-…)</c>, for logs.</summary>
    /// <returns>The text.</returns>
    public override string ToString() => $"{Name} ({Uuid})";
}
