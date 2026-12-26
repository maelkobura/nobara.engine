// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.Fluid;

/// <summary>The content to give a cell (<see cref="IFluidLayer.Set(Grid, ReadOnlySpan{FluidWrite})"/>).</summary>
/// <param name="Position">The cell, in the grid.</param>
/// <param name="Cell">Its content.</param>
[method: HotPath]
public readonly record struct FluidWrite(BlockCoordinate Position, FluidCell Cell);

/// <summary>
/// The fluid layer of the grids: what each cell holds, beside its block.
/// Resolve it with <c>context.Resolve&lt;IFluidLayer&gt;()</c>.
/// </summary>
/// <remarks>
/// <para>
/// A cell holds one fluid, up to the capacity that its block leaves
/// (<see cref="GetCapacity(Grid, BlockCoordinate)"/>). The writes take effect at
/// once, on the loop thread; a system of the tick that writes declares the
/// write access to <see cref="IVoxelWorlds.ChunkAccess"/>, and one that reads
/// the read access. Each chunk that changed is told once at the end of the
/// tick (<see cref="Subscribe"/>), whatever the number of writes.
/// </para>
/// <para>
/// Only a server writes: the layer of a client is a copy of the one of its
/// server, and a write there throws. A chunk that is not in memory is empty,
/// and refuses every write.
/// </para>
/// </remarks>
public interface IFluidLayer
{
    /// <summary>
    /// Gets the channel of nVoxel that holds the layer, for a module that
    /// copies the channels of many chunks at once, such as a renderer. Read its values with
    /// <see cref="FluidCell.FromRaw"/>. nFluid alone writes it.
    /// </summary>
    DenseChannelDefinition Channel { get; }

    /// <summary>Gets what a cell holds.</summary>
    /// <param name="grid">The grid.</param>
    /// <param name="position">The cell.</param>
    /// <returns>The content; empty when the chunk is not in memory.</returns>
    [HotPath]
    FluidCell Get(Grid grid, BlockCoordinate position);

    /// <summary>Gets what several cells hold.</summary>
    /// <param name="grid">The grid.</param>
    /// <param name="positions">The cells.</param>
    /// <param name="cells">Receives the content of each.</param>
    /// <exception cref="ArgumentException">There is not one result per cell.</exception>
    [HotPath]
    void Get(Grid grid, ReadOnlySpan<BlockCoordinate> positions, Span<FluidCell> cells);

    /// <summary>Gets what a cell of a chunk holds, in a job that declares the read access to the chunks or on the loop thread.</summary>
    /// <param name="chunk">The chunk.</param>
    /// <param name="localIndex">The local index of the cell.</param>
    /// <returns>The content.</returns>
    [HotPath]
    FluidCell Get(Chunk chunk, int localIndex);

    /// <summary>Copies what every cell of a chunk holds, in a job that declares the read access to the chunks or on the loop thread.</summary>
    /// <param name="chunk">The chunk.</param>
    /// <param name="cells">Receives the 32,768 cells, by local index.</param>
    /// <returns><see langword="false"/> when the chunk holds no fluid: every cell is empty.</returns>
    /// <exception cref="ArgumentException"><paramref name="cells"/> does not hold one cell per block.</exception>
    [HotPath]
    bool Copy(Chunk chunk, Span<FluidCell> cells);

    /// <summary>Gets what the block of a cell leaves to fluids.</summary>
    /// <param name="grid">The grid.</param>
    /// <param name="position">The cell.</param>
    /// <returns>The capacity; the default value, which holds nothing, when the chunk is not in memory.</returns>
    [HotPath]
    FluidCapacity GetCapacity(Grid grid, BlockCoordinate position);

    /// <summary>Gets what the block of a cell of a chunk leaves to fluids, in a job that declares the read access to the chunks or on the loop thread.</summary>
    /// <param name="chunk">The chunk.</param>
    /// <param name="localIndex">The local index of the cell.</param>
    /// <returns>The capacity.</returns>
    [HotPath]
    FluidCapacity GetCapacity(Chunk chunk, int localIndex);

    /// <summary>Gets what the state of a block leaves to fluids, on any thread, once nFluid has started.</summary>
    /// <param name="blockState">The index of the state.</param>
    /// <returns>The capacity. For a shape that depends on the data of its block, it is the one of a block without data.</returns>
    /// <exception cref="ArgumentOutOfRangeException">No block has the state.</exception>
    [HotPath]
    FluidCapacity GetCapacity(uint blockState);

    /// <summary>
    /// Gives its fluid to a chunk that a provider makes, before it enters the
    /// world (<see cref="IChunkContentProvider.Produce"/>), on any thread. The
    /// simulation looks at the chunk once it is loaded: a mass at rest sleeps,
    /// and any other one runs.
    /// </summary>
    /// <param name="content">The content of the chunk, whose blocks are there already.</param>
    /// <param name="cells">The 32,768 cells, by local index. What is above the capacity of a cell is cut.</param>
    /// <exception cref="ArgumentException"><paramref name="cells"/> does not hold one cell per block.</exception>
    [HotPath]
    void SetContent(ChunkContent content, ReadOnlySpan<FluidCell> cells);

    /// <summary>Replaces what a cell holds.</summary>
    /// <param name="grid">The grid.</param>
    /// <param name="position">The cell.</param>
    /// <param name="cell">The content, or <see cref="FluidCell.Empty"/>.</param>
    /// <returns><see langword="false"/>, and nothing changes, when the amount is above the capacity of the cell or the chunk is not in memory.</returns>
    /// <exception cref="InvalidOperationException">The context is a client.</exception>
    [HotPath]
    bool Set(Grid grid, BlockCoordinate position, FluidCell cell);

    /// <summary>Replaces what several cells hold.</summary>
    /// <param name="grid">The grid.</param>
    /// <param name="writes">The writes, applied in order; each one that is refused changes nothing.</param>
    /// <returns>The number of writes accepted.</returns>
    /// <exception cref="InvalidOperationException">The context is a client.</exception>
    [HotPath]
    int Set(Grid grid, ReadOnlySpan<FluidWrite> writes);

    /// <summary>Adds fluid to a cell, up to its capacity.</summary>
    /// <param name="grid">The grid.</param>
    /// <param name="position">The cell.</param>
    /// <param name="fluid">The fluid.</param>
    /// <param name="amount">The amount to add.</param>
    /// <returns>The amount added: 0 when the cell holds another fluid, is full, or is not in memory.</returns>
    /// <remarks>It makes no source: write one with <see cref="Set(Grid, BlockCoordinate, FluidCell)"/>.</remarks>
    /// <exception cref="InvalidOperationException">The context is a client.</exception>
    [HotPath]
    int Fill(Grid grid, BlockCoordinate position, Fluid fluid, int amount);

    /// <summary>Spreads a volume over several cells, each filled to its capacity before the next.</summary>
    /// <param name="grid">The grid.</param>
    /// <param name="positions">The cells, in the order to fill them.</param>
    /// <param name="fluid">The fluid.</param>
    /// <param name="volume">The volume to add; a cell of air takes <see cref="FluidCell.Full"/>.</param>
    /// <returns>The volume added; the caller keeps the rest.</returns>
    /// <exception cref="InvalidOperationException">The context is a client.</exception>
    [HotPath]
    long Fill(Grid grid, ReadOnlySpan<BlockCoordinate> positions, Fluid fluid, long volume);

    /// <summary>Takes fluid from a cell.</summary>
    /// <param name="grid">The grid.</param>
    /// <param name="position">The cell.</param>
    /// <param name="amount">The largest amount to take.</param>
    /// <param name="fluid">The fluid taken, or <see langword="null"/>.</param>
    /// <returns>The amount taken.</returns>
    /// <remarks>
    /// A source that loses fluid is no longer a source. A cell of a reservoir
    /// gives fluid and keeps its own.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The context is a client.</exception>
    [HotPath]
    int Drain(Grid grid, BlockCoordinate position, int amount, out Fluid? fluid);

    /// <summary>Takes a volume of one fluid from several cells, in order, as <see cref="Drain(Grid, BlockCoordinate, int, out Fluid?)"/> does from each.</summary>
    /// <param name="grid">The grid.</param>
    /// <param name="positions">The cells, in the order to empty them.</param>
    /// <param name="fluid">The fluid; the cells that hold another one are left as they are.</param>
    /// <param name="volume">The largest volume to take.</param>
    /// <returns>The volume taken.</returns>
    /// <exception cref="InvalidOperationException">The context is a client.</exception>
    [HotPath]
    long Drain(Grid grid, ReadOnlySpan<BlockCoordinate> positions, Fluid fluid, long volume);

    /// <summary>
    /// Follows the changes of the layer: the handler runs on the loop thread,
    /// once per chunk that changed, in the stage
    /// <see cref="Nobara.Game.TickStages.Late"/> of the tick. What a handler
    /// writes is told on the next tick.
    /// </summary>
    /// <param name="module">The module that follows.</param>
    /// <param name="handler">The handler.</param>
    /// <returns>The subscription; dispose it to stop.</returns>
    /// <remarks>
    /// A chunk that loads or unloads with its fluid is not told: follow the
    /// residency of the chunks for that. On a client, the changes are those
    /// that the server sent, some times per second, and a chunk that is received
    /// again while it is in memory is told as a whole.
    /// </remarks>
    IDisposable Subscribe(ModuleContext module, FluidChangesHandler handler);
}
