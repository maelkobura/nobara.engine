// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;
using Nobara.Core;

namespace Nobara.World;

/// <summary>
/// The types of generator that modules register, and the generators that the
/// <c>Generator</c> resources define with them. It exists on the server only:
/// a module that also runs on the client resolves it with
/// <c>context.TryResolve</c>.
/// </summary>
/// <remarks>
/// A module registers its types while it initializes. nWorld builds the
/// generators when it starts, before the modules that depend on it start, and
/// never changes them afterward: a reload of the resources in development mode
/// applies to the next start. Any thread may read them.
/// </remarks>
public interface IGeneratorRegistry
{
    /// <summary>Gets the generators, sorted by identifier, which does not depend on the order in which the modules load.</summary>
    /// <exception cref="InvalidOperationException">nWorld is not started.</exception>
    IReadOnlyList<Generator> Generators { get; }

    /// <summary>Registers a type of generator.</summary>
    /// <param name="module">The module that provides it.</param>
    /// <param name="type">The type.</param>
    /// <returns>The registration, which withdraws the type.</returns>
    /// <exception cref="ArgumentException">The name is not that of the module, a dot, and a name in lowercase, or it is already registered.</exception>
    /// <exception cref="InvalidOperationException">The generators are already built.</exception>
    GeneratorTypeRegistration RegisterType(ModuleContext module, GeneratorType type);

    /// <summary>
    /// Inserts stages in the generators, whichever module provides them, such
    /// as ores in every generator that has the insertion point
    /// <see cref="InsertionPoints.Ground"/>.
    /// </summary>
    /// <param name="module">The module that provides the stages.</param>
    /// <param name="insert">Inserts the stages of one generator. nWorld calls it once for each generator that has stages, when it starts.</param>
    /// <returns>The registration, which withdraws the stages until nWorld starts.</returns>
    /// <remarks>While the error policy keeps the module off, new chunks are generated without its stages.</remarks>
    /// <exception cref="InvalidOperationException">The generators are already built.</exception>
    StageInsertionRegistration InsertStages(ModuleContext module, Action<StageInsertions> insert);

    /// <summary>
    /// Registers a biome selector, which the <c>&lt;Selector&gt;</c> of any
    /// generator may then name. nWorld registers
    /// <see cref="BiomeSelectorSettings.DefaultType"/> and
    /// <see cref="BiomeSelectorSettings.ThresholdsType"/>.
    /// </summary>
    /// <param name="module">The module that provides it.</param>
    /// <param name="name">The identifier of the module, a dot, and a name in lowercase: <c>example.terrain.rings</c>.</param>
    /// <param name="create">
    /// Creates the selector of a generator that has biomes, when nWorld
    /// starts. It returns <see langword="null"/> when none of them can be
    /// chosen, and throws an <see cref="ArgumentException"/>, whose message
    /// becomes a load error, when the axes or the targets do not suit it.
    /// </param>
    /// <returns>The registration, which withdraws the selector.</returns>
    /// <exception cref="ArgumentException">The name is not that of the module, a dot, and a name in lowercase, or it is already registered.</exception>
    /// <exception cref="InvalidOperationException">The generators are already built.</exception>
    BiomeSelectorRegistration RegisterSelector(ModuleContext module, string name, Func<Generator, IBiomeSelector?> create);

    /// <summary>Registers a type of feature, which the <c>&lt;Custom&gt;</c> of any <c>Feature</c> resource may then name.</summary>
    /// <param name="module">The module that provides it.</param>
    /// <param name="type">The type.</param>
    /// <returns>The registration, which withdraws the type.</returns>
    /// <remarks>While the error policy keeps the module off, new chunks are generated without its features.</remarks>
    /// <exception cref="ArgumentException">The name is not that of the module, a dot, and a name in lowercase, or it is already registered.</exception>
    /// <exception cref="InvalidOperationException">The generators are already built.</exception>
    FeatureTypeRegistration RegisterFeatureType(ModuleContext module, FeatureType type);

    /// <summary>
    /// Brings a kind of value into the world with the blocks, such as the fluid
    /// beside them: once the last stage of a chunk has run, the handler puts the
    /// values in its content, for example in a channel of nVoxel.
    /// </summary>
    /// <typeparam name="T">The type of a value.</typeparam>
    /// <param name="module">The module that provides the values.</param>
    /// <param name="data">The kind of value.</param>
    /// <param name="handler">
    /// Writes the values in the content of a chunk. It is called for the chunks
    /// that the stages of the band made, when one of their stages writes the
    /// values. When it throws, the failure is that of the module, and the chunk
    /// fails.
    /// </param>
    /// <returns>The registration, which withdraws the handler.</returns>
    /// <remarks>While the error policy keeps the module off, new chunks come without its values.</remarks>
    /// <exception cref="ArgumentException">The kind of value is one of nWorld, or already has a handler.</exception>
    /// <exception cref="InvalidOperationException">The generators are already built.</exception>
    GenerationOutput RegisterOutput<T>(ModuleContext module, GenerationData<T> data, GenerationOutputHandler<T> handler)
        where T : unmanaged;

    /// <summary>Gets a generator by its object identifier.</summary>
    /// <param name="objectId">The identifier: <c>generator:example.worlds.overworld</c>.</param>
    /// <returns>The generator.</returns>
    /// <exception cref="KeyNotFoundException">No generator has that identifier.</exception>
    /// <exception cref="InvalidOperationException">nWorld is not started.</exception>
    Generator Get(string objectId);

    /// <summary>Finds a generator by its object identifier.</summary>
    /// <param name="objectId">The identifier.</param>
    /// <param name="generator">The generator, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the generator exists.</returns>
    /// <exception cref="InvalidOperationException">nWorld is not started.</exception>
    bool TryGet(string objectId, [NotNullWhen(true)] out Generator? generator);
}
