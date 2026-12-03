// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Network.Tests;

/// <summary>The pool of network buffers: sizes, reuse, ownership checks, and renting without allocation.</summary>
public sealed class BufferPoolTests
{
    [Theory]
    [InlineData(0, 256)]
    [InlineData(1, 256)]
    [InlineData(256, 256)]
    [InlineData(257, 512)]
    [InlineData(1000, 1024)]
    [InlineData(1024, 1024)]
    [InlineData(70_000, 131_072)]
    [InlineData(1 << 20, 1 << 20)]
    public void Rents_a_buffer_rounded_up_to_a_power_of_two(int minimumCapacity, int capacity)
    {
        var pool = new NetworkBufferPool();
        NetworkBuffer buffer = pool.Rent(minimumCapacity);

        Assert.Equal(capacity, buffer.Capacity);
        Assert.Equal(capacity, buffer.Span.Length);
        Assert.Equal(capacity, buffer.Memory.Length);
        Assert.Equal(0, buffer.Length);
        Assert.True(buffer.WrittenSpan.IsEmpty);
    }

    [Fact]
    public void Rents_with_a_length_of_zero_after_a_return()
    {
        var pool = new NetworkBufferPool();
        NetworkBuffer buffer = pool.Rent(100);
        buffer.Length = 100;
        pool.Return(buffer);

        NetworkBuffer again = pool.Rent(100);
        Assert.Same(buffer, again);
        Assert.Equal(0, again.Length);
    }

    [Fact]
    public void Reuses_a_returned_buffer_of_the_same_size()
    {
        var pool = new NetworkBufferPool();
        NetworkBuffer small = pool.Rent(300);
        NetworkBuffer large = pool.Rent(5000);
        small.Dispose();
        pool.Return(large);

        Assert.Same(large, pool.Rent(4097));
        Assert.Same(small, pool.Rent(512));
        Assert.NotSame(small, pool.Rent(512));
    }

    [Fact]
    public void Refuses_a_buffer_returned_twice()
    {
        var pool = new NetworkBufferPool();
        NetworkBuffer buffer = pool.Rent(10);
        pool.Return(buffer);

        Assert.Throws<InvalidOperationException>(() => pool.Return(buffer));
        Assert.Throws<InvalidOperationException>(buffer.Dispose);

        NetworkBuffer disposed = pool.Rent(10);
        disposed.Dispose();
        Assert.Throws<InvalidOperationException>(disposed.Dispose);
    }

    [Fact]
    public void Refuses_a_buffer_from_another_pool()
    {
        var pool = new NetworkBufferPool();
        var other = new NetworkBufferPool();
        NetworkBuffer buffer = other.Rent(10);

        Assert.Throws<ArgumentException>(() => pool.Return(buffer));
        Assert.Throws<ArgumentNullException>(() => pool.Return(null!));

        // The refused return leaves the buffer rented from its own pool.
        other.Return(buffer);
    }

    [Fact]
    public void Keeps_at_most_its_retained_count_of_free_buffers_per_size()
    {
        var pool = new NetworkBufferPool(maxBufferSize: 4096, maxRetainedPerSize: 2);
        NetworkBuffer first = pool.Rent(256);
        NetworkBuffer second = pool.Rent(256);
        NetworkBuffer third = pool.Rent(256);
        NetworkBuffer otherSize = pool.Rent(1024);
        pool.Return(first);
        pool.Return(second);
        pool.Return(third);
        pool.Return(otherSize);

        NetworkBuffer[] rented = [pool.Rent(256), pool.Rent(256), pool.Rent(256)];
        Assert.Contains(first, rented);
        Assert.Contains(second, rented);
        Assert.DoesNotContain(third, rented);
        Assert.Same(otherSize, pool.Rent(1024));
        Assert.Equal(2, pool.MaxRetainedPerSize);
    }

    [Theory]
    [InlineData(256, 256)]
    [InlineData(300, 512)]
    [InlineData(1 << 30, 1 << 30)]
    public void Rounds_its_largest_size_up_to_a_power_of_two(int maxBufferSize, int expected)
    {
        Assert.Equal(expected, new NetworkBufferPool(maxBufferSize).MaxBufferSize);
    }

    [Fact]
    public void Refuses_a_capacity_out_of_its_bounds()
    {
        var pool = new NetworkBufferPool(maxBufferSize: 1000);

        Assert.Equal(1024, pool.Rent(1024).Capacity);
        Assert.Throws<ArgumentOutOfRangeException>(() => pool.Rent(1025));
        Assert.Throws<ArgumentOutOfRangeException>(() => pool.Rent(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => pool.Rent(int.MinValue));
        Assert.Throws<ArgumentOutOfRangeException>(() => pool.Rent(int.MaxValue));
    }

    [Theory]
    [InlineData(255, 64)]
    [InlineData(0, 64)]
    [InlineData(-1, 64)]
    [InlineData((1 << 30) + 1, 64)]
    [InlineData(int.MaxValue, 64)]
    [InlineData(1024, 0)]
    [InlineData(1024, -5)]
    public void Refuses_construction_arguments_out_of_range(int maxBufferSize, int maxRetainedPerSize)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new NetworkBufferPool(maxBufferSize, maxRetainedPerSize));
    }

    [Fact]
    public void Refuses_a_length_out_of_the_capacity()
    {
        NetworkBuffer buffer = new NetworkBufferPool().Rent(256);

        buffer.Length = 256;
        Assert.Equal(256, buffer.WrittenSpan.Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => buffer.Length = 257);
        Assert.Throws<ArgumentOutOfRangeException>(() => buffer.Length = -1);
        Assert.Equal(256, buffer.Length);
    }

    [Fact]
    public void Writes_and_reads_through_a_rented_buffer()
    {
        var pool = new NetworkBufferPool();
        using NetworkBuffer buffer = pool.Rent(64);
        buffer.Span.Fill(0xCC);

        BitWriter writer = buffer.CreateWriter();
        writer.WriteVarInt32(-12345);
        writer.WriteBool(true);
        Assert.False(writer.HasError);
        buffer.Length = writer.BytesWritten;

        BitReader reader = buffer.CreateReader();
        Assert.Equal(-12345, reader.ReadVarInt32());
        Assert.True(reader.ReadBool());
        Assert.False(reader.HasError);
        Assert.Equal(buffer.Length * 8, reader.BitPosition + reader.RemainingBits);
    }

    [Fact]
    public void Rents_and_returns_without_allocation_once_warm()
    {
        var pool = new NetworkBufferPool();
        int checksum = 0;

        void Work()
        {
            for (int i = 0; i < 100; i++)
            {
                NetworkBuffer small = pool.Rent(200);
                NetworkBuffer large = pool.Rent(9000);
                BitWriter writer = small.CreateWriter();
                writer.WriteUInt32((uint)i);
                small.Length = writer.BytesWritten;
                BitReader reader = small.CreateReader();
                checksum += (int)reader.ReadUInt32();
                pool.Return(large);
                small.Dispose();
            }
        }

        BitStreamTests.AssertNoAllocation(Work);
        Assert.True(checksum > 0);
    }
}
