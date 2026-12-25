// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text;
using Nobara.Core;

namespace Nobara.Voxel.Tests;

/// <summary>Channels whose values hold indices, which a chunk names when it is written.</summary>
public sealed class ChannelIdentityTests : IDisposable
{
    private readonly List<VoxelHarness> _harnesses = [];

    private IChunkSerialization _serialization = null!;

    public void Dispose()
    {
        foreach (VoxelHarness harness in _harnesses) harness.Dispose();
    }

    [Fact]
    public void AChunkReadWhereTheIndicesDifferNamesTheSameThings()
    {
        DenseChannelDefinition first = Channel("lava", "oil", "water");
        DenseChannelDefinition second = Channel("acid", "water", "lava");
        byte[] bytes;
        using (Engine engine = Start(first))
        {
            using var chunk = new Chunk(new ChunkCoordinate(0, 0, 0));
            chunk.SetChannel(first, 3, Value(3, 200));
            chunk.SetChannel(first, 4, Value(1, 90));
            chunk.SetChannel(first, 5, Value(0, 8));
            chunk.SetChannel(first, 32_767, Value(3, 1));
            bytes = Write(chunk);
            Assert.DoesNotContain("oil", Encoding.UTF8.GetString(bytes));
        }

        using Engine other = Start(second);
        using Chunk read = Read(bytes);

        Assert.Equal(Value(2, 200), read.GetChannel(second, 3));
        Assert.Equal(Value(3, 90), read.GetChannel(second, 4));
        Assert.Equal(Value(0, 8), read.GetChannel(second, 5));
        Assert.Equal(Value(2, 1), read.GetChannel(second, 32_767));
        Assert.Equal(0u, read.GetChannel(second, 6));
    }

    [Fact]
    public void AChannelOfAnAbsentModuleKeepsItsNames()
    {
        DenseChannelDefinition channel = Channel("lava", "oil", "water");
        byte[] bytes;
        using (Engine engine = Start(channel))
        {
            using var chunk = new Chunk(new ChunkCoordinate(0, 0, 0));
            chunk.SetChannel(channel, 3, Value(3, 200));
            chunk.SetChannel(channel, 4, Value(1, 90));
            bytes = Write(chunk);
        }

        using Engine other = Start(null);
        Assert.False(_serialization.TryRead(bytes, new ChunkContent(), default, out _));
        using Chunk kept = Read(bytes);

        Assert.Equal(bytes, Write(kept));
    }

    [Fact]
    public void AMalformedTableOfNamesIsRefused()
    {
        DenseChannelDefinition channel = Channel("lava", "oil", "water");
        using Engine engine = Start(channel);
        using var chunk = new Chunk(new ChunkCoordinate(0, 0, 0));
        chunk.SetChannel(channel, 0, Value(2, 200));
        byte[] bytes = Write(chunk);
        int name = bytes.AsSpan().IndexOf("oil"u8);

        // The first value uses a position beyond the table.
        byte[] beyond = [.. bytes];
        beyond[name + 3] |= 7;
        AssertRefused(beyond, "beyond");

        // The module does not hold the name.
        byte[] unknown = [.. bytes];
        "sap"u8.CopyTo(unknown.AsSpan(name));
        AssertRefused(unknown, "cannot hold 'sap'");

        // Fewer bits of identity than the channel declares, then more names than the values hold.
        byte[] bits = [.. bytes];
        bits[name - 3] = 2;
        AssertRefused(bits, "bits of identity");
        byte[] count = [.. bytes];
        count[name - 2] = 100;
        AssertRefused(count, "more than its values hold");
    }

    [Fact]
    public void AnIdentityThatDoesNotFitItsChannelIsRefused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DenseChannelDefinition("example.a", DenseChannelBits.Eight) { Identities = new Names(9, []) });
        Assert.Throws<ArgumentException>(() => new DenseChannelDefinition("example.a", DenseChannelBits.Eight, 1) { Identities = new Names(3, []) });
    }

    private static uint Value(uint identity, uint amount) => identity | (amount << 3);

    private static DenseChannelDefinition Channel(params string[] names) =>
        new("example.liquid", DenseChannelBits.Sixteen) { Identities = new Names(3, names) };

    private Engine Start(DenseChannelDefinition? channel)
    {
        var harness = new VoxelHarness
        {
            ConfigureOwner = probe =>
            {
                _serialization = probe.Context.Resolve<IChunkSerialization>();
                if (channel is not null) _serialization.Declare(probe.Context, channel);
            },
        };
        _harnesses.Add(harness);
        Engine engine = harness.Start();
        harness.Tick(engine, 2);
        return engine;
    }

    private Grid Grid => _harnesses[^1].Owner.CreatedGrids[0];

    private byte[] Write(Chunk chunk)
    {
        var buffer = new ChunkBuffer();
        _serialization.Write(Grid, chunk, buffer, new ChunkWriteOptions(ChunkSections.Channels));
        return buffer.WrittenSpan.ToArray();
    }

    private Chunk Read(byte[] bytes)
    {
        var content = new ChunkContent();
        Assert.True(_serialization.TryRead(bytes, content, new ChunkReadOptions(KeepUnknown: true), out string? error), error);
        var chunk = new Chunk(new ChunkCoordinate(0, 0, 0));
        chunk.Fill(content.States, null);
        chunk.ReplaceMetadata(content);
        chunk.SetVersion(content.Version ?? 0);
        return chunk;
    }

    private void AssertRefused(byte[] bytes, string reason)
    {
        Assert.False(_serialization.TryRead(bytes, new ChunkContent(), default, out string? error));
        Assert.Contains(reason, error);
    }

    private sealed class Names(int bits, string[] names) : IChannelIdentities
    {
        private readonly byte[][] _names = [.. names.Select(Encoding.UTF8.GetBytes)];

        public int Bits { [HotPath] get; } = bits;

        [HotPath]
        public ReadOnlySpan<byte> GetName(uint identity) => _names[identity - 1];

        public bool TryGetIdentity(string name, out uint identity)
        {
            identity = (uint)(Array.IndexOf(names, name) + 1);
            return identity != 0;
        }
    }
}
