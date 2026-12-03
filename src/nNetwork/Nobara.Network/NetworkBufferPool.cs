// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Network;

/// <summary>
/// A pool of byte buffers for the network, by sizes that are powers of two,
/// so that writing and sending allocate nothing once the pool is warm.
/// </summary>
/// <remarks>
/// <para>
/// A buffer belongs to whoever rented it until it is returned, with
/// <see cref="NetworkBuffer.Dispose"/> or <see cref="Return"/>, or handed to
/// an API that documents that it takes it over. A returned buffer is not
/// used again by its former owner.
/// </para>
/// <para>
/// The pool is safe to use from any thread. A rent allocates only when no
/// buffer of its size is free; a return keeps at most
/// <see cref="MaxRetainedPerSize"/> buffers of each size and lets the others
/// go. Each context creates its own pool: nothing is shared between
/// contexts.
/// </para>
/// </remarks>
public sealed class NetworkBufferPool
{
    /// <summary>The size of the smallest buffer, in bytes.</summary>
    public const int MinBufferSize = 256;

    private readonly Bucket[] _buckets;

    /// <summary>Initializes a pool.</summary>
    /// <param name="maxBufferSize">The largest size that can be rented, in bytes; rounded up to a power of two, from <see cref="MinBufferSize"/> to 2^30.</param>
    /// <param name="maxRetainedPerSize">The largest number of free buffers kept for each size; at least 1.</param>
    /// <exception cref="ArgumentOutOfRangeException">An argument is out of range.</exception>
    public NetworkBufferPool(int maxBufferSize = 1 << 20, int maxRetainedPerSize = 64)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBufferSize, MinBufferSize);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxBufferSize, 1 << 30);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRetainedPerSize, 1);
        MaxBufferSize = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)maxBufferSize);
        MaxRetainedPerSize = maxRetainedPerSize;
        _buckets = new Bucket[BucketIndex(MaxBufferSize) + 1];
        for (int i = 0; i < _buckets.Length; i++)
        {
            int size = MinBufferSize << i;
            _buckets[i] = new Bucket(size, maxRetainedPerSize, () => new NetworkBuffer(this, new byte[size]));
        }
    }

    /// <summary>Gets the largest size that can be rented, in bytes.</summary>
    public int MaxBufferSize { get; }

    /// <summary>Gets the largest number of free buffers kept for each size.</summary>
    public int MaxRetainedPerSize { get; }

    /// <summary>Rents a buffer of at least a size, with a <see cref="NetworkBuffer.Length"/> of zero.</summary>
    /// <param name="minimumCapacity">The smallest capacity, in bytes, from 0 to <see cref="MaxBufferSize"/>.</param>
    /// <returns>The buffer; its content is what its last owner left.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="minimumCapacity"/> is out of range.</exception>
    [HotPath]
    public NetworkBuffer Rent(int minimumCapacity)
    {
        if ((uint)minimumCapacity > (uint)MaxBufferSize)
        {
            ThrowCapacity(minimumCapacity);
        }

        Bucket bucket = _buckets[BucketIndex(minimumCapacity)];
        NetworkBuffer buffer = bucket.Take();
        buffer.Rented = true;
        buffer.Length = 0;
        return buffer;
    }

    /// <summary>Gives a buffer back to the pool.</summary>
    /// <param name="buffer">A buffer rented from this pool.</param>
    /// <exception cref="ArgumentException"><paramref name="buffer"/> comes from another pool.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="buffer"/> was already returned.</exception>
    [HotPath]
    public void Return(NetworkBuffer buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (!ReferenceEquals(buffer.Pool, this))
        {
            ThrowForeign();
        }

        if (!buffer.Rented)
        {
            ThrowReturned();
        }

        buffer.Rented = false;
        buffer.Length = 0;
        _buckets[BucketIndex(buffer.Capacity)].Give(buffer);
    }

    [HotPath]
    private static int BucketIndex(int capacity)
    {
        uint size = System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Max(capacity, MinBufferSize));
        return System.Numerics.BitOperations.Log2(size) - System.Numerics.BitOperations.Log2(MinBufferSize);
    }

    [HotPath]
    private static void ThrowCapacity(int capacity) => throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "The capacity is negative or larger than the largest buffer of the pool.");

    [HotPath]
    private static void ThrowForeign() => throw new ArgumentException("The buffer comes from another pool.", "buffer");

    [HotPath]
    private static void ThrowReturned() => throw new InvalidOperationException("The buffer was already returned to its pool.");

    // A bucket creates a buffer through a delegate when it has none free: the
    // slow path of a rent, while the pool is cold.
    private sealed class Bucket(int size, int capacity, Func<NetworkBuffer> create)
    {
        private readonly Lock _lock = new();
        private readonly NetworkBuffer[] _free = new NetworkBuffer[capacity];
        private int _count;

        public int Size { get; } = size;

        [HotPath]
        public NetworkBuffer Take()
        {
            lock (_lock)
            {
                if (_count > 0)
                {
                    NetworkBuffer buffer = _free[--_count];
                    _free[_count] = null!;
                    return buffer;
                }
            }

            return create();
        }

        [HotPath]
        public void Give(NetworkBuffer buffer)
        {
            lock (_lock)
            {
                if (_count < _free.Length)
                {
                    _free[_count++] = buffer;
                }
            }
        }
    }
}

/// <summary>
/// A byte buffer rented from a <see cref="NetworkBufferPool"/>: its bytes and
/// the number of them in use.
/// </summary>
/// <remarks>
/// The buffer is not safe to use from several threads at once. Disposing it
/// returns it to its pool; it is then not used again.
/// </remarks>
public sealed class NetworkBuffer : IDisposable
{
    private readonly byte[] _data;
    private int _length;

    internal NetworkBuffer(NetworkBufferPool pool, byte[] data)
    {
        Pool = pool;
        _data = data;
    }

    /// <summary>Gets the number of bytes the buffer holds, a power of two.</summary>
    [HotPath]
    public int Capacity => _data.Length;

    /// <summary>Gets or sets the number of bytes in use, from the start of the buffer.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or larger than <see cref="Capacity"/>.</exception>
    [HotPath]
    public int Length
    {
        get => _length;
        set
        {
            if ((uint)value > (uint)_data.Length)
            {
                ThrowLength(value);
            }

            _length = value;
        }
    }

    /// <summary>Gets all the bytes of the buffer, to write into.</summary>
    [HotPath]
    public Span<byte> Span => _data;

    /// <summary>Gets the bytes in use.</summary>
    [HotPath]
    public ReadOnlySpan<byte> WrittenSpan => _data.AsSpan(0, _length);

    /// <summary>Gets all the bytes of the buffer as memory, for APIs that keep it beyond a call.</summary>
    public Memory<byte> Memory => _data;

    internal NetworkBufferPool Pool { get; }

    internal bool Rented { get; set; }

    /// <summary>Gets a writer at the start of the buffer.</summary>
    /// <returns>The writer; once done, set <see cref="Length"/> to its <see cref="BitWriter.BytesWritten"/>.</returns>
    [HotPath]
    public BitWriter CreateWriter() => new(_data);

    /// <summary>Gets a reader of the bytes in use.</summary>
    /// <returns>The reader.</returns>
    [HotPath]
    public BitReader CreateReader() => new(_data.AsSpan(0, _length));

    /// <summary>Returns the buffer to its pool.</summary>
    /// <exception cref="InvalidOperationException">The buffer was already returned.</exception>
    [HotPath]
    public void Dispose() => Pool.Return(this);

    [HotPath]
    private static void ThrowLength(int length) => throw new ArgumentOutOfRangeException(nameof(Length), length, "The length is negative or larger than the capacity.");
}
