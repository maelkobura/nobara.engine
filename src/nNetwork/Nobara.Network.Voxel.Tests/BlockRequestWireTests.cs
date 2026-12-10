// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Reflection;
using Nobara.Voxel;
using ItemBlockFace = Nobara.Items.BlockFace;

namespace Nobara.Network.Voxel.Tests;

/// <summary>The form of a block request on the wire, without an engine.</summary>
public sealed class BlockRequestWireTests
{
    [Fact]
    public void Reads_back_a_placement_with_the_states_of_the_server()
    {
        var buffer = new DiffBuffer();
        BlockPlacement[] placements = [new(new BlockCoordinate(-3, 70, 1_000_000), 12), new(new BlockCoordinate(4, -5, 6), 40)];
        BlockRequest request = Make("Place", 9u, null, placements);

        Assert.True(BlockRequestWire.TryWrite(buffer, request, 0x1_0002, new Shift(100)));

        var parsed = new ParsedRequest();
        Assert.True(BlockRequestWire.TryRead(buffer.Span, parsed, out string? reason), reason);
        Assert.Equal(9u, parsed.Number);
        Assert.Equal(BlockRequestKind.Place, parsed.Kind);
        Assert.Equal(0x1_0002ul, parsed.Grid);
        Assert.Equal([new BlockPlacement(new BlockCoordinate(-3, 70, 1_000_000), 112), new BlockPlacement(new BlockCoordinate(4, -5, 6), 140)], parsed.Placements);
        Assert.Equal([new BlockCoordinate(-3, 70, 1_000_000), new BlockCoordinate(4, -5, 6)], parsed.Positions);
    }

    [Fact]
    public void Reads_back_a_breaking_and_a_use()
    {
        var buffer = new DiffBuffer();
        var parsed = new ParsedRequest();

        Assert.True(BlockRequestWire.TryWrite(buffer, Make("Break", 3u, null, new[] { new BlockCoordinate(1, 2, 3) }), 0, null));
        Assert.True(BlockRequestWire.TryRead(buffer.Span, parsed, out string? reason), reason);
        Assert.Equal(BlockRequestKind.Break, parsed.Kind);
        Assert.Equal([new BlockCoordinate(1, 2, 3)], parsed.Positions);
        Assert.Empty(parsed.Placements);

        Assert.True(BlockRequestWire.TryWrite(buffer, Make("Interact", null, new BlockCoordinate(7, 8, 9), ItemBlockFace.East), 0, null));
        Assert.True(BlockRequestWire.TryRead(buffer.Span, parsed, out reason), reason);
        Assert.Equal(0u, parsed.Number);
        Assert.Equal(BlockRequestKind.Interact, parsed.Kind);
        Assert.Equal([new BlockCoordinate(7, 8, 9)], parsed.Positions);
        Assert.Equal(ItemBlockFace.East, parsed.Face);
    }

    [Fact]
    public void Writes_nothing_above_the_most_cells_of_a_request()
    {
        BlockCoordinate[] cells = Enumerable.Range(0, BlockRequestWire.MaxCells + 1).Select(i => new BlockCoordinate(i, 0, 0)).ToArray();

        Assert.False(BlockRequestWire.TryWrite(new DiffBuffer(), Make("Break", 1u, null, cells), 0, null));
    }

    [Fact]
    public void Keeps_the_longest_request_within_the_size_of_its_message()
    {
        var buffer = new DiffBuffer();
        BlockPlacement[] placements = Enumerable.Range(0, BlockRequestWire.MaxCells)
            .Select(_ => new BlockPlacement(new BlockCoordinate(int.MinValue, int.MinValue, int.MinValue), int.MaxValue))
            .ToArray();

        Assert.True(BlockRequestWire.TryWrite(buffer, Make("Place", uint.MaxValue, null, placements), ulong.MaxValue, null));
        Assert.True(buffer.Length <= BlockRequestWire.MaxSize);
    }

    [Theory]
    [InlineData(new byte[] { 1 }, "its header is malformed")]
    [InlineData(new byte[] { 1, 3, 0 }, "its kind is unknown")]
    [InlineData(new byte[] { 0, 0, 0, 1, 2, 4, 6 }, "its number does not fit its kind")]
    [InlineData(new byte[] { 1, 2, 0, 2, 4, 6, 1 }, "its number does not fit its kind")]
    [InlineData(new byte[] { 1, 0, 0, 0 }, "its number of cells is out of bounds")]
    [InlineData(new byte[] { 1, 1, 0, 1, 2, 4 }, "it is truncated or has bytes after its last cell")]
    [InlineData(new byte[] { 1, 1, 0, 1, 2, 4, 6, 8 }, "it is truncated or has bytes after its last cell")]
    [InlineData(new byte[] { 0, 2, 0, 2, 4, 6, 0 }, "its cell or its face is malformed")]
    [InlineData(new byte[] { 0, 2, 0, 2, 4, 6, 7 }, "its cell or its face is malformed")]
    public void Refuses_a_malformed_request(byte[] payload, string expected)
    {
        Assert.False(BlockRequestWire.TryRead(payload, new ParsedRequest(), out string? reason));
        Assert.Equal(expected, reason);
    }

    [Fact]
    public void Refuses_a_state_above_the_indices_of_a_registry()
    {
        var buffer = new DiffBuffer();
        buffer.WriteVarUInt(1);
        buffer.WriteByte((byte)BlockRequestKind.Place);
        buffer.WriteVarUInt(0);
        buffer.WriteVarUInt(1);
        buffer.WriteZigzag(0);
        buffer.WriteZigzag(0);
        buffer.WriteZigzag(0);
        buffer.WriteVarUInt((ulong)int.MaxValue + 1);

        Assert.False(BlockRequestWire.TryRead(buffer.Span, new ParsedRequest(), out string? reason));
        Assert.Equal("a state is out of bounds", reason);
    }

    /// <summary>Makes a request as nVoxel does, through its internal factories: a router only receives them.</summary>
    private static BlockRequest Make(string kind, params object?[] arguments) =>
        (BlockRequest)typeof(BlockRequest).GetMethod(kind, BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, arguments)!;

    /// <summary>A server whose states are those of the client shifted by a constant.</summary>
    private sealed class Shift(uint by) : IChunkStateMap
    {
        public uint ToStored(uint state) => state + by;

        public bool TryToLocal(uint stored, out uint state)
        {
            state = stored - by;
            return stored >= by;
        }
    }
}
