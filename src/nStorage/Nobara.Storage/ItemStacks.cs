// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Items;

namespace Nobara.Storage;

/// <summary>The stacks of one context.</summary>
internal sealed class ItemStacks : IItemStacks
{
    private IItemRegistry _items = null!;
    private StackInterner _interner = null!;

    public ItemComponentType<ItemSize> Size { get; private set; } = null!;

    /// <summary>Gets the table of interned components.</summary>
    internal StackInterner Interner => _interner;

    /// <summary>
    /// Takes the services and the component types, once the module
    /// initializes: the stacks are published during registration, before
    /// any service can be resolved.
    /// </summary>
    public void Initialize(IItemRegistry items, ItemComponentType<ItemSize> size)
    {
        _items = items;
        Size = size;
        _interner = new StackInterner();
    }

    public ItemStack Create(ItemType item, int count = 1)
    {
        ArgumentNullException.ThrowIfNull(item);
        var stack = new ItemStack(_interner.Default(item), 1);
        ItemStack.CheckCount(count, stack.MaxCount);
        return stack.WithCount(count);
    }

    public ItemStack Create(ItemType item, int count, ItemComponents components)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(components);
        var stack = new ItemStack(_interner.FromComponents(item, components), 1);
        ItemStack.CheckCount(count, stack.MaxCount);
        return stack.WithCount(count);
    }

    public ItemSize GetSize(in ItemStack stack) =>
        stack.Components.TryGet(Size, out ItemSize size) ? size : ItemSize.One;
}
