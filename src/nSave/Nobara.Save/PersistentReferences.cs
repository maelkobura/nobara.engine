// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Entity;

namespace Nobara.Save;

/// <summary>
/// Turns the entities that a component names, such as a mount or an owner,
/// into persistent identifiers and back, within the entity world of the
/// entity being converted. A save never holds a runtime entity identifier:
/// it changes from one session to the next.
/// </summary>
public sealed class PersistentReferences
{
    private readonly EntityWorld _world;
    private readonly PersistentIds.WorldIds _ids;
    private readonly IPersistentComponents _components;

    internal PersistentReferences(EntityWorld world, PersistentIds.WorldIds ids, IPersistentComponents components)
    {
        _world = world;
        _ids = ids;
        _components = components;
    }

    /// <summary>
    /// Gets the persistent identifier of an entity. A persistent entity
    /// without one receives the next identifier of the world.
    /// </summary>
    /// <param name="entity">The entity.</param>
    /// <returns>Its identifier; 0 for the null entity, an entity that is not alive, or one that is not persistent, which a save would not hold.</returns>
    public ulong GetId(EntityId entity)
    {
        if (entity.IsNull || !_world.IsAlive(entity)) return 0;
        if (_ids.TryGetId(entity, out ulong id)) return id;
        return _components.IsPersistent(_world, entity) ? _ids.GetOrAssign(entity) : 0;
    }

    /// <summary>Finds the entity that a persistent identifier names, in the entity world being read.</summary>
    /// <param name="id">The identifier.</param>
    /// <returns>The entity, or <see cref="EntityId.Null"/> for 0 or an entity that is not in memory.</returns>
    public EntityId Resolve(ulong id) => id != 0 && _ids.TryGetEntity(id, out EntityId entity) ? entity : EntityId.Null;
}
