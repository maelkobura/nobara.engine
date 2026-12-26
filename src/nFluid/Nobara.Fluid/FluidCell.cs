// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Fluid;

/// <summary>
/// What a cell holds: one fluid, an amount out of <see cref="Full"/>, and two
/// marks. It belongs to one context, since it holds the index of its fluid.
/// </summary>
/// <remarks>
/// It takes 16 bits, as the fluid layer stores it: 6 for the fluid, 8 for the
/// amount, one for the source, one for the reservoir.
/// </remarks>
public readonly struct FluidCell : IEquatable<FluidCell>
{
    /// <summary>The amount of a cell of air that is full.</summary>
    public const int Full = 255;

    internal const int TypeBits = 6;
    private const int TypeMask = (1 << TypeBits) - 1;
    private const int SourceBit = 1 << 14;
    private const int ReservoirBit = 1 << 15;

    private readonly ushort _value;

    /// <summary>Creates the content of a cell.</summary>
    /// <param name="fluid">The fluid.</param>
    /// <param name="amount">The amount, from 1 to <see cref="Full"/>.</param>
    /// <param name="isSource">Whether the cell is a source, for a fluid whose mode is <see cref="FluidMode.Levels"/>.</param>
    /// <param name="isReservoir">Whether the cell is part of a reservoir.</param>
    /// <exception cref="ArgumentOutOfRangeException">The amount is out of range.</exception>
    /// <exception cref="ArgumentException">A fluid whose mode is <see cref="FluidMode.Volume"/> has no source.</exception>
    [HotPath]
    public FluidCell(Fluid fluid, int amount, bool isSource = false, bool isReservoir = false)
    {
        ArgumentNullException.ThrowIfNull(fluid);
        if (amount is < 1 or > Full) throw new ArgumentOutOfRangeException(nameof(amount), "The amount of a cell is from 1 to 255.");
        if (isSource && fluid.Mode != FluidMode.Levels) throw new ArgumentException("Only a fluid whose mode is Levels has sources.", nameof(isSource));
        _value = (ushort)(fluid.Index | (amount << TypeBits) | (isSource ? SourceBit : 0) | (isReservoir ? ReservoirBit : 0));
    }

    [HotPath]
    private FluidCell(ushort value) => _value = value;

    /// <summary>Gets a cell without fluid.</summary>
    public static FluidCell Empty { [HotPath] get => default; }

    /// <summary>Gets whether the cell holds no fluid.</summary>
    public bool IsEmpty { [HotPath] get => _value == 0; }

    /// <summary>Gets the index of the fluid (<see cref="Fluid.Index"/>), or 0 when the cell is empty.</summary>
    public int FluidIndex { [HotPath] get => _value & TypeMask; }

    /// <summary>Gets the amount, from 0 to <see cref="Full"/>.</summary>
    public int Amount { [HotPath] get => (_value >> TypeBits) & Full; }

    /// <summary>Gets whether the cell is a source: the fluid runs from it, and it does not empty.</summary>
    public bool IsSource { [HotPath] get => (_value & SourceBit) != 0; }

    /// <summary>Gets whether the cell is part of a reservoir, such as an ocean: what is drained from it comes back.</summary>
    public bool IsReservoir { [HotPath] get => (_value & ReservoirBit) != 0; }

    /// <summary>Gets the value of the cell in the channel of the fluid layer.</summary>
    internal uint Raw { [HotPath] get => _value; }

    /// <summary>Compares two cells.</summary>
    /// <param name="left">A cell.</param>
    /// <param name="right">Another cell.</param>
    /// <returns><see langword="true"/> when they hold the same thing.</returns>
    [HotPath]
    public static bool operator ==(FluidCell left, FluidCell right) => left._value == right._value;

    /// <summary>Compares two cells.</summary>
    /// <param name="left">A cell.</param>
    /// <param name="right">Another cell.</param>
    /// <returns><see langword="true"/> when they do not hold the same thing.</returns>
    [HotPath]
    public static bool operator !=(FluidCell left, FluidCell right) => left._value != right._value;

    /// <summary>Tells whether the cell holds a fluid.</summary>
    /// <param name="fluid">The fluid.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    [HotPath]
    public bool Holds(Fluid fluid)
    {
        ArgumentNullException.ThrowIfNull(fluid);
        return FluidIndex == fluid.Index;
    }

    /// <summary>Gives the same cell with another amount.</summary>
    /// <param name="amount">The amount, from 0, which empties the cell, to <see cref="Full"/>.</param>
    /// <returns>The cell; an empty cell stays empty.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The amount is out of range.</exception>
    [HotPath]
    public FluidCell WithAmount(int amount)
    {
        if (amount is < 0 or > Full) throw new ArgumentOutOfRangeException(nameof(amount), "The amount of a cell is from 0 to 255.");
        return amount == 0 || IsEmpty ? default : new FluidCell((ushort)((_value & ~(Full << TypeBits)) | (amount << TypeBits)));
    }

    /// <summary>Gives the same cell without the mark of a source.</summary>
    /// <returns>The cell.</returns>
    [HotPath]
    public FluidCell WithoutSource() => new((ushort)(_value & ~SourceBit));

    /// <summary>Gives the same cell with or without the mark of a reservoir.</summary>
    /// <param name="isReservoir">Whether it is part of a reservoir.</param>
    /// <returns>The cell; an empty cell stays empty.</returns>
    [HotPath]
    public FluidCell WithReservoir(bool isReservoir) => IsEmpty ? default : new FluidCell((ushort)(isReservoir ? _value | ReservoirBit : _value & ~ReservoirBit));

    /// <inheritdoc/>
    [HotPath]
    public bool Equals(FluidCell other) => _value == other._value;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is FluidCell other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => _value;

    /// <summary>Returns the content of the cell, for a log.</summary>
    /// <returns>For example <c>3: 255/255 source</c>.</returns>
    public override string ToString() => IsEmpty ? "empty" : $"{FluidIndex}: {Amount}/{Full}{(IsSource ? " source" : string.Empty)}{(IsReservoir ? " reservoir" : string.Empty)}";

    /// <summary>
    /// Reads a value of the channel of the fluid layer (<see cref="IFluidLayer.Channel"/>), for a module that copies the channel itself.
    /// A value without a fluid or without an amount, which only a faulty server sends, is an empty cell.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The cell.</returns>
    [HotPath]
    public static FluidCell FromRaw(uint value) => (value & TypeMask) == 0 || (value & (Full << TypeBits)) == 0 ? default : new FluidCell((ushort)value);
}
