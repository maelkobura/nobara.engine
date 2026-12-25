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
/// identifiers for the block states. A read
/// keeps the block states, dense channels, and block data of modules absent
/// from the context, which the next write gives back as they were read.
/// </summary>
/// <remarks>One instance belongs to one thread at a time: it reuses its buffer and its table of states.</remarks>
internal sealed class ChunkRecords
{
    /// <summary>The number of heights of a column of chunks.</summary>
    public const int ColumnHeightCount = 32 * 32;

    private readonly IChunkSerialization _serialization;
    private readonly StableStateMap _states;
    private readonly ChunkBuffer _buffer = new();

    public ChunkRecords(IChunkSerialization serialization, IBlockRegistry blocks, IOriginalStates originals)
    {
        _serialization = serialization;
        _states = new StableStateMap(blocks, originals);
    }

    /// <summary>Writes a chunk into a new record, without its sections and entities.</summary>
    /// <param name="grid">The grid of the chunk.</param>
    /// <param name="chunk">The chunk.</param>
    /// <param name="sections">The parts of the chunk to write besides its blocks: scheduled ticks are written on the loop thread only.</param>
    /// <returns>The record.</returns>
    public ChunkRecord Write(Grid grid, Chunk chunk, ChunkSections sections)
    {
        _buffer.Clear();
        _states.Begin();
        _serialization.Write(grid, chunk, _buffer, new ChunkWriteOptions(sections, States: _states));
        var record = new ChunkRecord
        {
            FormatVersion = SaveFormat.Version,
            Voxel = ByteString.CopyFrom(_buffer.WrittenSpan),
        };
        _states.CopyTo(record.BlockStates);
        return record;
    }

    /// <summary>Reads the cells, metadata, and scheduled ticks of a record into a content.</summary>
    /// <param name="record">The record.</param>
    /// <param name="content">The content, emptied by the caller.</param>
    /// <param name="error">Why the record is refused, or <see langword="null"/>.</param>
    /// <returns><see langword="false"/> when the record is malformed, newer than this format, or names a block state with a malformed identifier.</returns>
    public bool TryRead(ChunkRecord record, ChunkContent content, out string? error)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(content);
        if (record.FormatVersion is 0 or > SaveFormat.Version)
        {
            error = $"The chunk record has the format version {record.FormatVersion}; this version reads 1 to {SaveFormat.Version}.";
            return false;
        }

        if (!_states.TryLoad(record.BlockStates, out error)) return false;
        return _serialization.TryRead(record.Voxel.Span, content, new ChunkReadOptions(States: _states, KeepUnknown: true), out error);
    }

    /// <summary>Gives a content the heights of its column, for a column that knows none yet.</summary>
    /// <param name="record">The record of the column.</param>
    /// <param name="content">The content.</param>
    /// <returns><see langword="false"/> when the record does not hold the heights of a column.</returns>
    public static bool TryReadHeights(ColumnRecord record, ChunkContent content)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(content);
        if (record.Heights.Count != ColumnHeightCount || record.GeneratedHeights.Count is not (0 or ColumnHeightCount)) return false;
        Span<int> heights = stackalloc int[ColumnHeightCount];
        for (int i = 0; i < heights.Length; i++) heights[i] = record.Heights[i];
        content.SetColumnHeights(heights, keepNewer: true);
        if (record.GeneratedHeights.Count == 0) return true;
        for (int i = 0; i < heights.Length; i++) heights[i] = record.GeneratedHeights[i];
        content.RestoreGeneratedColumnHeights(heights);
        return true;
    }
}
