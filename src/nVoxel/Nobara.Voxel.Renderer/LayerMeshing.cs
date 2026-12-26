// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Renderer;

namespace Nobara.Voxel.Renderer;

/// <summary>
/// Draws what a module keeps in the cells of the chunks beside their blocks,
/// such as fluids: it reads dense channels, and adds its geometry to that of
/// the blocks (<see cref="IVoxelMeshing.RegisterLayerMesher"/>).
/// </summary>
/// <remarks>
/// A mesher of a shape (<see cref="IBlockMesher"/>) is called for each block of
/// that shape; this one is called once per chunk, for the chunks where one of
/// its channels holds something, even when they have no block. The other
/// chunks cost nothing.
/// </remarks>
public interface ILayerMesher
{
    /// <summary>Gets the channels that the mesher reads, which its module or a dependency declared. It is read once, at the registration.</summary>
    IReadOnlyList<DenseChannelDefinition> Channels { get; }

    /// <summary>Makes the object that meshes the layer of one chunk at a time. It is used again from one remesh to the next, and several run at once.</summary>
    /// <returns>The object.</returns>
    ChunkLayerMesher CreateChunkMesher();
}

/// <summary>Meshes a layer in one chunk at a time, for an <see cref="ILayerMesher"/>. It may keep scratch memory from one chunk to the next.</summary>
public abstract class ChunkLayerMesher
{
    /// <summary>
    /// Freezes what the job reads besides its context, such as the tints of a
    /// chunk, on the loop thread, at the same moment as the copy of the blocks
    /// and of the channels. It allocates nothing.
    /// </summary>
    /// <param name="grid">The grid.</param>
    /// <param name="chunk">The chunk.</param>
    /// <returns><see langword="false"/> when the layer has nothing to draw in the chunk.</returns>
    [HotPath]
    public virtual bool TryFreeze(Grid grid, ChunkCoordinate chunk) => true;

    /// <summary>
    /// Writes the geometry of the layer in the chunk. It runs in a background
    /// job: it reads nothing that changes, and allocates nothing.
    /// </summary>
    /// <param name="chunk">The frozen copy of the chunk, with a border of one cell.</param>
    /// <param name="writer">Receives the geometry.</param>
    [HotPath]
    public abstract void Mesh(in LayerMeshContext chunk, LayerMeshWriter writer);
}

/// <summary>
/// The frozen copy of a chunk that a <see cref="ChunkLayerMesher"/> reads: its
/// blocks, its channels, and its light, with a border of one cell around it.
/// Coordinates go from -1 to 32.
/// </summary>
/// <remarks>
/// Draw the cells of the chunk alone, from 0 to 31. What a cell shows may depend on
/// the border: two chunks that compute the same edge from the same cells meet
/// without a gap.
/// </remarks>
[HotPath]
public readonly ref struct LayerMeshContext
{
    /// <summary>The cells along an edge of the copy: 32, and one more on each side.</summary>
    public const int Size = MeshInput.Size;

    /// <summary>The state of the cells of a chunk that is not loaded.</summary>
    public const uint NotLoaded = MeshInput.NotLoaded;

    private readonly MeshInput _input;
    private readonly BlockVisuals _visuals;
    private readonly uint[][] _channels;

    internal LayerMeshContext(MeshInput input, BlockVisuals visuals, uint[][] channels) => (_input, _visuals, _channels) = (input, visuals, channels);

    /// <summary>Gets the state of each cell of the copy, by <see cref="IndexOf"/>: 0 for air, or <see cref="NotLoaded"/>.</summary>
    public ReadOnlySpan<uint> States => _input.States;

    /// <summary>Gets the index of a cell in the copy. The next cell is 1 further along X, <see cref="Size"/> further along Z, and the square of it along Y.</summary>
    /// <param name="x">The X coordinate, from -1 to 32.</param>
    /// <param name="y">The Y coordinate, from -1 to 32.</param>
    /// <param name="z">The Z coordinate, from -1 to 32.</param>
    /// <returns>The index.</returns>
    public static int IndexOf(int x, int y, int z) => MeshInput.Index(x, y, z);

    /// <summary>Gets the values of a channel in the copy, by <see cref="IndexOf"/>. A chunk that is not loaded holds the default value.</summary>
    /// <param name="channel">The place of the channel in <see cref="ILayerMesher.Channels"/>.</param>
    /// <returns>The values.</returns>
    public ReadOnlySpan<uint> GetChannel(int channel) => _channels[channel];

    /// <summary>Tells whether the block of a cell hides what is behind one of its faces: an opaque block whose shape covers that face.</summary>
    /// <param name="cell">The index of the cell.</param>
    /// <param name="face">The face of the block of that cell.</param>
    /// <returns><see langword="true"/> when it does; a chunk that is not loaded hides it.</returns>
    public bool Hides(int cell, BlockFace face) => _input.Occludes(cell, BlockVisuals.Direction(face), _visuals);

    /// <summary>Gets the light of a cell; full light without nLighting.</summary>
    /// <param name="cell">The index of the cell.</param>
    /// <returns>The light.</returns>
    public ChunkLight GetLight(int cell) => ChunkMesher.CellLight(_input, cell);
}

/// <summary>Receives the geometry of a layer, in the coordinates of its chunk.</summary>
[HotPath]
public sealed class LayerMeshWriter
{
    private MeshOutput _output = null!;
    private int _first;

    internal LayerMeshWriter()
    {
    }

    /// <summary>Adds a vertex.</summary>
    /// <param name="vertex">The vertex: its position is in blocks from the corner of the chunk.</param>
    /// <returns>The index of the vertex for <see cref="AddTriangle"/>.</returns>
    public int AddVertex(in ChunkVertex vertex) => _output.AddVertex(vertex) - _first;

    /// <summary>Adds a triangle of three vertices that this mesher added, counterclockwise seen from its front.</summary>
    /// <param name="category">The category of the triangle.</param>
    /// <param name="a">The first vertex, as <see cref="AddVertex"/> returned it.</param>
    /// <param name="b">The second vertex.</param>
    /// <param name="c">The third vertex.</param>
    /// <exception cref="ArgumentOutOfRangeException">A vertex is not one of this mesher.</exception>
    public void AddTriangle(ChunkCategory category, int a, int b, int c)
    {
        int count = _output.VertexCount - _first;
        if ((uint)a >= (uint)count || (uint)b >= (uint)count || (uint)c >= (uint)count)
        {
            throw new ArgumentOutOfRangeException(nameof(a), "A triangle joins vertices that this mesher added.");
        }

        _output.AddTriangle(category, (uint)(a + _first), (uint)(b + _first), (uint)(c + _first));
    }

    internal void Begin(MeshOutput output) => (_output, _first) = (output, output.VertexCount);
}

/// <summary>The registration of an <see cref="ILayerMesher"/>.</summary>
/// <remarks>Use it on the loop thread of the client context.</remarks>
public sealed class LayerMesherRegistration : IDisposable
{
    private readonly ChunkRemesher _remesher;

    internal LayerMesherRegistration(ChunkRemesher remesher, ModuleContext module, ILayerMesher mesher)
    {
        (_remesher, Module, Mesher) = (remesher, module, mesher);
        Channels = [.. mesher.Channels];
    }

    /// <summary>Gets whether the mesher still draws.</summary>
    public bool IsActive { get; private set; } = true;

    internal ModuleContext Module { get; }

    internal ILayerMesher Mesher { get; }

    internal DenseChannelDefinition[] Channels { [HotPath] get; }

    /// <summary>
    /// Meshes a chunk again because cells of the layer changed, with the
    /// neighbors that show them and hold something of the layer too. The
    /// remesh comes after those of the blocks that a player changed. Call it
    /// once for the changes of a tick: the chunk is meshed again at most once per frame.
    /// </summary>
    /// <param name="grid">The grid.</param>
    /// <param name="chunk">The chunk. One that is not in memory is left alone.</param>
    /// <param name="from">The lowest corner of a box that holds every cell that changed.</param>
    /// <param name="to">The highest corner of the box, included.</param>
    public void MarkChanged(Grid grid, ChunkCoordinate chunk, LocalBlockCoordinate from, LocalBlockCoordinate to)
    {
        ArgumentNullException.ThrowIfNull(grid);
        if (IsActive) _remesher.OnLayerChanged(this, grid, chunk, from, to);
    }

    /// <summary>Meshes every chunk that holds something of the layer again, because its look changed.</summary>
    public void MarkAllChanged()
    {
        if (IsActive) _remesher.OnLayerChanged(this);
    }

    /// <summary>Stops the mesher: its geometry leaves the chunks. A second call does nothing.</summary>
    public void Dispose()
    {
        if (!IsActive) return;
        _remesher.OnLayerChanged(this);
        IsActive = false;
        _remesher.Remove(this);
    }

    /// <summary>Tells whether a chunk holds something of the layer.</summary>
    [HotPath]
    internal bool HasContent(Chunk chunk)
    {
        foreach (DenseChannelDefinition channel in Channels)
        {
            if (chunk.HasChannel(channel)) return true;
        }

        return false;
    }
}

/// <summary>The copy of a layer for one remesh, and what meshes it.</summary>
internal sealed class LayerWork
{
    public LayerWork(LayerMesherRegistration registration)
    {
        Registration = registration;
        Mesher = registration.Mesher.CreateChunkMesher();
        Channels = new uint[registration.Channels.Length][];
        for (int i = 0; i < Channels.Length; i++) Channels[i] = new uint[MeshInput.Volume];
    }

    public LayerMesherRegistration Registration { get; }

    public ChunkLayerMesher Mesher { [HotPath] get; }

    /// <summary>Gets the values of each channel, in the order of <see cref="MeshInput.States"/>.</summary>
    public uint[][] Channels { [HotPath] get; }

    /// <summary>Gets or sets whether the chunk of the remesh holds something of the layer.</summary>
    [HotPath]
    public bool IsActive { get; set; }
}
