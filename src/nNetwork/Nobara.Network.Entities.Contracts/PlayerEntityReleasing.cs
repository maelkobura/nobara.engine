// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Entity;
using Nobara.Game;

namespace Nobara.Network.Entities;

/// <summary>
/// A player whose entity is linked to their connection left a server: the
/// entity is about to be removed from the world. A handler that keeps it sets
/// <see cref="KeepEntity"/>: the entity stays in the world, linked to no
/// connection, and the player takes it back when they connect again.
/// </summary>
/// <remarks>
/// Emitted synchronously on the server, once the connection is closed, before
/// the entity is removed. Not emitted when the player connected again from
/// another connection: the new connection takes the entity at once.
/// </remarks>
public struct PlayerEntityReleasing
{
    /// <summary>Initializes the event.</summary>
    /// <param name="player">Who left.</param>
    /// <param name="dimension">The dimension of the entity.</param>
    /// <param name="entity">The entity of the player.</param>
    /// <param name="reason">Why the connection closed.</param>
    public PlayerEntityReleasing(PlayerIdentity player, DimensionId dimension, EntityId entity, DisconnectReason reason)
    {
        Player = player;
        Dimension = dimension;
        Entity = entity;
        Reason = reason;
        KeepEntity = false;
    }

    /// <summary>Gets who left.</summary>
    public PlayerIdentity Player { get; }

    /// <summary>Gets the dimension of the entity.</summary>
    public DimensionId Dimension { get; }

    /// <summary>Gets the entity of the player.</summary>
    public EntityId Entity { get; }

    /// <summary>Gets why the connection closed.</summary>
    public DisconnectReason Reason { get; }

    /// <summary>Gets or sets whether the entity stays in the world for the player to take back, such as a sleeping player that stays vulnerable.</summary>
    public bool KeepEntity { get; set; }
}
