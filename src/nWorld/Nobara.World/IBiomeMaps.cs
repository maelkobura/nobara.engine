// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>
/// The biomes of the chunks that are in memory, on the server and on the
/// client: which biome is here, for the weather, the creatures, the sounds, or
/// the colors. Resolve it with <c>context.Resolve&lt;IBiomeMaps&gt;()</c>.
/// </summary>
/// <remarks>
/// <para>
/// The biomes of a chunk come from its save, or else from its generator. The
/// server sends them with the blocks, so both sides give the same answer.
/// </para>
/// <para>
/// Only the terrain of a dimension has biomes. Each covers cells of
/// 4 × 4 × 4 blocks.
/// </para>
/// </remarks>
public interface IBiomeMaps
{
    /// <summary>
    /// Gets the job data that guards the maps. A tick system or a job that
    /// reads the biomes declares it as read; one that changes them declares it
    /// as written.
    /// </summary>
    JobData Access { get; }

    /// <summary>Gets the biome of a block. It allocates nothing.</summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="block">The block, of the terrain.</param>
    /// <param name="biome">The biome. It is <see cref="IBiomeRegistry.Placeholder"/> where the dimension has no biomes, and in place of a biome that no module defines.</param>
    /// <returns><see langword="false"/> when the chunk of the block is not in memory: its biome is not known.</returns>
    [HotPath]
    bool TryGetBiome(DimensionId dimension, BlockCoordinate block, [NotNullWhen(true)] out Biome? biome);

    /// <summary>Gets the biomes of a chunk, to read many of them. It allocates nothing.</summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="chunk">The chunk, of the terrain.</param>
    /// <param name="map">The biomes. The map never changes: a change of the biomes makes another one.</param>
    /// <returns><see langword="false"/> when the chunk is not in memory.</returns>
    [HotPath]
    bool TryGetMap(DimensionId dimension, ChunkCoordinate chunk, [NotNullWhen(true)] out BiomeMap? map);

    /// <summary>
    /// Changes the biome of every cell that a box of blocks touches, such as a
    /// land that a curse takes, on the loop thread of a server. The clients
    /// receive the change, and the save keeps it. The blocks do not change.
    /// </summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="from">A corner of the box.</param>
    /// <param name="to">The opposite corner, included.</param>
    /// <param name="biome">The new biome.</param>
    /// <returns><see langword="false"/> when a part of the box is not in memory: that part keeps its biomes.</returns>
    /// <exception cref="ArgumentException"><paramref name="biome"/> belongs to another context.</exception>
    /// <exception cref="InvalidOperationException">The context is that of a client: the server decides the biomes.</exception>
    bool SetBiome(DimensionId dimension, BlockCoordinate from, BlockCoordinate to, Biome biome);

    /// <summary>
    /// Subscribes to the changes of the biomes of a chunk that is already in
    /// memory. The biomes of a chunk that loads are there when nVoxel
    /// announces it (<see cref="IChunkLoading.SubscribeResidency"/>).
    /// </summary>
    /// <param name="module">The module.</param>
    /// <param name="handler">Called on the loop thread, after the change.</param>
    /// <returns>The subscription.</returns>
    BiomeChangeSubscription SubscribeChanged(ModuleContext module, Action<BiomeMapChange> handler);
}

/// <summary>A chunk in memory whose biomes changed.</summary>
/// <param name="Dimension">The dimension.</param>
/// <param name="Chunk">The chunk.</param>
/// <param name="Map">The new biomes.</param>
public readonly record struct BiomeMapChange(DimensionId Dimension, ChunkCoordinate Chunk, BiomeMap Map);

/// <summary>A subscription to the changes of the biomes.</summary>
public sealed class BiomeChangeSubscription : IDisposable
{
    internal BiomeChangeSubscription(ModuleContext module, Action<BiomeMapChange> handler) => (Module, Handler) = (module, handler);

    /// <summary>Gets whether the handler is still called.</summary>
    public bool IsActive { get; private set; } = true;

    internal ModuleContext Module { get; }

    internal Action<BiomeMapChange> Handler { get; }

    /// <summary>Stops the handler. A second call does nothing.</summary>
    public void Dispose() => IsActive = false;
}
