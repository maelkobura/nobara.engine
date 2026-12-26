// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;
using System.Collections.Immutable;
using System.Security.Cryptography;
using Google.Protobuf;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Voxel;
using Nobara.World.Schemas;

namespace Nobara.World;

/// <summary>The data attached to a cell of a template: its bytes, so that each block placed gets a value of its own.</summary>
internal readonly record struct TemplateData(int X, int Y, int Z, IBlockDataType Type, ReadOnlyMemory<byte> Bytes);

/// <summary>A box of blocks read from a <c>.nbst</c> file, ready to place in any of the four directions.</summary>
internal sealed class StructureTemplate
{
    /// <summary>The largest number of blocks along an axis.</summary>
    public const int MaxSize = 256;

    /// <summary>The largest number of blocks.</summary>
    public const int MaxVolume = 128 * Chunk.Volume;

    private const uint Format = 1;
    private const int Edge = VoxelCoordinates.ChunkSize;
    private const int UnchangedBytes = Chunk.Volume / 8;

    // 0 for a cell that leaves the world as it is, otherwise a position in the palettes.
    private readonly ushort[] _cells;

    // The states of the palette after 0, 1, 2, and 3 quarter turns.
    private readonly uint[][] _palettes;

    // What is wrong after 0, 1, 2, and 3 quarter turns.
    private readonly string?[] _cutBlocks = new string?[4];

    private StructureTemplate(string file, string hash, int sizeX, int sizeY, int sizeZ, ushort[] cells, uint[][] palettes, ImmutableArray<TemplateData> data)
    {
        (File, Hash, SizeX, SizeY, SizeZ, _cells, _palettes, Data) = (file, hash, sizeX, sizeY, sizeZ, cells, palettes, data);
    }

    /// <summary>Gets the path of the file, as the resource names it.</summary>
    public string File { get; }

    /// <summary>Gets the SHA-256 of the file.</summary>
    public string Hash { get; }

    public int SizeX { get; }

    public int SizeY { get; }

    public int SizeZ { get; }

    /// <summary>Gets the block data, at the cells of the file.</summary>
    public ImmutableArray<TemplateData> Data { get; }

    /// <summary>Gets the size after quarter turns.</summary>
    [HotPath]
    public (int X, int Y, int Z) SizeAfter(int turns) => (turns & 1) == 0 ? (SizeX, SizeY, SizeZ) : (SizeZ, SizeY, SizeX);

    /// <summary>Gets where a cell of the file is, from the lowest corner, after clockwise quarter turns.</summary>
    [HotPath]
    public (int X, int Z) Turn(int x, int z, int turns) => turns switch
    {
        0 => (x, z),
        1 => (SizeZ - 1 - z, x),
        2 => (SizeX - 1 - x, SizeZ - 1 - z),
        _ => (z, SizeX - 1 - x),
    };

    /// <summary>Gets the cell of the file that is at a place after clockwise quarter turns.</summary>
    [HotPath]
    public (int X, int Z) TurnBack(int x, int z, int turns) => turns switch
    {
        0 => (x, z),
        1 => (z, SizeZ - 1 - x),
        2 => (SizeX - 1 - x, SizeZ - 1 - z),
        _ => (SizeX - 1 - z, x),
    };

    /// <summary>Gets the state that a cell of the file places after quarter turns.</summary>
    /// <returns><see langword="false"/> when the cell leaves the world as it is.</returns>
    [HotPath]
    public bool TryGetState(int x, int y, int z, int turns, out uint state)
    {
        int entry = _cells[Index(x, y, z)];
        state = _palettes[turns][entry];
        return entry != 0;
    }

    /// <summary>Places the part of the template that is in a chunk.</summary>
    /// <param name="corner">The lowest corner of the template in the world, once turned.</param>
    /// <param name="turns">The quarter turns.</param>
    /// <param name="chunk">The chunk.</param>
    /// <param name="blocks">Its blocks.</param>
    [HotPath]
    public void Place(BlockCoordinate corner, int turns, ChunkCoordinate chunk, Span<uint> blocks)
    {
        (int sizeX, int sizeY, int sizeZ) = SizeAfter(turns);
        BlockCoordinate origin = VoxelCoordinates.ToBlock(chunk, default);
        long offsetX = (long)origin.X - corner.X, offsetY = (long)origin.Y - corner.Y, offsetZ = (long)origin.Z - corner.Z;
        int fromX = (int)Math.Clamp(-offsetX, 0, Edge), toX = (int)Math.Clamp(sizeX - offsetX, 0, Edge);
        int fromY = (int)Math.Clamp(-offsetY, 0, Edge), toY = (int)Math.Clamp(sizeY - offsetY, 0, Edge);
        int fromZ = (int)Math.Clamp(-offsetZ, 0, Edge), toZ = (int)Math.Clamp(sizeZ - offsetZ, 0, Edge);
        uint[] palette = _palettes[turns];

        // From a block to the next one along X in the world, in the cells of the file.
        int step = turns switch { 0 => 1, 1 => -SizeX, 2 => -1, _ => SizeX };
        for (int y = fromY; y < toY; y++)
        {
            for (int z = fromZ; z < toZ; z++)
            {
                if (fromX >= toX) return;

                int turnedX = (int)(fromX + offsetX), turnedZ = (int)(z + offsetZ);
                (int x, int fileZ) = TurnBack(turnedX, turnedZ, turns);
                int cell = Index(x, (int)(y + offsetY), fileZ);
                int block = fromX + (Edge * (z + (Edge * y)));
                for (int i = fromX; i < toX; i++, block++, cell += step)
                {
                    int entry = _cells[cell];
                    if (entry != 0) blocks[block] = palette[entry];
                }
            }
        }
    }

    /// <summary>Reads a file, and finds what is wrong with it.</summary>
    /// <param name="file">The path, as the resource names it.</param>
    /// <param name="bytes">The content.</param>
    /// <param name="blocks">The blocks of the context.</param>
    /// <param name="multiBlocks">The cells of the blocks that occupy several.</param>
    /// <param name="serialization">The form of the chunks.</param>
    /// <param name="problems">Receives what is wrong, each as the end of a sentence about the file.</param>
    /// <returns>The template, or <see langword="null"/> when there is a problem.</returns>
    public static StructureTemplate? Read(string file, byte[] bytes, IBlockRegistry blocks, IMultiBlockRegistry multiBlocks, IChunkSerialization serialization, List<string> problems)
    {
        StructureTemplateFile content;
        try
        {
            content = StructureTemplateFile.Parser.ParseFrom(bytes);
        }
        catch (InvalidProtocolBufferException exception)
        {
            problems.Add($"is not a template: {exception.Message}");
            return null;
        }

        if (content.Format != Format)
        {
            problems.Add($"has the format {content.Format}, and this version reads the format {Format}");
            return null;
        }

        if (content.SizeX is 0 or > MaxSize || content.SizeY is 0 or > MaxSize || content.SizeZ is 0 or > MaxSize || content.SizeX * content.SizeY * content.SizeZ > MaxVolume)
        {
            problems.Add($"has a size of {content.SizeX} × {content.SizeY} × {content.SizeZ} blocks: each is from 1 to {MaxSize}, and there are {MaxVolume:N0} blocks at most");
            return null;
        }

        (int sizeX, int sizeY, int sizeZ) = ((int)content.SizeX, (int)content.SizeY, (int)content.SizeZ);
        (int partsX, int partsY, int partsZ) = (PartsOf(sizeX), PartsOf(sizeY), PartsOf(sizeZ));
        if (content.Parts.Count != partsX * partsY * partsZ)
        {
            problems.Add($"has {content.Parts.Count} parts instead of {partsX * partsY * partsZ}");
            return null;
        }

        var states = new TemplateStates();
        foreach (string state in content.BlockStates)
        {
            if (blocks.TryParseState(state, out uint local)) states.Add(local);
            else problems.Add($"names the block state '{state}', which does not exist");
        }

        if (problems.Count > 0) return null;
        ushort[] cells = new ushort[sizeX * sizeY * sizeZ];
        var palette = new List<uint> { 0 };
        var entries = new Dictionary<uint, ushort>();
        var data = new List<TemplateData>();
        for (int i = 0; i < content.Parts.Count; i++)
        {
            (int partX, int partZ, int partY) = (i % partsX * Edge, i / partsX % partsZ * Edge, i / (partsX * partsZ) * Edge);
            StructureTemplatePart part = content.Parts[i];
            var chunk = new ChunkContent();
            if (!serialization.TryRead(part.Blocks.Span, chunk, new ChunkReadOptions(States: states), out string? error))
            {
                problems.Add($"has a part that cannot be read: {error}");
                return null;
            }

            if (part.Unchanged.Length is not (0 or UnchangedBytes))
            {
                problems.Add($"has a part with {part.Unchanged.Length} bytes of unchanged cells instead of {UnchangedBytes}");
                return null;
            }

            for (int cell = 0; cell < Chunk.Volume; cell++)
            {
                (int x, int y, int z) = (partX + (cell & 31), partY + (cell >> 10), partZ + ((cell >> 5) & 31));
                if (x >= sizeX || y >= sizeY || z >= sizeZ || IsUnchanged(part, cell)) continue;
                uint state = chunk.States[cell];
                if (!entries.TryGetValue(state, out ushort entry))
                {
                    if (palette.Count > ushort.MaxValue)
                    {
                        problems.Add($"holds more than {ushort.MaxValue:N0} different states");
                        return null;
                    }

                    entry = (ushort)palette.Count;
                    entries.Add(state, entry);
                    palette.Add(state);
                }

                cells[x + (sizeX * (z + (sizeZ * y)))] = entry;
            }

            for (int e = 0; e < chunk.BlockDataCount; e++)
            {
                CellBlockData value = chunk.GetBlockData(e);
                (int x, int y, int z) = (partX + (value.LocalIndex & 31), partY + (value.LocalIndex >> 10), partZ + ((value.LocalIndex >> 5) & 31));
                if (x >= sizeX || y >= sizeY || z >= sizeZ || IsUnchanged(part, value.LocalIndex)) continue;
                var written = new ArrayBufferWriter<byte>();
                value.Type.Serialize(value.Value, written);
                data.Add(new TemplateData(x, y, z, value.Type, written.WrittenMemory.ToArray()));
            }
        }

        uint[][] palettes = new uint[4][];
        for (int turns = 0; turns < palettes.Length; turns++) palettes[turns] = [.. palette.Select((s, i) => i == 0 ? 0 : BlockRotation.RotateState(blocks, s, turns))];

        // In an order of their own: that of the cells.
        ImmutableArray<TemplateData> sorted = [.. data.OrderBy(d => d.Y).ThenBy(d => d.Z).ThenBy(d => d.X).ThenBy(d => d.Type.Name, StringComparer.Ordinal)];
        var template = new StructureTemplate(file, Convert.ToHexStringLower(SHA256.HashData(bytes)), sizeX, sizeY, sizeZ, cells, palettes, sorted);
        for (int turns = 0; turns < 4; turns++) template._cutBlocks[turns] = template.FindCutBlock(blocks, multiBlocks, turns);
        if (template.FindCutBlock(0) is { } cut) problems.Add(cut);
        return problems.Count == 0 ? template : null;
    }

    /// <summary>Writes a file.</summary>
    /// <param name="size">The blocks along each axis.</param>
    /// <param name="cell">Gives the state of a cell, or <see langword="null"/> for one that leaves the world as it is.</param>
    /// <param name="data">The block data, by the cells of the box.</param>
    /// <param name="blocks">The blocks of the context.</param>
    /// <param name="serialization">The form of the chunks.</param>
    /// <returns>The content of the file.</returns>
    public static byte[] Write((int X, int Y, int Z) size, Func<int, int, int, uint?> cell, IEnumerable<(int X, int Y, int Z, IBlockDataType Type, object Value)> data, IBlockRegistry blocks, IChunkSerialization serialization)
    {
        var file = new StructureTemplateFile { Format = Format, SizeX = (uint)size.X, SizeY = (uint)size.Y, SizeZ = (uint)size.Z };
        var states = new TemplateStates();
        (int partsX, int partsY, int partsZ) = (PartsOf(size.X), PartsOf(size.Y), PartsOf(size.Z));
        ILookup<int, (int X, int Y, int Z, IBlockDataType Type, object Value)> values = data
            .OrderBy(d => d.Y).ThenBy(d => d.Z).ThenBy(d => d.X).ThenBy(d => d.Type.Name, StringComparer.Ordinal)
            .ToLookup(d => (d.X / Edge) + (partsX * ((d.Z / Edge) + (partsZ * (d.Y / Edge)))));
        var buffer = new ChunkBuffer();
        for (int i = 0; i < partsX * partsY * partsZ; i++)
        {
            (int partX, int partZ, int partY) = (i % partsX * Edge, i / partsX % partsZ * Edge, i / (partsX * partsZ) * Edge);
            var chunk = new ChunkContent();
            byte[] unchanged = new byte[UnchangedBytes];
            for (int index = 0; index < Chunk.Volume; index++)
            {
                (int x, int y, int z) = (partX + (index & 31), partY + (index >> 10), partZ + ((index >> 5) & 31));
                if (x >= size.X || y >= size.Y || z >= size.Z) continue;
                if (cell(x, y, z) is { } state) chunk.States[index] = state;
                else unchanged[index >> 3] |= (byte)(1 << (index & 7));
            }

            foreach ((int x, int y, int z, IBlockDataType type, object value) in values[i])
            {
                chunk.AddBlockData(type, (x & 31) + (Edge * ((z & 31) + (Edge * (y & 31)))), value);
            }

            buffer.Clear();
            serialization.Write(chunk, buffer, new ChunkWriteOptions(ChunkSections.BlockData, States: states));
            file.Parts.Add(new StructureTemplatePart
            {
                Blocks = ByteString.CopyFrom(buffer.WrittenSpan),
                Unchanged = unchanged.AsSpan().ContainsAnyExcept((byte)0) ? ByteString.CopyFrom(unchanged) : ByteString.Empty,
            });
        }

        file.BlockStates.Add(states.States.Select(blocks.Describe));
        return file.ToByteArray();
    }

    /// <summary>
    /// Tells which block of several cells would be broken after quarter turns:
    /// one that the box cuts or, turned, one whose cells do not turn with it.
    /// </summary>
    /// <returns>The end of a sentence about the file, or <see langword="null"/> when every block is whole.</returns>
    public string? FindCutBlock(int turns) => _cutBlocks[turns];

    private string? FindCutBlock(IBlockRegistry blocks, IMultiBlockRegistry multiBlocks, int turns)
    {
        uint[] palette = _palettes[turns];
        bool[] isMultiBlock = [.. palette.Select((s, i) => i != 0 && multiBlocks.IsMultiBlock(s))];
        if (!isMultiBlock.Contains(true)) return null;
        for (int i = 0; i < _cells.Length; i++)
        {
            if (!isMultiBlock[_cells[i]]) continue;
            (int x, int y, int z) = (i % SizeX, i / (SizeX * SizeZ), i / SizeX % SizeZ);
            uint state = palette[_cells[i]];
            if (!IsWhole(x, y, z, state)) return $"holds '{blocks.TypeOf(state).ObjectId}' at {x}, {y}, {z} without all its cells";
        }

        return null;

        bool IsWhole(int x, int y, int z, uint state)
        {
            (int turnedX, int turnedZ) = Turn(x, z, turns);
            BlockCoordinate origin = multiBlocks.GetOrigin(state, new BlockCoordinate(turnedX, y, turnedZ));
            StateProperty part = blocks.TypeOf(state).GetProperty("part");
            IReadOnlyList<BlockCell> footprint = multiBlocks.GetFootprint(state);
            for (int p = 0; p < footprint.Count; p++)
            {
                int cellY = origin.Y + footprint[p].Y;
                (int cellX, int cellZ) = TurnBack(origin.X + footprint[p].X, origin.Z + footprint[p].Z, turns);
                if ((uint)cellX >= (uint)SizeX || (uint)cellY >= (uint)SizeY || (uint)cellZ >= (uint)SizeZ) return false;
                if (!TryGetState(cellX, cellY, cellZ, turns, out uint other) || other != blocks.With(state, part, p)) return false;
            }

            return true;
        }
    }

    private static bool IsUnchanged(StructureTemplatePart part, int cell) => part.Unchanged.Length > 0 && (part.Unchanged[cell >> 3] & (1 << (cell & 7))) != 0;

    private static int PartsOf(int size) => (size + Edge - 1) / Edge;

    [HotPath]
    private int Index(int x, int y, int z) => x + (SizeX * (z + (SizeZ * y)));
}

/// <summary>The table of the states of a file.</summary>
internal sealed class TemplateStates : IChunkStateMap
{
    private readonly Dictionary<uint, uint> _positions = [];

    /// <summary>Gets the states, by their position in the table.</summary>
    public List<uint> States { get; } = [];

    /// <summary>Adds the next state of a file to read.</summary>
    public void Add(uint state) => States.Add(state);

    [HotPath]
    public uint ToStored(uint state)
    {
        if (_positions.TryGetValue(state, out uint position)) return position;
        position = (uint)States.Count;
        _positions.Add(state, position);
        States.Add(state);
        return position;
    }

    public bool TryToLocal(uint stored, out uint state)
    {
        bool isKnown = stored < (uint)States.Count;
        state = isKnown ? States[(int)stored] : 0;
        return isKnown;
    }
}
