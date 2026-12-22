// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Logging;
using Nobara.Items;
using Nobara.Storage.Records;

namespace Nobara.Storage;

/// <summary>
/// The inventory of an owner, as its owner holds it: the record that a save
/// gave, until something uses it, then the inventory. An inventory that
/// nobody uses costs no object, and is written again as it was read.
/// </summary>
/// <remarks>The loop thread changes it; a job may write its record while the loop thread waits.</remarks>
internal abstract class InventoryHolder(InventoryRecord? record)
{
    // What the save holds and the layout has no place for: kept, and tried again the next time.
    private readonly List<(string Section, PlacedStackRecord Stack)> _kept = [];
    private InventoryRecord? _record = record;

    /// <summary>Gets the inventory, once something used it.</summary>
    public Inventory? Inventory { get; private set; }

    /// <summary>Gets the owner.</summary>
    public abstract InventoryOwner Owner { get; }

    /// <summary>Gets the identifier of the layout that the save names; empty for none.</summary>
    public string RecordedLayout => _record?.Layout ?? string.Empty;

    /// <summary>Tells the save that the content changed.</summary>
    public abstract void MarkChanged();

    /// <summary>Forgets the record made of the inventory, which a transaction changed.</summary>
    public void OnApplied()
    {
        _record = null;
        MarkChanged();
    }

    /// <summary>Gets the inventory, made from the record the first time.</summary>
    public Inventory Open(Inventories inventories, InventoryLayout layout, Logger logger)
    {
        if (Inventory is not null)
        {
            return Inventory;
        }

        var inventory = new Inventory(inventories, inventories.TakeId(), layout) { Holder = this };
        foreach (InventorySectionRecord section in _record?.Sections ?? [])
        {
            inventory.TryGetSection(section.Name, out InventorySection? target);
            foreach (PlacedStackRecord placed in section.Stacks)
            {
                if (TryRead(inventories.Stacks, placed, logger) is not { } stack || target is null || !TryPlace(inventories.Stacks, target, placed, stack))
                {
                    _kept.Add((section.Name, placed));
                }
            }
        }

        if (_kept.Count > 0)
        {
            logger.Warning($"The layout '{layout}' has no place for {_kept.Count} stacks that the inventory of {Owner} holds: the save keeps them until it has.");
        }

        Inventory = inventory;
        return inventory;
    }

    /// <summary>Gets the content as a save holds it. The record never changes afterwards.</summary>
    public InventoryRecord ToRecord(ItemStacks stacks)
    {
        if (_record is not null)
        {
            return _record;
        }

        var record = new InventoryRecord { Layout = Inventory?.Layout.ObjectId ?? string.Empty };
        foreach (InventorySection section in Inventory?.Sections ?? [])
        {
            InventorySectionRecord? written = null;
            foreach (PlacedStack placed in section.Stacks)
            {
                written ??= SectionOf(record, section.Name);
                written.Stacks.Add(new PlacedStackRecord { Slot = (uint)placed.Slot, Rotated = placed.IsRotated, Stack = stacks.ToRecord(placed.Stack) });
            }
        }

        foreach ((string section, PlacedStackRecord placed) in _kept)
        {
            SectionOf(record, section).Stacks.Add(placed);
        }

        _record = record;
        return record;
    }

    /// <summary>Gets every stack, those without a place included.</summary>
    public List<ItemStack> ReadStacks(ItemStacks stacks, Logger logger)
    {
        var found = new List<ItemStack>();
        IEnumerable<PlacedStackRecord> records = _kept.Select(static k => k.Stack);
        if (Inventory is { } inventory)
        {
            foreach (InventorySection section in inventory.Sections)
            {
                foreach (PlacedStack placed in section.Stacks)
                {
                    found.Add(placed.Stack);
                }
            }
        }
        else if (_record is { } record)
        {
            records = record.Sections.SelectMany(static s => s.Stacks);
        }

        foreach (PlacedStackRecord placed in records)
        {
            if (TryRead(stacks, placed, logger) is { } stack)
            {
                found.Add(stack);
            }
        }

        return found;
    }

    /// <summary>Forgets the content and the inventory, which is closed.</summary>
    public void Empty()
    {
        Inventory = null;
        _record = null;
        _kept.Clear();
    }

    private static InventorySectionRecord SectionOf(InventoryRecord record, string name)
    {
        foreach (InventorySectionRecord section in record.Sections)
        {
            if (section.Name == name)
            {
                return section;
            }
        }

        var added = new InventorySectionRecord { Name = name };
        record.Sections.Add(added);
        return added;
    }

    private ItemStack? TryRead(ItemStacks stacks, PlacedStackRecord placed, Logger logger)
    {
        try
        {
            return stacks.FromRecord(placed.Stack ?? new ItemStackRecord());
        }
        catch (ItemStackFormatException exception)
        {
            logger.Warning($"A stack of the inventory of {Owner} cannot be read: {exception.Message}");
            return null;
        }
    }

    // Where it was, or else at the first free place of the section. The rules are not asked: the items were accepted once.
    private static bool TryPlace(ItemStacks stacks, InventorySection section, PlacedStackRecord placed, in ItemStack stack)
    {
        ItemSize size = section.Layout.Kind == SectionKind.Grid ? stacks.GetSize(stack) : ItemSize.One;
        bool rotated = placed.Rotated && size.Width != size.Height;
        if (placed.Slot < section.Size && TryPut(section, (int)placed.Slot, stack, size, rotated))
        {
            return true;
        }

        for (int slot = 0; slot < section.Size; slot++)
        {
            if (TryPut(section, slot, stack, size, rotated) || (size.Width != size.Height && TryPut(section, slot, stack, size, !rotated)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryPut(InventorySection section, int slot, in ItemStack stack, ItemSize size, bool rotated)
    {
        (int width, int height) = rotated ? (size.Height, size.Width) : (size.Width, size.Height);
        if (!section.IsInside(slot, width, height) || !section.IsFree(slot, width, height))
        {
            return false;
        }

        section.Put(slot, stack, width, height, rotated);
        return true;
    }
}

/// <summary>How the owners of one kind hold their inventories.</summary>
internal interface IInventoryOwnerKind
{
    /// <summary>Gets the layout that the definition of an owner names, or <see langword="null"/>.</summary>
    InventoryLayout? LayoutOf(in InventoryOwner owner);

    /// <summary>Finds what an owner holds, or <see langword="null"/>.</summary>
    InventoryHolder? Find(in InventoryOwner owner);

    /// <summary>Gives a holder to an owner that has none.</summary>
    /// <exception cref="InvalidOperationException">The owner is not in memory.</exception>
    InventoryHolder Attach(in InventoryOwner owner);

    /// <summary>Hears that something uses the inventory of a holder from now on.</summary>
    void OnOpened(InventoryHolder holder);

    /// <summary>Forgets every holder, as the session ends.</summary>
    void Clear();
}
