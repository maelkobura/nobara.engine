// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using Nobara.Core.Resources;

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

    /// <summary>Reads a <c>&lt;Noise&gt;</c> of a resource, for the decoder of a generator module. What the element does not give keeps its default.</summary>
    /// <param name="resource">The resource being decoded, which an error names.</param>
    /// <param name="content">The message.</param>
    /// <returns>The settings, which <see cref="Noise"/> accepts.</returns>
    /// <exception cref="WorldLoadException">A setting is out of its range, which an override can cause after the build.</exception>
    public static NoiseSettings Read(ResourceData resource, Schemas.Noise content)
    {
        ArgumentNullException.ThrowIfNull(resource);
        ArgumentNullException.ThrowIfNull(content);
        NoiseSettings settings = Convert(content);
        return settings.FindProblem() is { } problem
            ? throw new WorldLoadException([new WorldProblem(resource.ObjectId, $"the {problem.Setting.ToLowerInvariant()} of a noise {problem.Message}", resource.Source)])
            : settings;
    }

    /// <summary>Converts a message, without checking its values.</summary>
    internal static NoiseSettings Convert(Schemas.Noise content)
    {
        var defaults = new NoiseSettings();
        return new NoiseSettings
        {
            Algorithm = content.Type switch
            {
                Schemas.NoiseType.Perlin => NoiseAlgorithm.Perlin,
                Schemas.NoiseType.Simplex => NoiseAlgorithm.Simplex,
                Schemas.NoiseType.Value => NoiseAlgorithm.Value,
                _ => (NoiseAlgorithm)(-1),
            },
            Frequency = content.HasFrequency ? content.Frequency : defaults.Frequency,
            Octaves = content.HasOctaves ? content.Octaves : defaults.Octaves,
            Lacunarity = content.HasLacunarity ? content.Lacunarity : defaults.Lacunarity,
            Persistence = content.HasPersistence ? content.Persistence : defaults.Persistence,
            Amplitude = content.HasAmplitude ? content.Amplitude : defaults.Amplitude,
        };
    }

    /// <summary>Finds the first setting out of its range, or <see langword="null"/>.</summary>
    internal (string Setting, string Message)? FindProblem()
    {
        if (Algorithm is not (NoiseAlgorithm.Perlin or NoiseAlgorithm.Simplex or NoiseAlgorithm.Value))
        {
            return (nameof(Algorithm), "is unknown");
        }

        if (Octaves is < 1 or > MaxOctaves)
        {
            return (nameof(Octaves), $"must be from 1 to {MaxOctaves}");
        }

        if (!(Lacunarity > 0 && double.IsFinite(Lacunarity)))
        {
            return (nameof(Lacunarity), "must be finite and above 0");
        }

        if (!(Persistence >= 0 && double.IsFinite(Persistence)))
        {
            return (nameof(Persistence), "must be finite and 0 or more");
        }

        if (!double.IsFinite(Amplitude))
        {
            return (nameof(Amplitude), "must be finite");
        }

        if (!double.IsFinite(TotalWeight()))
        {
            return (nameof(Persistence), "is too large for this number of octaves");
        }

        double frequency = Frequency;
        for (int i = 0; i < Octaves; i++)
        {
            if (frequency is not (>= MinFrequency and <= MaxFrequency))
            {
                return (nameof(Frequency), "must be from 2^-32 to 2^20 in every octave");
            }

            frequency *= Lacunarity;
        }

        return null;
    }

    /// <summary>Calculates the sum of the weights of the octaves, the first weighing 1.</summary>
    internal double TotalWeight()
    {
        double total = 0;
        double weight = 1;
        for (int i = 0; i < Octaves; i++)
        {
            total += weight;
            weight *= Persistence;
        }

        return total;
    }
}
