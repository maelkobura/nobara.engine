// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;
using Nobara.Core;

namespace Nobara.Network.MemoryTransport;

/// <summary>
/// One direction of a link: the writer is the loop thread of one context,
/// the reader the loop thread of the other. Packets wait in order, each in a
/// buffer rented from the shared array pool, which the reader returns once it
/// handed the packet over.
/// </summary>
/// <remarks>
/// A short lock guards the queue: each call holds it for a copy at most. Once
/// the queue has grown to the traffic, writing and reading allocate nothing.
/// </remarks>
internal sealed class MemoryPipe
{
    private readonly Lock _gate = new();
    private readonly Queue<Packet> _packets = new();
    private bool _closed;
    private long _lastDeliveryTime;

    /// <summary>Queues a copy of a packet.</summary>
    /// <param name="channel">The channel of the packet.</param>
    /// <param name="payload">The packet.</param>
    /// <param name="deliveryTime">When the reader may take it, in <see cref="System.Diagnostics.Stopwatch"/> ticks.</param>
    /// <returns><see langword="false"/> when the pipe is closed; nothing is queued then.</returns>
    [HotPath]
    public bool Write(NetworkChannel channel, ReadOnlySpan<byte> payload, long deliveryTime)
    {
        lock (_gate)
        {
            if (_closed)
            {
                return false;
            }

            byte[] buffer = ArrayPool<byte>.Shared.Rent(Math.Max(payload.Length, 1));
            payload.CopyTo(buffer);

            // A packet never overtakes the one before it, whatever the latency of each.
            _lastDeliveryTime = Math.Max(_lastDeliveryTime, deliveryTime);
            _packets.Enqueue(new Packet(buffer, payload.Length, channel, _lastDeliveryTime));
            return true;
        }
    }

    /// <summary>Ends the stream after the packets already queued: the reader learns it once it took them.</summary>
    /// <param name="deliveryTime">When the reader may learn it, at the earliest.</param>
    [HotPath]
    public void Close(long deliveryTime)
    {
        lock (_gate)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            _lastDeliveryTime = Math.Max(_lastDeliveryTime, deliveryTime);
            _packets.Enqueue(new Packet(null, 0, default, _lastDeliveryTime));
        }
    }

    /// <summary>The reader leaves: the writer cannot write any more, and the buffers of the packets that wait go back to the pool.</summary>
    [HotPath]
    public void Abandon()
    {
        lock (_gate)
        {
            _closed = true;
            while (_packets.TryDequeue(out Packet packet))
            {
                if (packet.Buffer is { } buffer)
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }
        }
    }

    /// <summary>Takes the next packet, if it is due.</summary>
    /// <param name="now">The time, in <see cref="System.Diagnostics.Stopwatch"/> ticks.</param>
    /// <param name="packet">The packet; return its buffer with <see cref="Recycle"/>. A packet without buffer is the end of the stream.</param>
    /// <returns><see langword="false"/> when nothing is due.</returns>
    [HotPath]
    public bool TryRead(long now, out Packet packet)
    {
        lock (_gate)
        {
            if (_packets.TryPeek(out packet) && packet.DeliveryTime <= now)
            {
                _packets.Dequeue();
                return true;
            }

            packet = default;
            return false;
        }
    }

    /// <summary>Returns the buffer of a packet taken by <see cref="TryRead"/> to the pool.</summary>
    /// <param name="buffer">The buffer.</param>
    [HotPath]
    public static void Recycle(byte[] buffer) => ArrayPool<byte>.Shared.Return(buffer);

    /// <summary>A packet that waits in a pipe.</summary>
    /// <param name="Buffer">The rented buffer that holds it, or <see langword="null"/> for the end of the stream.</param>
    /// <param name="Length">Its length.</param>
    /// <param name="Channel">Its channel.</param>
    /// <param name="DeliveryTime">When the reader may take it.</param>
    [HotPath]
    internal readonly record struct Packet(byte[]? Buffer, int Length, NetworkChannel Channel, long DeliveryTime);
}
