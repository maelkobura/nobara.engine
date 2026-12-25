// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;

namespace Nobara.World;

/// <summary>A trunk, and a ball of leaves around its top.</summary>
internal sealed class TreeShape : IFeatureShape
{
    private readonly uint _log;
    private readonly uint? _leaves;
    private readonly int _minHeight;
    private readonly int _maxHeight;
    private readonly int _radius;

    public TreeShape(Schemas.FeatureTree content, IBlockRegistry blocks)
    {
        // A block that may point in six directions or more stands up.
        BlockType log = blocks.Get(content.Log);
        _log = log.DefaultState;
        if (log.TryGetProperty("orientation", out StateProperty? orientation) && orientation.IndexOf("up") is >= 0 and int up) _log = blocks.With(_log, orientation, up);
        _leaves = content.Leaves.Length > 0 ? blocks.Get(content.Leaves).DefaultState : null;
        _minHeight = content.MinHeight;
        _maxHeight = content.MaxHeight;
        _radius = content.HasRadius ? content.Radius : 2;
        Extent = _leaves is null ? new FeatureExtent(0, _maxHeight - 1, 0) : new FeatureExtent(_radius, _maxHeight - 1 + _radius, 0);
    }

    public FeatureExtent Extent { get; }

    [HotPath]
    public void Build(ref FeatureCanvas canvas, ref DerivedRandom random)
    {
        int top = random.NextInt32(_minHeight, _maxHeight + 1) - 1;
        for (int y = 0; y <= top; y++) canvas.Place(0, y, 0, _log);
        if (_leaves is not { } leaves) return;
        for (int dy = Math.Max(-_radius, 1 - top); dy <= _radius && !canvas.IsRefused; dy++)
        {
            for (int dz = -_radius; dz <= _radius; dz++)
            {
                for (int dx = -_radius; dx <= _radius; dx++)
                {
                    // The square of the radius plus a half, in integers: rounder than the radius alone.
                    if ((dx * dx) + (dy * dy) + (dz * dz) > _radius * (_radius + 1)) continue;
                    if (dx != 0 || dz != 0 || dy > 0) canvas.PlaceIfFree(dx, top + dy, dz, leaves);
                }
            }
        }
    }
}

/// <summary>An ellipsoid of blocks around a point drawn in the block of the origin.</summary>
internal sealed class EllipsoidShape : IFeatureShape
{
    /// <summary>The largest ratio between a radius of a vein and that of a ball of the same volume, for two of its axes.</summary>
    private const double Stretch = 1.25;

    private readonly uint _state;
    private readonly double _minRadius;
    private readonly double _maxRadius;
    private readonly double _volume;

    public EllipsoidShape(Schemas.FeatureBoulder content, IBlockRegistry blocks)
    {
        _state = blocks.Get(content.Block).DefaultState;
        (_minRadius, _maxRadius) = (content.MinRadius, content.MaxRadius);
        Extent = ExtentOf(_maxRadius);
    }

    public EllipsoidShape(Schemas.FeatureVein content, IBlockRegistry blocks)
    {
        // The product of the radii of an ellipsoid of this volume. The third one makes up for the draws of the two others.
        _volume = content.Size * 3 / (4 * 3.141592653589793);
        double ball = DeterministicMath.Pow(_volume, 1.0 / 3);
        _state = blocks.Get(content.Block).DefaultState;
        (_minRadius, _maxRadius) = (ball / Stretch, ball * Stretch);
        Extent = ExtentOf(ball * Stretch * Stretch);
    }

    public FeatureExtent Extent { get; }

    [HotPath]
    public void Build(ref FeatureCanvas canvas, ref DerivedRandom random)
    {
        double rx = Draw(ref random);
        double ry = Draw(ref random);
        double rz = _volume > 0 ? _volume / (rx * ry) : Draw(ref random);
        double cx = random.NextDouble() - 0.5;
        double cy = random.NextDouble() - 0.5;
        double cz = random.NextDouble() - 0.5;
        int reach = Extent.Horizontal;
        for (int y = -reach; y <= reach && !canvas.IsRefused; y++)
        {
            double dy = (y - cy) / ry;
            for (int z = -reach; z <= reach; z++)
            {
                double dz = (z - cz) / rz;
                double left = 1 - (dy * dy) - (dz * dz);
                if (left < 0) continue;
                for (int x = -reach; x <= reach; x++)
                {
                    double dx = (x - cx) / rx;
                    if (dx * dx <= left) canvas.PlaceIfFree(x, y, z, _state);
                }
            }
        }
    }

    // Half a block more: the center is anywhere in the block of the origin.
    private static FeatureExtent ExtentOf(double radius)
    {
        int reach = (int)Math.Floor(radius + 0.5);
        return new FeatureExtent(reach, reach, reach);
    }

    [HotPath]
    private double Draw(ref DerivedRandom random) => _minRadius + (random.NextDouble() * (_maxRadius - _minRadius));
}

/// <summary>A single block, which may occupy several cells.</summary>
internal sealed class PlantShape : IFeatureShape
{
    private readonly FeatureCell[] _cells;

    public PlantShape(Schemas.FeaturePlant content, FeatureShapeContext context)
    {
        _cells = [.. context.GetCells(context.Blocks.Get(content.Block).DefaultState)];
        Extent = new FeatureExtent(
            _cells.Max(c => Math.Max(Math.Abs(c.X), Math.Abs(c.Z))),
            Math.Max(0, _cells.Max(c => c.Y)),
            Math.Max(0, -_cells.Min(c => c.Y)));
    }

    public FeatureExtent Extent { get; }

    public bool IsWhole => _cells.Length > 1;

    [HotPath]
    public void Build(ref FeatureCanvas canvas, ref DerivedRandom random)
    {
        foreach (FeatureCell cell in _cells)
        {
            canvas.Place(cell.X, cell.Y, cell.Z, cell.State);
            if (cell.Y == 0) canvas.RequireSupport(cell.X, cell.Y, cell.Z);
        }
    }
}
