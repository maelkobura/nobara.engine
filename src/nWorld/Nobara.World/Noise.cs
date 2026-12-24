// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>
/// A coherent noise in two or three dimensions: a value that varies smoothly
/// with the position and depends only on the position, the settings, and the
/// seed. It gives the same bits on every processor, at any distance from the
/// origin, for one point or for a whole block of points.
/// </summary>
/// <remarks>
/// <para>
/// A noise is immutable: create it once, when the generator loads, and share it
/// between threads. Creating it allocates; evaluating it does not.
/// </para>
/// <para>
/// Positions are in blocks, from -2⁴⁰ to 2⁴⁰ on each axis. The noise does not
/// repeat in this range. Outside of it, and for <c>NaN</c>, the value is not
/// specified.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// var hills = new Noise(new NoiseSettings { Frequency = 0.01, Octaves = 4, Amplitude = 24 }, seed.Derive("example.hills"));
/// double height = 64 + hills.Evaluate(x, z);
/// </code>
/// </example>
public sealed class Noise
{
    // Positions in the lattice are fixed-point numbers with 40 bits after the point:
    // products and sums are exact, so the distance from the origin changes nothing.
    private const int FractionBits = 40;
    private const double One = 1099511627776;
    private const long FractionMask = (1L << FractionBits) - 1;

    // From a cell of squares or cubes to a cell of triangles or tetrahedra, and back.
    private const double Skew2 = 0.36602540378443865;
    private const double Unskew2 = 0.2113248654051871;
    private const double Skew3 = 1.0 / 3;
    private const double Unskew3 = 1.0 / 6;

    // The inverse of the largest sum of the contributions around a point, rounded down.
    private const double PerlinScale2 = 1.5132;
    private const double PerlinScale3 = 0.9649;
    private const double SimplexScale2 = 100.04;
    private const double SimplexScale3 = 76.88;

    /// <summary>Eight directions of length 1, none along an axis or a diagonal.</summary>
    private static readonly ImmutableArray<double> Gradients2 =
    [
        0.9238795325112867, 0.3826834323650898, 0.3826834323650898, 0.9238795325112867,
        -0.3826834323650898, 0.9238795325112867, -0.9238795325112867, 0.3826834323650898,
        -0.9238795325112867, -0.3826834323650898, -0.3826834323650898, -0.9238795325112867,
        0.3826834323650898, -0.9238795325112867, 0.9238795325112867, -0.3826834323650898,
    ];

    /// <summary>The directions from the center of a cube to the middle of its twelve edges.</summary>
    private static readonly ImmutableArray<double> Gradients3 =
    [
        1, 1, 0, -1, 1, 0, 1, -1, 0, -1, -1, 0,
        1, 0, 1, -1, 0, 1, 1, 0, -1, -1, 0, -1,
        0, 1, 1, 0, -1, 1, 0, 1, -1, 0, -1, -1,
    ];

    private readonly Octave[] _octaves;

    /// <summary>Creates a noise.</summary>
    /// <param name="settings">The shape of the noise.</param>
    /// <param name="seed">The seed, derived for this noise: two noises with the same seed look alike.</param>
    /// <exception cref="ArgumentException">A setting is out of its range, or an octave has a frequency out of range.</exception>
    public Noise(NoiseSettings settings, GenerationSeed seed)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Check(settings.Algorithm is NoiseAlgorithm.Perlin or NoiseAlgorithm.Simplex or NoiseAlgorithm.Value, nameof(NoiseSettings.Algorithm), "is unknown");
        Check(settings.Octaves is >= 1 and <= NoiseSettings.MaxOctaves, nameof(NoiseSettings.Octaves), $"must be from 1 to {NoiseSettings.MaxOctaves}");
        Check(settings.Lacunarity > 0 && double.IsFinite(settings.Lacunarity), nameof(NoiseSettings.Lacunarity), "must be finite and above 0");
        Check(settings.Persistence >= 0 && double.IsFinite(settings.Persistence), nameof(NoiseSettings.Persistence), "must be finite and 0 or more");
        Check(double.IsFinite(settings.Amplitude), nameof(NoiseSettings.Amplitude), "must be finite");

        double total = 0;
        double weight = 1;
        for (int i = 0; i < settings.Octaves; i++)
        {
            total += weight;
            weight *= settings.Persistence;
        }

        Check(double.IsFinite(total), nameof(NoiseSettings.Persistence), "is too large for this number of octaves");

        Settings = settings;
        _octaves = new Octave[settings.Octaves];
        double frequency = settings.Frequency;
        weight = 1;
        for (int i = 0; i < _octaves.Length; i++)
        {
            Check(
                frequency is >= NoiseSettings.MinFrequency and <= NoiseSettings.MaxFrequency,
                nameof(NoiseSettings.Frequency),
                "must be from 2^-32 to 2^20 in every octave");
            _octaves[i] = new Octave(settings.Algorithm, frequency, settings.Amplitude * (weight / total), seed.Derive((ulong)i));
            frequency *= settings.Lacunarity;
            weight *= settings.Persistence;
        }
    }

    /// <summary>Gets the settings of the noise.</summary>
    public NoiseSettings Settings { get; }

    /// <summary>Calculates the noise in two dimensions, at a point of a horizontal plane.</summary>
    /// <param name="x">The position along X, in blocks.</param>
    /// <param name="z">The position along Z, in blocks.</param>
    /// <returns>A value between minus <see cref="NoiseSettings.Amplitude"/> and <see cref="NoiseSettings.Amplitude"/>.</returns>
    [HotPath]
    public double Evaluate(double x, double z)
    {
        double value = 0;
        foreach (ref readonly Octave octave in _octaves.AsSpan())
        {
            double noise;
            if (octave.IsSimplex)
            {
                noise = Simplex2(
                    octave.Seed,
                    Scale(x, octave.Skewed2) + Scale(z, octave.Shared2) + octave.OffsetX,
                    Scale(x, octave.Shared2) + Scale(z, octave.Skewed2) + octave.OffsetZ);
            }
            else
            {
                Int128 px = Scale(x, octave.Step) + octave.OffsetX;
                Segment segment = Segment2(octave, Cell(px), new Plane2(octave, Scale(z, octave.Step) + octave.OffsetZ));
                noise = segment.At(Fraction(px));
            }

            value += octave.Amplitude * noise;
        }

        return value;
    }

    /// <summary>Calculates the noise in three dimensions, at a point.</summary>
    /// <param name="x">The position along X, in blocks.</param>
    /// <param name="y">The position along Y, in blocks.</param>
    /// <param name="z">The position along Z, in blocks.</param>
    /// <returns>A value between minus <see cref="NoiseSettings.Amplitude"/> and <see cref="NoiseSettings.Amplitude"/>.</returns>
    [HotPath]
    public double Evaluate(double x, double y, double z)
    {
        double value = 0;
        foreach (ref readonly Octave octave in _octaves.AsSpan())
        {
            double noise;
            if (octave.IsSimplex)
            {
                Int128 sharedX = Scale(x, octave.Shared3);
                Int128 sharedY = Scale(y, octave.Shared3);
                Int128 sharedZ = Scale(z, octave.Shared3);
                noise = Simplex3(
                    octave.Seed,
                    Scale(x, octave.Skewed3) + sharedY + sharedZ + octave.OffsetX,
                    sharedX + Scale(y, octave.Skewed3) + sharedZ + octave.OffsetY,
                    sharedX + sharedY + Scale(z, octave.Skewed3) + octave.OffsetZ);
            }
            else
            {
                Int128 px = Scale(x, octave.Step) + octave.OffsetX;
                var row = new Row3(octave, Scale(y, octave.Step) + octave.OffsetY, Scale(z, octave.Step) + octave.OffsetZ);
                noise = Segment3(octave, Cell(px), row).At(Fraction(px));
            }

            value += octave.Amplitude * noise;
        }

        return value;
    }

    /// <summary>
    /// Calculates the noise in two dimensions over a rectangle of a horizontal
    /// plane. Each value has the bits that <see cref="Evaluate(double, double)"/>
    /// gives at the same point, at a lower cost.
    /// </summary>
    /// <param name="values">Receives the values, X varying first, then Z. Its length is the number of points.</param>
    /// <param name="x">The block of the first point along X.</param>
    /// <param name="z">The block of the first point along Z.</param>
    /// <param name="sizeX">The number of points along X, at least 1.</param>
    /// <param name="sizeZ">The number of points along Z, at least 1.</param>
    /// <param name="spacing">The distance between two neighboring points, in blocks, at least 1.</param>
    /// <exception cref="ArgumentOutOfRangeException">A size or the spacing is less than 1.</exception>
    /// <exception cref="ArgumentException">The length of <paramref name="values"/> is not the number of points.</exception>
    [HotPath]
    public void Fill(Span<double> values, int x, int z, int sizeX, int sizeZ, int spacing = 1)
    {
        CheckSizes(values.Length, sizeX, 1, sizeZ, spacing);
        values.Clear();
        foreach (ref readonly Octave octave in _octaves.AsSpan())
        {
            int index = 0;
            for (int row = 0; row < sizeZ; row++)
            {
                Span<double> line = values.Slice(index, sizeX);
                index += sizeX;
                long pz = z + ((long)row * spacing);
                if (octave.IsSimplex)
                {
                    Int128 u = Scale(x, octave.Skewed2) + Scale(pz, octave.Shared2) + octave.OffsetX;
                    Int128 v = Scale(x, octave.Shared2) + Scale(pz, octave.Skewed2) + octave.OffsetZ;
                    Int128 stepU = Scale(spacing, octave.Skewed2);
                    Int128 stepV = Scale(spacing, octave.Shared2);
                    for (int i = 0; i < line.Length; i++)
                    {
                        line[i] += octave.Amplitude * Simplex2(octave.Seed, u, v);
                        u += stepU;
                        v += stepV;
                    }

                    continue;
                }

                var plane = new Plane2(octave, Scale(pz, octave.Step) + octave.OffsetZ);
                Int128 px = Scale(x, octave.Step) + octave.OffsetX;
                Int128 step = Scale(spacing, octave.Step);
                long cell = Cell(px);
                Segment segment = Segment2(octave, cell, plane);
                for (int i = 0; i < line.Length; i++)
                {
                    if (Cell(px) != cell)
                    {
                        cell = Cell(px);
                        segment = Segment2(octave, cell, plane);
                    }

                    line[i] += octave.Amplitude * segment.At(Fraction(px));
                    px += step;
                }
            }
        }
    }

    /// <summary>
    /// Calculates the noise in three dimensions over a box. Each value has the
    /// bits that <see cref="Evaluate(double, double, double)"/> gives at the
    /// same point, at a lower cost.
    /// </summary>
    /// <param name="values">Receives the values, X varying first, then Z, then Y, the order of the blocks of a chunk. Its length is the number of points.</param>
    /// <param name="origin">The block of the first point.</param>
    /// <param name="sizeX">The number of points along X, at least 1.</param>
    /// <param name="sizeY">The number of points along Y, at least 1.</param>
    /// <param name="sizeZ">The number of points along Z, at least 1.</param>
    /// <param name="spacing">The distance between two neighboring points, in blocks, at least 1.</param>
    /// <exception cref="ArgumentOutOfRangeException">A size or the spacing is less than 1.</exception>
    /// <exception cref="ArgumentException">The length of <paramref name="values"/> is not the number of points.</exception>
    [HotPath]
    public void Fill(Span<double> values, BlockCoordinate origin, int sizeX, int sizeY, int sizeZ, int spacing = 1)
    {
        CheckSizes(values.Length, sizeX, sizeY, sizeZ, spacing);
        values.Clear();
        foreach (ref readonly Octave octave in _octaves.AsSpan())
        {
            int index = 0;
            for (int layer = 0; layer < sizeY; layer++)
            {
                long py = origin.Y + ((long)layer * spacing);
                for (int row = 0; row < sizeZ; row++)
                {
                    long pz = origin.Z + ((long)row * spacing);
                    Span<double> line = values.Slice(index, sizeX);
                    index += sizeX;
                    if (octave.IsSimplex)
                    {
                        FillSimplexLine(line, octave, origin.X, py, pz, spacing);
                    }
                    else
                    {
                        FillLatticeLine(line, octave, origin.X, py, pz, spacing);
                    }
                }
            }
        }
    }

    /// <summary>Calculates the noise in three dimensions at every block of a chunk.</summary>
    /// <param name="values">Receives the values, in the order of the blocks of a chunk (<see cref="VoxelCoordinates.ToIndex(LocalBlockCoordinate)"/>). Its length is <see cref="VoxelCoordinates.ChunkVolume"/>.</param>
    /// <param name="chunk">The coordinate of the chunk.</param>
    /// <exception cref="ArgumentException">The length of <paramref name="values"/> is not the number of blocks of a chunk.</exception>
    [HotPath]
    public void FillChunk(Span<double> values, ChunkCoordinate chunk)
    {
        const int size = VoxelCoordinates.ChunkSize;
        Fill(values, new BlockCoordinate(chunk.X * size, chunk.Y * size, chunk.Z * size), size, size, size);
    }

    [HotPath]
    private static void FillSimplexLine(Span<double> line, in Octave octave, long x, long y, long z, int spacing)
    {
        Int128 sharedX = Scale(x, octave.Shared3);
        Int128 sharedY = Scale(y, octave.Shared3);
        Int128 sharedZ = Scale(z, octave.Shared3);
        Int128 u = Scale(x, octave.Skewed3) + sharedY + sharedZ + octave.OffsetX;
        Int128 v = sharedX + Scale(y, octave.Skewed3) + sharedZ + octave.OffsetY;
        Int128 w = sharedX + sharedY + Scale(z, octave.Skewed3) + octave.OffsetZ;
        Int128 stepU = Scale(spacing, octave.Skewed3);
        Int128 stepShared = Scale(spacing, octave.Shared3);
        for (int i = 0; i < line.Length; i++)
        {
            line[i] += octave.Amplitude * Simplex3(octave.Seed, u, v, w);
            u += stepU;
            v += stepShared;
            w += stepShared;
        }
    }

    [HotPath]
    private static void FillLatticeLine(Span<double> line, in Octave octave, long x, long y, long z, int spacing)
    {
        var row = new Row3(octave, Scale(y, octave.Step) + octave.OffsetY, Scale(z, octave.Step) + octave.OffsetZ);
        Int128 px = Scale(x, octave.Step) + octave.OffsetX;
        Int128 step = Scale(spacing, octave.Step);
        long cell = Cell(px);
        Segment segment = Segment3(octave, cell, row);
        for (int i = 0; i < line.Length; i++)
        {
            if (Cell(px) != cell)
            {
                cell = Cell(px);
                segment = Segment3(octave, cell, row);
            }

            line[i] += octave.Amplitude * segment.At(Fraction(px));
            px += step;
        }
    }

    private static void Check(bool condition, string setting, string message)
    {
        if (!condition)
        {
            throw new ArgumentException($"The setting {setting} of a noise {message}.", "settings");
        }
    }

    [HotPath]
    private static void CheckSizes(int length, int sizeX, int sizeY, int sizeZ, int spacing)
    {
        if (sizeX < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(sizeX), sizeX, "The size must be at least 1.");
        }

        if (sizeY < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(sizeY), sizeY, "The size must be at least 1.");
        }

        if (sizeZ < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(sizeZ), sizeZ, "The size must be at least 1.");
        }

        if (spacing < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(spacing), spacing, "The spacing must be at least 1.");
        }

        if ((Int128)sizeX * sizeY * sizeZ != length)
        {
            throw new ArgumentException("The length of the values must be the number of points.", "values");
        }
    }

    /// <summary>Converts a position to the lattice, without error.</summary>
    [HotPath]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Int128 Scale(long position, long step) => Math.BigMul(position, step);

    /// <summary>
    /// Converts a position to the lattice. The whole blocks are converted apart,
    /// without error; the fraction of a block is rounded to the nearest value.
    /// </summary>
    [HotPath]
    private static Int128 Scale(double position, long step)
    {
        double whole = Math.Floor(position);
        Int128 scaled = Math.BigMul((long)whole, step);
        double fraction = position - whole;
        return fraction == 0 ? scaled : scaled + (long)Math.Floor((fraction * step) + 0.5);
    }

    [HotPath]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long Cell(Int128 position) => (long)(position >> FractionBits);

    [HotPath]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double Fraction(Int128 position) => ((long)position & FractionMask) * (1 / One);

    [HotPath]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Hash(ulong hash, long cell) => GenerationSeed.Mix(hash + (ulong)cell);

    /// <summary>The part of a cell of squares that a line along X crosses.</summary>
    [HotPath]
    private static Segment Segment2(in Octave octave, long cell, in Plane2 plane)
    {
        Corner2(octave, Hash(plane.Near, cell), plane.Z, out double slope00, out double value00);
        Corner2(octave, Hash(plane.Near, cell + 1), plane.Z, out double slope10, out double value10);
        Corner2(octave, Hash(plane.Far, cell), plane.Z - 1, out double slope01, out double value01);
        Corner2(octave, Hash(plane.Far, cell + 1), plane.Z - 1, out double slope11, out double value11);
        return new Segment(
            Mix(slope00, slope01, plane.Weight),
            Mix(value00, value01, plane.Weight),
            Mix(slope10, slope11, plane.Weight),
            Mix(value10, value11, plane.Weight));
    }

    /// <summary>The part of a cell of cubes that a line along X crosses.</summary>
    [HotPath]
    private static Segment Segment3(in Octave octave, long cell, in Row3 row)
    {
        Face(octave, cell, row, out double leftSlope, out double leftValue);
        Face(octave, cell + 1, row, out double rightSlope, out double rightValue);
        return new Segment(leftSlope, leftValue, rightSlope, rightValue);
    }

    [HotPath]
    private static void Face(in Octave octave, long cell, in Row3 row, out double slope, out double value)
    {
        Corner3(octave, Hash(row.Hash00, cell), row.Y, row.Z, out double slope00, out double value00);
        Corner3(octave, Hash(row.Hash10, cell), row.Y - 1, row.Z, out double slope10, out double value10);
        Corner3(octave, Hash(row.Hash01, cell), row.Y, row.Z - 1, out double slope01, out double value01);
        Corner3(octave, Hash(row.Hash11, cell), row.Y - 1, row.Z - 1, out double slope11, out double value11);
        slope = Mix(Mix(slope00, slope10, row.WeightY), Mix(slope01, slope11, row.WeightY), row.WeightZ);
        value = Mix(Mix(value00, value10, row.WeightY), Mix(value01, value11, row.WeightY), row.WeightZ);
    }

    /// <summary>What a corner of a square gives along X: a slope from the corner, and a value at its X.</summary>
    [HotPath]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Corner2(in Octave octave, ulong hash, double z, out double slope, out double value)
    {
        if (octave.IsValue)
        {
            (slope, value) = (0, LatticeValue(hash));
            return;
        }

        int gradient = Gradient2(hash);
        slope = Gradients2[gradient] * PerlinScale2;
        value = Gradients2[gradient + 1] * z * PerlinScale2;
    }

    /// <summary>What a corner of a cube gives along X: a slope from the corner, and a value at its X.</summary>
    [HotPath]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Corner3(in Octave octave, ulong hash, double y, double z, out double slope, out double value)
    {
        if (octave.IsValue)
        {
            (slope, value) = (0, LatticeValue(hash));
            return;
        }

        int gradient = Gradient3(hash);
        slope = Gradients3[gradient] * PerlinScale3;
        value = ((Gradients3[gradient + 1] * y) + (Gradients3[gradient + 2] * z)) * PerlinScale3;
    }

    /// <summary>A random value from -1 included to 1 excluded.</summary>
    [HotPath]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double LatticeValue(ulong hash) => ((long)hash >> 11) * (1.0 / 4503599627370496);

    [HotPath]
    private static double Simplex2(ulong seed, Int128 u, Int128 v)
    {
        long cellU = Cell(u);
        long cellV = Cell(v);
        double fractionU = Fraction(u);
        double fractionV = Fraction(v);
        double unskew = (fractionU + fractionV) * Unskew2;
        double x = fractionU - unskew;
        double z = fractionV - unskew;
        int middle = fractionU > fractionV ? 1 : 0;

        double sum = Contribution2(seed, cellU, cellV, x, z);
        sum += Contribution2(seed, cellU + middle, cellV + 1 - middle, x - middle + Unskew2, z - (1 - middle) + Unskew2);
        sum += Contribution2(seed, cellU + 1, cellV + 1, x - 1 + (2 * Unskew2), z - 1 + (2 * Unskew2));
        return sum * SimplexScale2;
    }

    [HotPath]
    private static double Simplex3(ulong seed, Int128 u, Int128 v, Int128 w)
    {
        long cellU = Cell(u);
        long cellV = Cell(v);
        long cellW = Cell(w);
        double fractionU = Fraction(u);
        double fractionV = Fraction(v);
        double fractionW = Fraction(w);
        double unskew = (fractionU + fractionV + fractionW) * Unskew3;
        double x = fractionU - unskew;
        double y = fractionV - unskew;
        double z = fractionW - unskew;

        // The second corner is one step along the largest coordinate, the third is one step along the two largest.
        bool uv = fractionU >= fractionV;
        bool uw = fractionU >= fractionW;
        bool vw = fractionV >= fractionW;
        int firstU = uv && uw ? 1 : 0;
        int firstV = !uv && vw ? 1 : 0;
        int firstW = 1 - firstU - firstV;
        int secondU = uv || uw ? 1 : 0;
        int secondV = !uv || vw ? 1 : 0;
        int secondW = 2 - secondU - secondV;

        double sum = Contribution3(seed, cellU, cellV, cellW, x, y, z);
        sum += Contribution3(
            seed,
            cellU + firstU,
            cellV + firstV,
            cellW + firstW,
            x - firstU + Unskew3,
            y - firstV + Unskew3,
            z - firstW + Unskew3);
        sum += Contribution3(
            seed,
            cellU + secondU,
            cellV + secondV,
            cellW + secondW,
            x - secondU + (2 * Unskew3),
            y - secondV + (2 * Unskew3),
            z - secondW + (2 * Unskew3));
        sum += Contribution3(
            seed,
            cellU + 1,
            cellV + 1,
            cellW + 1,
            x - 1 + (3 * Unskew3),
            y - 1 + (3 * Unskew3),
            z - 1 + (3 * Unskew3));
        return sum * SimplexScale3;
    }

    /// <summary>What a corner of a triangle gives at a point relative to it: nothing beyond the opposite side.</summary>
    [HotPath]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double Contribution2(ulong seed, long cellU, long cellV, double x, double z)
    {
        double fade = 0.5 - (x * x) - (z * z);
        if (fade <= 0)
        {
            return 0;
        }

        int gradient = Gradient2(Hash(Hash(seed, cellV), cellU));
        fade *= fade;
        return fade * fade * ((Gradients2[gradient] * x) + (Gradients2[gradient + 1] * z));
    }

    /// <summary>What a corner of a tetrahedron gives at a point relative to it: nothing beyond the opposite side.</summary>
    [HotPath]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double Contribution3(ulong seed, long cellU, long cellV, long cellW, double x, double y, double z)
    {
        double fade = 0.5 - (x * x) - (y * y) - (z * z);
        if (fade <= 0)
        {
            return 0;
        }

        int gradient = Gradient3(Hash(Hash(Hash(seed, cellV), cellW), cellU));
        fade *= fade;
        return fade * fade * ((Gradients3[gradient] * x) + (Gradients3[gradient + 1] * y) + (Gradients3[gradient + 2] * z));
    }

    [HotPath]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Gradient2(ulong hash) => (int)(hash >> 61) * 2;

    [HotPath]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Gradient3(ulong hash) => (int)(((hash >> 32) * 12) >> 32) * 3;

    [HotPath]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double Mix(double start, double end, double weight) => start + ((end - start) * weight);

    /// <summary>One octave, with its steps in the lattice for one block.</summary>
    private readonly struct Octave
    {
        public Octave(NoiseAlgorithm algorithm, double frequency, double amplitude, GenerationSeed seed)
        {
            IsSimplex = algorithm == NoiseAlgorithm.Simplex;
            IsValue = algorithm == NoiseAlgorithm.Value;
            Amplitude = amplitude;
            Seed = seed.Value;
            Step = ToFixed(frequency);
            Skewed2 = ToFixed(frequency * (1 + Skew2));
            Shared2 = ToFixed(frequency * Skew2);
            Skewed3 = ToFixed(frequency * (1 + Skew3));
            Shared3 = ToFixed(frequency * Skew3);

            // The lattices of the octaves do not meet at the origin, where a gradient noise would always be 0.
            DerivedRandom random = seed.CreateRandom();
            OffsetX = (long)(random.NextUInt64() >> (64 - FractionBits));
            OffsetY = (long)(random.NextUInt64() >> (64 - FractionBits));
            OffsetZ = (long)(random.NextUInt64() >> (64 - FractionBits));
        }

        public bool IsSimplex { get; }

        public bool IsValue { get; }

        public double Amplitude { get; }

        public ulong Seed { get; }

        public long Step { get; }

        public long Skewed2 { get; }

        public long Shared2 { get; }

        public long Skewed3 { get; }

        public long Shared3 { get; }

        public long OffsetX { get; }

        public long OffsetY { get; }

        public long OffsetZ { get; }

        private static long ToFixed(double value) => (long)Math.Floor((value * One) + 0.5);
    }

    /// <summary>What the points of a line along X share, in two dimensions.</summary>
    [HotPath]
    private readonly struct Plane2
    {
        public Plane2(in Octave octave, Int128 z)
        {
            long cell = Cell(z);
            Near = Hash(octave.Seed, cell);
            Far = Hash(octave.Seed, cell + 1);
            Z = Fraction(z);
            Weight = DeterministicMath.Fade(Z);
        }

        public ulong Near { get; }

        public ulong Far { get; }

        public double Z { get; }

        public double Weight { get; }
    }

    /// <summary>What the points of a line along X share, in three dimensions.</summary>
    [HotPath]
    private readonly struct Row3
    {
        public Row3(in Octave octave, Int128 y, Int128 z)
        {
            long cellY = Cell(y);
            long cellZ = Cell(z);
            ulong bottom = Hash(octave.Seed, cellY);
            ulong top = Hash(octave.Seed, cellY + 1);
            Hash00 = Hash(bottom, cellZ);
            Hash10 = Hash(top, cellZ);
            Hash01 = Hash(bottom, cellZ + 1);
            Hash11 = Hash(top, cellZ + 1);
            Y = Fraction(y);
            Z = Fraction(z);
            WeightY = DeterministicMath.Fade(Y);
            WeightZ = DeterministicMath.Fade(Z);
        }

        public ulong Hash00 { get; }

        public ulong Hash10 { get; }

        public ulong Hash01 { get; }

        public ulong Hash11 { get; }

        public double Y { get; }

        public double Z { get; }

        public double WeightY { get; }

        public double WeightZ { get; }
    }

    /// <summary>
    /// The noise along X inside one cell: each end gives a line, and the point
    /// passes smoothly from the first line to the second.
    /// </summary>
    [HotPath]
    private readonly struct Segment(double leftSlope, double leftValue, double rightSlope, double rightValue)
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public double At(double x) =>
            Mix((leftSlope * x) + leftValue, (rightSlope * (x - 1)) + rightValue, DeterministicMath.Fade(x));
    }
}
