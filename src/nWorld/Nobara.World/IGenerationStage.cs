// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using Nobara.Core;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>
/// One step of the generation of a chunk: the shape of the terrain, its
/// surface, its caves, its trees. A chunk goes through the stages of its
/// generator in order, and enters the world after the last one.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Run"/> is called from several worker threads at once, for
/// different chunks: a stage keeps no state that it changes. What it needs
/// (noises, seeds, indices of blocks) is prepared when it is created.
/// </para>
/// <para>
/// The result depends on the seed, the position, and what the stage reads
/// through the chunk, never on the order in which the chunks are generated.
/// The analyzers check the code of its assembly, which is marked
/// <c>[assembly: DeterministicGeneration]</c>.
/// </para>
/// </remarks>
[DeterministicGeneration]
public interface IGenerationStage
{
    /// <summary>Generates its part of a chunk.</summary>
    /// <param name="chunk">The chunk, as the previous stages left it, and the chunks around it.</param>
    [HotPath]
    void Run(in StageChunk chunk);
}

/// <summary>What a stage reads and writes, and how far around a chunk it reads.</summary>
/// <remarks>
/// A stage that reads <c>n</c> chunks around makes nWorld bring them to the
/// previous stage first, even when nobody asked for them: keep the radii
/// small, and put the stages that read far as early as possible.
/// </remarks>
public sealed class StageOptions
{
    /// <summary>The largest radius of a stage, in chunks.</summary>
    public const int MaxRadius = 4;

    /// <summary>Gets how far the stage reads along X and Z, in chunks: 0 reads its own chunk only, 1 the chunks that touch it.</summary>
    public int HorizontalRadius { get; init; }

    /// <summary>Gets how far the stage reads along Y, in chunks.</summary>
    public int VerticalRadius { get; init; }

    /// <summary>Gets what the stage reads in its chunk and around it. What it only reads in its own chunk and also writes may be left out.</summary>
    public IReadOnlyList<GenerationData> Reads { get; init; } = [];

    /// <summary>Gets what the stage writes in its own chunk, at least one.</summary>
    public IReadOnlyList<GenerationData> Writes { get; init; } = [];
}

/// <summary>What a stage is created with, once for each dimension of a world session.</summary>
public sealed class StageContext
{
    internal StageContext(DimensionGeneration dimension, string name)
    {
        Dimension = dimension;
        Name = name;
        StageSeed = dimension.Seed.Derive(name);
    }

    /// <summary>Gets the dimension: its generator, its seed, and its band.</summary>
    public DimensionGeneration Dimension { get; }

    /// <summary>Gets the name of the stage.</summary>
    public string Name { get; }

    /// <summary>Gets the seed of the stage, derived from that of the dimension and from the name of the stage: its draws have nothing to do with those of the others.</summary>
    public GenerationSeed StageSeed { get; }
}

/// <summary>How a dimension is generated during a world session.</summary>
/// <remarks>Instances are immutable: any thread reads them.</remarks>
public sealed class DimensionGeneration
{
    internal DimensionGeneration(DimensionId dimension, Generator generator, GenerationSeed seed, int minY, int maxY) =>
        (Dimension, Generator, Seed, MinY, MaxY) = (dimension, generator, seed, minY, maxY);

    /// <summary>Gets the dimension.</summary>
    public DimensionId Dimension { get; }

    /// <summary>Gets its generator.</summary>
    public Generator Generator { get; }

    /// <summary>Gets its seed. It never leaves the server.</summary>
    public GenerationSeed Seed { get; }

    /// <summary>Gets the height of the lowest blocks that the stages fill; everything under them is <see cref="Generator.Fill"/>.</summary>
    public int MinY { get; }

    /// <summary>Gets the height of the highest blocks that the stages fill; everything above them is air.</summary>
    public int MaxY { get; }

    /// <summary>
    /// Gets the biomes that the generator chooses and the values of its axes,
    /// at any position, or <see langword="null"/> when it has no
    /// <see cref="Generator.Selector"/> or no biome to choose.
    /// </summary>
    public BiomeSampler? Biomes { get; internal set; }

    /// <summary>Gets the seed of the world, for what two dimensions share.</summary>
    internal GenerationSeed WorldSeed { get; init; }

    /// <summary>Gets or sets what decides the structures, or <see langword="null"/> without a stage for them.</summary>
    internal StructurePlanner? Structures { get; set; }

    /// <summary>Gets what gives the structures that the saved world has started.</summary>
    internal Func<ImmutableArray<StructurePlan>> StartedStructures { get; init; } = static () => [];

    /// <summary>
    /// Gets the fingerprint of the settings, in lowercase hexadecimal: the
    /// SHA-256 of the band, of the names of the stages, and of the compiled
    /// generator, biomes, features, and settings, overrides applied. It depends neither
    /// on the order in which the modules load, nor on their versions, nor on
    /// the seed. Empty when the dimension cannot be generated, and while its
    /// stages are created.
    /// </summary>
    public string Fingerprint { get; internal set; } = string.Empty;
}

/// <summary>Thrown when a stage touches what it did not declare: a kind of value, or a chunk beyond its radius.</summary>
public sealed class GenerationAccessException : Exception
{
    /// <summary>Initializes the exception.</summary>
    /// <param name="message">What was touched, and by which stage.</param>
    public GenerationAccessException(string message)
        : base(message)
    {
    }
}

/// <summary>Reports a stage that threw while it generated a chunk; the exception of the stage is the inner exception. The chunk fails.</summary>
public sealed class GenerationStageException : Exception
{
    /// <summary>Initializes the exception.</summary>
    /// <param name="stage">The name of the stage.</param>
    /// <param name="chunk">The chunk that it generated.</param>
    /// <param name="innerException">The exception that it threw.</param>
    public GenerationStageException(string stage, ChunkCoordinate chunk, Exception innerException)
        : base($"The generation stage '{stage}' failed in chunk {chunk}: {innerException?.Message}", innerException)
    {
        Stage = stage;
        Chunk = chunk;
    }

    /// <summary>Gets the name of the stage.</summary>
    public string Stage { get; }

    /// <summary>Gets the chunk.</summary>
    public ChunkCoordinate Chunk { get; }
}
