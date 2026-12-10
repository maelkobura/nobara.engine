// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Context;
using Nobara.Core;
using Nobara.Entity;
using Nobara.Game;

namespace Nobara.Network.Entities;

/// <summary>
/// Creates and destroys, on a client, the replicated entities that a module
/// makes itself rather than from a definition, such as the grids of nVoxel,
/// which their module creates with their storage. A server replicates such an
/// entity with
/// <see cref="INetworkEntities.Replicate(DimensionId, EntityId, EntityFactory, ReadOnlySpan{byte}, NetworkConnection?)"/>
/// and the data the client needs to create it; the client calls the factory
/// of the same name, then applies the values of the marked components as for
/// any entity.
/// </summary>
/// <remarks>Its methods run on the loop thread of the client, while the snapshots are read.</remarks>
public interface IReplicatedEntityFactory
{
    /// <summary>Creates the entity of a creation the server sent.</summary>
    /// <param name="dimension">The dimension of the entity.</param>
    /// <param name="world">The entity world of that dimension on the client.</param>
    /// <param name="data">The data the server gave to <c>Replicate</c>.</param>
    /// <param name="entity">The entity created, alive in <paramref name="world"/>.</param>
    /// <returns><see langword="false"/> when the data does not describe an entity: the snapshot is dropped, and the server sends it again.</returns>
    bool TryCreate(DimensionId dimension, EntityWorld world, ReadOnlySpan<byte> data, out EntityId entity);

    /// <summary>
    /// Destroys an entity the factory created: the server destroyed it, the
    /// client stopped seeing it, or the connection closed. It is not called
    /// when the world session ends, since the worlds go with it.
    /// </summary>
    /// <param name="dimension">The dimension of the entity.</param>
    /// <param name="world">The entity world of that dimension on the client.</param>
    /// <param name="entity">The entity, which may be gone already.</param>
    void Destroy(DimensionId dimension, EntityWorld world, EntityId entity);
}

/// <summary>
/// A factory added with <see cref="INetworkEntities.AddFactory"/>, by the
/// same name on both sides: a server names it to replicate an entity, a
/// client calls it to create the entity.
/// </summary>
public sealed class EntityFactory
{
    internal EntityFactory(int index, ModuleContext module, string name, IReplicatedEntityFactory implementation)
    {
        Index = index;
        Module = module;
        Name = name;
        Implementation = implementation;
    }

    /// <summary>Gets the name of the factory, unique in the distribution.</summary>
    public string Name { get; }

    /// <summary>Gets the identifier of the module that added it.</summary>
    public string ModuleId => Module.Module.Id;

    internal int Index { get; }

    internal ModuleContext Module { get; }

    internal IReplicatedEntityFactory Implementation { get; }

    /// <inheritdoc/>
    public override string ToString() => $"entity factory '{Name}'";
}
