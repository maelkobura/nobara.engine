// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Items;

namespace Nobara.Storage;

/// <summary>Tells whether a slot takes an item, by code: a rule that tags cannot express.</summary>
/// <param name="stack">One item of the stack to place, with its components.</param>
/// <returns><see langword="true"/> when the slot takes it.</returns>
/// <remarks>
/// It runs on the loop thread while a transaction is evaluated, possibly
/// several times for one stack. It gives the same answer on the client, which
/// predicts, and on the server, which decides: it reads the stack and nothing
/// that differs between them, and changes nothing. An exception it throws
/// cancels the transaction and reaches the code that ran it.
/// </remarks>
public delegate bool SlotPredicate(in ItemStack stack);

/// <summary>
/// The rules of a section, or of one slot of a list: which items it takes, how
/// many in one stack, and whether items go in and out. The default value of
/// each property is no rule.
/// </summary>
/// <remarks>
/// The rules of a slot come on top of those of its section: a stack passes the
/// filters of both, and the limits and directions that the slot sets replace
/// those of the section. The rules never change once created.
/// </remarks>
public sealed class SlotRules
{
    private readonly ItemTag[] _accept = [];
    private readonly ItemTag[] _refuse = [];
    private readonly int? _maxStack;

    /// <summary>Gets the absence of rules.</summary>
    public static SlotRules None { get; } = new();

    /// <summary>Gets the tags of the items to take: an item has one of them at least. Empty to take every item.</summary>
    public IReadOnlyList<ItemTag> Accept
    {
        get => _accept;
        init => _accept = [.. value];
    }

    /// <summary>Gets the tags of the items to refuse, even when <see cref="Accept"/> takes them.</summary>
    public IReadOnlyList<ItemTag> Refuse
    {
        get => _refuse;
        init => _refuse = [.. value];
    }

    /// <summary>Gets the filter written in code, or <see langword="null"/>.</summary>
    public SlotPredicate? Predicate { get; init; }

    /// <summary>
    /// Gets the largest number of items of one stack, at least 1, or
    /// <see langword="null"/> for the maximum of the item. A stack never goes
    /// above <see cref="ItemStack.MaxCount"/>, whatever the value.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is below 1.</exception>
    public int? MaxStack
    {
        get => _maxStack;
        init
        {
            if (value is { } max)
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(max, 1, nameof(MaxStack));
            }

            _maxStack = value;
        }
    }

    /// <summary>Gets whether items go in; <see langword="null"/> for yes, or for the rule of the section.</summary>
    public bool? CanInsert { get; init; }

    /// <summary>Gets whether items go out; <see langword="null"/> for yes, or for the rule of the section.</summary>
    public bool? CanExtract { get; init; }

    /// <summary>Tells whether the filters take an item: its tags, then the predicate.</summary>
    /// <param name="stack">One item of the stack.</param>
    internal bool Takes(in ItemStack stack)
    {
        ItemType item = stack.Item;
        foreach (ItemTag tag in _refuse)
        {
            if (tag.Contains(item))
            {
                return false;
            }
        }

        bool accepted = _accept.Length == 0;
        foreach (ItemTag tag in _accept)
        {
            if (tag.Contains(item))
            {
                accepted = true;
                break;
            }
        }

        return accepted && (Predicate is null || Predicate(stack));
    }
}

/// <summary>How a section places its stacks.</summary>
public enum SectionKind
{
    /// <summary>A number of slots, one stack in each.</summary>
    List,

    /// <summary>Columns and rows of cells: a stack covers the cells of its size.</summary>
    Grid,
}

/// <summary>The description of one section of an inventory: its name, its shape, and its rules. It never changes.</summary>
public sealed class SectionLayout
{
    private readonly SlotRules?[]? _slotRules;

    private SectionLayout(string name, SectionKind kind, int width, int height, SlotRules? rules, SlotRules?[]? slotRules, bool ownerOnly)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!LayoutCheck.IsSectionName(name))
        {
            throw new ArgumentException($"'{name}' is not the name of a section: lowercase letters, digits, and underscores, such as 'main'.", nameof(name));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        if ((long)width * height > InventoryLayout.MaxSlots)
        {
            throw new ArgumentOutOfRangeException(nameof(width), $"The section '{name}' has {(long)width * height} slots; an inventory has at most {InventoryLayout.MaxSlots}.");
        }

        Name = name;
        Kind = kind;
        Width = width;
        Height = height;
        Rules = rules ?? SlotRules.None;
        OwnerOnly = ownerOnly;
        _slotRules = slotRules;
    }

    /// <summary>Gets the name, unique in the inventory.</summary>
    public string Name { get; }

    /// <summary>Gets how the section places its stacks.</summary>
    public SectionKind Kind { get; }

    /// <summary>Gets the number of columns of a grid, or the number of slots of a list.</summary>
    public int Width { get; }

    /// <summary>Gets the number of rows of a grid; 1 for a list.</summary>
    public int Height { get; }

    /// <summary>Gets the number of slots of a list, or of cells of a grid.</summary>
    public int Size => Width * Height;

    /// <summary>Gets the rules of every slot.</summary>
    public SlotRules Rules { get; }

    /// <summary>
    /// Gets whether the server sends the content of the section only to the
    /// clients that own the inventory, not to those who view it, such as the
    /// hidden pocket of a bag that another player searches.
    /// </summary>
    public bool OwnerOnly { get; }

    /// <summary>Creates a list.</summary>
    /// <param name="name">The name: lowercase letters, digits, and underscores.</param>
    /// <param name="size">The number of slots, from 1 to <see cref="InventoryLayout.MaxSlots"/>.</param>
    /// <param name="rules">The rules of every slot, or <see langword="null"/> for none.</param>
    /// <param name="slotRules">The rules of single slots, by index, on top of <paramref name="rules"/>; or <see langword="null"/>.</param>
    /// <param name="ownerOnly">Whether only the clients that own the inventory receive its content.</param>
    /// <returns>The section.</returns>
    /// <exception cref="ArgumentException">The name is not valid.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The size, or the index of a slot, is out of range.</exception>
    public static SectionLayout List(string name, int size, SlotRules? rules = null, IReadOnlyDictionary<int, SlotRules>? slotRules = null, bool ownerOnly = false)
    {
        SlotRules?[]? slots = null;
        if (slotRules is { Count: > 0 })
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(size, InventoryLayout.MaxSlots);
            slots = new SlotRules?[Math.Max(size, 0)];
            foreach ((int index, SlotRules value) in slotRules)
            {
                if (index < 0 || index >= size)
                {
                    throw new ArgumentOutOfRangeException(nameof(slotRules), $"The section '{name}' has no slot {index}.");
                }

                slots[index] = value;
            }
        }

        return new SectionLayout(name, SectionKind.List, size, 1, rules, slots, ownerOnly);
    }

    /// <summary>Creates a spatial grid.</summary>
    /// <param name="name">The name: lowercase letters, digits, and underscores.</param>
    /// <param name="width">The number of columns, at least 1.</param>
    /// <param name="height">The number of rows, at least 1.</param>
    /// <param name="rules">The rules of the section, or <see langword="null"/> for none.</param>
    /// <param name="ownerOnly">Whether only the clients that own the inventory receive its content.</param>
    /// <returns>The section.</returns>
    /// <exception cref="ArgumentException">The name is not valid.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A side is below 1, or the grid has more than <see cref="InventoryLayout.MaxSlots"/> cells.</exception>
    public static SectionLayout Grid(string name, int width, int height, SlotRules? rules = null, bool ownerOnly = false) =>
        new(name, SectionKind.Grid, width, height, rules, slotRules: null, ownerOnly);

    /// <summary>Gets the rules that one slot adds to those of the section.</summary>
    /// <param name="slot">The slot, from 0 to <see cref="Size"/> minus 1.</param>
    /// <returns>The rules, <see cref="SlotRules.None"/> when the slot adds none.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The section has no such slot.</exception>
    public SlotRules RulesOf(int slot)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(slot, Size);
        return _slotRules?[slot] ?? SlotRules.None;
    }

    /// <summary>Returns the name and the shape.</summary>
    /// <returns>For example <c>main (list of 27)</c> or <c>bag (grid of 6 × 4)</c>.</returns>
    public override string ToString() => Kind == SectionKind.List ? $"{Name} (list of {Width})" : $"{Name} (grid of {Width} × {Height})";
}

/// <summary>
/// The description of an inventory: its named sections, in order. An
/// <c>Inventory</c> resource gives one, which
/// <see cref="IInventories.GetLayout"/> returns, and code creates others. It
/// never changes, and any number of inventories share it.
/// </summary>
public sealed class InventoryLayout
{
    /// <summary>The largest number of slots of one inventory, the cells of its grids included.</summary>
    public const int MaxSlots = 4096;

    private readonly SectionLayout[] _sections;

    /// <summary>Creates a layout from code.</summary>
    /// <param name="sections">The sections, at least one, each with its own name.</param>
    /// <exception cref="ArgumentException">There is no section, two have the same name, or together they have more than <see cref="MaxSlots"/> slots.</exception>
    public InventoryLayout(params IEnumerable<SectionLayout> sections)
        : this(objectId: null, sections)
    {
    }

    internal InventoryLayout(string? objectId, IEnumerable<SectionLayout> sections)
    {
        ArgumentNullException.ThrowIfNull(sections);
        _sections = [.. sections];
        ObjectId = objectId;
        if (_sections.Length == 0)
        {
            throw new ArgumentException("An inventory has at least one section.", nameof(sections));
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        long slots = 0;
        foreach (SectionLayout section in _sections)
        {
            slots += section.Size;
            if (!names.Add(section.Name))
            {
                throw new ArgumentException($"Two sections have the name '{section.Name}'.", nameof(sections));
            }
        }

        if (slots > MaxSlots)
        {
            throw new ArgumentException($"The sections have {slots} slots together; an inventory has at most {MaxSlots}.", nameof(sections));
        }
    }

    /// <summary>Gets the object identifier of the resource, such as <c>inventory:example.chest</c>; <see langword="null"/> for a layout created from code.</summary>
    public string? ObjectId { get; }

    /// <summary>Gets the sections, in order.</summary>
    public IReadOnlyList<SectionLayout> Sections => _sections;

    /// <summary>Returns the identifier, or the sections of a layout created from code.</summary>
    /// <returns>For example <c>inventory:example.chest</c>.</returns>
    public override string ToString() => ObjectId ?? string.Join(", ", (object[])_sections);
}
