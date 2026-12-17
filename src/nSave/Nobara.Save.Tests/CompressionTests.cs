// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;
using Nobara.Save.Tests.Support;

namespace Nobara.Save.Tests;

/// <summary>The zstd compression of the blobs.</summary>
public sealed class CompressionTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(19)]
    public void RoundTripsDataAtEveryLevel(int level)
    {
        var compression = new SaveCompression(level);
        byte[] data = Enumerable.Range(0, 100_000).Select(i => (byte)(i % 17 == 0 ? i : 3)).ToArray();
        var frame = new ArrayBufferWriter<byte>();
        var output = new ArrayBufferWriter<byte>();

        int length = compression.Compress(data, frame);

        Assert.Equal(frame.WrittenCount, length);
        Assert.True(length < data.Length / 4, $"{length} bytes");
        Assert.True(compression.TryDecompress(frame.WrittenSpan, output, data.Length, out int decompressed));
        Assert.Equal(data.Length, decompressed);
        Assert.Equal(data, output.WrittenSpan.ToArray());
    }

    [Fact]
    public void RoundTripsEmptyData()
    {
        var compression = new SaveCompression();
        var frame = new ArrayBufferWriter<byte>();
        var output = new ArrayBufferWriter<byte>();

        compression.Compress([], frame);

        Assert.True(compression.TryDecompress(frame.WrittenSpan, output, 0, out int length));
        Assert.Equal(0, length);
    }

    [Fact]
    public void RefusesMalformedFramesAndFramesThatAnnounceTooMuch()
    {
        var compression = new SaveCompression();
        var frame = new ArrayBufferWriter<byte>();
        compression.Compress(new byte[5000], frame);
        byte[] bytes = frame.WrittenSpan.ToArray();
        var output = new ArrayBufferWriter<byte>();

        Assert.False(compression.TryDecompress(bytes, output, 4999, out _));
        Assert.False(compression.TryDecompress(bytes.AsSpan(0, bytes.Length - 1), output, 5000, out _));
        Assert.False(compression.TryDecompress([1, 2, 3, 4, 5, 6, 7, 8], output, 5000, out _));
        Assert.False(compression.TryDecompress([], output, 5000, out _));
        Assert.False(compression.TryDecompress([.. bytes, 0x28, 0xB5, 0x2F, 0xFD, 0], output, 5000, out _));
        byte[] damaged = bytes.ToArray();
        damaged[^3] ^= 0x5A;
        Assert.False(compression.TryDecompress(damaged, output, 5000, out _));
        Assert.Equal(0, output.WrittenCount);
    }

    [Fact]
    public void RefusesLevelsOutOfBounds()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SaveCompression(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SaveCompression(20));
    }

    [Fact]
    public void CompressesAndDecompressesWithoutAllocatingOnceWarm()
    {
        var compression = new SaveCompression();
        byte[] data = Enumerable.Range(0, 20_000).Select(i => (byte)(i / 100)).ToArray();
        var frame = new ArrayBufferWriter<byte>(65536);
        var output = new ArrayBufferWriter<byte>(65536);

        AllocationRounds.AssertNone(() =>
        {
            frame.ResetWrittenCount();
            output.ResetWrittenCount();
            compression.Compress(data, frame);
            compression.TryDecompress(frame.WrittenSpan, output, data.Length, out _);
        });
    }
}
