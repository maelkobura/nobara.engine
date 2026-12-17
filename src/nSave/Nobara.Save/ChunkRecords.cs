// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;
using Nobara.Blocks;
using Nobara.Save.Records;
using Nobara.Voxel;

namespace Nobara.Save;

/// <summary>
/// Writes chunks into records and reads them back: the cells, metadata, and
/// scheduled ticks through the serialization of nVoxel, with stable
/// identifiers for the block states, and the heights of the column. A read
/// keeps the dense channels and block data of modules absent from the
/// context, which the next write gives back as they were read.
/// </summary>
/// <remarks>One instance belongs to one thread at a time: it reuses its buffer and its table of states.</remarks>
internal sealed class ChunkRecords
{
    /// <summary>The number of heights of a column of chunks.</summary>
    public const int ColumnHeightCount = 32 * 32;

    private readonly IChunkSerialization _serialization;
    private readonly StableStateMap _states;
    private readonly ChunkBuffer _buffer = new();

    public ChunkRecords(IChunkSerialization serialization, IBlockRegistry blocks)
    {
        _serialization = serialization;
        _states = new StableStateMap(blocks);
    }

    /// <summary>Writes a chunk into a new record, without its sections and entities.</summary>
    /// <param name="grid">The grid of the chunk.</param>
    /// <param name="chunk">The chunk.</param>
    /// <param name="sections">The parts of the chunk to write besides its blocks: scheduled ticks are written on the loop thread only.</param>
    /// <param name="columnHeights">The 1,024 heights of the column (<see cref="IHeightMaps.CopyColumn"/>), or empty.</param>
    /// <returns>The record.</returns>
    public ChunkRecord Write(Grid grid, Chunk chunk, ChunkSections sections, ReadOnlySpan<int> columnHeights)
    {
        if (!columnHeights.IsEmpty && columnHeights.Length != ColumnHeightCount) throw new ArgumentException("A column has 32 × 32 heights.", nameof(columnHeights));
        _buffer.Clear();
        _states.Begin();
        _serialization.Write(grid, chunk, _buffer, new ChunkWriteOptions(sections, States: _states));
        var record = new ChunkRecord
        {
            FormatVersion = SaveFormat.Version,
            Voxel = ByteString.CopyFrom(_buffer.WrittenSpan),
        };
        _states.CopyTo(record.BlockStates);
        foreach (int height in columnHeights) record.ColumnHeights.Add(height);
        return record;
    }

    /// <summary>Reads the cells, metadata, scheduled ticks, and column heights of a record into a content.</summary>
    /// <param name="record">The record.</param>
    /// <param name="content">The content, emptied by the caller.</param>
    /// <param name="error">Why the record is refused, or <see langword="null"/>.</param>
    /// <returns><see langword="false"/> when the record is malformed, newer than this format, or names a block state this context does not know.</returns>
    public bool TryRead(ChunkRecord record, ChunkContent content, out string? error)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(content);
        if (record.FormatVersion is 0 or > SaveFormat.Version)
        {
            error = $"The chunk record has the format version {record.FormatVersion}; this version reads 1 to {SaveFormat.Version}.";
            return false;
        }

        if (record.ColumnHeights.Count is not (0 or ColumnHeightCount))
        {
            error = $"The chunk record carries {record.ColumnHeights.Count} column heights, neither 0 nor {ColumnHeightCount}.";
            return false;
        }

        if (!_states.TryLoad(record.BlockStates, out error)) return false;
        if (!_serialization.TryRead(record.Voxel.Span, content, new ChunkReadOptions(States: _states, KeepUnknown: true), out error)) return false;
        if (record.ColumnHeights.Count == ColumnHeightCount)
        {
            Span<int> heights = stackalloc int[ColumnHeightCount];
            for (int i = 0; i < heights.Length; i++) heights[i] = record.ColumnHeights[i];
            content.SetColumnHeights(heights);
        }

        return true;
    }
}
