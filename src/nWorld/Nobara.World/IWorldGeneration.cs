// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;
using Nobara.Core;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>
/// Gives a generator to the dimensions of a server, and the seed to its
/// world. It exists on the server only: a module that also runs on the client
/// resolves it with <c>context.TryResolve</c>.
/// </summary>
/// <remarks>
/// Use it on the loop thread of the context. Once the session starts, nWorld
/// generates the chunks of the terrain that no other source of chunks holds,
/// such as a save. With nSave, a world keeps the seed and the settings that it
/// was generated with, and nSave keeps the chunks: a chunk is generated once.
/// </remarks>
/// <example>
/// <code>
/// IWorldGeneration generation = context.Resolve&lt;IWorldGeneration&gt;();
/// Generator overworld = context.Resolve&lt;IGeneratorRegistry&gt;().Get("generator:example.worlds.overworld");
/// generation.SetWorldSeed(new GenerationSeed(1234));
/// generation.SetGenerator(context, DimensionId.Default, overworld);
/// sessions.Start();
/// </code>
/// </example>
public interface IWorldGeneration
{
    /// <summary>
    /// Gets the seed of the world: that of the session, or the one set for
    /// the next session; <see langword="null"/> when there is neither. It is
    /// known once the session starts, or once its world is open when the
    /// session opens a saved one.
    /// </summary>
    GenerationSeed? WorldSeed { get; }

    /// <summary>Gets what the generation keeps and has done in the session.</summary>
    WorldGenerationStatistics Statistics { get; }

    /// <summary>
    /// Sets the seed of the world of the next session, such as the one a
    /// player typed. Without it, nWorld draws one at random when the session
    /// starts. A saved world that was generated keeps its own seed, and this
    /// one is left out.
    /// </summary>
    /// <param name="seed">The seed.</param>
    /// <exception cref="InvalidOperationException">A world session exists.</exception>
    void SetWorldSeed(GenerationSeed seed);

    /// <summary>Gives a generator to a dimension, for every session until the handle is disposed.</summary>
    /// <param name="owner">The module that decides it. While the error policy keeps it off, a new session does without the generator.</param>
    /// <param name="dimension">The dimension, which nVoxel must know when the session starts.</param>
    /// <param name="generator">The generator.</param>
    /// <param name="options">What the dimension changes, or <see langword="null"/> for nothing.</param>
    /// <returns>The handle that takes the generator back from the next session on.</returns>
    /// <exception cref="ArgumentException">The dimension has a generator, the generator has no stage, or the band is empty.</exception>
    /// <exception cref="InvalidOperationException">A world session exists.</exception>
    DimensionGeneratorHandle SetGenerator(ModuleContext owner, DimensionId dimension, Generator generator, DimensionGeneratorOptions? options = null);

    /// <summary>Gets how a dimension is generated in the session.</summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="generation">Its generator, seed, and band, or <see langword="null"/>.</param>
    /// <returns><see langword="false"/> outside a session, while a saved world opens, and for a dimension without a generator.</returns>
    bool TryGet(DimensionId dimension, [NotNullWhen(true)] out DimensionGeneration? generation);

    /// <summary>
    /// Generates a chunk again to check that its generation is deterministic,
    /// and compares it. Nothing in the world changes: the chunk is generated
    /// twice, apart, with new instances of the stages, and the results of each
    /// stage are compared, then the natural blocks of the chunk in memory. It
    /// serves development: it takes the time of two chunks, with all those
    /// around that they need. A stage that cannot be created is reported to its
    /// module, as in the world.
    /// </summary>
    /// <param name="dimension">A dimension with a generator.</param>
    /// <param name="chunk">A chunk of its band, in memory or not.</param>
    /// <returns>What differs. The task completes out of the loop thread, and is canceled when the session ends.</returns>
    /// <exception cref="ArgumentException">The dimension has no generator that runs, or the chunk is out of its band.</exception>
    Task<ChunkRegeneration> RegenerateAsync(DimensionId dimension, ChunkCoordinate chunk);

    /// <summary>
    /// Calls a handler when a saved world opens with other generation
    /// settings than those it was last generated with, once for each
    /// dimension that changed. The new settings are recorded at the next
    /// save point: without one, the handler is called again the next time.
    /// </summary>
    /// <param name="module">The module of the handler, to which an exception is reported.</param>
    /// <param name="handler">The handler, called on the loop thread while the session starts, before any chunk is generated.</param>
    /// <returns>The subscription.</returns>
    GenerationSettingsSubscription SubscribeSettingsChanged(ModuleContext module, Action<GenerationSettingsChange> handler);
}

/// <summary>What the generation of a session keeps outside the world, and what it has done.</summary>
/// <param name="PendingChunks">The chunks asked for and not handed over.</param>
/// <param name="ProtoChunks">The chunks kept outside the world, those that wait to be used again included.</param>
/// <param name="Columns">The columns of chunks whose heights are known or looked for.</param>
/// <param name="StagesScheduled">The runs of a stage in a chunk since the start of the session.</param>
public readonly record struct WorldGenerationStatistics(int PendingChunks, int ProtoChunks, int Columns, long StagesScheduled)
{
    /// <summary>Gets whether nothing is kept outside the world.</summary>
    public bool IsEmpty => PendingChunks == 0 && ProtoChunks == 0 && Columns == 0;
}

/// <summary>What a dimension changes in its generator.</summary>
public sealed class DimensionGeneratorOptions
{
    /// <summary>Gets the seed of the dimension; without it, the seed derives from that of the world and from the number of the dimension. A dimension of a saved world that was generated keeps its own.</summary>
    public GenerationSeed? Seed { get; init; }

    /// <summary>Gets the lowest height that the stages fill, instead of <see cref="Generator.MinY"/>.</summary>
    public int? MinY { get; init; }

    /// <summary>Gets the highest height that the stages fill, instead of <see cref="Generator.MaxY"/>.</summary>
    public int? MaxY { get; init; }
}

/// <summary>The generator that a module gave to a dimension. Dispose it to take it back: a session that exists keeps it until it ends.</summary>
public sealed class DimensionGeneratorHandle : IDisposable
{
    private readonly Action<DimensionGeneratorHandle> _release;

    internal DimensionGeneratorHandle(ModuleContext owner, DimensionId dimension, Generator generator, DimensionGeneratorOptions options, Action<DimensionGeneratorHandle> release) =>
        (Owner, Dimension, Generator, Options, _release) = (owner, dimension, generator, options, release);

    /// <summary>Gets the dimension.</summary>
    public DimensionId Dimension { get; }

    /// <summary>Gets the generator.</summary>
    public Generator Generator { get; }

    internal ModuleContext Owner { get; }

    internal DimensionGeneratorOptions Options { get; }

    /// <summary>Takes the generator back. A second call does nothing.</summary>
    public void Dispose() => _release(this);
}
