// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Entity;
using Nobara.Game;

namespace Nobara.Storage;

/// <summary>What an inventory belongs to.</summary>
public enum InventoryOwnerKind
{
    /// <summary>Nothing: the default value.</summary>
    None,

    /// <summary>A block, whose inventory is block data: it needs nVoxel.</summary>
    Block,

    /// <summary>An entity, whose inventory is a component: it needs nEntity.</summary>
    Entity,

    /// <summary>A player, whose inventories are saved with them, whatever becomes of their entity: it needs nSave.</summary>
    Player,

    /// <summary>The world, under a key, such as the vault of a guild: it needs nSave.</summary>
    Key,
}

/// <summary>
/// What an inventory belongs to, in a neutral form: a block given by its grid
/// and its position, an entity, a player and a name, or a key. nStorage
/// depends on no world module. Give it to <see cref="IInventoryOwners"/>.
/// </summary>
public readonly record struct InventoryOwner
{
    /// <summary>Gets what the owner is.</summary>
    public InventoryOwnerKind Kind { get; private init; }

    /// <summary>Gets the identifier of the grid of a block, as block positions hold it.</summary>
    public ulong Grid { get; private init; }

    /// <summary>Gets the X position of a block in its grid.</summary>
    public int X { get; private init; }

    /// <summary>Gets the Y position of a block in its grid.</summary>
    public int Y { get; private init; }

    /// <summary>Gets the Z position of a block in its grid.</summary>
    public int Z { get; private init; }

    /// <summary>Gets the dimension of an entity.</summary>
    public DimensionId Dimension { get; private init; }

    /// <summary>Gets the entity.</summary>
    public EntityId Entity { get; private init; }

    /// <summary>Gets the UUID of a player.</summary>
    public Guid Player { get; private init; }

    /// <summary>Gets the name of the inventory among those of its player, or the key; <see langword="null"/> for a block and an entity.</summary>
    public string? Name { get; private init; }

    /// <summary>Names a block.</summary>
    /// <param name="grid">The identifier of the grid, such as <c>BlockPosition.Grid</c> or <c>UseTarget.Grid</c>.</param>
    /// <param name="x">The X position in the grid.</param>
    /// <param name="y">The Y position.</param>
    /// <param name="z">The Z position.</param>
    /// <returns>The owner. Any cell of a multi-block names the whole of it.</returns>
    public static InventoryOwner OfBlock(ulong grid, int x, int y, int z) => new() { Kind = InventoryOwnerKind.Block, Grid = grid, X = x, Y = y, Z = z };

    /// <summary>Names an entity, the one of a grid included.</summary>
    /// <param name="dimension">The dimension of its world.</param>
    /// <param name="entity">The entity.</param>
    /// <returns>The owner.</returns>
    public static InventoryOwner OfEntity(DimensionId dimension, EntityId entity) => new() { Kind = InventoryOwnerKind.Entity, Dimension = dimension, Entity = entity };

    /// <summary>Names one of the inventories of a player.</summary>
    /// <param name="player">The UUID of the player.</param>
    /// <param name="name">The name, qualified by the module that uses it, such as <c>example.arms.bag</c>.</param>
    /// <returns>The owner.</returns>
    /// <exception cref="ArgumentException">The name is empty.</exception>
    public static InventoryOwner OfPlayer(Guid player, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new() { Kind = InventoryOwnerKind.Player, Player = player, Name = name };
    }

    /// <summary>Names an inventory of the world.</summary>
    /// <param name="key">The key, qualified by the module that uses it, such as <c>example.arms.vault/12</c>.</param>
    /// <returns>The owner.</returns>
    /// <exception cref="ArgumentException">The key is empty.</exception>
    public static InventoryOwner OfKey(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return new() { Kind = InventoryOwnerKind.Key, Name = key };
    }

    /// <summary>Describes the owner.</summary>
    /// <returns>For example <c>block (3, 64, -2) of grid 1</c>.</returns>
    public override string ToString() => Kind switch
    {
        InventoryOwnerKind.Block => $"block ({X}, {Y}, {Z}) of grid {Grid}",
        InventoryOwnerKind.Entity => $"{Entity} of {Dimension}",
        InventoryOwnerKind.Player => $"'{Name}' of player {Player}",
        InventoryOwnerKind.Key => $"key '{Name}'",
        _ => "no owner",
    };
}
