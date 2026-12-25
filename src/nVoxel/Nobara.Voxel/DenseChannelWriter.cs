// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;

namespace Nobara.Voxel;

/// <summary>A value to write to a cell of a chunk (<see cref="DenseChannelWriter.Write"/>).</summary>
/// <param name="LocalIndex">The local index of the cell.</param>
/// <param name="Value">The value, within the width of the channel.</param>
[method: HotPath]
public readonly record struct DenseChannelWrite(int LocalIndex, uint Value);

/// <summary>A cell that a batch gave another block, or other block data, while a channel held a value there.</summary>
/// <param name="LocalIndex">The local index of the cell.</param>
/// <param name="OldState">The state before the batch.</param>
/// <param name="NewState">The state after the batch.</param>
/// <param name="Value">The value that the channel held, which is not its default.</param>
[method: HotPath]
public readonly record struct ReplacedChannelCell(int LocalIndex, uint OldState, uint NewState, uint Value);

/// <summary>What a batch did to the cells of a chunk where a channel held a value.</summary>
public readonly ref struct ReplacedChannelCells
{
    [HotPath]
    internal ReplacedChannelCells(Grid grid, Chunk chunk, BlockCause cause, BlockActor actor, bool wasReset, ReadOnlySpan<ReplacedChannelCell> cells)
    {
        Grid = grid;
        Chunk = chunk;
        Cause = cause;
        Actor = actor;
        WasReset = wasReset;
        Cells = cells;
    }

    /// <summary>Gets the grid.</summary>
    public Grid Grid { [HotPath] get; }

    /// <summary>Gets the chunk.</summary>
    public Chunk Chunk { [HotPath] get; }

    /// <summary>Gets the cause of the batch.</summary>
    public BlockCause Cause { [HotPath] get; }

    /// <summary>Gets who acted.</summary>
    public BlockActor Actor { [HotPath] get; }

    /// <summary>
    /// Gets whether nVoxel put the cells back to the default value of the
    /// channel, as it does for a block that is replaced. It is
    /// <see langword="false"/> for a batch that keeps the metadata
    /// (<see cref="BlockBatch.PreserveData"/>), and for writes of block data.
    /// </summary>
    public bool WasReset { [HotPath] get; }

    /// <summary>Gets the cells whose value was not the default, in the order of their local index.</summary>
    public ReadOnlySpan<ReplacedChannelCell> Cells { [HotPath] get; }
}

/// <summary>Handles the cells of a chunk whose block changed while a channel held a value there.</summary>
/// <param name="cells">The cells, which the handler reads before it returns.</param>
public delegate void ReplacedChannelCellsHandler(in ReplacedChannelCells cells);

/// <summary>Hears of a cell without a block whose value moved with a split or a merge of grids.</summary>
/// <param name="grid">The grid that the value left, or reached.</param>
/// <param name="chunk">The chunk of the cell.</param>
/// <param name="localIndex">The local index of the cell.</param>
public delegate void ChannelCellMovedHandler(Grid grid, Chunk chunk, int localIndex);

/// <summary>Hears of a value that a merge of grids leaves in no cell.</summary>
/// <param name="grid">The grid that absorbs the other one.</param>
/// <param name="chunk">The chunk of the cell that the value could not keep, or reach.</param>
/// <param name="localIndex">The local index of the cell.</param>
/// <param name="value">The value lost.</param>
public delegate void ChannelValueLostHandler(Grid grid, Chunk chunk, int localIndex, uint value);

/// <summary>
/// Writes a dense channel in place and in bulk, without a batch of blocks, on
/// behalf of the module that declared it: thousands of cells per tick, such as
/// those of a simulation. Get it from
/// <see cref="IChunkSerialization.ClaimWriter"/>.
/// </summary>
/// <remarks>
/// <para>
/// A write needs the write access to <see cref="IVoxelWorlds.ChunkAccess"/>:
/// a tick system declares it, and so does a job. The indices of one
/// <see cref="Nobara.Core.Jobs.IJobFor"/> may write different chunks at the
/// same time; a chunk has one writer at a time.
/// </para>
/// <para>
/// nVoxel notifies nobody: the module tells those that follow its channel. A
/// write raises <see cref="Chunk.ChannelVersion"/> and leaves
/// <see cref="Chunk.Version"/> as it is, so that a save writes the chunk
/// again, while a mesh, a light, or a difference of the network that was
/// worked out from the blocks still stands.
/// </para>
/// </remarks>
public sealed class DenseChannelWriter
{
    internal DenseChannelWriter(string ownerId, DenseChannelDefinition channel) => (OwnerId, Channel) = (ownerId, channel);

    /// <summary>Gets the module that writes the channel.</summary>
    public string OwnerId { get; }

    /// <summary>Gets the channel.</summary>
    public DenseChannelDefinition Channel { get; }

    /// <summary>
    /// Gets or sets what nVoxel calls when a batch changes cells where the
    /// channel holds a value: once per chunk, on the loop thread, once the
    /// batch is applied and before its notifications, so that the module puts
    /// back what the new block leaves room for. A batch of
    /// <see cref="IVoxelBatches.WriteMetadata"/> calls it too, with the values
    /// after the batch. It is not called for a chunk that loads, nor for what a
    /// client shows ahead of its server.
    /// </summary>
    public ReplacedChannelCellsHandler? Replaced { get; set; }

    /// <summary>
    /// Gets or sets what nVoxel calls when it moves the value of a cell without
    /// a block from one grid to another, with a split or a merge: once for the
    /// cell it left and once for the one it reached, on the loop thread. The
    /// value of a cell with a block moves with the block, and
    /// <see cref="Replaced"/> tells it.
    /// </summary>
    public ChannelCellMovedHandler? Moved { get; set; }

    /// <summary>
    /// Gets or sets what nVoxel calls for each value that a merge leaves in no
    /// cell, on the loop thread: the one of a cell of air where a block
    /// arrives with a value of its own, and the one that meets a block or
    /// another value. A cell outside the bounds of the grid that absorbs has no
    /// chunk, and is not told.
    /// </summary>
    public ChannelValueLostHandler? Lost { get; set; }

    /// <summary>Writes one cell.</summary>
    /// <param name="chunk">The chunk.</param>
    /// <param name="localIndex">The local index of the cell.</param>
    /// <param name="value">The value, within the width of the channel.</param>
    /// <returns><see langword="true"/> when the value changed.</returns>
    [HotPath]
    public bool Set(Chunk chunk, int localIndex, uint value)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        if (value == Channel.DefaultValue && !chunk.HasChannel(Channel)) return false;
        var write = new DenseChannelWrite(localIndex, value);
        return chunk.WriteChannel(Channel, new ReadOnlySpan<DenseChannelWrite>(in write), default) != 0;
    }

    /// <summary>Writes some cells of a chunk.</summary>
    /// <param name="chunk">The chunk.</param>
    /// <param name="writes">The writes, applied in order.</param>
    /// <param name="changed">Receives a set bit for each cell whose value changed, by local index, over the bits already set; empty, or 512 words.</param>
    /// <returns>The number of writes that changed a value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A cell is outside the chunk, or a value does not fit the width of the channel; the writes before it are done.</exception>
    [HotPath]
    public int Write(Chunk chunk, ReadOnlySpan<DenseChannelWrite> writes, Span<ulong> changed = default)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        return chunk.WriteChannel(Channel, writes, changed);
    }

    /// <summary>Writes every cell of a chunk.</summary>
    /// <param name="chunk">The chunk.</param>
    /// <param name="values">The 32,768 values, by local index.</param>
    /// <param name="changed">Receives a set bit for each cell whose value changed, by local index, over the bits already set; empty, or 512 words.</param>
    /// <returns>The number of cells whose value changed.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A value does not fit the width of the channel; the cells before it are written.</exception>
    [HotPath]
    public int WriteAll(Chunk chunk, ReadOnlySpan<uint> values, Span<ulong> changed = default)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        return chunk.WriteChannel(Channel, values, changed);
    }

    /// <summary>Releases the memory of the channel in a chunk where every cell is back to the default value.</summary>
    /// <param name="chunk">The chunk.</param>
    /// <returns><see langword="true"/> when the memory was released.</returns>
    public bool Release(Chunk chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        return chunk.ReleaseChannel(Channel);
    }
}
