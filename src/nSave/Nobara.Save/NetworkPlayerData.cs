// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network;
using Nobara.Network.Entities;

namespace Nobara.Save;

/// <summary>The links between players and entities, for the loading of players.</summary>
internal interface IPlayerLinks
{
    /// <summary>Tells whether a player is linked to an entity, or has one kept for them.</summary>
    bool IsLinked(Guid player);

    /// <summary>Links a connected player to the entity created for them.</summary>
    void Bind(Guid player, DimensionId dimension, EntityId entity);
}

/// <summary>
/// Loads the data of players as they connect, and takes it out of memory as
/// they leave. Created only when nNetwork is active.
/// </summary>
[UsesOptionalDependency("nobara.network")]
internal sealed class NetworkPlayerData
{
    private readonly ModuleContext _context;
    private readonly INetwork _network;
    private readonly WorldSaves _saves;
    private readonly IPlayerLinks? _links;
    private readonly Dictionary<NetworkConnection, PreparedPlayer> _prepared = [];

    private NetworkPlayerData(ModuleContext context, INetwork network, WorldSaves saves, IPlayerLinks? links)
    {
        _context = context;
        _network = network;
        _saves = saves;
        _links = links;
    }

    /// <summary>Follows the players of a context. Call it as nSave initializes: the modules that depend on it then hear of a player whose data is loaded.</summary>
    public static void Follow(ModuleContext context, WorldSaves saves, IPlayerLinks? links)
    {
        if (!context.TryResolve(out INetwork? network)) return;
        var data = new NetworkPlayerData(context, network, saves, links);
        network.Players.AddEntryStep(context, new EntryStep(data));
        network.SubscribeConnections(context, data.OnConnectionChanged);
    }

    /// <summary>Reads the data of a player in a job, before they enter the world where they left it.</summary>
    private async ValueTask<PlayerEntryPreparation> PrepareAsync(NetworkConnection connection, PlayerIdentity player)
    {
        if (_saves.World is not { } world) return PlayerEntryPreparation.Ready;
        var prepared = new PreparedPlayer(world, player.Uuid);
        _prepared[connection] = prepared;
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _context.Jobs.Schedule(new ReadPlayerJob(prepared, world.PlayerParticipants(), read), default(JobHandle), JobPriority.Background);

        // Resumes on the loop thread.
        await read.Task;
        if (prepared.Error is { } error)
        {
            _context.Logger.Error($"The data of {player} cannot be read in world '{world.Info.Name}': {error.Message} The player is refused, and the save stays as it is.", error);
            return PlayerEntryPreparation.Refuse("The data of this player cannot be read on this server.");
        }

        return world.TryGetPlace(prepared.Record, out DimensionId dimension, out WorldPosition position)
            ? PlayerEntryPreparation.At(new WorldEntry(dimension, position))
            : PlayerEntryPreparation.Ready;
    }

    private void OnConnectionChanged(NetworkConnection connection)
    {
        _prepared.Remove(connection, out PreparedPlayer? prepared);
        if (connection.Player is not { } player || _saves.World is not { } world) return;
        Guid id = player.Identity.Uuid;
        if (connection.State == ConnectionState.Connected)
        {
            // A player who comes back while their data is still in memory, such as after a cut, keeps it.
            if (!world.IsLoaded(id)) Load(player, world, prepared is { IsStale: false } && prepared.World == world ? prepared : null);
            return;
        }

        // The same player is connected again, or a module keeps their entity: their data stays in memory.
        if (connection.DisconnectReason == DisconnectReason.Replaced || _links?.IsLinked(id) == true) return;
        world.UnloadPlayer(id, player.Identity.Name);
        foreach (PreparedPlayer other in _prepared.Values)
        {
            if (other.Id == id) other.IsStale = true;
        }
    }

    private void Load(NetworkPlayer player, OpenWorld world, PreparedPlayer? prepared)
    {
        Guid id = player.Identity.Uuid;
        try
        {
            if (prepared is null)
            {
                // They left while they were connecting again: what they left is newer, and in the cache.
                prepared = new PreparedPlayer(world, id);
                prepared.Read(world.PlayerParticipants());
            }

            (DimensionId dimension, EntityId entity) = world.LoadPlayer(prepared, _links is { } links && !links.IsLinked(id));
            if (!entity.IsNull) _links!.Bind(id, dimension, entity);
        }
        catch (Exception exception) when (exception is not (OutOfMemoryException or EngineStopException))
        {
            _context.Logger.Error($"The data of {player} cannot be loaded: {exception.Message} The player is disconnected, and the save stays as it is.", exception);
            _network.Disconnect(player.Connection);
        }
    }

    private sealed class EntryStep(NetworkPlayerData data) : IPlayerEntryStep
    {
        public ValueTask<PlayerEntryPreparation> PrepareAsync(NetworkConnection connection, PlayerIdentity player, CancellationToken cancellation) =>
            data.PrepareAsync(connection, player);
    }

    /// <summary>Reads a player in the background.</summary>
    private readonly struct ReadPlayerJob(PreparedPlayer player, SaveParticipant[] participants, TaskCompletionSource done) : IJob
    {
        public void Execute()
        {
            try
            {
                player.Read(participants);
            }
            finally
            {
                done.TrySetResult();
            }
        }
    }
}

/// <summary>The links of nNetwork.Entities. Created only when the extension is active.</summary>
[UsesOptionalDependency("nobara.network")]
[UsesOptionalDependency("nobara.network.entities")]
internal sealed class NetworkPlayerLinks : IPlayerLinks
{
    private readonly IPlayerEntities _entities;
    private readonly INetwork _network;
    private readonly List<PlayerEntityLink> _links = [];

    private NetworkPlayerLinks(IPlayerEntities entities, INetwork network)
    {
        _entities = entities;
        _network = network;
    }

    /// <summary>Creates the links of a context, or <see langword="null"/> without the extension, and follows the entities of the players who leave.</summary>
    public static IPlayerLinks? Create(ModuleContext context, WorldSaves saves)
    {
        if (!context.TryResolve(out IPlayerEntities? entities) || !context.TryResolve(out INetwork? network)) return null;
        entities.SubscribeRemoving(context, link => saves.World?.OnEntityRemoving(link.Player.Uuid, link.Dimension, link.Entity));
        return new NetworkPlayerLinks(entities, network);
    }

    public bool IsLinked(Guid player)
    {
        _links.Clear();
        _entities.GetLinks(_links);
        bool found = _links.Exists(link => link.Player.Uuid == player);
        _links.Clear();
        return found;
    }

    public void Bind(Guid player, DimensionId dimension, EntityId entity)
    {
        if (_network.Players.Find(player) is { } connected) _entities.Bind(connected, dimension, entity);
    }
}
