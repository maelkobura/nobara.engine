// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Entity;

namespace Nobara.Save;

/// <summary>
/// A lazy reference to a persistent entity, such as a mount or an owner,
/// which a component may hold: it names the entity by its persistent
/// identifier, so that it stays good while the entity is not in memory, and
/// from one session to the next. An <see cref="EntityId"/> does neither: the
/// entity has another one each time it loads.
/// </summary>
/// <param name="Id">The persistent identifier, or 0 for no entity.</param>
/// <remarks>
/// Make one with <see cref="IEntityReferences.Of"/> and follow it with
/// <see cref="IEntityReferences.Resolve"/>. In a converter, write
/// <see cref="PersistentReferences.GetId(EntityReference)"/>, and read the
/// identifier back with the constructor.
/// </remarks>
public readonly record struct EntityReference(ulong Id)
{
    /// <summary>Gets the reference to no entity; the default value.</summary>
    public static EntityReference None => default;

    /// <summary>Gets whether the reference names no entity.</summary>
    public bool IsNone => Id == 0;

    /// <inheritdoc/>
    public override string ToString() => IsNone ? "no entity" : $"persistent entity {Id}";
}

/// <summary>What became of the entity of an <see cref="EntityReference"/>.</summary>
public enum EntityReferenceState
{
    /// <summary>The reference names no entity.</summary>
    None,

    /// <summary>The entity is in memory.</summary>
    Loaded,

    /// <summary>
    /// The entity is not in memory: its chunk, its grid, or its player is
    /// not. It may also have been destroyed in an earlier session, which the
    /// save does not record.
    /// </summary>
    NotLoaded,

    /// <summary>The entity was destroyed since the world opened: it will never load.</summary>
    Destroyed,
}

/// <summary>
/// The lazy references between persistent entities. nSave never loads an
/// entity because something names it: the module that follows a reference
/// decides whether to place a ticket on the chunk of the entity, or to wait.
/// Resolve it with <c>context.Resolve&lt;IEntityReferences&gt;()</c>.
/// </summary>
/// <remarks>
/// Use it on the loop thread. In a session that keeps no world, references work the same, and last as long as the session.
/// </remarks>
public interface IEntityReferences
{
    /// <summary>Makes a reference to an entity. A persistent entity without an identifier receives one.</summary>
    /// <param name="world">The world of the entity.</param>
    /// <param name="entity">The entity, or <see cref="EntityId.Null"/>.</param>
    /// <returns>The reference; <see cref="EntityReference.None"/> for the null entity, one that is not alive, or one that no save holds.</returns>
    /// <exception cref="InvalidOperationException">The world is still opening: its identifiers are not known.</exception>
    EntityReference Of(EntityWorld world, EntityId entity);

    /// <summary>Finds the entity of a reference. It looks it up at each call: do not keep the entity from one tick to the next.</summary>
    /// <param name="world">The world of the entity.</param>
    /// <param name="reference">The reference.</param>
    /// <param name="entity">The entity when it is in memory, or <see cref="EntityId.Null"/>.</param>
    /// <returns>What became of the entity.</returns>
    /// <exception cref="InvalidOperationException">The world is still opening: its identifiers are not known.</exception>
    EntityReferenceState Resolve(EntityWorld world, EntityReference reference, out EntityId entity);

    /// <summary>Calls a handler once, when the entity of a reference is in memory, its components included.</summary>
    /// <param name="module">The module that waits; an exception of the handler is charged to it.</param>
    /// <param name="world">The world of the entity.</param>
    /// <param name="reference">The reference; nothing ever comes of one to no entity, or to one that was destroyed.</param>
    /// <param name="handler">Receives the entity, at the start of a frame, between two ticks; at the next one when the entity is in memory already.</param>
    /// <returns>What stops waiting when it is disposed. The end of the session stops it too.</returns>
    /// <exception cref="InvalidOperationException">The world is still opening: its identifiers are not known.</exception>
    IDisposable WhenLoaded(ModuleContext module, EntityWorld world, EntityReference reference, Action<EntityId> handler);
}

/// <summary>A module that waits for an entity.</summary>
internal sealed class EntityWait(ModuleContext module, PersistentIds.WorldIds ids, ulong id, Action<EntityId> handler) : IDisposable
{
    public ModuleContext Module { get; } = module;

    public ulong Id { get; } = id;

    public Action<EntityId> Handler { get; } = handler;

    public bool IsDisposed { get; private set; }

    public void Dispose()
    {
        IsDisposed = true;
        ids.StopWaiting(Id, this);
    }
}

/// <summary>The references of a context, with the identifiers of the world open, or of the session when it keeps none.</summary>
internal sealed class EntityReferences(WorldSaves saves) : IEntityReferences
{
    private readonly List<(EntityWorld World, PersistentIds.WorldIds Ids)> _worlds = [];

    public EntityReference Of(EntityWorld world, EntityId entity)
    {
        ArgumentNullException.ThrowIfNull(world);
        PersistentIds.WorldIds ids = saves.RequireIds().For(world);
        if (entity.IsNull || !world.IsAlive(entity)) return EntityReference.None;
        if (ids.TryGetId(entity, out ulong id)) return new EntityReference(id);
        return saves.IsPersistent(world, entity) ? new EntityReference(ids.GetOrAssign(entity)) : EntityReference.None;
    }

    public EntityReferenceState Resolve(EntityWorld world, EntityReference reference, out EntityId entity)
    {
        ArgumentNullException.ThrowIfNull(world);
        PersistentIds.WorldIds ids = saves.RequireIds().For(world);
        entity = EntityId.Null;
        if (reference.IsNone) return EntityReferenceState.None;
        if (!ids.TryGetEntity(reference.Id, out EntityId found)) return ids.IsDestroyed(reference.Id) ? EntityReferenceState.Destroyed : EntityReferenceState.NotLoaded;

        // An entity that leaves memory is forgotten first: one that is known and dead was destroyed.
        if (!world.IsAlive(found)) return EntityReferenceState.Destroyed;
        entity = found;
        return EntityReferenceState.Loaded;
    }

    public IDisposable WhenLoaded(ModuleContext module, EntityWorld world, EntityReference reference, Action<EntityId> handler)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(handler);
        PersistentIds.WorldIds ids = saves.RequireIds().For(world);
        var wait = new EntityWait(module, ids, reference.Id, handler);
        if (!reference.IsNone && !ids.IsDestroyed(reference.Id)) ids.Wait(reference.Id, wait);
        return wait;
    }

    /// <summary>Calls the handlers whose entity is in memory, at the start of a frame.</summary>
    public void Serve(PersistentIds ids)
    {
        _worlds.Clear();
        ids.CopyWorlds(_worlds);
        foreach ((EntityWorld world, PersistentIds.WorldIds worldIds) in _worlds)
        {
            foreach (EntityWait wait in worldIds.TakeServed())
            {
                if (wait.IsDisposed) continue;

                // The entity may have died, or left memory again, since.
                if (!worldIds.TryGetEntity(wait.Id, out EntityId entity))
                {
                    worldIds.Wait(wait.Id, wait);
                    continue;
                }

                if (!world.IsAlive(entity)) continue;
                try
                {
                    wait.Handler(entity);
                }
                catch (Exception exception) when (exception is not (OutOfMemoryException or EngineStopException))
                {
                    wait.Module.ReportFault(exception);
                }
            }
        }
    }
}
