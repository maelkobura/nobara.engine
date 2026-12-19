// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;
using Nobara.Entity;
using Nobara.Save.Records;

namespace Nobara.Save;

/// <summary>
/// Writes persistent entities into records and creates them back from
/// records. An entity is written with its definition and the value of each
/// persistent component it holds; the components of modules absent from the
/// context, read with it, are written again as they were read.
/// </summary>
internal sealed class EntityRecords(PersistentComponentRegistry components, IEntityWorlds worlds)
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
        IReadOnlyList<ComponentRecord> orphans = worldIds.GetOrphans(entity);
        if (!always && orphans.Count == 0 && !components.IsPersistent(world, entity)) return null;

        var references = new PersistentReferences(world, worldIds, components);
        var record = new EntityRecord
        {
            PersistentId = worldIds.GetOrAssign(entity),
            // The definition of a record that this context does not know is kept as it was read.
            Definition = world.TryGetDefinition(entity, out EntityDefinition? definition) ? definition.ObjectId : worldIds.GetDefinition(entity) ?? string.Empty,
        };
        foreach (PersistentComponent component in components.Components)
        {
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

        record.Components.Add(orphans);
        return record;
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
    /// <returns><see langword="false"/> when the value of a component could not be read: writing the entity again would lose it.</returns>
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
        var references = new PersistentReferences(world, worldIds, components);
        List<ComponentRecord>? orphans = null;
        for (int i = 0; i < records.Count; i++)
        {
            EntityId entity = created[i];
            if (entity.IsNull) continue;
            orphans?.Clear();
            foreach (ComponentRecord value in records[i].Components)
            {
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
                    problems.Add($"The persistent component '{component.Name}' of entity {records[i].PersistentId} cannot be read: {exception.Message}");
                    if (exception is not InvalidProtocolBufferException) component.Module.ReportFault(exception);
                }
            }

            if (orphans is { Count: > 0 }) worldIds.SetOrphans(entity, [.. orphans]);
        }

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
