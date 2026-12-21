// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Items;
using Nobara.Storage.Records;

namespace Nobara.Storage;

/// <summary>
/// The value of the item component <c>nobara.storage.size</c>: the cells
/// that an item covers in a spatial grid section, before any rotation.
/// </summary>
/// <param name="Width">The number of columns, at least 1.</param>
/// <param name="Height">The number of rows, at least 1.</param>
/// <remarks>
/// An item without the component covers one cell, <see cref="One"/>. A stack
/// may change its size for itself, such as a folded bag.
/// </remarks>
public readonly record struct ItemSize(int Width, int Height)
{
    /// <summary>Gets the size of an item without the component: one cell.</summary>
    public static ItemSize One => new(1, 1);

    /// <summary>Returns the width and the height.</summary>
    /// <returns>For example <c>2 × 3</c>.</returns>
    public override string ToString() => $"{Width} × {Height}";
}

/// <summary>
/// The value of the item component <c>nobara.storage.identity</c>: the
/// unique identity that a server gives to one item, from a counter of its
/// world distinct from the persistent ids of entities.
/// </summary>
/// <param name="Value">The identity, from 1.</param>
public readonly record struct UniqueItemId(ulong Value)
{
    /// <summary>Returns the identity.</summary>
    /// <returns>For example <c>#42</c>.</returns>
    public override string ToString() => "#" + Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>Registers the component types of nStorage.</summary>
internal static class StorageComponents
{
    /// <summary>The qualified name of the size in a spatial grid.</summary>
    public const string SizeName = "nobara.storage.size";

    /// <summary>The qualified name of the unique identity.</summary>
    public const string IdentityName = "nobara.storage.identity";

    /// <summary>Registers the size.</summary>
    public static ItemComponentType<ItemSize> RegisterSize(Core.ModuleContext context, IItemRegistry items) =>
        items.RegisterComponent(context, SizeName, ReadSize, EqualityComparer<ItemSize>.Default, new SizeConverter());

    /// <summary>Registers the unique identity.</summary>
    public static ItemComponentType<UniqueItemId> RegisterIdentity(Core.ModuleContext context, IItemRegistry items) =>
        items.RegisterComponent(context, IdentityName, ReadIdentity, EqualityComparer<UniqueItemId>.Default, new IdentityConverter());

    private static ItemSize ReadSize(ComponentValues values)
    {
        int width = values.GetInt("Width", fallback: 1);
        int height = values.GetInt("Height", fallback: 1);
        if (width < 1 || height < 1)
        {
            throw values.Error($"a size is at least 1 × 1, not {width} × {height}.");
        }

        return new ItemSize(width, height);
    }

    private static UniqueItemId ReadIdentity(ComponentValues values) =>
        throw values.Error("a unique identity is given by the server, never declared by an item.");

    private sealed class SizeConverter : IItemComponentConverter<ItemSize, ItemSizeRecord>
    {
        public ItemSizeRecord Write(ItemSize value) => new() { Width = (uint)value.Width, Height = (uint)value.Height };

        public ItemSize Read(ItemSizeRecord message, uint version) =>
            new((int)Math.Clamp(message.Width, 1u, int.MaxValue), (int)Math.Clamp(message.Height, 1u, int.MaxValue));
    }

    private sealed class IdentityConverter : IItemComponentConverter<UniqueItemId, UniqueItemIdRecord>
    {
        public UniqueItemIdRecord Write(UniqueItemId value) => new() { Value = value.Value };

        public UniqueItemId Read(UniqueItemIdRecord message, uint version) => new(message.Value);
    }
}
