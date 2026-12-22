// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;

namespace Nobara.Storage;

/// <summary>
/// An inventory: named sections that hold stacks of items. It is an object
/// outside the entity worlds; an entity or a block that has one holds a
/// reference to it. Create it with <see cref="IInventories"/>, and change it
/// with an <see cref="InventoryTransaction"/>.
/// </summary>
/// <remarks>Use it on the loop thread of its context.</remarks>
public sealed class Inventory
{
    private readonly InventorySection[] _sections;

    internal Inventory(Inventories owner, ulong id, InventoryLayout layout)
    {
        Owner = owner;
        Id = id;
        Layout = layout;
        _sections = new InventorySection[layout.Sections.Count];
        for (int i = 0; i < _sections.Length; i++)
        {
            _sections[i] = new InventorySection(this, layout.Sections[i], i);
        }
    }

    /// <summary>
    /// Gets the identifier, which the server gives: unique among the
    /// inventories of its context, from 1. It lasts as long as the object, and
    /// is not an identifier for a save.
    /// </summary>
    public ulong Id { get; }

    /// <summary>Gets the number of transactions that changed the inventory.</summary>
    /// <remarks>
    /// On a client, an inventory that it received counts the transactions of
    /// the server, then those that the client predicts on top of them.
    /// </remarks>
    public ulong Version { get; internal set; }

    /// <summary>Gets the layout the inventory was created from.</summary>
    public InventoryLayout Layout { get; }

    /// <summary>Gets the sections, in the order of the layout.</summary>
    public IReadOnlyList<InventorySection> Sections => _sections;

    /// <summary>Gets whether a client received the inventory from its server: a transaction on it is a request, which the client predicts.</summary>
    public bool IsReceived { get; internal init; }

    /// <summary>
    /// Gets whether the inventory is over: on a client, the server closed it,
    /// or the connection did; on a server, what it belongs to left memory or
    /// was destroyed (<see cref="IInventoryOwners"/>). It keeps the content it
    /// had, and takes no more transactions.
    /// </summary>
    public bool IsClosed { get; internal set; }

    /// <summary>Gets or sets, on a server, the connections that receive the inventory; <see langword="null"/> before the first one.</summary>
    internal InventoryViews? Views { get; set; }

    /// <summary>Gets or sets, on a client, the version that the server last sent.</summary>
    internal ulong ReceivedVersion { get; set; }

    /// <summary>Gets or sets what holds the inventory for its owner; <see langword="null"/> for one that a module created.</summary>
    internal InventoryHolder? Holder { get; set; }

    /// <summary>Gets the service that created the inventory.</summary>
    internal Inventories Owner { get; }

    /// <summary>Gets the acceptance rules; the array is replaced, never changed.</summary>
    internal InventoryRegistration[] Rules { get; private set; } = [];

    /// <summary>Gets the subscribers to this inventory; the array is replaced, never changed.</summary>
    internal InventoryRegistration[] Subscribers { get; private set; } = [];

    /// <summary>Gets a section by its name.</summary>
    /// <param name="section">The name.</param>
    /// <returns>The section.</returns>
    /// <exception cref="KeyNotFoundException">The inventory has no such section.</exception>
    public InventorySection this[string section] =>
        TryGetSection(section, out InventorySection? found) ? found : throw new KeyNotFoundException($"The inventory '{Layout}' has no section '{section}'.");

    /// <summary>Finds a section by its name.</summary>
    /// <param name="name">The name.</param>
    /// <param name="section">The section, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the inventory has it.</returns>
    public bool TryGetSection(string name, [NotNullWhen(true)] out InventorySection? section)
    {
        ArgumentNullException.ThrowIfNull(name);
        foreach (InventorySection candidate in _sections)
        {
            if (candidate.Name == name)
            {
                section = candidate;
                return true;
            }
        }

        section = null;
        return false;
    }

    /// <summary>
    /// Adds an acceptance rule: code that sees what each transaction makes of
    /// the inventory, before it is applied, and may refuse it, such as a limit
    /// of weight.
    /// </summary>
    /// <param name="name">The name that <see cref="TransactionResult.Rule"/> gives when the rule refuses, such as <c>example.arms.weight</c>.</param>
    /// <param name="rule">The rule.</param>
    /// <returns>The registration; dispose it to remove the rule.</returns>
    /// <exception cref="ArgumentException">The name is empty.</exception>
    public InventoryRegistration AddRule(string name, InventoryRule rule)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(rule);
        var registration = new InventoryRegistration(name, rule, r => Rules = [.. Rules.Where(other => other != r)]);
        Rules = [.. Rules, registration];
        return registration;
    }

    /// <summary>Calls a handler after each transaction that changes this inventory.</summary>
    /// <param name="module">The module that subscribes: an exception of the handler follows its error policy, and the handler is not called while the module is disabled.</param>
    /// <param name="handler">The handler.</param>
    /// <returns>The registration; dispose it to unsubscribe.</returns>
    public InventoryRegistration Subscribe(Core.ModuleContext module, InventoryHandler handler)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(handler);
        var registration = new InventoryRegistration(module, handler, r => Subscribers = [.. Subscribers.Where(other => other != r)]);
        Subscribers = [.. Subscribers, registration];
        return registration;
    }

    /// <summary>Returns the layout, the identifier, and the version.</summary>
    /// <returns>For example <c>inventory:example.chest #4 (version 12)</c>.</returns>
    public override string ToString() => $"{Layout} #{Id} (version {Version})";

    /// <summary>Counts a transaction that changed the inventory.</summary>
    internal void Advance()
    {
        Version++;
        Holder?.OnApplied();
    }

    /// <summary>Ends the inventory: no transaction, no rule, and no subscriber any more.</summary>
    internal void Close()
    {
        IsClosed = true;
        foreach (InventoryRegistration registration in (InventoryRegistration[])[.. Rules, .. Subscribers])
        {
            registration.Dispose();
        }
    }
}

/// <summary>One section of an <see cref="Inventory"/>, and the stacks it holds.</summary>
/// <remarks>
/// <para>
/// A slot is a number from 0 to <see cref="Size"/> minus 1. In a grid, it is
/// a cell, counted row by row: <c>row × Width + column</c>. A stack in a grid
/// is placed at its top-left cell and found from any cell that it covers.
/// </para>
/// <para>Reading a section allocates nothing.</para>
/// </remarks>
public sealed class InventorySection
{
    // By slot; in a grid, a stack is at its top-left cell only.
    private readonly ItemStack[] _stacks;

    // For a grid, the stack that covers each cell: its top-left cell and
    // whether it is rotated, as ((cell << 1) | rotated) + 1; 0 when free.
    private readonly int[]? _cells;

    internal InventorySection(Inventory inventory, SectionLayout layout, int index)
    {
        Inventory = inventory;
        Layout = layout;
        Index = index;
        _stacks = new ItemStack[layout.Size];
        _cells = layout.Kind == SectionKind.Grid ? new int[layout.Size] : null;
    }

    /// <summary>Gets the inventory.</summary>
    public Inventory Inventory { get; }

    /// <summary>Gets the shape and the rules.</summary>
    public SectionLayout Layout { get; }

    /// <summary>
    /// Gets whether the server keeps the content of the section from this
    /// client, which does not own the inventory
    /// (<see cref="SectionLayout.OwnerOnly"/>): it reads as empty, and takes
    /// part in no transaction.
    /// </summary>
    public bool IsHidden { get; internal set; }

    /// <summary>Gets the position of the section in <see cref="Inventory.Sections"/>.</summary>
    public int Index { get; }

    /// <summary>Gets the name.</summary>
    public string Name => Layout.Name;

    /// <summary>Gets the number of slots of a list, or of cells of a grid.</summary>
    public int Size => _stacks.Length;

    /// <summary>Gets the stacks of the section, each once, in the order of their slots.</summary>
    public PlacedStacks Stacks => new(this);

    /// <summary>Gets the stack in a slot; in a grid, the stack that covers the cell.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The stack, or the empty stack.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The section has no such slot.</exception>
    public ItemStack this[int slot] => TryGetStack(slot, out PlacedStack placed) ? placed.Stack : ItemStack.Empty;

    /// <summary>Gets a slot, to name it in a transaction.</summary>
    /// <param name="index">The index of the slot.</param>
    /// <returns>The slot.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The section has no such slot.</exception>
    public InventorySlot Slot(int index)
    {
        CheckSlot(index);
        return new InventorySlot(this, index);
    }

    /// <summary>Gets the slot of a cell of a grid.</summary>
    /// <param name="column">The column, from 0 at the left.</param>
    /// <param name="row">The row, from 0 at the top.</param>
    /// <returns>The slot.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The section has no such cell.</exception>
    public InventorySlot Cell(int column, int row)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(column);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(column, Layout.Width);
        ArgumentOutOfRangeException.ThrowIfNegative(row);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(row, Layout.Height);
        return new InventorySlot(this, (row * Layout.Width) + column);
    }

    /// <summary>Finds the stack in a slot, and where it is placed.</summary>
    /// <param name="slot">The slot; in a grid, any cell that the stack covers.</param>
    /// <param name="placed">The stack.</param>
    /// <returns><see langword="true"/> when the slot is not free.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The section has no such slot.</exception>
    public bool TryGetStack(int slot, out PlacedStack placed)
    {
        CheckSlot(slot);
        int origin = OriginOf(slot, out bool rotated);
        if (origin < 0)
        {
            placed = default;
            return false;
        }

        (int width, int height) = Footprint(origin);
        placed = new PlacedStack(origin, _stacks[origin], rotated, width, height);
        return true;
    }

    /// <summary>Returns the name and the shape.</summary>
    /// <returns>For example <c>main (list of 27)</c>.</returns>
    public override string ToString() => Layout.ToString();

    /// <summary>Gets the slot where the stack of a slot is placed, or -1 when the slot is free.</summary>
    internal int OriginOf(int slot, out bool rotated)
    {
        if (_cells is null)
        {
            rotated = false;
            return _stacks[slot].IsEmpty ? -1 : slot;
        }

        int cell = _cells[slot];
        rotated = cell != 0 && ((cell - 1) & 1) != 0;
        return cell == 0 ? -1 : (cell - 1) >> 1;
    }

    /// <summary>Gets the stack placed at a slot, without looking at the cells it covers.</summary>
    internal ItemStack At(int origin) => _stacks[origin];

    /// <summary>
    /// Gets the cells that a placed stack covers. They are read from the grid:
    /// a reload may have changed the size of the item since it was placed.
    /// </summary>
    internal (int Width, int Height) Footprint(int origin)
    {
        if (_cells is null)
        {
            return (1, 1);
        }

        int cell = _cells[origin];
        int columns = Layout.Width - (origin % Layout.Width);
        int width = 1;
        while (width < columns && _cells[origin + width] == cell)
        {
            width++;
        }

        int height = 1;
        for (int below = origin + Layout.Width; below < _cells.Length && _cells[below] == cell; below += Layout.Width)
        {
            height++;
        }

        return (width, height);
    }

    /// <summary>Tells whether cells are inside the section.</summary>
    internal bool IsInside(int origin, int width, int height) =>
        width <= Layout.Width - (origin % Layout.Width) && height <= Layout.Height - (origin / Layout.Width);

    /// <summary>Tells whether cells inside the section are free.</summary>
    internal bool IsFree(int origin, int width, int height)
    {
        if (_cells is null)
        {
            return _stacks[origin].IsEmpty;
        }

        for (int row = 0; row < height; row++)
        {
            if (_cells.AsSpan(origin + (row * Layout.Width), width).ContainsAnyExcept(0))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Puts a stack on free cells.</summary>
    internal void Put(int origin, in ItemStack stack, int width, int height, bool rotated)
    {
        _stacks[origin] = stack;
        Cover(origin, width, height, ((origin << 1) | (rotated ? 1 : 0)) + 1);
    }

    /// <summary>Removes a placed stack.</summary>
    internal void Take(int origin)
    {
        (int width, int height) = Footprint(origin);
        _stacks[origin] = ItemStack.Empty;
        Cover(origin, width, height, 0);
    }

    /// <summary>Changes the number of items of a placed stack.</summary>
    internal void SetCount(int origin, int count) => _stacks[origin] = new ItemStack(_stacks[origin].Differences, count);

    private void Cover(int origin, int width, int height, int value)
    {
        if (_cells is null)
        {
            return;
        }

        for (int row = 0; row < height; row++)
        {
            _cells.AsSpan(origin + (row * Layout.Width), width).Fill(value);
        }
    }

    private void CheckSlot(int slot)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(slot, Size);
    }
}

/// <summary>One slot of a section, or one cell of a grid. Get it with <see cref="InventorySection.Slot"/> or <see cref="InventorySection.Cell"/>.</summary>
public readonly record struct InventorySlot
{
    internal InventorySlot(InventorySection section, int index)
    {
        Section = section;
        Index = index;
    }

    /// <summary>Gets the section.</summary>
    public InventorySection Section { get; }

    /// <summary>Gets the index in the section.</summary>
    public int Index { get; }

    /// <summary>Gets the stack in the slot, or that covers the cell; or the empty stack.</summary>
    public ItemStack Stack => Section[Index];

    /// <summary>Returns the section and the index.</summary>
    /// <returns>For example <c>main[3]</c>.</returns>
    public override string ToString() => $"{Section?.Name}[{Index}]";
}

/// <summary>A stack in a section, and the cells it covers.</summary>
/// <param name="Slot">The slot, the top-left cell in a grid.</param>
/// <param name="Stack">The stack.</param>
/// <param name="IsRotated">Whether the stack is turned by 90° in its grid: its width and its height are swapped.</param>
/// <param name="Width">The columns covered, after rotation; 1 in a list.</param>
/// <param name="Height">The rows covered, after rotation; 1 in a list.</param>
public readonly record struct PlacedStack(int Slot, ItemStack Stack, bool IsRotated, int Width, int Height);

/// <summary>The stacks of a section, each once, for <c>foreach</c>. Do not apply a transaction to the section while going through them.</summary>
public readonly struct PlacedStacks
{
    private readonly InventorySection _section;

    internal PlacedStacks(InventorySection section) => _section = section;

    /// <summary>Starts at the first stack.</summary>
    /// <returns>The enumerator.</returns>
    public Enumerator GetEnumerator() => new(_section);

    /// <summary>Goes through the stacks of a section without allocating.</summary>
    public struct Enumerator
    {
        private readonly InventorySection _section;
        private int _slot;

        internal Enumerator(InventorySection section)
        {
            _section = section;
            _slot = -1;
        }

        /// <summary>Gets the current stack.</summary>
        public readonly PlacedStack Current => _section.TryGetStack(_slot, out PlacedStack placed) ? placed : default;

        /// <summary>Goes to the next stack.</summary>
        /// <returns><see langword="false"/> after the last one.</returns>
        public bool MoveNext()
        {
            while (++_slot < _section.Size)
            {
                if (!_section.At(_slot).IsEmpty)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
