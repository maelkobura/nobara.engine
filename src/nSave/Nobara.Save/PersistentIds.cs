// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Entity;
using Nobara.Save.Records;

namespace Nobara.Save;

/// <summary>
/// The persistent identifiers of a world: a counter of 64 bits, stored in
/// the metadata of the world, that only grows, and the identifier of each
/// entity of each entity world that has one. An identifier is never given
/// twice, even once its entity is destroyed.
/// </summary>
/// <remarks>Any thread may call it: converters run in jobs.</remarks>
internal sealed class PersistentIds
{
    private readonly Lock _lock = new();
    private readonly Dictionary<EntityWorld, WorldIds> _worlds = new(ReferenceEqualityComparer.Instance);
    private ulong _next;

    /// <summary>Creates the identifiers of a world.</summary>
    /// <param name="next">The identifier the next entity receives, as the metadata of the world hold it; 1 for a new world.</param>
    public PersistentIds(ulong next = 1)
    {
        if (next == 0) throw new ArgumentOutOfRangeException(nameof(next), "Persistent identifiers start at 1.");
        _next = next;
    }

    /// <summary>Gets the identifier the next entity receives, which the metadata of the world store.</summary>
    public ulong Next
    {
        get
        {
            lock (_lock) return _next;
        }
    }

    /// <summary>Gets the identifiers of the entities of an entity world.</summary>
    /// <param name="world">The entity world.</param>
    /// <returns>Its identifiers; the same object every time.</returns>
    public WorldIds For(EntityWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);
        lock (_lock)
        {
            if (!_worlds.TryGetValue(world, out WorldIds? ids))
            {
                ids = new WorldIds(this);
                _worlds.Add(world, ids);
            }

            return ids;
        }
    }

    /// <summary>Forgets an entity world and its identifiers, such as when its dimension unloads.</summary>
    /// <param name="world">The entity world.</param>
    public void Forget(EntityWorld world)
    {
        lock (_lock) _worlds.Remove(world);
    }

    /// <summary>Gives the next identifier.</summary>
    internal ulong Assign()
    {
        lock (_lock)
        {
            if (_next == ulong.MaxValue) throw new InvalidOperationException("The world has given every persistent identifier.");
            return _next++;
        }
    }

    /// <summary>Makes sure that an identifier read from a save is never given again.</summary>
    internal void Observe(ulong id)
    {
        lock (_lock)
        {
            if (id >= _next) _next = id == ulong.MaxValue ? id : id + 1;
        }
    }

    /// <summary>
    /// The identifiers of one entity world, and what a save remembers of its
    /// entities beside their components: the definition they were read with,
    /// and the components of modules absent from the context.
    /// </summary>
    internal sealed class WorldIds(PersistentIds owner)
    {
        private readonly Dictionary<EntityId, Entry> _byEntity = [];
        private readonly Dictionary<ulong, EntityId> _byId = [];
        private int _orphanHolders;

        /// <summary>Gets the number of entities with an identifier.</summary>
        public int Count
        {
            get
            {
                lock (_byEntity) return _byEntity.Count;
            }
        }

        /// <summary>Gets the identifier of an entity, giving it the next one when it has none.</summary>
        public ulong GetOrAssign(EntityId entity)
        {
            if (entity.IsNull) throw new ArgumentException("The null entity has no persistent identifier.", nameof(entity));
            lock (_byEntity)
            {
                if (_byEntity.TryGetValue(entity, out Entry? entry)) return entry.Id;
                ulong id = owner.Assign();
                _byEntity.Add(entity, new Entry(id));
                _byId.Add(id, entity);
                return id;
            }
        }

        public bool TryGetId(EntityId entity, out ulong id)
        {
            lock (_byEntity)
            {
                bool found = _byEntity.TryGetValue(entity, out Entry? entry);
                id = found ? entry!.Id : 0;
                return found;
            }
        }

        public bool TryGetEntity(ulong id, out EntityId entity)
        {
            lock (_byEntity) return _byId.TryGetValue(id, out entity);
        }

        /// <summary>Tells whether an entity holds components of absent modules, which keep it persistent.</summary>
        public bool HasOrphans(EntityId entity)
        {
            lock (_byEntity) return _orphanHolders > 0 && _byEntity.TryGetValue(entity, out Entry? entry) && entry.Orphans.Length > 0;
        }

        /// <summary>Gives an entity read from a save its identifier.</summary>
        /// <returns><see langword="false"/> when another entity of the world has the identifier, or the entity has another one.</returns>
        public bool TryBind(EntityId entity, ulong id, string definition)
        {
            if (id == 0) return false;
            lock (_byEntity)
            {
                if (_byId.ContainsKey(id) || _byEntity.ContainsKey(entity)) return false;
                _byEntity.Add(entity, new Entry(id) { Definition = definition.Length == 0 ? null : definition });
                _byId.Add(id, entity);
            }

            owner.Observe(id);
            return true;
        }

        /// <summary>Forgets an entity, such as one destroyed: its identifier is never given again.</summary>
        public void Forget(EntityId entity)
        {
            lock (_byEntity)
            {
                if (!_byEntity.Remove(entity, out Entry? entry)) return;
                _byId.Remove(entry.Id);
                if (entry.Orphans.Length > 0) _orphanHolders--;
            }
        }

        /// <summary>Gets the definition an entity was read with.</summary>
        public string? GetDefinition(EntityId entity)
        {
            lock (_byEntity) return _byEntity.TryGetValue(entity, out Entry? entry) ? entry.Definition : null;
        }

        /// <summary>Gets the components of absent modules that an entity was read with.</summary>
        public IReadOnlyList<ComponentRecord> GetOrphans(EntityId entity)
        {
            lock (_byEntity) return _byEntity.TryGetValue(entity, out Entry? entry) ? entry.Orphans : [];
        }

        /// <summary>Keeps the components of absent modules of an entity, to write them again.</summary>
        public void SetOrphans(EntityId entity, ComponentRecord[] orphans)
        {
            lock (_byEntity)
            {
                if (!_byEntity.TryGetValue(entity, out Entry? entry)) return;
                _orphanHolders += (orphans.Length > 0 ? 1 : 0) - (entry.Orphans.Length > 0 ? 1 : 0);
                entry.Orphans = orphans;
            }
        }

        private sealed class Entry(ulong id)
        {
            public ulong Id { get; } = id;

            public string? Definition { get; init; }

            public ComponentRecord[] Orphans { get; set; } = [];
        }
    }
}
