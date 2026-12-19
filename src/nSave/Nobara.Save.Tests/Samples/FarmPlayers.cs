// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Network;
using Nobara.Network.Entities;

namespace Nobara.Save.Tests.Samples;

// The sample of the guide on reloading a world: a game module gives an
// entity to the players that the save does not know.

/// <summary>The players of a farming game.</summary>
public sealed class FarmPlayers
{
    private readonly IEntityWorlds _worlds;
    private readonly IPlayerEntities _entities;
    private readonly string _farmer;

    /// <summary>Follows the players. Call it while the module initializes.</summary>
    /// <param name="context">The context of the module.</param>
    /// <param name="farmer">The entity definition of a player, such as <c>entity:farm.farmer</c>.</param>
    public FarmPlayers(ModuleContext context, string farmer)
    {
        _worlds = context.Resolve<IEntityWorlds>();
        _entities = context.Resolve<IPlayerEntities>();
        _farmer = farmer;
        context.Resolve<INetwork>().SubscribeConnections(context, OnConnectionChanged);
    }

    /// <summary>Gets the number of players who came for the first time.</summary>
    public int Newcomers { get; private set; }

    private void OnConnectionChanged(NetworkConnection connection)
    {
        if (connection.State != ConnectionState.Connected || connection.Player is not { } player) return;

        // The save gave this player their entity back, or it never left.
        if (_entities.TryGetEntity(player, out _, out _)) return;

        Newcomers++;
        if (!_worlds.TryGet(player.Entry.Dimension, out EntityWorld? world)) return;
        EntityId entity = world.Instantiate(_worlds.GetDefinition(_farmer));
        world.Add(entity, _worlds.WorldTransform, new WorldTransform(player.Entry.Position, Quaternion.Identity, Vector3.One));
        _entities.Bind(player, player.Entry.Dimension, entity);
    }
}
