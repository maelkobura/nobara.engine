// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using Nobara.Core;

namespace Nobara.Network;

/// <summary>
/// The messages queued on one channel of one connection during a frame,
/// grouped into packets of at most a target size.
/// </summary>
/// <remarks>
/// A packet is a sequence of records: the type of the message on 4 bytes,
/// little endian, its length in bytes as a variable-length integer, then its
/// bytes. The buffers grow and never shrink, so a steady flow allocates
/// nothing.
/// </remarks>
internal sealed class Outbox
{
    private byte[] _data = new byte[NetworkChannels.TargetPacketSize];
    private int[] _packetEnds = new int[4];
    private int _length;
    private int _packetStart;
    private int _packetCount;

    /// <summary>Gets whether nothing is queued.</summary>
    public bool IsEmpty
    {
        [HotPath]
        get => _length == 0;
    }

    /// <summary>Gets the number of packets queued.</summary>
    public int PacketCount
    {
        [HotPath]
        get => _packetCount + (_length > _packetStart ? 1 : 0);
    }

    /// <summary>Appends a message, in a new packet when the current one would grow past the limit.</summary>
    /// <param name="type">The wire identifier of the message type.</param>
    /// <param name="payload">The bytes of the message.</param>
    /// <param name="packetLimit">The largest packet; a record larger than it goes alone.</param>
    [HotPath]
    public void Append(uint type, ReadOnlySpan<byte> payload, int packetLimit)
    {
        int size = RecordSize(payload.Length);
        if (_length > _packetStart && _length - _packetStart + size > packetLimit)
        {
            ClosePacket();
        }

        EnsureCapacity(_length + size);
        Span<byte> record = _data.AsSpan(_length, size);
        BinaryPrimitives.WriteUInt32LittleEndian(record, type);
        int offset = 4 + WriteVarUInt(record[4..], (uint)payload.Length);
        payload.CopyTo(record[offset..]);
        _length += size;
    }

    /// <summary>Gets a queued packet.</summary>
    /// <param name="index">The packet, from 0 to <see cref="PacketCount"/> excluded.</param>
    /// <returns>Its bytes, valid until the next change.</returns>
    [HotPath]
    public ReadOnlySpan<byte> GetPacket(int index)
    {
        int start = index == 0 ? 0 : _packetEnds[index - 1];
        int end = index < _packetCount ? _packetEnds[index] : _length;
        return _data.AsSpan(start, end - start);
    }

    /// <summary>Forgets everything queued.</summary>
    [HotPath]
    public void Clear()
    {
        _length = 0;
        _packetStart = 0;
        _packetCount = 0;
    }

    /// <summary>Gets the size of the record of a message.</summary>
    /// <param name="payloadLength">The length of the message.</param>
    /// <returns>The size in bytes, header included.</returns>
    [HotPath]
    public static int RecordSize(int payloadLength) => 4 + VarUIntSize((uint)payloadLength) + payloadLength;

    [HotPath]
    private static int VarUIntSize(uint value)
    {
        int size = 1;
        while (value >= 0x80)
        {
            value >>= 7;
            size++;
        }

        return size;
    }

    [HotPath]
    private static int WriteVarUInt(Span<byte> destination, uint value)
    {
        int index = 0;
        while (value >= 0x80)
        {
            destination[index++] = (byte)(value | 0x80);
            value >>= 7;
        }

        destination[index++] = (byte)value;
        return index;
    }

    [HotPath]
    private void ClosePacket()
    {
        if (_packetCount == _packetEnds.Length)
        {
            Array.Resize(ref _packetEnds, _packetEnds.Length * 2);
        }

        _packetEnds[_packetCount++] = _length;
        _packetStart = _length;
    }

    [HotPath]
    private void EnsureCapacity(int capacity)
    {
        if (capacity > _data.Length)
        {
            Array.Resize(ref _data, Math.Max(capacity, _data.Length * 2));
        }
    }
}

/// <summary>Reads the records of a received packet.</summary>
[HotPath]
internal ref struct PacketReader
{
    private readonly ReadOnlySpan<byte> _packet;
    private int _position;

    public PacketReader(ReadOnlySpan<byte> packet)
    {
        _packet = packet;
        _position = 0;
    }

    /// <summary>Gets whether every record was read.</summary>
    public readonly bool AtEnd => _position >= _packet.Length;

    /// <summary>Reads the next record.</summary>
    /// <param name="type">The wire identifier of the message type.</param>
    /// <param name="payload">The bytes of the message.</param>
    /// <returns><see langword="false"/> when the header is truncated or announces more bytes than the packet holds; the rest of the packet cannot be read then.</returns>
    [HotPath]
    public bool TryRead(out uint type, out ReadOnlySpan<byte> payload)
    {
        payload = default;
        type = 0;
        ReadOnlySpan<byte> rest = _packet[_position..];
        if (rest.Length < 5)
        {
            return false;
        }

        type = BinaryPrimitives.ReadUInt32LittleEndian(rest);
        uint length = 0;
        int index = 4;
        for (int shift = 0; ; shift += 7)
        {
            if (index >= rest.Length || shift > 21)
            {
                return false;
            }

            byte b = rest[index++];
            length |= (uint)(b & 0x7F) << shift;
            if (b < 0x80)
            {
                break;
            }
        }

        if (length > (uint)(rest.Length - index))
        {
            return false;
        }

        payload = rest.Slice(index, (int)length);
        _position += index + (int)length;
        return true;
    }
}
