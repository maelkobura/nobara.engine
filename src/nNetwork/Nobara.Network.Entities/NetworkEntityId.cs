// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Network.Entities;

/// <summary>
/// The identifier of a replicated entity, the same on the server and on every
/// client: an index, and a generation that tells apart the entities that use
/// the same index one after the other. The server attributes it; the default
/// value names no entity.
/// </summary>
/// <remarks>
/// An index is used again only once every client that knew its previous
/// entity acknowledged its destruction.
/// </remarks>
public readonly struct NetworkEntityId : IEquatable<NetworkEntityId>
{
    /// <summary>Initializes an identifier.</summary>
    /// <param name="index">The index, from 1.</param>
    /// <param name="generation">The generation.</param>
    [HotPath]
    public NetworkEntityId(int index, ushort generation)
    {
        Index = index;
        Generation = generation;
    }

    /// <summary>Gets the index, from 1; 0 for the default value.</summary>
    public int Index { get; }

    /// <summary>Gets the generation of the index.</summary>
    public ushort Generation { get; }

    /// <summary>Gets whether the identifier names an entity.</summary>
    public bool IsValid
    {
        [HotPath]
        get => Index > 0;
    }

    /// <inheritdoc/>
    [HotPath]
    public bool Equals(NetworkEntityId other) => Index == other.Index && Generation == other.Generation;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is NetworkEntityId other && Equals(other);

    /// <inheritdoc/>
    [HotPath]
    public override int GetHashCode() => (Index * 65_537) ^ Generation;

    /// <inheritdoc/>
    public override string ToString() => $"network entity {Index}v{Generation}";

    /// <summary>Tells whether two identifiers are equal.</summary>
    /// <param name="left">An identifier.</param>
    /// <param name="right">Another identifier.</param>
    /// <returns><see langword="true"/> when they name the same entity.</returns>
    [HotPath]
    public static bool operator ==(NetworkEntityId left, NetworkEntityId right) => left.Equals(right);

    /// <summary>Tells whether two identifiers differ.</summary>
    /// <param name="left">An identifier.</param>
    /// <param name="right">Another identifier.</param>
    /// <returns><see langword="true"/> when they name different entities.</returns>
    [HotPath]
    public static bool operator !=(NetworkEntityId left, NetworkEntityId right) => !left.Equals(right);
}

/// <summary>
/// The component that marks a replicated entity, on the server and on the
/// clients (<c>nobara.network.entities.replicated</c>). nNetwork.Entities
/// adds it and writes it; other modules read it, for example to find the
/// replicated entities of a client with a query.
/// </summary>
public struct ReplicatedEntity
{
    /// <summary>The identifier of the entity on the network.</summary>
    public NetworkEntityId Id;

    /// <summary>
    /// On a client, whether the local player owns the entity: it receives the
    /// newest state of the entity, which is not interpolated. Always
    /// <see langword="false"/> on a server.
    /// </summary>
    public bool OwnedLocally;
}
