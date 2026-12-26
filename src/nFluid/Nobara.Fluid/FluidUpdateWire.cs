// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.Numerics;
using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.Fluid;

/// <summary>
/// The bytes of an update of the fluid of a chunk. The first byte tells the
/// form: some cells, or all of them.
/// </summary>
/// <remarks>
/// Some cells: their number, a little-endian 16-bit integer; the distance of
/// each one from the cell before it, a variable-length integer; the head of
/// each; the amount of each. All of them: the 32,768 heads, then the 32,768
/// amounts, by local index. A head is a byte: the index of the fluid on the
/// server in the low 6 bits, then the marks of a source and of a reservoir. An
/// empty cell is two zeros. Heads and amounts are apart since heads repeat, and
/// so compress to almost nothing.
/// </remarks>
internal static class FluidUpdateWire
{
    /// <summary>The most cells of a list; a chunk with more takes several.</summary>
    public const int MaxListed = Chunk.Volume / 2;

    /// <summary>The longest list: each cell takes three bytes, and one more when it is 128 cells or more after the last one.</summary>
    public const int MaxListSize = 3 + (3 * MaxListed) + (Chunk.Volume / 128) + 2;

    /// <summary>The length of an update with every cell.</summary>
    public const int WholeSize = 1 + (2 * Chunk.Volume);

    private const byte List = 0;
    private const byte Whole = 1;
    private const int TypeMask = (1 << FluidCell.TypeBits) - 1;

    /// <summary>Writes the marked cells, up to <see cref="MaxListed"/>.</summary>
    /// <param name="cells">The 32,768 cells of the chunk, of which only the marked ones are read.</param>
    /// <param name="mask">A bit per cell.</param>
    /// <param name="next">The first cell to look at; receives where the next list starts, or 32,768 after the last one.</param>
    /// <param name="destination">At least <see cref="MaxListSize"/> bytes.</param>
    /// <returns>The length, or 0 when no cell is left.</returns>
    [HotPath]
    public static int WriteList(ReadOnlySpan<FluidCell> cells, ReadOnlySpan<ulong> mask, ref int next, Span<byte> destination)
    {
        Span<ushort> listed = stackalloc ushort[MaxListed];
        int count = 0;
        int length = 3;
        int previous = -1;
        int word = next >> 6;
        ulong bits = word < mask.Length ? mask[word] & (ulong.MaxValue << (next & 63)) : 0;
        while (count < MaxListed)
        {
            while (bits == 0 && ++word < mask.Length) bits = mask[word];
            if (bits == 0) break;
            int index = (word << 6) + BitOperations.TrailingZeroCount(bits);
            bits &= bits - 1;
            uint gap = (uint)(index - previous);
            for (; gap >= 0x80; gap >>= 7) destination[length++] = (byte)(gap | 0x80);
            destination[length++] = (byte)gap;
            previous = index;
            listed[count++] = (ushort)index;
        }

        next = bits == 0 && word >= mask.Length ? Chunk.Volume : previous + 1;
        if (count == 0) return 0;
        destination[0] = List;
        BinaryPrimitives.WriteUInt16LittleEndian(destination[1..], (ushort)count);
        Span<byte> heads = destination.Slice(length, count);
        Span<byte> amounts = destination.Slice(length + count, count);
        for (int i = 0; i < count; i++) Write(cells[listed[i]], out heads[i], out amounts[i]);
        return length + (2 * count);
    }

    /// <summary>Writes every cell.</summary>
    /// <param name="cells">The 32,768 cells.</param>
    /// <param name="destination">At least <see cref="WholeSize"/> bytes.</param>
    [HotPath]
    public static void WriteWhole(ReadOnlySpan<FluidCell> cells, Span<byte> destination)
    {
        destination[0] = Whole;
        Span<byte> heads = destination.Slice(1, Chunk.Volume);
        Span<byte> amounts = destination.Slice(1 + Chunk.Volume, Chunk.Volume);
        for (int i = 0; i < cells.Length; i++) Write(cells[i], out heads[i], out amounts[i]);
    }

    /// <summary>Reads an update, whose every byte is checked.</summary>
    /// <param name="content">The bytes, which come from the network.</param>
    /// <param name="fluids">The index on this side of each fluid of the server; 0 for one that it did not name.</param>
    /// <param name="writes">Receives the cells, at least 32,768.</param>
    /// <returns>The number of cells, or -1 when the bytes are malformed.</returns>
    [HotPath]
    public static int Read(ReadOnlySpan<byte> content, ReadOnlySpan<byte> fluids, Span<DenseChannelWrite> writes)
    {
        if (content.IsEmpty) return -1;
        if (content[0] == Whole)
        {
            if (content.Length != WholeSize) return -1;
            for (int i = 0; i < Chunk.Volume; i++)
            {
                if (!TryRead(content[1 + i], content[1 + Chunk.Volume + i], fluids, out uint value)) return -1;
                writes[i] = new DenseChannelWrite(i, value);
            }

            return Chunk.Volume;
        }

        if (content[0] != List || content.Length < 3) return -1;
        int count = BinaryPrimitives.ReadUInt16LittleEndian(content[1..]);
        if (count is 0 or > MaxListed) return -1;
        int position = 3;
        int index = -1;
        for (int i = 0; i < count; i++)
        {
            int gap = 0;
            for (int shift = 0; ; shift += 7)
            {
                if (shift > 14 || position == content.Length) return -1;
                byte part = content[position++];
                gap |= (part & 0x7F) << shift;
                if (part < 0x80) break;
            }

            index += gap;
            if (gap == 0 || index >= Chunk.Volume) return -1;
            writes[i] = new DenseChannelWrite(index, 0);
        }

        if (content.Length != position + (2 * count)) return -1;
        for (int i = 0; i < count; i++)
        {
            if (!TryRead(content[position + i], content[position + count + i], fluids, out uint value)) return -1;
            writes[i] = new DenseChannelWrite(writes[i].LocalIndex, value);
        }

        return count;
    }

    [HotPath]
    private static void Write(FluidCell cell, out byte head, out byte amount)
    {
        amount = (byte)cell.Amount;
        head = (byte)(cell.FluidIndex | (cell.IsSource ? 0x40 : 0) | (cell.IsReservoir ? 0x80 : 0));
    }

    [HotPath]
    private static bool TryRead(byte head, byte amount, ReadOnlySpan<byte> fluids, out uint value)
    {
        value = 0;
        if (head == 0 || amount == 0) return head == amount;
        uint fluid = fluids[head & TypeMask];
        value = fluid | ((uint)amount << FluidCell.TypeBits) | ((uint)(head >> FluidCell.TypeBits) << (FluidCell.TypeBits + 8));
        return fluid != 0;
    }
}
