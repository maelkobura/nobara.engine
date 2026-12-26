// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Voxel;

namespace Nobara.Fluid.Tests;

/// <summary>The bytes of the updates of the fluid layer.</summary>
public sealed class FluidUpdateWireTests
{
    [Fact]
    public void AMalformedUpdateIsRefusedWhole()
    {
        // A list of one cell, at index 0, whose fluid is the first of the server.
        byte[] fluids = new byte[64];
        fluids[1] = 5;
        var writes = new DenseChannelWrite[Chunk.Volume];
        Assert.Equal(1, FluidUpdateWire.Read([0, 1, 0, 1, 0x41, 9], fluids, writes));
        Assert.Equal((0, 5, 9, true), (writes[0].LocalIndex, FluidCell.FromRaw(writes[0].Value).FluidIndex, FluidCell.FromRaw(writes[0].Value).Amount, FluidCell.FromRaw(writes[0].Value).IsSource));
        byte[][] contents =
        [
            [], [7], [0], [0, 0, 0], [0, 1, 0, 1, 1], [0, 1, 0, 0, 1, 5], [0, 1, 0, 1, 63, 5], [0, 1, 0, 1, 1, 0], [0, 1, 0, 1, 0, 5],
            [0, 1, 0, 0xFF, 0xFF, 0x7F, 1, 5], [0, 1, 0, 0x80, 0x80, 0x80, 1, 1, 5], [0, 1, 0, 1, 1, 5, 9], [0, 0xFF, 0xFF, 1, 1, 5], [0, 1, 0, 0x81], [1, 2, 3],
        ];
        foreach (byte[] content in contents) Assert.True(FluidUpdateWire.Read(content, fluids, writes) == -1, Convert.ToHexString(content));
        var random = new Random(8);
        byte[] noise = new byte[200];
        for (int i = 0; i < 20_000; i++)
        {
            random.NextBytes(noise);
            noise[0] = 0;
            noise[2] = 0;
            Assert.InRange(FluidUpdateWire.Read(noise.AsSpan(0, random.Next(noise.Length)), fluids, writes), -1, 255);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(700)]
    [InlineData(20_000)]
    [InlineData(Chunk.Volume)]
    public void AnUpdateReadsAsItWasWritten(int count)
    {
        var random = new Random(count);
        var cells = new FluidCell[Chunk.Volume];
        ulong[] mask = new ulong[Chunk.Volume / 64];
        int[] order = [.. Enumerable.Range(0, Chunk.Volume)];
        random.Shuffle(order);
        foreach (int index in order.AsSpan(0, count))
        {
            mask[index >> 6] |= 1UL << (index & 63);
            cells[index] = random.Next(4) == 0 ? FluidCell.Empty : FluidCell.FromRaw((uint)(random.Next(1, 4) | (random.Next(1, 256) << 6) | (random.Next(4) << 14)));
        }

        byte[] fluids = [.. Enumerable.Range(0, 64).Select(i => (byte)i)];
        byte[] content = new byte[FluidUpdateWire.WholeSize];
        var writes = new DenseChannelWrite[Chunk.Volume];
        var read = new Dictionary<int, uint>();
        int next = 0;
        for (int size; (size = next == Chunk.Volume ? 0 : FluidUpdateWire.WriteList(cells, mask, ref next, content)) != 0;)
        {
            Assert.InRange(size, 1, FluidUpdateWire.MaxListSize);
            int written = FluidUpdateWire.Read(content.AsSpan(0, size), fluids, writes);
            Assert.True(written > 0);
            foreach (DenseChannelWrite write in writes.AsSpan(0, written)) read.Add(write.LocalIndex, write.Value);
        }

        Assert.Equal(count, read.Count);
        foreach (int index in order.AsSpan(0, count)) Assert.Equal(cells[index].Raw, read[index]);

        FluidUpdateWire.WriteWhole(cells, content);
        Assert.Equal(Chunk.Volume, FluidUpdateWire.Read(content, fluids, writes));
        for (int i = 0; i < Chunk.Volume; i++) Assert.Equal((i, cells[i].Raw), (writes[i].LocalIndex, writes[i].Value));
    }
}
