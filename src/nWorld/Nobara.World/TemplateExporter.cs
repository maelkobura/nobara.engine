// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using Nobara.Blocks;
using Nobara.Core.Mathematics;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>What <see cref="IStructures.Export"/> made of a box of the world.</summary>
/// <param name="File">The content of the <c>.nbst</c> file, or <see langword="null"/> when there is a problem.</param>
/// <param name="Problems">Why there is no file: each names a block, a type of data, or a limit.</param>
/// <param name="Warnings">What the file leaves out, such as the fluids.</param>
public sealed record StructureExport(byte[]? File, ImmutableArray<string> Problems, ImmutableArray<string> Warnings);

/// <summary>Makes a template of the blocks of a terrain.</summary>
internal static class TemplateExporter
{
    /// <summary>The problems of one kind that are told one by one.</summary>
    private const int ToldProblems = 8;

    /// <summary>Reads the blocks of a box, both corners included, and makes the file.</summary>
    /// <param name="terrain">The terrain, whose chunks must be in memory.</param>
    /// <param name="first">A corner.</param>
    /// <param name="second">The opposite corner.</param>
    /// <param name="unchanged">The identifier of the block whose cells will leave the world as it is, or <see langword="null"/>.</param>
    /// <param name="blocks">The blocks.</param>
    /// <param name="multiBlocks">The cells of the blocks that occupy several.</param>
    /// <param name="originals">The states that the context lacks.</param>
    /// <param name="serialization">The form of the chunks.</param>
    public static StructureExport Export(Grid terrain, BlockCoordinate first, BlockCoordinate second, string? unchanged, IBlockRegistry blocks, IMultiBlockRegistry multiBlocks, IOriginalStates originals, IChunkSerialization serialization)
    {
        BlockType? left = null;
        if (unchanged is not null && !blocks.TryGet(unchanged, out left)) return Fail($"No block is '{unchanged}'.");
        var min = new BlockCoordinate(Math.Min(first.X, second.X), Math.Min(first.Y, second.Y), Math.Min(first.Z, second.Z));
        long sizeX = Math.Abs((long)first.X - second.X) + 1, sizeY = Math.Abs((long)first.Y - second.Y) + 1, sizeZ = Math.Abs((long)first.Z - second.Z) + 1;
        if (Math.Max(sizeX, Math.Max(sizeY, sizeZ)) > StructureTemplate.MaxSize || sizeX * sizeY * sizeZ > StructureTemplate.MaxVolume)
        {
            return Fail($"The box has {sizeX} × {sizeY} × {sizeZ} blocks: each side is of {StructureTemplate.MaxSize} at most, and there are {StructureTemplate.MaxVolume:N0} blocks at most.");
        }

        var chunks = new Dictionary<ChunkCoordinate, Chunk>();
        var order = new List<ChunkCoordinate>();
        ChunkCoordinate from = VoxelCoordinates.ToChunk(min), to = VoxelCoordinates.ToChunk(new BlockCoordinate((int)(min.X + sizeX - 1), (int)(min.Y + sizeY - 1), (int)(min.Z + sizeZ - 1)));
        for (int y = from.Y; y <= to.Y; y++)
        {
            for (int z = from.Z; z <= to.Z; z++)
            {
                for (int x = from.X; x <= to.X; x++)
                {
                    var coordinate = new ChunkCoordinate(x, y, z);
                    if (!terrain.Storage.TryGetChunk(coordinate, out Chunk? chunk)) return Fail($"The chunk {x}, {y}, {z} is not in memory: come closer.");
                    chunks.Add(coordinate, chunk!);
                    order.Add(coordinate);
                }
            }
        }

        var problems = new List<string>();
        var warnings = new List<string>();
        var data = new List<(int X, int Y, int Z, IBlockDataType Type, object Value)>();
        Inspect();
        if (problems.Count > 0) return new StructureExport(null, [.. problems], [.. warnings]);

        byte[] file = StructureTemplate.Write(((int)sizeX, (int)sizeY, (int)sizeZ), Cell, data, blocks, serialization);

        // What a game that loads it would say, such as a door cut in two.
        var refusals = new List<string>();
        if (StructureTemplate.Read("export", file, blocks, multiBlocks, serialization, refusals) is null) return new StructureExport(null, [.. refusals.Select(r => $"The template {r}.")], [.. warnings]);
        return new StructureExport(file, [], [.. warnings]);

        static StructureExport Fail(string problem) => new(null, [problem], []);

        uint? Cell(int x, int y, int z)
        {
            var block = new BlockCoordinate(min.X + x, min.Y + y, min.Z + z);
            uint state = chunks[VoxelCoordinates.ToChunk(block)].GetState(VoxelCoordinates.ToIndex(block));
            return left is not null && ReferenceEquals(blocks.TypeOf(state), left) ? null : state;
        }

        void Inspect()
        {
            int unknown = 0;
            var undeclared = new SortedSet<string>(StringComparer.Ordinal);
            var channels = new SortedSet<string>(StringComparer.Ordinal);
            var values = new List<CellBlockData>();
            foreach (ChunkCoordinate coordinate in order)
            {
                Chunk chunk = chunks[coordinate];
                BlockCoordinate origin = VoxelCoordinates.ToBlock(coordinate, default);
                if (chunk.HasOriginalStates)
                {
                    for (int i = 0; i < Chunk.Volume; i++)
                    {
                        uint original = chunk.GetOriginalState(i);
                        if (original == 0 || !TryGetCell(origin, i, out (int X, int Y, int Z) cell) || Cell(cell.X, cell.Y, cell.Z) is null || ++unknown > ToldProblems) continue;
                        problems.Add($"The block at {min.X + cell.X}, {min.Y + cell.Y}, {min.Z + cell.Z} is '{originals.GetIdentifier(original)}', which no module defines.");
                    }
                }

                values.Clear();
                chunk.GetBlockData(values);
                foreach (CellBlockData value in values)
                {
                    if (!TryGetCell(origin, value.LocalIndex, out (int X, int Y, int Z) cell) || Cell(cell.X, cell.Y, cell.Z) is null) continue;
                    if (serialization.TryGetBlockDataType(value.Type.Name, out IBlockDataType? declared) && ReferenceEquals(declared, value.Type)) data.Add((cell.X, cell.Y, cell.Z, value.Type, value.Value));
                    else if (undeclared.Add(value.Type.Name)) problems.Add($"The block at {min.X + cell.X}, {min.Y + cell.Y}, {min.Z + cell.Z} has data of the type '{value.Type.Name}', which no module declares.");
                }

                foreach (DenseChannelDefinition channel in serialization.Channels)
                {
                    if (channel.Name == Chunk.NaturalChannelName || channels.Contains(channel.Name) || !chunk.HasChannel(channel)) continue;
                    for (int i = 0; i < Chunk.Volume; i++)
                    {
                        if (chunk.GetChannel(channel, i) == channel.DefaultValue || !TryGetCell(origin, i, out _)) continue;
                        channels.Add(channel.Name);
                        break;
                    }
                }
            }

            if (unknown > ToldProblems) problems.Add($"{unknown - ToldProblems:N0} other blocks are of no module either.");
            foreach (string channel in channels) warnings.Add($"The values of the channel '{channel}' are left out.");
        }

        bool TryGetCell(BlockCoordinate origin, int index, out (int X, int Y, int Z) cell)
        {
            (long x, long y, long z) = ((long)origin.X + (index & 31) - min.X, (long)origin.Y + (index >> 10) - min.Y, (long)origin.Z + ((index >> 5) & 31) - min.Z);
            cell = ((int)x, (int)y, (int)z);
            return x >= 0 && x < sizeX && y >= 0 && y < sizeY && z >= 0 && z < sizeZ;
        }
    }
}
