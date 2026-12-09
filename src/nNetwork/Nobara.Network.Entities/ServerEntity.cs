// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;

namespace Nobara.Network.Entities;

/// <summary>
/// A replicated entity on a server: where it is, its state on the wire as of
/// its last change, and how many clients still hold it. It stays in the table
/// after the entity is gone, until every client that held it acknowledged its
/// destruction.
/// </summary>
internal sealed class ServerEntity
{
    public ServerEntity(NetworkEntityId id, DimensionId dimension, EntityWorld world, EntityId entity, int definition, float importance)
    {
        Id = id;
        Dimension = dimension;
        World = world;
        Entity = entity;
        Definition = definition;
        Importance = importance;
    }

    public NetworkEntityId Id { get; }

    public DimensionId Dimension { get; }

    public EntityWorld World { get; }

    public EntityId Entity { get; }

    /// <summary>Gets the index of the definition in the session table of the definitions of the server, or -1 for an entity of a factory.</summary>
    public int Definition { get; }

    /// <summary>Gets the factory the clients create the entity through, or <see langword="null"/> for an entity of a definition.</summary>
    public EntityFactory? Factory { get; init; }

    /// <summary>Gets the data the clients give to the factory.</summary>
    public byte[] FactoryData { get; init; } = [];

    public float Importance { get; }

    /// <summary>Gets or sets the connection that controls the entity.</summary>
    public NetworkConnection? Owner { get; set; }

    /// <summary>Gets or sets whether the owner was given to <c>Replicate</c> or <c>SetOwner</c>, rather than taken from the link of a player.</summary>
    public bool ExplicitOwner { get; set; }

    /// <summary>Gets or sets whether the entity is still replicated: alive, and not unreplicated.</summary>
    public bool Alive { get; set; } = true;

    /// <summary>Gets or sets whether the capture of this tick found the entity.</summary>
    public bool Seen { get; set; }

    /// <summary>Gets or sets the marked components the entity has.</summary>
    public EntityLayout? Layout { get; set; }

    /// <summary>Gets or sets the forms on the wire of its marked components, as of <see cref="ChangeTick"/>.</summary>
    public byte[] State { get; set; } = [];

    /// <summary>Gets or sets the tick of the last change of a marked component, 0 before the first capture.</summary>
    public ulong ChangeTick { get; set; }

    public WorldPosition Position { get; set; }

    public AreaCell Cell { get; set; }

    /// <summary>Gets or sets whether the entity has a box in the world, which places it in the areas of interest rather than its position.</summary>
    public bool HasBounds { get; set; }

    /// <summary>Gets or sets the corner of the box with the smallest coordinates.</summary>
    public WorldPosition BoundsMinimum { get; set; }

    /// <summary>Gets or sets the corner of the box with the largest coordinates.</summary>
    public WorldPosition BoundsMaximum { get; set; }

    /// <summary>Gets the distance from a point to the entity: to its box when it has one, otherwise to its position.</summary>
    [HotPath]
    public float DistanceTo(in WorldPosition point)
    {
        if (!HasBounds)
        {
            return Position.RelativeTo(point).Length();
        }

        Vector3 offset = point.RelativeTo(BoundsMinimum);
        Vector3 inside = Vector3.Clamp(offset, Vector3.Zero, BoundsMaximum.RelativeTo(BoundsMinimum));
        return (offset - inside).Length();
    }

    /// <summary>Gets or sets the clients that hold the entity, or have not acknowledged its destruction yet.</summary>
    public int Holders { get; set; }

    public override string ToString() => $"{Id} ({Entity} in {Dimension})";
}
