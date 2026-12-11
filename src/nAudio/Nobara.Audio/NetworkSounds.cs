// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network;
using Nobara.Network.Entities;

namespace Nobara.Audio;

/// <summary>
/// The only place where the module uses nNetwork, its optional dependency,
/// and nNetwork.Entities with nEntity when they are active: the session
/// index table of the sound events, and the messages of the emission
/// service. A server writes one message for an emission and sends it to each
/// client near it; a client reads it and plays the sound.
/// </summary>
/// <remarks>
/// A message holds the index of the event in the table of the server
/// (varint), three flags (an entity, a volume, a pitch), the seed (32 bits),
/// the volume and the pitch when they differ from 1 (from 0 to 8, to 1/256),
/// then either the position (the chunk in zigzag varints, the position in it
/// to 1/256 of a block), or the identifier of the entity (index in varint,
/// generation in 16 bits) and the offset in its frame (three floats, which
/// are relative to the entity).
/// </remarks>
[UsesOptionalDependency(NetworkModuleId)]
[UsesOptionalDependency(EntitiesModuleId)]
[UsesOptionalDependency(EntityModuleId)]
internal sealed class NetworkSounds : ISoundLink
{
    /// <summary>The identifier of nNetwork.</summary>
    public const string NetworkModuleId = "nobara.network";

    /// <summary>The identifier of nNetwork.Entities, which the sounds that follow an entity need.</summary>
    public const string EntitiesModuleId = "nobara.network.entities";

    /// <summary>The identifier of nEntity, which the sounds that follow an entity need.</summary>
    public const string EntityModuleId = "nobara.entity";

    /// <summary>The name of the session index table of the sound events.</summary>
    public const string TableName = "audio.sounds";

    /// <summary>The name of the message of a sound on the unreliable channel.</summary>
    public const string SoundMessage = "audio.sound";

    /// <summary>The name of the message of a sound on the reliable channel.</summary>
    public const string ReliableSoundMessage = "audio.reliableSound";

    /// <summary>The largest message, in bytes.</summary>
    public const int MaxMessageSize = 64;

    private const int EntityFlag = 1;
    private const int VolumeFlag = 2;
    private const int PitchFlag = 4;
    private const int FlagBits = 3;
    private const float Precision = 1f / 256;

    private readonly ISoundRegistry _registry;
    private readonly IAudioSystem _audio;
    private readonly INetwork _network;
    private readonly SessionTableRegistration _table;
    private readonly ByteMessageType _unreliable;
    private readonly ByteMessageType _reliable;
    private readonly NetworkSubscription? _unreliableSubscription;
    private readonly NetworkSubscription? _reliableSubscription;
    private readonly EntityTargets? _entities;
    private readonly List<InterestArea> _areas = [];
    private readonly QuantizedFloat _local = new(0, WorldPosition.ChunkSize, Precision);
    private readonly QuantizedFloat _factor = new(0, SoundEmission.MaxFactor, Precision);
    private readonly Random _seeds = new();
    private long _emitted;
    private long _sent;
    private long _unheard;
    private long _unplaced;
    private long _received;
    private long _played;
    private long _ignored;

    private NetworkSounds(ModuleContext context, ISoundRegistry registry, IAudioSystem audio, Func<IReadOnlyList<string>> identifiers, bool entities)
    {
        _registry = registry;
        _audio = audio;
        _network = context.Resolve<INetwork>();
        _table = _network.SessionTables.Register(context, TableName, identifiers);
        _unreliable = _network.DeclareBytes(SoundMessage, NetworkChannel.UnreliableMessages, MessageDirection.ServerToClient, MaxMessageSize);
        _reliable = _network.DeclareBytes(ReliableSoundMessage, NetworkChannel.Messages, MessageDirection.ServerToClient, MaxMessageSize);
        if (entities)
        {
            _entities = new EntityTargets(context.Resolve<INetworkEntities>(), context.Resolve<IEntityWorlds>());
        }

        if (context.Side == Side.Client)
        {
            _unreliableSubscription = _network.Subscribe(context, _unreliable, Receive);
            _reliableSubscription = _network.Subscribe(context, _reliable, Receive);
        }
    }

    /// <inheritdoc/>
    public ServerSoundStatistics Statistics => new(_emitted, _sent, _unheard, _unplaced, _received, _played, _ignored);

    /// <summary>Registers the table and declares the messages. Call it during initialization, only when nNetwork is active.</summary>
    /// <param name="context">The context of the module.</param>
    /// <param name="registry">The sound events.</param>
    /// <param name="audio">Plays the sounds a client receives.</param>
    /// <param name="identifiers">Reads the identifiers of the events, in the order of their indices, at each handshake.</param>
    /// <param name="entities">Whether nNetwork.Entities and nEntity are active, for the sounds that follow an entity.</param>
    /// <returns>The link of the emission service.</returns>
    public static ISoundLink Create(ModuleContext context, ISoundRegistry registry, IAudioSystem audio, Func<IReadOnlyList<string>> identifiers, bool entities) =>
        new NetworkSounds(context, registry, audio, identifiers, entities);

    /// <inheritdoc/>
    [HotPath]
    public void Emit(SoundEvent sound, DimensionId dimension, in WorldPosition position, in SoundEmission emission)
    {
        _emitted++;
        uint seed = emission.Seed ?? NextSeed();
        Span<byte> payload = stackalloc byte[MaxMessageSize];
        int length = Write(payload, sound.Index, seed, emission, isEntity: false, default, default, position);
        Send(sound, dimension, position, payload[..length], emission, held: null);
    }

    /// <inheritdoc/>
    [HotPath]
    public void Emit(SoundEvent sound, DimensionId dimension, EntityId entity, Vector3 offset, in SoundEmission emission)
    {
        _emitted++;
        if (_entities is null || !_entities.TryLocate(dimension, entity, offset, out NetworkEntityId id, out WorldPosition position))
        {
            _unplaced++;
            return;
        }

        uint seed = emission.Seed ?? NextSeed();
        Span<byte> payload = stackalloc byte[MaxMessageSize];
        int length = Write(payload, sound.Index, seed, emission, isEntity: true, id, offset, default);
        Send(sound, dimension, position, payload[..length], emission, id);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _unreliableSubscription?.Dispose();
        _reliableSubscription?.Dispose();
        _table.Dispose();
    }

    [HotPath]
    private uint NextSeed() => (uint)_seeds.NextInt64(0, 1L << 32);

    // The clients whose area holds the chunk of the sound, within its maximum distance, but the initiator and those that do not hold its entity.
    [HotPath]
    private void Send(SoundEvent sound, DimensionId dimension, in WorldPosition position, ReadOnlySpan<byte> payload, in SoundEmission emission, NetworkEntityId? held)
    {
        NetworkConnection? initiator = null;
        if (emission.InitiatorEntity is { } initiatorEntity && _entities is not null)
        {
            _entities.TryGetOwner(dimension, initiatorEntity, out initiator);
        }

        float maxDistance = sound.Spatial is { } spatial ? spatial.MaxDistance : float.PositiveInfinity;
        ByteMessageType type = emission.Reliable ? _reliable : _unreliable;
        _areas.Clear();
        _network.Areas.GetAreas(dimension, AreaCell.Of(position), _areas);
        int sent = 0;
        for (int i = 0; i < _areas.Count; i++)
        {
            InterestArea area = _areas[i];
            NetworkConnection connection = area.Connection;
            if (ReferenceEquals(connection, initiator)
                || (emission.Initiator is { } player && area.Player.Identity.Equals(player))
                || (held is { } id && !_entities!.IsHeldBy(connection, id))
                || position.RelativeTo(area.Position).LengthSquared() > maxDistance * maxDistance)
            {
                continue;
            }

            if (_network.Send(connection, type, payload))
            {
                sent++;
            }
        }

        _areas.Clear();
        _sent += sent;
        if (sent == 0)
        {
            _unheard++;
        }
    }

    [HotPath]
    private int Write(Span<byte> buffer, int sound, uint seed, in SoundEmission emission, bool isEntity, NetworkEntityId entity, Vector3 offset, in WorldPosition position)
    {
        float volume = emission.Volume;
        float pitch = emission.Pitch;
        int flags = (isEntity ? EntityFlag : 0) | (volume != 1 ? VolumeFlag : 0) | (pitch != 1 ? PitchFlag : 0);
        var writer = new BitWriter(buffer);
        writer.WriteVarUInt32((uint)sound);
        writer.WriteBits((uint)flags, FlagBits);
        writer.WriteUInt32(seed);
        if ((flags & VolumeFlag) != 0)
        {
            writer.WriteQuantized(volume, _factor);
        }

        if ((flags & PitchFlag) != 0)
        {
            writer.WriteQuantized(pitch, _factor);
        }

        if (isEntity)
        {
            writer.WriteVarUInt32((uint)entity.Index);
            writer.WriteUInt16(entity.Generation);
            writer.WriteVector3(offset);
        }
        else
        {
            writer.WriteWorldPosition(position, _local);
        }

        return writer.BytesWritten;
    }

    // A client plays what its server sends; what it cannot play is counted, never thrown.
    private void Receive(NetworkConnection sender, ReadOnlySpan<byte> payload)
    {
        _received++;
        var reader = new BitReader(payload);
        uint index = reader.ReadVarUInt32();
        int flags = (int)reader.ReadBits(FlagBits);
        uint seed = reader.ReadUInt32();
        float volume = (flags & VolumeFlag) != 0 ? reader.ReadQuantized(_factor) : 1;
        float pitch = (flags & PitchFlag) != 0 ? reader.ReadQuantized(_factor) : 1;
        bool isEntity = (flags & EntityFlag) != 0;
        NetworkEntityId entity = default;
        Vector3 offset = default;
        WorldPosition position = default;
        if (isEntity)
        {
            int entityIndex = (int)reader.ReadVarUInt32();
            ushort generation = reader.ReadUInt16();
            offset = reader.ReadVector3();
            entity = new NetworkEntityId(entityIndex, generation);
        }
        else
        {
            position = reader.ReadWorldPosition(_local);
        }

        int local = _table.GetTable(sender)?.ToLocal((int)index) ?? -1;
        if (reader.HasError || reader.RemainingBits >= 8 || local < 0 || local >= _registry.Sounds.Count || !float.IsFinite(offset.X + offset.Y + offset.Z))
        {
            _ignored++;
            return;
        }

        SoundEvent sound = _registry.Sounds[local];
        pitch = MathF.Max(pitch, Precision);
        if (!isEntity)
        {
            _audio.PlayAt(sound, position, volume, pitch, seed);
        }
        else if (_entities is not null && _entities.TryGetAnchor(entity, out ISoundAnchor? anchor))
        {
            _audio.PlayAttached(sound, anchor, offset, volume, pitch, seed);
        }
        else
        {
            _ignored++;
            return;
        }

        _played++;
    }

    /// <summary>The replicated entities, for the sounds that follow one: where they are on a server, what stands for them on a client.</summary>
    private sealed class EntityTargets(INetworkEntities entities, IEntityWorlds worlds)
    {
        // Past this many anchors, those of the entities that are gone are dropped.
        private const int PruneCount = 256;

        private readonly Dictionary<EntityId, EntityAnchor> _anchors = [];
        private readonly List<EntityId> _gone = [];

        [HotPath]
        public bool TryLocate(DimensionId dimension, EntityId entity, Vector3 offset, out NetworkEntityId id, out WorldPosition position)
        {
            position = default;
            ComponentType<WorldTransform> transform = worlds.WorldTransform;
            if (!entities.TryGetNetworkId(dimension, entity, out id)
                || !worlds.TryGet(dimension, out EntityWorld? world)
                || !world.IsAlive(entity)
                || !world.Has(entity, transform.Untyped))
            {
                return false;
            }

            position = world.Read(entity, transform).TransformPoint(offset);
            return true;
        }

        [HotPath]
        public bool TryGetOwner(DimensionId dimension, EntityId entity, out NetworkConnection? owner) => entities.TryGetOwner(dimension, entity, out owner);

        [HotPath]
        public bool IsHeldBy(NetworkConnection client, NetworkEntityId id) => entities.IsHeldBy(client, id);

        // One anchor per entity for as long as it lives: the first sound of an entity creates it, which allocates once.
        public bool TryGetAnchor(NetworkEntityId id, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ISoundAnchor? anchor)
        {
            if (!entities.TryGetEntity(id, out EntityWorld? world, out EntityId entity))
            {
                anchor = null;
                return false;
            }

            if (!_anchors.TryGetValue(entity, out EntityAnchor? found) || !ReferenceEquals(found.World, world))
            {
                Prune();
                found = new EntityAnchor(world, entity, worlds.WorldTransform);
                _anchors[entity] = found;
            }

            anchor = found;
            return true;
        }

        private void Prune()
        {
            if (_anchors.Count < PruneCount)
            {
                return;
            }

            foreach (KeyValuePair<EntityId, EntityAnchor> pair in _anchors)
            {
                if (!pair.Value.TryGetTransform(out _))
                {
                    _gone.Add(pair.Key);
                }
            }

            foreach (EntityId gone in _gone)
            {
                _anchors.Remove(gone);
            }

            _gone.Clear();
        }
    }

    /// <summary>What a sound of an entity follows on a client: its transform, while it exists.</summary>
    private sealed class EntityAnchor(EntityWorld world, EntityId entity, ComponentType<WorldTransform> transform) : ISoundAnchor
    {
        public EntityWorld World { get; } = world;

        public bool TryGetTransform(out WorldTransform value)
        {
            if (World.IsDestroyed || !World.IsAlive(entity) || !World.Has(entity, transform.Untyped))
            {
                value = default;
                return false;
            }

            value = World.Read(entity, transform);
            return true;
        }
    }
}
