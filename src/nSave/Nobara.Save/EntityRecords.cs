// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Google.Protobuf;
using Nobara.Entity;
using Nobara.Save.Records;
using Nobara.Voxel;

namespace Nobara.Save;

/// <summary>
/// Writes persistent entities into records and creates them back from
/// records. An entity is written with its definition and the value of each
/// persistent component it holds; the components of modules absent from the
/// context, read with it, are written again as they were read, and so is the
/// value of a component that could not be read, until the game changes it.
/// </summary>
internal sealed class EntityRecords(PersistentComponentRegistry components, IEntityWorlds worlds, IVoxelWorlds voxels)
{
    /// <summary>Writes an entity into a new record.</summary>
    /// <param name="world">The world of the entity.</param>
    /// <param name="entity">The entity, alive.</param>
    /// <param name="ids">The persistent identifiers of the world.</param>
    /// <param name="always">Whether to write the entity even when no component makes it persistent, such as the entity of a player.</param>
    /// <param name="faults">Receives the converters that threw, to report on the loop thread; <see langword="null"/> when the caller is on it, which reports them at once.</param>
    /// <returns>The record, or <see langword="null"/> when the entity is not persistent: it holds no persistent component that makes it so, nor a component of an absent module that it was read with.</returns>
    /// <remarks>A job may write entities while nothing changes the world, with a list of its own for <paramref name="faults"/>.</remarks>
    public EntityRecord? Write(EntityWorld world, EntityId entity, PersistentIds ids, bool always = false, List<(PersistentComponent Component, Exception Exception)>? faults = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(ids);
        if (!world.IsAlive(entity)) throw new ArgumentException($"The {entity} is not alive in {world}.", nameof(entity));
        PersistentIds.WorldIds worldIds = ids.For(world);

        // Components of absent modules made the entity persistent when it was saved: it stays so.
        IReadOnlyList<UnreadableComponent> unreadable = GetUnchanged(world, entity, worldIds);
        if (!always && !worldIds.HasOrphans(entity) && !components.IsPersistent(world, entity)) return null;

        var references = new PersistentReferences(world, worldIds, components);
        var record = new EntityRecord
        {
            PersistentId = worldIds.GetOrAssign(entity),
            // The definition of a record that this context does not know is kept as it was read.
            Definition = world.TryGetDefinition(entity, out EntityDefinition? definition) ? definition.ObjectId : worldIds.GetDefinition(entity) ?? string.Empty,
        };
        foreach (PersistentComponent component in components.Components)
        {
            if (unreadable.FirstOrDefault(u => u.Component == component) is { } kept)
            {
                record.Components.Add(kept.Record);
                continue;
            }

            if (!world.Has(entity, component.Handle)) continue;
            ByteString data;
            try
            {
                data = component.Write(world, entity, references);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // The value the save held before is lost rather than replaced with a wrong one: the module hears of it.
                var fault = new InvalidOperationException($"The converter of the persistent component '{component.Name}' failed to write {entity}.", exception);
                if (faults is null) component.Module.ReportFault(fault);
                else faults.Add((component, fault));
                continue;
            }

            record.Components.Add(new ComponentRecord { Type = component.Name, Version = component.Version, Data = data });
        }

        record.Components.Add(worldIds.GetOrphans(entity));

        // A grid moves by its own: the parent of its entity, if any, means nothing for it.
        if (!world.Has(entity, voxels.GridComponent)) record.Parent = ParentOf(world, entity, references) ?? worldIds.GetWaitingParent(entity);
        return record;
    }

    // The components read in vain that still hold what they were loaded with. What the game wrote since wins, for good.
    private static IReadOnlyList<UnreadableComponent> GetUnchanged(EntityWorld world, EntityId entity, PersistentIds.WorldIds worldIds)
    {
        IReadOnlyList<UnreadableComponent> unreadable = worldIds.GetUnreadable(entity);
        if (unreadable.Count == 0) return unreadable;
        UnreadableComponent[] unchanged = [.. unreadable.Where(u => u.Component.IsSame(world, entity, u.Loaded))];
        if (unchanged.Length < unreadable.Count) worldIds.SetUnreadable(entity, unchanged);
        return unchanged;
    }

    /// <summary>Describes what an entity is attached to, and where, for its record or until its parent is back in memory.</summary>
    /// <returns>The parent, or <see langword="null"/> for a root, or when the parent is not persistent.</returns>
    public ParentRecord? ParentOf(EntityWorld world, EntityId entity, PersistentIds ids) =>
        ParentOf(world, entity, new PersistentReferences(world, ids.For(world), components));

    private ParentRecord? ParentOf(EntityWorld world, EntityId entity, PersistentReferences references)
    {
        ulong parent = references.GetId(world.GetParent(entity));
        if (parent == 0) return null;
        LocalTransform local = world.Read(entity, worlds.LocalTransform);
        var record = new ParentRecord
        {
            PersistentId = parent,
            X = local.Position.X,
            Y = local.Position.Y,
            Z = local.Position.Z,
            RotationX = local.Rotation.X,
            RotationY = local.Rotation.Y,
            RotationZ = local.Rotation.Z,
            RotationW = local.Rotation.W,
            DestroyedWithParent = world.Read(entity, worlds.ParentLink).WhenParentDestroyed == OrphanPolicy.Destroy,
        };
        if (local.Scale != Vector3.One) (record.ScaleX, record.ScaleY, record.ScaleZ) = (local.Scale.X, local.Scale.Y, local.Scale.Z);
        return record;
    }

    /// <summary>Attaches an entity to its parent, at the place that its record gives.</summary>
    /// <exception cref="ArgumentException">The parent cannot have this child: it has no world transform, or is attached to it.</exception>
    public void Attach(EntityWorld world, EntityId child, EntityId parent, ParentRecord place)
    {
        var local = new LocalTransform(
            TransformConverter.ToFinite(new Vector3(place.X, place.Y, place.Z)),
            TransformConverter.ToRotation(place.RotationX, place.RotationY, place.RotationZ, place.RotationW),
            TransformConverter.ToScale(place.ScaleX, place.ScaleY, place.ScaleZ));
        if (world.Has(child, worlds.LocalTransform)) world.Set(child, worlds.LocalTransform, local);
        else world.Add(child, worlds.LocalTransform, local);
        world.SetParent(child, parent, place.DestroyedWithParent ? OrphanPolicy.Destroy : OrphanPolicy.Detach, keepWorldTransform: false);
    }

    /// <summary>
    /// Creates the entities of records in a world: each from its definition
    /// when the context knows it, then with the value of each of its
    /// components. Every entity exists before any component is read, so that
    /// the references between them resolve.
    /// </summary>
    /// <param name="world">The world.</param>
    /// <param name="records">The records.</param>
    /// <param name="ids">The persistent identifiers of the world.</param>
    /// <param name="created">Receives the entity of each record, in order; <see cref="EntityId.Null"/> for a record that is refused.</param>
    /// <param name="problems">Receives what was refused or could not be read, for the log; nothing when all went well.</param>
    /// <returns><see langword="false"/> when the value of a component could not be read: the entity has the one of its definition, or none, and writing it again keeps the one of the save until the game changes it.</returns>
    public bool Read(EntityWorld world, IReadOnlyList<EntityRecord> records, PersistentIds ids, Span<EntityId> created, List<string> problems)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(problems);
        if (created.Length < records.Count) throw new ArgumentException("One entity is received per record.", nameof(created));

        PersistentIds.WorldIds worldIds = ids.For(world);
        for (int i = 0; i < records.Count; i++)
        {
            EntityRecord record = records[i];
            created[i] = EntityId.Null;
            if (record.PersistentId == 0 || worldIds.TryGetEntity(record.PersistentId, out _))
            {
                problems.Add($"An entity record has the persistent identifier {record.PersistentId}, which is 0 or taken in {world}: it is left out.");
                continue;
            }

            EntityId entity = Create(world, record.Definition, problems);
            worldIds.TryBind(entity, record.PersistentId, record.Definition);
            created[i] = entity;
        }

        bool isComplete = true;
        for (int i = 0; i < records.Count; i++)
        {
            if (created[i].IsNull) continue;
            isComplete &= ReadComponents(world, created[i], records[i], worldIds, problems);
            if (records[i].Parent is { } parent) worldIds.WaitForParent(created[i], parent);
        }

        return isComplete;
    }

    /// <summary>Gives an entity that exists, such as the one of a grid, the identifier and the components of a record, except its world transform.</summary>
    /// <param name="world">The world.</param>
    /// <param name="entity">The entity, without an identifier.</param>
    /// <param name="record">The record.</param>
    /// <param name="ids">The persistent identifiers of the world.</param>
    /// <param name="problems">Receives what could not be read, for the log.</param>
    /// <returns><see langword="false"/> when the identifier is 0 or taken: nothing was read.</returns>
    public bool TryReadInto(EntityWorld world, EntityId entity, EntityRecord record, PersistentIds ids, List<string> problems)
    {
        PersistentIds.WorldIds worldIds = ids.For(world);
        if (!worldIds.TryBind(entity, record.PersistentId, record.Definition)) return false;
        ReadComponents(world, entity, record, worldIds, problems, TransformName);
        return true;
    }

    /// <summary>Gets the name of the component that holds the world transform.</summary>
    public string TransformName => worlds.GetComponent(worlds.WorldTransform).Name;

    private bool ReadComponents(EntityWorld world, EntityId entity, EntityRecord record, PersistentIds.WorldIds worldIds, List<string> problems, string? except = null)
    {
        bool isComplete = true;
        var references = new PersistentReferences(world, worldIds, components);
        List<ComponentRecord>? orphans = null;
        List<UnreadableComponent>? unreadable = null;
        foreach (ComponentRecord value in record.Components)
        {
            if (value.Type == except) continue;
            if (!components.TryGet(value.Type, out PersistentComponent? component))
            {
                // A component of a module absent from the context, or no longer persistent: kept as it is.
                (orphans ??= []).Add(value);
                continue;
            }

            try
            {
                component.Read(world, entity, value.Data, value.Version, references);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                isComplete = false;
                (unreadable ??= []).Add(new UnreadableComponent(component, value, component.Copy(world, entity)));
                problems.Add($"The persistent component '{component.Name}' of entity {record.PersistentId} cannot be read, and the save keeps it until the game changes it: {exception.Message}");
                if (exception is not InvalidProtocolBufferException) component.Module.ReportFault(exception);
            }
        }

        if (orphans is not null) worldIds.SetOrphans(entity, [.. orphans]);
        if (unreadable is not null) worldIds.SetUnreadable(entity, [.. unreadable]);
        return isComplete;
    }

    private EntityId Create(EntityWorld world, string definition, List<string> problems)
    {
        if (definition.Length == 0) return world.Create();
        try
        {
            if (worlds.TryGetDefinition(definition, out EntityDefinition? found)) return world.Instantiate(found);
        }
        catch (EntityLoadException exception)
        {
            problems.Add($"The definition '{definition}' cannot be loaded: {exception.Message}");
            return world.Create();
        }

        problems.Add($"The definition '{definition}' is not known in this context: the entity holds its persistent components only.");
        return world.Create();
    }
}
