// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;

namespace Nobara.World;

/// <summary>
/// The biomes that the <c>Biome</c> resources of every module define, on the
/// client and on the server. Resolve it with
/// <c>context.Resolve&lt;IBiomeRegistry&gt;()</c>.
/// </summary>
/// <remarks>
/// nWorld builds the registry while it initializes, before the modules that
/// depend on it. A reload of the resources in development mode changes the
/// colors of the biomes; the rest applies to the next start. Any thread may
/// read it.
/// </remarks>
public interface IBiomeRegistry
{
    /// <summary>Gets the biomes, sorted by identifier, which does not depend on the order in which the modules load.</summary>
    /// <exception cref="InvalidOperationException">The registry is not built yet.</exception>
    IReadOnlyList<Biome> Biomes { get; }

    /// <summary>Gets the biome tags, sorted by identifier.</summary>
    /// <exception cref="InvalidOperationException">The registry is not built yet.</exception>
    IReadOnlyList<BiomeTag> Tags { get; }

    /// <summary>
    /// Gets <c>biome:nobara.placeholder</c>, given where no biome is known: in
    /// a dimension that has none, and in place of a biome that no module of
    /// the context defines, such as one that a saved world holds.
    /// </summary>
    /// <exception cref="InvalidOperationException">The registry is not built yet.</exception>
    Biome Placeholder { get; }

    /// <summary>Gets a biome by its object identifier.</summary>
    /// <param name="objectId">The identifier: <c>biome:example.biomes.plains</c>.</param>
    /// <returns>The biome.</returns>
    /// <exception cref="KeyNotFoundException">No biome has that identifier.</exception>
    /// <exception cref="InvalidOperationException">The registry is not built yet.</exception>
    Biome Get(string objectId);

    /// <summary>Finds a biome by its object identifier.</summary>
    /// <param name="objectId">The identifier.</param>
    /// <param name="biome">The biome, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the biome exists.</returns>
    /// <exception cref="InvalidOperationException">The registry is not built yet.</exception>
    bool TryGet(string objectId, [NotNullWhen(true)] out Biome? biome);

    /// <summary>Finds a biome tag.</summary>
    /// <param name="id">The identifier, short (<c>#example.cold</c>) or in full form (<c>#biome:example.cold</c>).</param>
    /// <param name="tag">The tag, or <see langword="null"/> when no module contributes to it.</param>
    /// <returns><see langword="true"/> when the tag exists.</returns>
    /// <exception cref="InvalidOperationException">The registry is not built yet.</exception>
    bool TryGetTag(string id, [NotNullWhen(true)] out BiomeTag? tag);
}
