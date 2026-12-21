// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;
using Nobara.Core.Resources;
using Nobara.Items;
using Nobara.Network;
using Nobara.Storage.Records;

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
        return new ItemStack(_interner.Intern(set.Item, set.Changed.With(Identity, new UniqueItemId(identity)), set.RemovedSpan.ToArray(), set.UnknownSpan.ToArray()), 1);
    }

    public ItemSize GetSize(in ItemStack stack) =>
        stack.Components.TryGet(Size, out ItemSize size) ? size : ItemSize.One;

    public ItemStackRecord ToRecord(in ItemStack stack)
    {
        StackComponents set = stack.Differences;
        var record = new ItemStackRecord { Item = set.Item.ObjectId, Count = (uint)stack.Count };
        var entries = new List<StackComponentRecord>(set.Changed.Count + set.RemovedSpan.Length + set.UnknownSpan.Length);
        foreach (ItemComponentType type in set.Changed.Types)
        {
            entries.Add(new StackComponentRecord { Name = type.Name, Version = type.Version, Value = type.WriteValue(set.Changed.GetValue(type)!) });
        }

        foreach (ItemComponentType type in set.RemovedSpan)
        {
            entries.Add(new StackComponentRecord { Name = type.Name, Removed = true });
        }

        foreach (UnknownComponent unknown in set.UnknownSpan)
        {
            entries.Add(new StackComponentRecord { Name = unknown.Name, Version = unknown.Version, Value = unknown.Value, Removed = unknown.Removed });
        }

        entries.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        record.Components.AddRange(entries);
        return record;
    }

    public ItemStack FromRecord(ItemStackRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (record.Item.Length == 0 || record.Count == 0)
        {
            throw new ItemStackFormatException($"A saved stack holds an item and at least one of it, not {record.Count} of '{record.Item}'.");
        }

        if (!_items.TryGet(record.Item, out ItemType? item))
        {
            throw new ItemStackFormatException($"The saved stack names the item '{record.Item}', which no module of this context defines.");
        }

        ItemComponents changed = ItemComponents.Empty;
        var removed = new List<ItemComponentType>();
        var unknown = new List<UnknownComponent>();
        foreach (StackComponentRecord entry in record.Components)
        {
            if (!_items.TryGetComponentType(entry.Name, out ItemComponentType? type) || (!entry.Removed && !type.IsSerializable))
            {
                unknown.Add(new UnknownComponent(entry.Name, entry.Version, entry.Value, entry.Removed));
            }
            else if (entry.Removed)
            {
                if (item.Components.Contains(type))
                {
                    removed.Add(type);
                }
            }
            else
            {
                object value;
                try
                {
                    value = type.ReadValue(entry.Value.Span, entry.Version);
                }
                catch (InvalidProtocolBufferException exception)
                {
                    throw new ItemStackFormatException($"The saved value of '{entry.Name}' in a stack of '{record.Item}' is not a valid message: {exception.Message}");
                }
                object? fallback = item.Components.GetValue(type);
                if (fallback is null || !type.AreEqual(fallback, value))
                {
                    changed = changed.WithValue(type, value);
                }

                if (value is UniqueItemId identity)
                {
                    MovePast(identity.Value);
                }
            }
        }

        unknown.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        StackComponents set = _interner.Intern(item, changed, StackInterner.Sorted(removed), [.. unknown]);
        return new ItemStack(set, (int)Math.Min(record.Count, int.MaxValue));
    }

    /// <summary>Gets whether this context gives identities: a server, or a context that is not a client of one.</summary>
    private bool IsAuthority => _network.Role != NetworkRole.Client;

    private void MovePast(ulong identity)
    {
        ulong current = Interlocked.Read(ref _nextIdentity);
        while (current <= identity)
        {
            ulong seen = Interlocked.CompareExchange(ref _nextIdentity, identity + 1, current);
            if (seen == current)
            {
                return;
            }

            current = seen;
        }
    }
}
