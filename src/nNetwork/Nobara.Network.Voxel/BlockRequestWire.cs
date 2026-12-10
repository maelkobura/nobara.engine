// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Voxel;
using ItemBlockFace = Nobara.Items.BlockFace;

namespace Nobara.Network.Voxel;

/// <summary>
/// The form of a block request on the wire: its number (variable-length),
/// its kind (one byte), the key of its grid (variable-length, 0 for the
/// terrain), then, to place, the number of blocks and, for each, its origin
/// cell (three zigzag integers) and its state in the indices of the server;
/// to break, the number of cells and each cell; to use, the cell and the
/// face (one byte).
/// </summary>
internal static class BlockRequestWire
{
    /// <summary>The most blocks or cells one request carries.</summary>
    public const int MaxCells = 256;

    /// <summary>The longest request: its header, and the longest cells and states.</summary>
    public const int MaxSize = 5 + 1 + 10 + 5 + (MaxCells * ((3 * 5) + 5));

    /// <summary>Writes a request of a client.</summary>
    /// <param name="destination">The buffer, cleared first.</param>
    /// <param name="request">The request.</param>
    /// <param name="grid">The key of the grid on the wire: 0 for the terrain.</param>
    /// <param name="states">The table that gives the indices of the server of the states of the client, or <see langword="null"/> when both are the same.</param>
    /// <returns><see langword="false"/> when the request carries more than <see cref="MaxCells"/> cells, or a state the server does not know.</returns>
    public static bool TryWrite(DiffBuffer destination, in BlockRequest request, ulong grid, IChunkStateMap? states)
    {
        destination.Clear();
        destination.WriteVarUInt(request.Number);
        destination.WriteByte((byte)request.Kind);
        destination.WriteVarUInt(grid);
        switch (request.Kind)
        {
            case BlockRequestKind.Place:
                IReadOnlyList<BlockPlacement> placements = request.Placements;
                if (placements.Count > MaxCells)
                {
                    return false;
                }

                destination.WriteVarUInt((uint)placements.Count);
                for (int i = 0; i < placements.Count; i++)
                {
                    uint state = states?.ToStored(placements[i].State) ?? placements[i].State;
                    if (state > int.MaxValue)
                    {
                        return false;
                    }

                    WriteCell(destination, placements[i].Position);
                    destination.WriteVarUInt(state);
                }

                return true;
            case BlockRequestKind.Break:
                IReadOnlyList<BlockCoordinate> positions = request.Positions;
                if (positions.Count > MaxCells)
                {
                    return false;
                }

                destination.WriteVarUInt((uint)positions.Count);
                for (int i = 0; i < positions.Count; i++)
                {
                    WriteCell(destination, positions[i]);
                }

                return true;
            default:
                WriteCell(destination, request.Position);
                destination.WriteByte((byte)request.Face);
                return true;
        }
    }

    /// <summary>Reads and checks a request a client sent.</summary>
    /// <param name="payload">The bytes of the message.</param>
    /// <param name="into">Receives the request, cleared first.</param>
    /// <param name="reason">Receives why the request does not read.</param>
    /// <returns><see langword="false"/> when the request is malformed; <see cref="ParsedRequest.Number"/> is then read when it could be.</returns>
    public static bool TryRead(ReadOnlySpan<byte> payload, ParsedRequest into, out string? reason)
    {
        into.Reset();
        var reader = new DiffReader(payload);
        ulong number = reader.ReadVarUInt();
        byte kind = reader.ReadByte();
        into.Grid = reader.ReadVarUInt();
        if (reader.HasError || number > uint.MaxValue)
        {
            reason = "its header is malformed";
            return false;
        }

        into.Number = (uint)number;

        // A use is not shown ahead, so it has no number; a placement or a breaking has one.
        if ((number == 0) != (kind == (byte)BlockRequestKind.Interact))
        {
            reason = "its number does not fit its kind";
            return false;
        }

        if (kind > (byte)BlockRequestKind.Interact)
        {
            reason = "its kind is unknown";
            return false;
        }

        into.Kind = (BlockRequestKind)kind;
        if (into.Kind == BlockRequestKind.Interact)
        {
            BlockCoordinate cell = ReadCell(ref reader);
            byte face = reader.ReadByte();
            if (reader.HasError || face is (byte)ItemBlockFace.None or > (byte)ItemBlockFace.East || reader.Remaining != 0)
            {
                reason = "its cell or its face is malformed";
                return false;
            }

            into.Positions.Add(cell);
            into.Face = (ItemBlockFace)face;
            reason = null;
            return true;
        }

        ulong count = reader.ReadVarUInt();
        if (reader.HasError || count is 0 or > MaxCells)
        {
            reason = "its number of cells is out of bounds";
            return false;
        }

        for (ulong i = 0; i < count; i++)
        {
            BlockCoordinate cell = ReadCell(ref reader);
            if (into.Kind == BlockRequestKind.Place)
            {
                ulong state = reader.ReadVarUInt();
                if (state > int.MaxValue)
                {
                    reason = "a state is out of bounds";
                    return false;
                }

                into.Placements.Add(new BlockPlacement(cell, (uint)state));
            }

            into.Positions.Add(cell);
        }

        if (reader.HasError || reader.Remaining != 0)
        {
            reason = "it is truncated or has bytes after its last cell";
            return false;
        }

        reason = null;
        return true;
    }

    [HotPath]
    private static void WriteCell(DiffBuffer destination, BlockCoordinate cell)
    {
        destination.WriteZigzag(cell.X);
        destination.WriteZigzag(cell.Y);
        destination.WriteZigzag(cell.Z);
    }

    private static BlockCoordinate ReadCell(ref DiffReader reader) => new(reader.ReadZigzag(), reader.ReadZigzag(), reader.ReadZigzag());
}

/// <summary>A block request read on a server; reused from one request to the next.</summary>
internal sealed class ParsedRequest
{
    /// <summary>Gets or sets the number of the request.</summary>
    public uint Number { get; set; }

    /// <summary>Gets or sets the kind of the request.</summary>
    public BlockRequestKind Kind { get; set; }

    /// <summary>Gets or sets the key of the grid: 0 for the terrain.</summary>
    public ulong Grid { get; set; }

    /// <summary>Gets or sets the face, for a use.</summary>
    public ItemBlockFace Face { get; set; }

    /// <summary>Gets the blocks to place, in the states of the server.</summary>
    public List<BlockPlacement> Placements { get; } = [];

    /// <summary>Gets every cell: the origins of the blocks to place, the cells to break, or the block used.</summary>
    public List<BlockCoordinate> Positions { get; } = [];

    public void Reset()
    {
        Number = 0;
        Kind = BlockRequestKind.Place;
        Grid = 0;
        Face = ItemBlockFace.None;
        Placements.Clear();
        Positions.Clear();
    }
}
