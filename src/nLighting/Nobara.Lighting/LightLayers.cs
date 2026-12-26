// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.Lighting;

/// <summary>What something in a cell does to light: a block, or what a <see cref="LightLayer"/> puts beside it.</summary>
/// <param name="Emission">The light it emits.</param>
/// <param name="Filter">The levels it takes from the light that enters the cell, on top of the level that light loses at each block.</param>
public readonly record struct LightEffect(LightColor Emission, LightColor Filter)
{
    /// <summary>Gets whether it neither emits nor filters light.</summary>
    public bool IsNone => Emission.IsNone && Filter.IsNone;
}

/// <summary>
/// Tells nLighting what a module keeps in the cells of a grid beside their
/// blocks, such as fluids. Give it to <see cref="ILighting.AddLayer"/>.
/// </summary>
/// <remarks>
/// Each cell has a kind: 0 when the layer does nothing to light there, or else
/// the index of an effect of the layer. nLighting calls it on the loop thread,
/// with the read access to <see cref="IVoxelWorlds.ChunkAccess"/>.
/// </remarks>
public interface ILightLayerSource
{
    /// <summary>Gets the kind of a cell.</summary>
    /// <param name="chunk">The chunk.</param>
    /// <param name="localIndex">The local index of the cell.</param>
    /// <returns>The kind.</returns>
    byte GetKind(Chunk chunk, int localIndex);

    /// <summary>Copies the kind of every cell of a chunk, when the chunk loads.</summary>
    /// <param name="chunk">The chunk.</param>
    /// <param name="kinds">Receives the 32,768 kinds, by local index.</param>
    /// <returns><see langword="false"/> when every kind is 0; <paramref name="kinds"/> may then hold anything.</returns>
    bool CopyKinds(Chunk chunk, Span<byte> kinds);
}

/// <summary>
/// What a module keeps beside the blocks and that emits or filters light. A
/// cell then emits the brightest of its block and of its layers, component by
/// component, and its filters add up.
/// </summary>
/// <remarks>
/// nLighting keeps the kind of each cell, so <see cref="Update"/> costs a
/// comparison for a cell whose kind did not change. A chunk where every kind is
/// 0 keeps nothing.
/// </remarks>
public sealed class LightLayer : IDisposable
{
    /// <summary>The number of kinds of a layer, the kind 0 included.</summary>
    public const int MaxKinds = 256;

    private readonly Lighting _lighting;
    private readonly LightEffect[] _effects;
    private readonly Stack<LayerCells> _pool = [];
    private readonly ulong[] _keys = new ulong[MaxKinds];

    internal LightLayer(Lighting lighting, ILightLayerSource source, LightEffect[] effects) => (_lighting, Source, _effects) = (lighting, source, effects);

    /// <summary>Gets the emission of each kind, packed as a block channel.</summary>
    internal ushort[] Emissions { [HotPath] get; } = new ushort[MaxKinds];

    /// <summary>Gets the filter of each kind, packed as a light value.</summary>
    internal ushort[] Filters { [HotPath] get; } = new ushort[MaxKinds];

    /// <summary>Gets whether a kind emits light.</summary>
    internal bool Emits { get; private set; }

    /// <summary>Gets whether a kind takes light from the sky.</summary>
    internal bool CoversSky { get; private set; }

    /// <summary>Gets whether the layer was removed.</summary>
    public bool IsRevoked { get; internal set; }

    internal ILightLayerSource Source { get; }

    /// <summary>
    /// Tells that cells of a chunk may have changed. The light follows in the
    /// next propagation, at the stage <c>Late</c>. Call it on the loop thread.
    /// </summary>
    /// <param name="grid">The grid.</param>
    /// <param name="chunk">The chunk.</param>
    /// <param name="cells">One bit per cell, by local index: 512 words. Cells whose kind is the same cost little.</param>
    /// <exception cref="ArgumentException"><paramref name="cells"/> does not hold one bit per cell.</exception>
    /// <remarks>A chunk that loads or unloads needs no call. Once the layer is removed, it does nothing.</remarks>
    public void Update(Grid grid, Chunk chunk, ReadOnlySpan<ulong> cells)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(chunk);
        if (cells.Length != Chunk.Volume / 64) throw new ArgumentException("A chunk has one bit per cell.", nameof(cells));
        _lighting.UpdateLayer(this, grid, chunk, cells);
    }

    /// <summary>
    /// Removes the layer: the light goes back to what the blocks and the other
    /// layers make of it, from the next propagation on. Call it on the loop
    /// thread. Disposing twice does nothing.
    /// </summary>
    public void Dispose() => _lighting.RemoveLayer(this);

    /// <summary>Gets the kind of a cell; 0 once the layer is removed.</summary>
    internal byte GetKind(Chunk chunk, int index) => IsRevoked ? (byte)0 : Source.GetKind(chunk, index);

    /// <summary>Packs the effects, once it is known whether light has color.</summary>
    internal void Start(LightSourceRegistry sources)
    {
        for (int kind = 1; kind < _effects.Length; kind++)
        {
            LightEffect effect = _effects[kind];
            Emissions[kind] = sources.PackEmission(LightSourceRegistry.Pack(effect.Emission));
            Filters[kind] = sources.PackFilter(LightSourceRegistry.Pack(effect.Filter));
            _keys[kind] = ((ulong)Emissions[kind] << 16) | Filters[kind];
            Emits |= Emissions[kind] != 0;
            CoversSky |= Filters[kind] >> 12 != 0;
        }
    }

    /// <summary>Reads the cells of a chunk that loads.</summary>
    /// <returns>The cells, or <see langword="null"/> when the layer does nothing to light there.</returns>
    internal LayerCells? Read(Chunk chunk)
    {
        LayerCells cells = Create();
        if (Source.CopyKinds(chunk, cells.Kinds))
        {
            cells.Count = cells.Kinds.Length - cells.Kinds.AsSpan().Count((byte)0);
            if (cells.Count > 0) return cells;
        }

        Return(cells);
        return null;
    }

    /// <summary>Creates the cells of a chunk, all of kind 0.</summary>
    internal LayerCells Create() => _pool.TryPop(out LayerCells? cells) ? cells : new LayerCells(this);

    /// <summary>Takes back the cells of a chunk.</summary>
    internal void Return(LayerCells cells)
    {
        Array.Clear(cells.Kinds);
        cells.Count = 0;
        cells.Next = null;
        _pool.Push(cells);
    }

    /// <summary>Gets a number that stands for what the layer does to light in every cell of a chunk, the same in every session.</summary>
    internal ulong GetDigest(ReadOnlySpan<byte> kinds)
    {
        const ulong Prime = 1099511628211;
        ulong hash = 14695981039346656037;
        while (kinds.Length > 0)
        {
            // Run by run: a sea is a few of them.
            byte kind = kinds[0];
            int length = kinds.IndexOfAnyExcept(kind);
            if (length < 0) length = kinds.Length;
            hash = (hash ^ _keys[kind]) * Prime;
            hash = (hash ^ (uint)length) * Prime;
            kinds = kinds[length..];
        }

        return hash;
    }
}

/// <summary>The kinds of the cells of a chunk in one layer, and the next layer of the chunk.</summary>
/// <remarks>Written on the loop thread between passes; read by the propagation jobs.</remarks>
internal sealed class LayerCells(LightLayer layer)
{
    public LightLayer Layer { [HotPath] get; } = layer;

    /// <summary>Gets the kind of each cell, by local index.</summary>
    public byte[] Kinds { [HotPath] get; } = new byte[LightChunk.Volume];

    /// <summary>Gets or sets the number of cells whose kind is not 0.</summary>
    public int Count { get; set; }

    /// <summary>Gets or sets another layer of the same chunk.</summary>
    public LayerCells? Next { [HotPath] get; set; }

    /// <summary>Adds the emission of the layers of a cell to the one of its block: the brightest of each component.</summary>
    [HotPath]
    public static ushort AddEmission(LayerCells? cells, int index, ushort emission)
    {
        for (; cells is not null; cells = cells.Next) emission = Faces.Max(emission, cells.Layer.Emissions[cells.Kinds[index]]);
        return emission;
    }

    /// <summary>Adds the filters of the layers of a cell to the one of its block.</summary>
    [HotPath]
    public static ushort AddFilter(LayerCells? cells, int index, ushort filter)
    {
        for (; cells is not null; cells = cells.Next)
        {
            ushort added = cells.Layer.Filters[cells.Kinds[index]];
            if (added != 0) filter = Faces.Add(filter, added);
        }

        return filter;
    }

    /// <summary>Tells whether a layer takes light from the sky in a cell.</summary>
    public static bool CoversSky(LayerCells? cells, int index) => AddFilter(cells, index, 0) >> 12 != 0;

    /// <summary>Tells whether a layer of the chain has a kind that emits light.</summary>
    public static bool AnyEmits(LayerCells? cells)
    {
        for (; cells is not null; cells = cells.Next)
        {
            if (cells.Layer.Emits) return true;
        }

        return false;
    }

    /// <summary>Tells whether a layer of the chain has a kind that takes light from the sky.</summary>
    public static bool AnyCoversSky(LayerCells? cells)
    {
        for (; cells is not null; cells = cells.Next)
        {
            if (cells.Layer.CoversSky) return true;
        }

        return false;
    }

    /// <summary>Gets the highest layer of cells, from 0 to 31, that takes light from the sky in a column of blocks.</summary>
    /// <param name="cells">The layers of the chunk.</param>
    /// <param name="column">The column, by <c>x + 32 z</c>.</param>
    /// <returns>The layer, or -1.</returns>
    public static int GetTop(LayerCells? cells, int column)
    {
        for (int y = 31; y >= 0; y--)
        {
            if (CoversSky(cells, column + (1024 * y))) return y;
        }

        return -1;
    }

    /// <summary>Gets a number that stands for what the layers do to light in a chunk: 0 without a layer.</summary>
    public static ulong GetDigest(LayerCells? cells)
    {
        // A sum: the order of the layers does not matter.
        ulong digest = 0;
        for (; cells is not null; cells = cells.Next) digest += cells.Layer.GetDigest(cells.Kinds);
        return digest;
    }

    /// <summary>Gives the cells of a chain back.</summary>
    public static void Return(LayerCells? cells)
    {
        while (cells is not null)
        {
            LayerCells? next = cells.Next;
            cells.Layer.Return(cells);
            cells = next;
        }
    }
}
