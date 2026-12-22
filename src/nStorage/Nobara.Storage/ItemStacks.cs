// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using Google.Protobuf;
using Nobara.Core.Logging;
using Nobara.Core.Resources;
using Nobara.Items;
using Nobara.Network;
using Nobara.Storage.Records;

namespace Nobara.Storage;

/// <summary>The stacks of one context.</summary>
internal sealed class ItemStacks : IItemStacks
{
    /// <summary>The longest message of one component on the network, in bytes.</summary>
    internal const int MaxWireValueBytes = 64 * 1024;

    private IItemRegistry _items = null!;
    private INetwork _network = null!;
    private StackInterner _interner = null!;
    private SessionTableRegistration? _itemTable;
    private SessionTableRegistration? _componentTable;
    private Dictionary<ItemComponentType, int> _componentIndices = [];
    private ulong _nextIdentity = 1;

    // The items of saves that no module defines, with the number of stacks read. Jobs read stacks too.
    private readonly ConcurrentDictionary<string, long> _unknownItems = new(StringComparer.Ordinal);
    private Logger? _logger;

    public ItemComponentType<ItemSize> Size { get; private set; } = null!;

    public ItemComponentType<UniqueItemId> Identity { get; private set; } = null!;

    public ulong NextIdentity => Interlocked.Read(ref _nextIdentity);

    /// <summary>Gets or sets what is told when the counter of identities moves: the save participant of the world, when nSave is present.</summary>
    internal Action? IdentitiesChanged { get; set; }

    /// <summary>Gets the table of interned components.</summary>
    internal StackInterner Interner => _interner;

    /// <summary>
    /// Takes the services and the component types, once the module
    /// initializes: the stacks are published during registration, before
    /// any service can be resolved.
    /// </summary>
    public void Initialize(IItemRegistry items, INetwork network, Logger logger, ItemComponentType<ItemSize> size, ItemComponentType<UniqueItemId> identity, FreeProperty uniqueProperty)
    {
        _items = items;
        _network = network;
        _logger = logger;
        Size = size;
        Identity = identity;
        _interner = new StackInterner(items, identity, uniqueProperty);
    }

    /// <summary>Takes the session tables: the one of the item types, which nItems registered, and the one of the component types.</summary>
    public void AttachTables(SessionTableRegistration itemTable, SessionTableRegistration componentTable)
    {
        _itemTable = itemTable;
        _componentTable = componentTable;
    }

    /// <summary>Numbers the component types, once the registry froze: no type is registered after.</summary>
    public void NumberComponents()
    {
        var indices = new Dictionary<ItemComponentType, int>();
        for (int i = 0; i < _items.ComponentTypes.Count; i++)
        {
            indices.Add(_items.ComponentTypes[i], i);
        }

        _componentIndices = indices;
    }

    /// <summary>Gives the names of the component types in the order of their session indices.</summary>
    public IReadOnlyList<string> ComponentNames() => _items.ComponentTypes.Select(t => t.Name).ToArray();

    /// <summary>Sets the counter of identities, as the save of a world holds it.</summary>
    /// <remarks>The counter never goes down: a stack read before the section keeps it past its identity.</remarks>
    public void LoadIdentities(ulong next) => MovePast(Math.Max(1, next) - 1);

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
        IdentitiesChanged?.Invoke();
        StackComponents set = stack.Differences;
        return new ItemStack(_interner.Intern(set.Item, set.Changed.With(Identity, new UniqueItemId(identity)), set.RemovedSpan.ToArray(), set.UnknownSpan.ToArray(), set.Original), 1);
    }

    public ItemSize GetSize(in ItemStack stack) =>
        stack.Components.TryGet(Size, out ItemSize size) ? size : ItemSize.One;

    public ItemStackRecord ToRecord(in ItemStack stack)
    {
        StackComponents set = stack.Differences;
        if (set.Original is { } original)
        {
            return new ItemStackRecord(original) { Count = (uint)stack.Count };
        }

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
            return ReadUnknown(record);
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

    // The placeholder stands for an item that no module defines, and carries its record.
    private ItemStack ReadUnknown(ItemStackRecord record)
    {
        if (_unknownItems.AddOrUpdate(record.Item, 1, static (_, stacks) => stacks + 1) == 1)
        {
            _logger?.Warning($"A save holds '{record.Item}', which no module defines: placeholders stand for its stacks, and the save keeps them until its module is back.");
        }

        foreach (StackComponentRecord entry in record.Components)
        {
            if (entry.Name != Identity.Name || entry.Removed) continue;
            try
            {
                // The item keeps its identity: nobody else receives it meanwhile.
                MovePast(((UniqueItemId)Identity.ReadValue(entry.Value.Span, entry.Version)).Value);
            }
            catch (InvalidProtocolBufferException)
            {
                // The module of the item finds out once it is back.
            }
        }

        var original = new ItemStackRecord(record) { Count = 0 };
        return new ItemStack(_interner.Intern(_items.Placeholder, ItemComponents.Empty, [], [], original), (int)Math.Min(record.Count, int.MaxValue));
    }

    /// <summary>Tells how many stacks were read of each item that no module defines.</summary>
    public void SummarizeUnknown()
    {
        if (_unknownItems.IsEmpty) return;
        IEnumerable<string> items = _unknownItems.OrderBy(static i => i.Key, StringComparer.Ordinal).Select(static i => $"'{i.Key}' in {i.Value} stacks");
        _logger?.Info($"Unknown items read from saves: {string.Join(", ", items)}. A stack that loaded twice counts twice.");
    }

    public void Write(ref BitWriter writer, in ItemStack stack, NetworkConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (stack.IsEmpty)
        {
            writer.WriteVarUInt32(0);
            return;
        }

        Write(ref writer, stack, Table(_itemTable, connection), Table(_componentTable, connection));
    }

    /// <summary>Writes a stack for every client of this server, whose indices are those of the session.</summary>
    internal void WriteToClients(ref BitWriter writer, in ItemStack stack)
    {
        if (stack.IsEmpty)
        {
            writer.WriteVarUInt32(0);
            return;
        }

        Write(ref writer, stack, items: null, components: null);
    }

    /// <summary>Tells whether every difference of a stack has a protobuf message.</summary>
    internal static bool IsSerializable(in ItemStack stack)
    {
        foreach (ItemComponentType type in stack.Differences.Changed.Types)
        {
            if (!type.IsSerializable)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Gets the stack with the default components of its item.</summary>
    internal ItemStack WithoutDifferences(in ItemStack stack) => new(_interner.Default(stack.Item), stack.Count);

    // Without tables, the indices are those of this context, a server.
    private void Write(ref BitWriter writer, in ItemStack stack, SessionTable? items, SessionTable? components)
    {
        StackComponents set = stack.Differences;
        int item = items?.ToServer(set.Item.Index) ?? set.Item.Index;
        if (item < 0)
        {
            throw new InvalidOperationException($"The server has no item '{set.Item.ObjectId}'.");
        }

        writer.WriteVarUInt32((uint)item + 1);
        writer.WriteVarUInt32((uint)stack.Count);
        writer.WriteVarUInt32((uint)set.Changed.Count);
        foreach (ItemComponentType type in set.Changed.Types)
        {
            writer.WriteVarUInt32((uint)ServerIndex(components, type));
            ByteString value = type.WriteValue(set.Changed.GetValue(type)!);
            writer.WriteVarUInt32((uint)value.Length);
            writer.WriteBytes(value.Span);
        }

        writer.WriteVarUInt32((uint)set.RemovedSpan.Length);
        foreach (ItemComponentType type in set.RemovedSpan)
        {
            writer.WriteVarUInt32((uint)ServerIndex(components, type));
        }
    }

    public bool TryRead(ref BitReader reader, NetworkConnection connection, out ItemStack stack) =>
        TryRead(ref reader, connection, anyCount: false, out stack);

    /// <summary>Reads a stack; <paramref name="anyCount"/> accepts more items than the maximum, which a server keeps when it read them from a save.</summary>
    internal bool TryRead(ref BitReader reader, NetworkConnection connection, bool anyCount, out ItemStack stack)
    {
        ArgumentNullException.ThrowIfNull(connection);
        stack = ItemStack.Empty;
        uint itemCode = reader.ReadVarUInt32();
        if (reader.HasError)
        {
            return false;
        }

        if (itemCode == 0)
        {
            return true;
        }

        SessionTable? items = _itemTable?.GetTable(connection);
        SessionTable? components = _componentTable?.GetTable(connection);
        int index = items?.ToLocal((int)Math.Min(itemCode - 1, int.MaxValue)) ?? -1;
        uint count = reader.ReadVarUInt32();
        uint changedCount = reader.ReadVarUInt32();
        if (reader.HasError || components is null || index < 0 || count == 0 || count > int.MaxValue || changedCount > _componentIndices.Count)
        {
            return Fail(ref reader);
        }

        ItemType item = _items.GetByIndex(index);
        if (!anyCount && count > (uint)new ItemStack(_interner.Default(item), 1).MaxCount)
        {
            return Fail(ref reader);
        }

        ItemComponents changed = ItemComponents.Empty;
        for (uint i = 0; i < changedCount; i++)
        {
            ItemComponentType? type = LocalType(components, reader.ReadVarUInt32());
            uint length = reader.ReadVarUInt32();
            if (reader.HasError || type is null || !type.IsSerializable || length > MaxWireValueBytes || length * 8L > reader.RemainingBits)
            {
                return Fail(ref reader);
            }

            byte[] bytes = new byte[length];
            if (!reader.ReadBytes(bytes))
            {
                return Fail(ref reader);
            }

            object value;
            try
            {
                value = type.ReadValue(bytes, type.Version);
            }
            catch (InvalidProtocolBufferException)
            {
                return Fail(ref reader);
            }

            // A server gives identities: one that a client sends is a forgery.
            if (ReferenceEquals(type, Identity) && _network.Role == NetworkRole.Server)
            {
                return Fail(ref reader);
            }

            changed = changed.WithValue(type, value);
        }

        uint removedCount = reader.ReadVarUInt32();
        if (reader.HasError || removedCount > _componentIndices.Count)
        {
            return Fail(ref reader);
        }

        // The common case allocates nothing.
        if (changedCount == 0 && removedCount == 0)
        {
            stack = new ItemStack(_interner.Default(item), (int)count);
            return true;
        }

        var removed = new ItemComponentType[removedCount];
        for (uint i = 0; i < removedCount; i++)
        {
            ItemComponentType? type = LocalType(components, reader.ReadVarUInt32());
            if (reader.HasError || type is null || !item.Components.Contains(type))
            {
                return Fail(ref reader);
            }

            removed[i] = type;
        }

        stack = new ItemStack(_interner.Intern(item, changed, StackInterner.Sorted(removed), []), (int)count);
        return true;
    }

    /// <summary>Gets whether this context gives identities: a server, or a context that is not a client of one.</summary>
    private bool IsAuthority => _network.Role != NetworkRole.Client;

    private static bool Fail(ref BitReader reader)
    {
        reader.Fail();
        return false;
    }

    private static SessionTable Table(SessionTableRegistration? registration, NetworkConnection connection) =>
        registration?.GetTable(connection) ?? throw new InvalidOperationException($"The session tables of {connection} have not arrived.");

    private int ServerIndex(SessionTable? components, ItemComponentType type)
    {
        int index = _componentIndices.TryGetValue(type, out int local) ? components?.ToServer(local) ?? local : -1;
        return index >= 0 ? index : throw new InvalidOperationException($"The server has no item component '{type.Name}'.");
    }

    private ItemComponentType? LocalType(SessionTable components, uint serverIndex)
    {
        int local = components.ToLocal((int)Math.Min(serverIndex, int.MaxValue));
        return local >= 0 && local < _items.ComponentTypes.Count ? _items.ComponentTypes[local] : null;
    }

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
