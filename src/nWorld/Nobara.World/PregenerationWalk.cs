// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Voxel;

namespace Nobara.World;

/// <summary>
/// Goes through the chunks of an area, column after column in a square spiral
/// around the center, each one from its top: two columns that follow each
/// other touch, so the chunks around them serve again, and the heights of a
/// column come from the chunks at its top.
/// </summary>
internal sealed class PregenerationWalk
{
    private readonly ChunkCoordinate _top;
    private readonly int _radius;
    private readonly int _height;
    private int _x;
    private int _z;
    private int _stepX = 1;
    private int _stepZ;
    private int _side = 1;
    private int _onSide;
    private int _sides;
    private int _depth;
    private long _left;

    /// <summary>Creates the walk.</summary>
    /// <param name="top">The highest chunk of the middle column.</param>
    /// <param name="radius">The radius, in chunks.</param>
    /// <param name="height">The number of chunks in a column.</param>
    public PregenerationWalk(ChunkCoordinate top, int radius, int height)
    {
        (_top, _radius, _height) = (top, radius, height);
        long columns = 0;
        long half = radius;
        for (long z = 0; z <= radius; z++)
        {
            while ((half * half) + (z * z) > (long)radius * radius) half--;
            columns += ((2 * half) + 1) * (z == 0 ? 1 : 2);
        }

        Count = _left = columns * height;
    }

    /// <summary>Gets the number of chunks.</summary>
    public long Count { get; }

    /// <summary>Gets the next chunk.</summary>
    /// <returns><see langword="false"/> after the last one.</returns>
    public bool TryNext(out ChunkCoordinate chunk)
    {
        chunk = default;
        if (_left == 0) return false;

        // The corners of the square are out of the circle.
        while (((long)_x * _x) + ((long)_z * _z) > (long)_radius * _radius) Turn();
        chunk = new ChunkCoordinate(_top.X + _x, _top.Y - _depth, _top.Z + _z);
        _left--;
        if (++_depth < _height) return true;
        _depth = 0;
        Turn();
        return true;
    }

    // Two sides of each length: 1, 1, 2, 2, 3, 3.
    private void Turn()
    {
        _x += _stepX;
        _z += _stepZ;
        if (++_onSide < _side) return;
        _onSide = 0;
        (_stepX, _stepZ) = (-_stepZ, _stepX);
        if (++_sides % 2 == 0) _side++;
    }
}
