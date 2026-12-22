// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Save.Records;

namespace Nobara.Save;

/// <summary>What the save holds of a player, read in a job before they enter the world.</summary>
/// <param name="world">The world it is read from.</param>
/// <param name="id">The UUID of the player.</param>
internal sealed class PreparedPlayer(OpenWorld world, Guid id)
{
    /// <summary>Gets the world.</summary>
    public OpenWorld World { get; } = world;

    /// <summary>Gets the player.</summary>
    public Guid Id { get; } = id;

    /// <summary>Gets or sets whether the player left the world since: the data is older than the cache.</summary>
    public bool IsStale { get; set; }

    /// <summary>Gets the record, or <see langword="null"/> for a player that the save does not know.</summary>
    public PlayerRecord? Record { get; private set; }

    /// <summary>Gets the sections of the player.</summary>
    public List<LoadedSection> Sections { get; } = [];

    /// <summary>Gets why the data cannot be read, or <see langword="null"/>.</summary>
    public Exception? Error { get; private set; }

    /// <summary>Reads the player, on any thread.</summary>
    [AllocatingWork("Runs in the background, when a player connects; records are protobuf messages.")]
    public void Read(SaveParticipant[] participants)
    {
        if (!World.Cache.TryEnterRead())
        {
            Error = new InvalidOperationException("The world is closed.");
            return;
        }

        try
        {
            Record = World.Cache.Read(SaveKeys.PlayerRecord(Id), PlayerRecord.Parser, static r => r.FormatVersion);
            WorldOpening.ReadSections(key => World.Cache.Read(key, Section.Parser, static s => s.FormatVersion), SaveDomain.Of(Id), participants, Sections);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Error = exception;
        }
        finally
        {
            World.Cache.ExitRead();
        }
    }
}

/// <content>The players, whose data enters memory when they connect and leaves it when they go.</content>
internal sealed partial class OpenWorld
{
    private readonly HashSet<Guid> _loadedPlayers = [];

    // Players whose data could not be loaded: what memory holds of them is not theirs.
    private readonly HashSet<Guid> _refused = [];

    // The records of the players in memory whose entity this context could not create: the save keeps it.
    private readonly Dictionary<Guid, PlayerRecord> _unused = [];

    // The entities of the players who leave, captured before they were removed.
    private readonly Dictionary<Guid, (DimensionId Dimension, EntityRecord? Entity)> _removed = [];

    /// <summary>Tells whether the data of a player is in memory.</summary>
    public bool IsLoaded(Guid player) => _loadedPlayers.Contains(player);

    /// <summary>Gets the participants that have a section per player.</summary>
    public SaveParticipant[] PlayerParticipants() =>
        [.. _services.Participants.Participants.Where(p => p.Kind == SaveDomainKind.Player && _services.Context.IsModuleActive(p.ModuleId))];

    /// <summary>Gets where the entity of a player was when they left.</summary>
    /// <returns><see langword="false"/> when the save holds no entity, or this context has no such dimension.</returns>
    public bool TryGetPlace(PlayerRecord? record, out DimensionId dimension, out WorldPosition position)
    {
        dimension = default;
        position = default;
        if (record?.Entity is not { } entity || !_services.Worlds.TryGet(new DimensionId(record.Dimension), out EntityWorld? world)) return false;
        string transform = _services.Worlds.GetComponent(_services.Worlds.WorldTransform).Name;
        if (entity.Components.FirstOrDefault(c => c.Type == transform) is not { } component) return false;
        try
        {
            TransformRecord read = TransformRecord.Parser.ParseFrom(component.Data);
            position = new WorldPosition(read.ChunkX, read.ChunkY, read.ChunkZ, new(read.X, read.Y, read.Z));
        }
        catch (InvalidProtocolBufferException)
        {
            return false;
        }

        dimension = world.Dimension;
        return true;
    }

    /// <summary>Gives the participants the sections of a player who enters the world, and creates their entity.</summary>
    /// <param name="player">What the save holds of them.</param>
    /// <param name="createEntity">Whether the entity can be given to the player; otherwise, the save keeps it.</param>
    /// <returns>The entity, or <see cref="EntityId.Null"/> when the save holds none.</returns>
    /// <remarks>When it throws, the data of the player is not saved until they leave and come back.</remarks>
    public (DimensionId Dimension, EntityId Entity) LoadPlayer(PreparedPlayer player, bool createEntity)
    {
        Guid id = player.Id;
        _refused.Add(id);
        if (player.Error is { } error) throw new InvalidOperationException($"The data of player {id} cannot be read: {error.Message}", error);
        foreach (LoadedSection section in player.Sections)
        {
            section.Apply();
            section.Participant.TakeChanged(section.Domain);
            _sections.Add((section.Participant, section.Domain));
        }

        _refused.Remove(id);
        _loadedPlayers.Add(id);
        if (player.Record is not { } record) return default;
        _captured[SaveKeys.PlayerRecord(id)] = record.ToByteString();
        if (record.Entity is null) return default;
        if (!createEntity || !_services.Worlds.TryGet(new DimensionId(record.Dimension), out EntityWorld? world))
        {
            _unused[id] = record;
            return default;
        }

        Span<EntityId> created = [EntityId.Null];
        var problems = new List<string>();
        bool isComplete = _services.Tools.Entities.Read(world, [record.Entity], Ids, created, problems);
        foreach (string problem in problems) _services.Context.Logger.Warning($"In the data of player {id} of world '{Info.Name}': {problem}");
        if (!isComplete)
        {
            // Saved again, the entity would lose what could not be read.
            _refused.Add(id);
            _loadedPlayers.Remove(id);
            Ids.For(world).Forget(created[0]);
            world.AnnounceUnloading(created[0]);
            world.Destroy(created[0]);
            throw new InvalidOperationException("a component of their entity cannot be read.");
        }

        return (world.Dimension, created[0]);
    }

    /// <summary>Copies the entity of a player who leaves, just before it is removed.</summary>
    public void OnEntityRemoving(Guid player, DimensionId dimension, EntityId entity)
    {
        if (_refused.Contains(player) || !_services.Worlds.TryGet(dimension, out EntityWorld? world) || !world.IsAlive(entity)) return;
        _removed[player] = (dimension, _services.Tools.Entities.Write(world, entity, Ids, always: true));
        PersistentIds.WorldIds ids = Ids.For(world);
        foreach (EntityId child in world.GetChildren(entity))
        {
            // Destroying the entity detaches its children, such as a pet, which find it again when the player is back.
            if (ids.TryGetId(child, out _) && _services.Tools.Entities.ParentOf(world, child, Ids) is { } parent) ids.WaitForParent(child, parent);
        }

        ids.Forget(entity);
    }

    /// <summary>Writes a player who left in the cache, and forgets them.</summary>
    public void UnloadPlayer(Guid id, string name)
    {
        bool isRefused = _refused.Remove(id);
        _loadedPlayers.Remove(id);
        _unused.Remove(id, out PlayerRecord? kept);
        _removed.Remove(id, out (DimensionId Dimension, EntityRecord? Entity) removed);
        if (!isRefused)
        {
            if (removed.Entity is not null) kept = new PlayerRecord { Dimension = removed.Dimension.Value, Entity = removed.Entity };
            var player = new SavedPlayer(id, name, DimensionId.Default, EntityId.Null);
            var items = new List<CapturedItem> { new PlayerItem(player, null, Ids, kept) };
            var faults = new List<(ModuleContext Module, Exception Exception)>();
            CopyAll(items, faults);
            items.RemoveAll(item => item is PlayerItem { Record: { } record } && !TakeIfChanged(item.Key, record));
            AddSections([player], items, faults, SaveDomainKind.Player);
            foreach (CapturedItem item in items) Cache.Add(item, writeNow: true);
            foreach ((ModuleContext module, Exception exception) in faults) module.ReportFault(exception);
        }

        _captured.Remove(SaveKeys.PlayerRecord(id));
        _sections.RemoveWhere(section => section.Domain == SaveDomain.Of(id));
        foreach (SaveParticipant participant in _services.Participants.Participants)
        {
            if (participant.Kind == SaveDomainKind.Player && _services.Context.IsModuleActive(participant.ModuleId)) participant.Unload(SaveDomain.Of(id));
        }
    }
}
