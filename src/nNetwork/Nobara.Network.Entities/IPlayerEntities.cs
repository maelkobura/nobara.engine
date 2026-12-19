// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Entity;
using Nobara.Game;

namespace Nobara.Network.Entities;

/// <summary>
/// Links the players of a server to their entities. A game module that gives
/// each player an entity links it here; when the player leaves, the entity is
/// removed from the world, unless a module keeps it (<see cref="PlayerEntityReleasing"/>),
/// and a player who connects again takes a kept entity back.
/// </summary>
/// <remarks>
/// Resolve it with <c>context.Resolve&lt;IPlayerEntities&gt;()</c>, after
/// declaring a dependency on <c>nobara.network.entities</c>. Call it on the
/// loop thread. Links live for the world session of the server.
/// </remarks>
public interface IPlayerEntities
{
    /// <summary>The name of the session index table of the entity definitions.</summary>
    const string DefinitionsTable = "networkEntities.definitions";

    /// <summary>Gets the number of entities kept in the world for players who left.</summary>
    int KeptCount { get; }

    /// <summary>Gets the session index table of the entity definitions, on both sides: a definition is named by its index on the wire.</summary>
    SessionTableRegistration Definitions { get; }

    /// <summary>Links an entity to a player in the world, replacing the previous link of the player.</summary>
    /// <param name="player">A player of a connected connection.</param>
    /// <param name="dimension">The dimension of the entity.</param>
    /// <param name="entity">The entity, in the world of that dimension.</param>
    /// <exception cref="InvalidOperationException">The context is not a server, or the connection of the player is not connected.</exception>
    void Bind(NetworkPlayer player, DimensionId dimension, EntityId entity);

    /// <summary>Gets the entity linked to a player: linked by <see cref="Bind"/>, or taken back at their reconnection.</summary>
    /// <param name="player">The player.</param>
    /// <param name="dimension">The dimension of the entity.</param>
    /// <param name="entity">The entity.</param>
    /// <returns><see langword="true"/> when the player has an entity.</returns>
    [HotPath]
    bool TryGetEntity(NetworkPlayer player, out DimensionId dimension, out EntityId entity);

    /// <summary>
    /// Adds every entity that belongs to a player to a list: those of the
    /// players in the world, and those kept for players who left. A module
    /// that goes through the entities of a world, such as a save, tells the
    /// entities of players from the others with it.
    /// </summary>
    /// <param name="links">The list to fill; it is not cleared first.</param>
    void GetLinks(List<PlayerEntityLink> links);

    /// <summary>
    /// Calls a handler just before the entity of a player who left is removed
    /// from the world: once no module kept it
    /// (<see cref="PlayerEntityReleasing"/>), while it is still alive and can
    /// be read, such as by a save. It is not called for an entity that a
    /// module keeps, nor for one that a new connection of the player takes.
    /// </summary>
    /// <param name="module">The module; an exception of the handler is charged to it, and the entity is removed.</param>
    /// <param name="handler">The handler, called on the loop thread with the player and their entity.</param>
    /// <returns>The subscription; dispose it to remove the handler.</returns>
    IDisposable SubscribeRemoving(ModuleContext module, Action<PlayerEntityLink> handler);
}

/// <summary>An entity that belongs to a player.</summary>
/// <param name="Player">The identity of the player.</param>
/// <param name="Dimension">The dimension of the entity.</param>
/// <param name="Entity">The entity, which may be destroyed since it was linked.</param>
/// <param name="IsKept">Whether the player left, and a module keeps the entity in the world until they come back.</param>
public readonly record struct PlayerEntityLink(PlayerIdentity Player, DimensionId Dimension, EntityId Entity, bool IsKept);
