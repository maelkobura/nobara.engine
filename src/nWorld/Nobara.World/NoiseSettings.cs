// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.World;

/// <summary>
/// The shape of a <see cref="Noise"/>: the algorithm, and the octaves added
/// together, each finer and weaker than the one before.
/// </summary>
public sealed record NoiseSettings
{
    /// <summary>The smallest frequency of an octave: 2⁻³².</summary>
    public const double MinFrequency = 1.0 / 4294967296;

    /// <summary>The largest frequency of an octave: 2²⁰.</summary>
    public const double MaxFrequency = 1048576;

    /// <summary>The largest number of octaves.</summary>
    public const int MaxOctaves = 16;

    /// <summary>Gets the algorithm. The default is <see cref="NoiseAlgorithm.Perlin"/>.</summary>
    public NoiseAlgorithm Algorithm { get; init; }

    /// <summary>
    /// Gets the frequency of the first octave, in cells of the lattice per
    /// block: 0.01 gives shapes of about 100 blocks. From
    /// <see cref="MinFrequency"/> to <see cref="MaxFrequency"/>; the default is 0.01.
    /// </summary>
    public double Frequency { get; init; } = 0.01;

    /// <summary>Gets the number of octaves, from 1 to <see cref="MaxOctaves"/>. The default is 1.</summary>
    public int Octaves { get; init; } = 1;

    /// <summary>
    /// Gets the factor from the frequency of an octave to that of the next,
    /// above 0. The default is 2. The frequency of every octave stays between
    /// <see cref="MinFrequency"/> and <see cref="MaxFrequency"/>.
    /// </summary>
    public double Lacunarity { get; init; } = 2;

    /// <summary>Gets the factor from the amplitude of an octave to that of the next, 0 or more. The default is 0.5.</summary>
    public double Persistence { get; init; } = 0.5;

    /// <summary>
    /// Gets the largest distance of the sum of the octaves from 0. The noise
    /// stays between minus this value and this value whatever the number of
    /// octaves. The default is 1; a negative value turns the noise upside down.
    /// </summary>
    public double Amplitude { get; init; } = 1;
}
