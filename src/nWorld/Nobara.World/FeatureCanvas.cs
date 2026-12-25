// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>
/// Receives the blocks of one feature, by their offset from its origin. The
/// shape is built twice: first to check that the whole feature fits, against
/// the blocks that the previous stage left, then to place the part of it that
/// the chunk holds.
/// </summary>
/// <remarks>
/// Where two features cover the same cell, a block that an
/// <see cref="IFeatureShape.IsWhole"/> shape places with
/// <see cref="Place(int, int, int, uint)"/> wins, then one that another shape
/// places with it, then one placed with <see cref="PlaceIfFree"/>.
/// Between two of the same kind, the order of the features decides
/// (<see cref="Feature.Priority"/>).
/// </remarks>
[HotPath]
public ref struct FeatureCanvas
{
    internal const byte Free = 1;
    internal const byte Needed = 2;
    internal const byte Whole = 3;

    private readonly StageChunk _chunk;
    private readonly PlacedFeature _feature;
    private readonly int _minY;
    private readonly int _maxY;

    // Empty while the shape is checked.
    private readonly Span<uint> _blocks;
    private readonly Span<byte> _strengths;

    // The last chunk read: the next block is nearly always in the same one.
    private ReadOnlySpan<uint> _near;
    private ChunkCoordinate _nearChunk;

    internal FeatureCanvas(in StageChunk chunk, PlacedFeature feature, BlockCoordinate origin, int minY, int maxY, Span<uint> blocks, Span<byte> strengths)
    {
        _chunk = chunk;
        _feature = feature;
        _minY = minY;
        _maxY = maxY;
        _blocks = blocks;
        _strengths = strengths;
        Origin = origin;
    }

    /// <summary>Gets the origin of the feature: the block over the ground, or the place drawn underground.</summary>
    public BlockCoordinate Origin { get; }

    /// <summary>Gets whether the feature is already known not to fit. The rest of the shape changes nothing: it may stop there.</summary>
    public bool IsRefused { get; private set; }

    /// <summary>Places a block that the feature cannot do without: when it does not fit, nothing of the feature is placed.</summary>
    /// <param name="x">The offset along X.</param>
    /// <param name="y">The offset along Y.</param>
    /// <param name="z">The offset along Z.</param>
    /// <param name="state">The index of the state.</param>
    /// <exception cref="GenerationAccessException">The block is out of the extent, or occupies several cells and the shape is not whole.</exception>
    public void Place(int x, int y, int z, uint state) => Place(x, y, z, state, _feature.IsWhole ? Whole : Needed);

    /// <summary>Places a block where there is room for it, such as the leaves of a tree, and leaves out the others.</summary>
    /// <param name="x">The offset along X.</param>
    /// <param name="y">The offset along Y.</param>
    /// <param name="z">The offset along Z.</param>
    /// <param name="state">The index of the state.</param>
    /// <exception cref="GenerationAccessException">The block is out of the extent, or occupies several cells.</exception>
    public void PlaceIfFree(int x, int y, int z, uint state) => Place(x, y, z, state, Free);

    /// <summary>Requires a <c>&lt;Support&gt;</c> block under a block of the feature. The one under the origin is already checked.</summary>
    /// <param name="x">The offset of the block to support along X.</param>
    /// <param name="y">Its offset along Y.</param>
    /// <param name="z">Its offset along Z.</param>
    /// <exception cref="GenerationAccessException">The block to support, or the one under it, is out of the extent; one block under the origin is always in reach.</exception>
    public void RequireSupport(int x, int y, int z)
    {
        if (!_blocks.IsEmpty || IsRefused || _feature.Support is not { } support) return;
        FeatureExtent extent = _feature.Extent;
        if (!Contains(extent, x, y, z) || y - 1 < -Math.Max(extent.Down, 1)) ThrowOutside(x, y - 1, z);
        long under = (long)Origin.Y + y - 1;
        uint state = under is < int.MinValue or > int.MaxValue ? 0 : Read(new BlockCoordinate(Origin.X + x, (int)under, Origin.Z + z));
        if (!support[state]) IsRefused = true;
    }

    private static bool Contains(FeatureExtent extent, int x, int y, int z) =>
        x >= -extent.Horizontal && x <= extent.Horizontal && z >= -extent.Horizontal && z <= extent.Horizontal && y >= -extent.Down && y <= extent.Up;

    private void Place(int x, int y, int z, uint state, byte strength)
    {
        if (!Contains(_feature.Extent, x, y, z)) ThrowOutside(x, y, z);
        if (strength != Whole && _feature.IsMultiBlock[state]) ThrowPartial();
        if (IsRefused) return;
        var block = new BlockCoordinate(Origin.X + x, Origin.Y + y, Origin.Z + z);
        if (_blocks.IsEmpty)
        {
            // A feature cut by the end of the band would be as wrong as one cut by the border of a chunk.
            IsRefused = block.Y < _minY || block.Y > _maxY || (strength != Free && !_feature.Replace[Read(block)]);
            return;
        }

        if (VoxelCoordinates.ToChunk(block) != _chunk.Coordinate) return;
        int index = VoxelCoordinates.ToIndex(block);
        if (_strengths[index] >= strength || (strength == Free && !_feature.Replace[Read(block)])) return;
        _strengths[index] = strength;
        _blocks[index] = state;
    }

    private uint Read(BlockCoordinate block)
    {
        ChunkCoordinate chunk = VoxelCoordinates.ToChunk(block);
        if (_near.IsEmpty || chunk != _nearChunk)
        {
            _near = _chunk.Read(GenerationData.Blocks, chunk.X - _chunk.Coordinate.X, chunk.Y - _chunk.Coordinate.Y, chunk.Z - _chunk.Coordinate.Z);
            _nearChunk = chunk;
        }

        return _near[VoxelCoordinates.ToIndex(block)];
    }

    private readonly void ThrowOutside(int x, int y, int z) =>
        throw new GenerationAccessException($"The feature '{_feature}' uses the block at ({x}, {y}, {z}) from its origin, out of the extent of its shape: {_feature.Extent}.");

    private readonly void ThrowPartial() =>
        throw new GenerationAccessException($"The feature '{_feature}' places a block that occupies several cells: its shape must be whole, and place the block with Place.");
}
