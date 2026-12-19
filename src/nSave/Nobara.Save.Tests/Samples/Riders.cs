// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;
using Nobara.Core;
using Nobara.Entity;
using Nobara.Save.Tests.Schemas;
using Nobara.Voxel;

namespace Nobara.Save.Tests.Samples;

// The sample of the guide on references between saved entities: a rider
// remembers their horse, and calls it back from a chunk that is not loaded.

/// <summary>The horse of a rider.</summary>
public struct Rider
{
    /// <summary>The horse, whether it is in memory or not.</summary>
    public EntityReference Horse;

    /// <summary>The chunk where the rider left it.</summary>
    public ChunkCoordinate Stable;
}

/// <summary>Converts <see cref="Rider"/> to its message, <c>RiderRecord</c>, and back.</summary>
public sealed class RiderConverter : IComponentConverter<Rider, RiderRecord>
{
    /// <inheritdoc/>
    public RiderRecord Write(in Rider value, PersistentReferences references) =>
        new() { Horse = references.GetId(value.Horse), X = value.Stable.X, Y = value.Stable.Y, Z = value.Stable.Z };

    /// <inheritdoc/>
    public Rider Read(RiderRecord message, in Rider current, uint version, PersistentReferences references) =>
        new() { Horse = new EntityReference(message.Horse), Stable = new ChunkCoordinate(message.X, message.Y, message.Z) };
}

/// <summary>The riders of the farm, on the server.</summary>
public sealed class FarmRiders
{
    private ModuleContext? _context;
    private IEntityReferences? _references;

    /// <summary>Gets the component of riders.</summary>
    public ComponentType<Rider> Rider { get; private set; }

    /// <summary>Registers the component and marks it.</summary>
    /// <param name="context">The context of the module.</param>
    public void Initialize(ModuleContext context)
    {
        _context = context;
        _references = context.Resolve<IEntityReferences>();
        Rider = context.Resolve<IEntityWorlds>().RegisterComponent<Rider>(context, "example.save.rider");
        context.Resolve<IPersistentComponents>().Mark(context, Rider, new RiderConverter());
    }

    /// <summary>Makes a rider remember a horse, and the chunk it stands in.</summary>
    /// <param name="world">The world of both.</param>
    /// <param name="rider">The rider.</param>
    /// <param name="horse">The horse.</param>
    /// <param name="stable">The chunk of the horse.</param>
    public void Leave(EntityWorld world, EntityId rider, EntityId horse, ChunkCoordinate stable) =>
        world.Set(rider, Rider, new Rider { Horse = _references!.Of(world, horse), Stable = stable });

    /// <summary>Calls the horse of a rider, and loads its chunk when it is away.</summary>
    /// <param name="world">The world of the rider.</param>
    /// <param name="terrain">The terrain of their dimension.</param>
    /// <param name="rider">The rider.</param>
    /// <param name="come">Receives the horse, now or once it is in memory.</param>
    /// <returns>What became of the horse.</returns>
    [SuppressMessage("Reliability", "CA2000", Justification = "The handler disposes the ticket once the horse is there.")]
    public EntityReferenceState Call(EntityWorld world, Grid terrain, EntityId rider, Action<EntityId> come)
    {
        Rider value = world.Read(rider, Rider);
        EntityReferenceState state = _references!.Resolve(world, value.Horse, out EntityId horse);
        switch (state)
        {
            case EntityReferenceState.Loaded:
                come(horse);
                break;
            case EntityReferenceState.NotLoaded:
                ChunkTicket ticket = _context!.Resolve<IChunkLoading>().AddTicket(_context, terrain, value.Stable, TicketLevel.Loaded);
                _references.WhenLoaded(_context, world, value.Horse, found =>
                {
                    come(found);
                    ticket.Dispose();
                });
                break;
            case EntityReferenceState.Destroyed:
                world.Set(rider, Rider, default);
                break;
        }

        return state;
    }
}
