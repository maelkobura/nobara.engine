// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Game;
using Nobara.Entity;
using Nobara.Network;
using Nobara.Network.Entities;

namespace Nobara.Save;

/// <summary>A player that a save point captures.</summary>
/// <param name="Id">The UUID of the player.</param>
/// <param name="Name">Their name.</param>
/// <param name="Dimension">The dimension of their entity; the default one without an entity.</param>
/// <param name="Entity">Their entity, or <see cref="EntityId.Null"/>.</param>
internal readonly record struct SavedPlayer(Guid Id, string Name, DimensionId Dimension, EntityId Entity);

/// <summary>Where the players of the server come from.</summary>
internal interface ISavedPlayers
{
    /// <summary>Adds the players of the world, each once: those connected, and those whose entity a module keeps after they left.</summary>
    void Get(List<SavedPlayer> players);
}

/// <summary>The players that the network connects. Created only when nNetwork is active.</summary>
[UsesOptionalDependency("nobara.network")]
internal sealed class NetworkSavedPlayers : ISavedPlayers
{
    private readonly INetwork _network;
    private readonly ISavedPlayers? _linked;

    private NetworkSavedPlayers(INetwork network, ISavedPlayers? linked)
    {
        _network = network;
        _linked = linked;
    }

    /// <summary>Creates the source of players of a context, or <see langword="null"/> without the network.</summary>
    public static ISavedPlayers? Create(ModuleContext context, ISavedPlayers? linked) =>
        context.TryResolve(out INetwork? network) ? new NetworkSavedPlayers(network, linked) : null;

    public void Get(List<SavedPlayer> players)
    {
        // Those with an entity first; then the connected ones that the game gave none.
        _linked?.Get(players);
        int count = players.Count;
        foreach (NetworkPlayer player in _network.Players.Players)
        {
            if (Contains(players, count, player.Identity.Uuid)) continue;
            players.Add(new SavedPlayer(player.Identity.Uuid, player.Identity.Name, DimensionId.Default, EntityId.Null));
        }
    }

    /// <summary>Tells whether a player is among the first ones of a list.</summary>
    internal static bool Contains(List<SavedPlayer> players, int count, Guid id)
    {
        for (int i = 0; i < count; i++)
        {
            if (players[i].Id == id) return true;
        }

        return false;
    }
}

/// <summary>The players linked to entities. Created only when nNetwork.Entities is active.</summary>
[UsesOptionalDependency("nobara.network.entities")]
internal sealed class LinkedSavedPlayers : ISavedPlayers
{
    private readonly IPlayerEntities _entities;
    private readonly List<PlayerEntityLink> _links = [];

    private LinkedSavedPlayers(IPlayerEntities entities) => _entities = entities;

    /// <summary>Creates the source of linked players of a context, or <see langword="null"/> without the extension.</summary>
    public static ISavedPlayers? Create(ModuleContext context) =>
        context.TryResolve(out IPlayerEntities? entities) ? new LinkedSavedPlayers(entities) : null;

    public void Get(List<SavedPlayer> players)
    {
        _links.Clear();
        _entities.GetLinks(_links);
        foreach (PlayerEntityLink link in _links)
        {
            // A player connected again before their kept entity was given back is listed once, as connected.
            if (players.Exists(player => player.Id == link.Player.Uuid)) continue;
            players.Add(new SavedPlayer(link.Player.Uuid, link.Player.Name, link.Dimension, link.Entity));
        }

        _links.Clear();
    }
}
