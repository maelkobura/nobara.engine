// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Nobara.Core;

namespace Nobara.Network;

/// <summary>Reads and writes the inputs of one type, kept as raw bytes so that the queues are not generic.</summary>
internal abstract class InputCodec
{
    /// <summary>Gets the size of an input in memory.</summary>
    public abstract int Size
    {
        [HotPath]
        get;
    }

    /// <summary>Gets the largest number of bits of an input on the wire.</summary>
    public abstract int MaxBits { get; }

    /// <summary>Reads an input from the wire into its bytes.</summary>
    /// <returns><see langword="false"/> when the bits are not an input.</returns>
    [HotPath]
    public abstract bool Read(ref BitReader reader, Span<byte> input);

    /// <summary>Writes the bytes of an input to the wire.</summary>
    [HotPath]
    public abstract void Write(ref BitWriter writer, ReadOnlySpan<byte> input);
}

/// <summary>The codec of the inputs of type <typeparamref name="TInput"/>.</summary>
internal sealed class InputCodec<TInput> : InputCodec
    where TInput : unmanaged, INetSerializable<TInput>
{
    public override int Size => Unsafe.SizeOf<TInput>();

    public override int MaxBits => TInput.MaxBitCount;

    public override bool Read(ref BitReader reader, Span<byte> input)
    {
        if (!TInput.Read(ref reader, out TInput value))
        {
            return false;
        }

        MemoryMarshal.Write(input, in value);
        return true;
    }

    public override void Write(ref BitWriter writer, ReadOnlySpan<byte> input)
    {
        TInput value = MemoryMarshal.Read<TInput>(input);
        TInput.Write(ref writer, value);
    }
}

/// <summary>
/// The inputs a server keeps for one client: a ring of the next ticks, and
/// the last input received, repeated when one is missing.
/// </summary>
internal sealed class ServerInputQueue
{
    private readonly byte[] _slots;
    private readonly ulong[] _ticks;
    private readonly byte[] _current;
    private readonly int _size;

    public ServerInputQueue(int capacity, int size)
    {
        Capacity = capacity;
        _size = size;
        _slots = new byte[capacity * size];
        _ticks = new ulong[capacity];
        _current = new byte[size];
    }

    /// <summary>Gets how many ticks ahead of the server the queue holds.</summary>
    public int Capacity { get; }

    /// <summary>Gets whether the client sent at least one input that reached its tick.</summary>
    public bool HasCurrent { get; private set; }

    /// <summary>Gets the input of the tick that runs, or the last one received.</summary>
    public ReadOnlySpan<byte> Current
    {
        [HotPath]
        get => _current;
    }

    /// <summary>Gets the last tick the server ran for this client.</summary>
    public ulong ConsumedTick { get; private set; }

    /// <summary>Gets the newest tick of an input received.</summary>
    public ulong NewestTick { get; private set; }

    public long Received { get; private set; }

    public long Repeated { get; private set; }

    public long Late { get; set; }

    public long Rejected { get; set; }

    /// <summary>Gets or sets the smallest margin of the packets received since the last feedback, or <see cref="int.MaxValue"/>.</summary>
    public int Margin { get; set; } = int.MaxValue;

    /// <summary>Gets or sets the tokens of the rate of packets, refilled at each tick of the server.</summary>
    public double Tokens { get; set; } = -1;

    /// <summary>Gets the number of inputs waiting for their tick.</summary>
    public int Queued
    {
        get
        {
            int count = 0;
            for (ulong tick = ConsumedTick + 1; tick <= ConsumedTick + (ulong)Capacity; tick++)
            {
                if (_ticks[(int)(tick % (ulong)Capacity)] == tick)
                {
                    count++;
                }
            }

            return count;
        }
    }

    /// <summary>Gets the slot of a tick to fill, or an empty span when the tick is there already.</summary>
    [HotPath]
    public Span<byte> Reserve(ulong tick)
    {
        int index = (int)(tick % (ulong)Capacity);
        if (_ticks[index] == tick)
        {
            return default;
        }

        return _slots.AsSpan(index * _size, _size);
    }

    /// <summary>Marks the slot of a tick filled by <see cref="Reserve"/>.</summary>
    [HotPath]
    public void Commit(ulong tick)
    {
        _ticks[(int)(tick % (ulong)Capacity)] = tick;
        Received++;
        if (tick > NewestTick)
        {
            NewestTick = tick;
        }
    }

    /// <summary>Moves to a tick of the server: its input becomes the current one, or the last one is repeated.</summary>
    [HotPath]
    public void Consume(ulong tick)
    {
        ConsumedTick = tick;
        int index = (int)(tick % (ulong)Capacity);
        if (_ticks[index] == tick)
        {
            _slots.AsSpan(index * _size, _size).CopyTo(_current);
            HasCurrent = true;
        }
        else if (HasCurrent)
        {
            Repeated++;
        }
    }

    /// <summary>
    /// Gets the newest tick up to which the server holds every input: the
    /// client need not send them again.
    /// </summary>
    [HotPath]
    public ulong Acknowledged()
    {
        ulong tick = ConsumedTick;
        while (tick < ConsumedTick + (ulong)Capacity && _ticks[(int)((tick + 1) % (ulong)Capacity)] == tick + 1)
        {
            tick++;
        }

        return tick;
    }
}

/// <summary>The inputs a client submitted, kept until the server acknowledges them.</summary>
internal sealed class ClientInputStream
{
    /// <summary>The ticks the client keeps: more than the largest redundancy.</summary>
    public const int Capacity = 64;

    private readonly byte[] _slots;
    private readonly ulong[] _ticks = new ulong[Capacity];
    private readonly int _size;

    public ClientInputStream(int size)
    {
        _size = size;
        _slots = new byte[Capacity * size];
    }

    /// <summary>Gets the newest tick submitted, or 0.</summary>
    public ulong Newest { get; private set; }

    /// <summary>Gets the newest tick sent, or 0.</summary>
    public ulong Sent { get; set; }

    /// <summary>Gets or sets the newest tick the server holds with every one before it.</summary>
    public ulong Acknowledged { get; set; }

    /// <summary>Gets the slot of a tick to write.</summary>
    [HotPath]
    public Span<byte> Write(ulong tick)
    {
        int index = (int)(tick % Capacity);
        _ticks[index] = tick;
        if (tick > Newest || tick + Capacity <= Newest)
        {
            // A later tick, or a jump of the clock back to numbers far behind.
            Newest = tick;
        }

        return _slots.AsSpan(index * _size, _size);
    }

    /// <summary>Gets the input of a tick, or of the closest tick before it still kept.</summary>
    /// <returns><see langword="false"/> when no tick at or before it is kept.</returns>
    [HotPath]
    public bool TryRead(ulong tick, out ReadOnlySpan<byte> input)
    {
        for (int back = 0; back < Capacity && back <= (long)tick; back++)
        {
            ulong at = tick - (ulong)back;
            int index = (int)(at % Capacity);
            if (_ticks[index] == at && at != 0)
            {
                input = _slots.AsSpan(index * _size, _size);
                return true;
            }
        }

        input = default;
        return false;
    }

    /// <summary>Gets the input of exactly a tick, while it is among the last <see cref="Capacity"/> ticks up to <see cref="Newest"/>.</summary>
    /// <returns><see langword="false"/> when that tick was never written, or is too old to be kept.</returns>
    [HotPath]
    public bool TryReadExact(ulong tick, out ReadOnlySpan<byte> input)
    {
        int index = (int)(tick % Capacity);
        if (tick != 0 && tick <= Newest && tick + Capacity > Newest && _ticks[index] == tick)
        {
            input = _slots.AsSpan(index * _size, _size);
            return true;
        }

        input = default;
        return false;
    }

    /// <summary>Forgets every input, when the connection ends.</summary>
    public void Clear()
    {
        Array.Clear(_ticks);
        Newest = 0;
        Sent = 0;
        Acknowledged = 0;
    }
}
