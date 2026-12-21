// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Resources;
using Nobara.Items;
using Nobara.Network;

namespace Nobara.Storage;

/// <summary>The stacks of one context.</summary>
internal sealed class ItemStacks : IItemStacks
{
    private IItemRegistry _items = null!;
    private INetwork _network = null!;
    private StackInterner _interner = null!;
    private ulong _nextIdentity = 1;

    public ItemComponentType<ItemSize> Size { get; private set; } = null!;

    public ItemComponentType<UniqueItemId> Identity { get; private set; } = null!;

    public ulong NextIdentity => Interlocked.Read(ref _nextIdentity);

    /// <summary>Gets the table of interned components.</summary>
    internal StackInterner Interner => _interner;

    /// <summary>
    /// Takes the services and the component types, once the module
    /// initializes: the stacks are published during registration, before
    /// any service can be resolved.
    /// </summary>
    public void Initialize(IItemRegistry items, INetwork network, ItemComponentType<ItemSize> size, ItemComponentType<UniqueItemId> identity, FreeProperty uniqueProperty)
    {
        _items = items;
        _network = network;
        Size = size;
        Identity = identity;
        _interner = new StackInterner(identity, uniqueProperty);
    }

    public ItemStack Create(ItemType item, int count = 1)
    {
        ArgumentNullException.ThrowIfNull(item);
        var stack = new ItemStack(_interner.Default(item), 1);
        ItemStack.CheckCount(count, stack.MaxCount);
        stack = stack.WithCount(count);
        return HasUniqueIdentity(item) && IsAuthority ? AssignIdentity(stack) : stack;
    }

    public ItemStack Create(ItemType item, int count, ItemComponents components)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(components);
        if (components.Contains(Identity))
        {
            throw new ArgumentException("A unique identity is given by AssignIdentity, never passed with the components.", nameof(components));
        }

        var stack = new ItemStack(_interner.FromComponents(item, components), 1);
        ItemStack.CheckCount(count, stack.MaxCount);
        stack = stack.WithCount(count);
        return HasUniqueIdentity(item) && IsAuthority ? AssignIdentity(stack) : stack;
    }

    public bool HasUniqueIdentity(ItemType item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return _interner.IsUnique(item);
    }

    public ItemStack AssignIdentity(in ItemStack stack)
    {
        if (stack.IsEmpty || stack.Count != 1 || stack.Identity is not null)
        {
            throw new InvalidOperationException($"Only a stack of one item without an identity receives one, not {stack}.");
        }

        if (!IsAuthority)
        {
            throw new InvalidOperationException("A client connected to a server receives unique identities from it.");
        }

        ulong identity = Interlocked.Increment(ref _nextIdentity) - 1;
        StackComponents set = stack.Differences;
        return new ItemStack(_interner.Intern(set.Item, set.Changed.With(Identity, new UniqueItemId(identity)), set.RemovedSpan.ToArray()), 1);
    }

    public ItemSize GetSize(in ItemStack stack) =>
        stack.Components.TryGet(Size, out ItemSize size) ? size : ItemSize.One;

    /// <summary>Gets whether this context gives identities: a server, or a context that is not a client of one.</summary>
    private bool IsAuthority => _network.Role != NetworkRole.Client;
}
