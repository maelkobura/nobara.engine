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

    /// <summary>Adds the entity worlds that have identifiers, with them, to a list.</summary>
    public void CopyWorlds(List<(EntityWorld World, WorldIds Ids)> worlds)
    {
        lock (_lock)
        {
            foreach ((EntityWorld world, WorldIds ids) in _worlds) worlds.Add((world, ids));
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
    /// the components of modules absent from the context, and those whose
    /// value could not be read.
    /// </summary>
    internal sealed class WorldIds(PersistentIds owner)
    {
        private readonly Dictionary<EntityId, Entry> _byEntity = [];
        private readonly Dictionary<ulong, EntityId> _byId = [];

        // The entities that were destroyed since the world opened: not those that left memory.
        private readonly HashSet<ulong> _destroyed = [];

        // The entities whose parent is not in memory, by the identifier of the parent, and the parents that came back since they were last attached.
        private readonly Dictionary<ulong, List<EntityId>> _waitingChildren = [];
        private readonly HashSet<ulong> _returned = [];

        // Those who wait for an entity, and those whose entity is there.
        private readonly Dictionary<ulong, List<EntityWait>> _waits = [];
        private readonly List<EntityWait> _served = [];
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

        /// <summary>Tells whether a save keeps components of an entity that the game does not see, of absent modules or unreadable, which keep it persistent.</summary>
        public bool HasOrphans(EntityId entity)
        {
            lock (_byEntity) return _orphanHolders > 0 && _byEntity.TryGetValue(entity, out Entry? entry) && entry.KeepsPersistent;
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
                if (_waitingChildren.ContainsKey(id)) _returned.Add(id);
                if (_waits.Remove(id, out List<EntityWait>? waits)) _served.AddRange(waits);
            }

            owner.Observe(id);
            return true;
        }

        /// <summary>Forgets an entity that leaves memory, or that was destroyed: its identifier is never given again.</summary>
        /// <param name="entity">The entity.</param>
        /// <param name="isDestroyed">Whether the entity is gone for good, so that a reference to it tells so until the world closes.</param>
        public void Forget(EntityId entity, bool isDestroyed = false)
        {
            lock (_byEntity)
            {
                if (!_byEntity.Remove(entity, out Entry? entry)) return;
                _byId.Remove(entry.Id);
                if (entry.KeepsPersistent) _orphanHolders--;
                if (entry.Parent is not null) StopWaiting(entity, entry);
                if (!isDestroyed) return;
                _destroyed.Add(entry.Id);
                _waits.Remove(entry.Id);
            }
        }

        /// <summary>Tells whether the entity of an identifier was destroyed since the world opened.</summary>
        public bool IsDestroyed(ulong id)
        {
            lock (_byEntity) return _destroyed.Contains(id);
        }

        /// <summary>Gets the parent that an entity waits for, or <see langword="null"/>.</summary>
        public ParentRecord? GetWaitingParent(EntityId entity)
        {
            lock (_byEntity) return _byEntity.TryGetValue(entity, out Entry? entry) ? entry.Parent : null;
        }

        /// <summary>Keeps the parent of an entity until it is in memory, with the place of the entity there.</summary>
        public void WaitForParent(EntityId entity, ParentRecord parent)
        {
            if (parent.PersistentId == 0) return;
            lock (_byEntity)
            {
                if (!_byEntity.TryGetValue(entity, out Entry? entry)) return;
                if (entry.Parent is not null) StopWaiting(entity, entry);
                entry.Parent = parent;
                if (!_waitingChildren.TryGetValue(parent.PersistentId, out List<EntityId>? children))
                {
                    children = [];
                    _waitingChildren.Add(parent.PersistentId, children);
                }

                children.Add(entity);
                if (_byId.ContainsKey(parent.PersistentId)) _returned.Add(parent.PersistentId);
            }
        }

        /// <summary>Takes the entities whose parent is in memory again.</summary>
        public void TakeReunited(List<(EntityId Child, EntityId Parent, ParentRecord Place)> reunited)
        {
            lock (_byEntity)
            {
                if (_returned.Count == 0) return;
                foreach (ulong id in _returned)
                {
                    if (!_byId.TryGetValue(id, out EntityId parent) || !_waitingChildren.Remove(id, out List<EntityId>? children)) continue;
                    foreach (EntityId child in children)
                    {
                        Entry entry = _byEntity[child];
                        reunited.Add((child, parent, entry.Parent!));
                        entry.Parent = null;
                    }
                }

                _returned.Clear();
            }
        }

        /// <summary>Adds someone who waits for an entity.</summary>
        public void Wait(ulong id, EntityWait wait)
        {
            lock (_byEntity)
            {
                if (_byId.ContainsKey(id))
                {
                    _served.Add(wait);
                    return;
                }

                if (!_waits.TryGetValue(id, out List<EntityWait>? waits))
                {
                    waits = [];
                    _waits.Add(id, waits);
                }

                waits.Add(wait);
            }
        }

        /// <summary>Removes someone who waited for an entity.</summary>
        public void StopWaiting(ulong id, EntityWait wait)
        {
            lock (_byEntity)
            {
                _served.Remove(wait);
                if (_waits.TryGetValue(id, out List<EntityWait>? waits) && waits.Remove(wait) && waits.Count == 0) _waits.Remove(id);
            }
        }

        /// <summary>Takes those whose entity is in memory.</summary>
        public EntityWait[] TakeServed()
        {
            lock (_byEntity)
            {
                if (_served.Count == 0) return [];
                EntityWait[] served = [.. _served];
                _served.Clear();
                return served;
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
                bool kept = entry.KeepsPersistent;
                entry.Orphans = orphans;
                CountHolder(entry, kept);
            }
        }

        /// <summary>Gets the components of an entity whose value could not be read, and that the game has not changed since, as far as the last write knows.</summary>
        public IReadOnlyList<UnreadableComponent> GetUnreadable(EntityId entity)
        {
            lock (_byEntity) return _byEntity.TryGetValue(entity, out Entry? entry) ? entry.Unreadable : [];
        }

        /// <summary>Keeps the components of an entity whose value could not be read, to write them again.</summary>
        public void SetUnreadable(EntityId entity, UnreadableComponent[] unreadable)
        {
            lock (_byEntity)
            {
                if (!_byEntity.TryGetValue(entity, out Entry? entry)) return;
                bool kept = entry.KeepsPersistent;
                entry.Unreadable = unreadable;
                CountHolder(entry, kept);
            }
        }

        private void CountHolder(Entry entry, bool kept) => _orphanHolders += (entry.KeepsPersistent ? 1 : 0) - (kept ? 1 : 0);

        private void StopWaiting(EntityId entity, Entry entry)
        {
            ulong parent = entry.Parent!.PersistentId;
            entry.Parent = null;
            if (_waitingChildren.TryGetValue(parent, out List<EntityId>? children) && children.Remove(entity) && children.Count == 0) _waitingChildren.Remove(parent);
        }

        private sealed class Entry(ulong id)
        {
            public ulong Id { get; } = id;

            public string? Definition { get; init; }

            public ComponentRecord[] Orphans { get; set; } = [];

            public UnreadableComponent[] Unreadable { get; set; } = [];

            /// <summary>Gets whether a component that the game does not see makes the entity persistent.</summary>
            public bool KeepsPersistent => Orphans.Length > 0 || Array.Exists(Unreadable, static u => u.Component.MakesEntityPersistent);

            /// <summary>Gets or sets the parent to attach the entity to, once it is in memory.</summary>
            public ParentRecord? Parent { get; set; }
        }
    }
}

/// <summary>A component of an entity whose saved value could not be read.</summary>
/// <param name="Component">The component.</param>
/// <param name="Record">The value, as it was read.</param>
/// <param name="Loaded">What the entity held in its place once it was read: the value of its definition, or <see langword="null"/> for no component. As long as it does, the save keeps <paramref name="Record"/>.</param>
internal sealed record UnreadableComponent(PersistentComponent Component, ComponentRecord Record, byte[]? Loaded);
