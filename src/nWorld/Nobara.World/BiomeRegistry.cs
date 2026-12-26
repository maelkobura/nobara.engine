// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Resources;

namespace Nobara.World;

/// <summary>A <c>Biome</c> resource, decoded once per process.</summary>
internal sealed record BiomeDefinition(ResourceData Resource, Schemas.Biome Content)
{
    public static BiomeDefinition Decode(ResourceData resource) => new(resource, Schemas.Biome.Parser.ParseFrom(resource.Content.Span));
}

/// <summary>The biomes of a context.</summary>
internal sealed class BiomeRegistry : IBiomeRegistry
{
    /// <summary>The object identifier of the placeholder.</summary>
    public const string PlaceholderId = "biome:nobara.placeholder";

    private readonly Dictionary<string, Biome> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BiomeTag> _tagsById = new(StringComparer.Ordinal);
    private Biome[]? _biomes;
    private BiomeTag[] _tags = [];

    public IReadOnlyList<Biome> Biomes => Built;

    public Biome Placeholder => Get(PlaceholderId);

    public IReadOnlyList<BiomeTag> Tags
    {
        get
        {
            _ = Built;
            return _tags;
        }
    }

    private Biome[] Built => _biomes ?? throw new InvalidOperationException("The biome registry is built while nWorld initializes; a module that depends on nobara.world reads it from its own initialization on.");

    public Biome Get(string objectId) =>
        TryGet(objectId, out Biome? biome) ? biome : throw new KeyNotFoundException($"No biome has the identifier '{objectId}'.");

    public bool TryGet(string objectId, [NotNullWhen(true)] out Biome? biome)
    {
        ArgumentNullException.ThrowIfNull(objectId);
        _ = Built;
        return _byId.TryGetValue(objectId, out biome);
    }

    public bool TryGetTag(string id, [NotNullWhen(true)] out BiomeTag? tag)
    {
        ArgumentNullException.ThrowIfNull(id);
        _ = Built;
        string full = id.StartsWith('#') && !id.Contains(':', StringComparison.Ordinal) ? $"#{WorldModule.BiomeType}:{id[1..]}" : id;
        return _tagsById.TryGetValue(full, out tag);
    }

    /// <summary>Builds the registry.</summary>
    /// <exception cref="WorldLoadException">A biome cannot be loaded.</exception>
    public void Build(IReadOnlyList<BiomeDefinition> definitions, IReadOnlyList<ResourceTag> tags, IBlockRegistry blocks)
    {
        var problems = new List<WorldProblem>();
        BiomeDefinition[] sorted = [.. definitions.OrderBy(d => d.Resource.ObjectId, StringComparer.Ordinal)];
        var biomes = new Biome[sorted.Length];
        for (int i = 0; i < sorted.Length; i++)
        {
            (ResourceData resource, Schemas.Biome content) = sorted[i];
            var broken = new List<WorldRuleProblem>();
            WorldRules.CheckBiome(content, broken);
            problems.AddRange(broken.Select(p => new WorldProblem(resource.ObjectId, p.Message, resource.Source)));
            biomes[i] = new Biome(i, resource, content, ReadBlockTints(resource, content, blocks, problems));
        }

        if (!sorted.Any(d => string.Equals(d.Resource.ObjectId, PlaceholderId, StringComparison.Ordinal)))
        {
            problems.Add(new WorldProblem(PlaceholderId, "the placeholder is missing: the resources of nobara.world are not loaded.", default));
        }

        if (biomes.Length > ushort.MaxValue)
        {
            problems.Add(new WorldProblem(PlaceholderId, $"there are {biomes.Length} biomes, and a context holds {ushort.MaxValue} at most", default));
        }

        if (problems.Count > 0)
        {
            throw new WorldLoadException(problems);
        }

        foreach (Biome biome in biomes)
        {
            _byId.Add(biome.ObjectId, biome);
        }

        _biomes = biomes;
        _tags = [.. tags
            .OrderBy(t => t.Id, StringComparer.Ordinal)
            .Select(t => new BiomeTag(t.Id, [.. t.Members.Select(m => _byId[m]).OrderBy(b => b.Index)], biomes.Length))];
        foreach (BiomeTag tag in _tags)
        {
            _tagsById.Add(tag.Id, tag);
        }
    }

    /// <summary>Applies the new colors of the biomes that a hot reload changed, and refuses the rest.</summary>
    /// <param name="reload">The reload.</param>
    /// <param name="definitions">The biomes in their new form.</param>
    /// <param name="blocks">The blocks.</param>
    /// <returns><see langword="true"/> when a color changed.</returns>
    public bool ReloadColors(ResourceReload reload, IReadOnlyList<BiomeDefinition> definitions, IBlockRegistry blocks)
    {
        bool changed = false;
        foreach (ResourceData resource in reload.Changed)
        {
            // A biome that an earlier reload added is not in the registry.
            BiomeDefinition? definition = definitions.FirstOrDefault(d => string.Equals(d.Resource.ObjectId, resource.ObjectId, StringComparison.Ordinal));
            if (definition is null || !_byId.TryGetValue(resource.ObjectId, out Biome? biome))
            {
                reload.Refuse(resource.ObjectId, WorldRules.KeptSettings);
                continue;
            }

            var broken = new List<WorldRuleProblem>();
            var problems = new List<WorldProblem>();
            WorldRules.CheckBiome(definition.Content, broken);
            ImmutableArray<BlockTint> tints = ReadBlockTints(resource, definition.Content, blocks, problems);
            if (broken.Count + problems.Count > 0)
            {
                reload.Refuse(resource.ObjectId, string.Join("; ", broken.Select(p => p.Message).Concat(problems.Select(p => p.Message))));
                continue;
            }

            changed |= biome.SetColors(BiomeColors.Read(definition.Content, tints));
            if (Biome.ReadClimate(definition.Content) != (biome.Temperature, biome.Humidity) || !HaveSameProperties(resource, biome.Resource))
            {
                reload.Refuse(resource.ObjectId, $"only the colors of a biome change while the game runs: {WorldRules.KeptSettings}");
            }
        }

        return changed;
    }

    private static bool HaveSameProperties(ResourceData a, ResourceData b) =>
        a.Properties.Count == b.Properties.Count
        && a.Properties.Zip(b.Properties).All(p => p.First.Qualifier == p.Second.Qualifier && p.First.Name == p.Second.Name && IsSame(p.First.Value, p.Second.Value));

    // The positions in the file are left out: they move with every edit.
    private static bool IsSame(GenericElement a, GenericElement b) =>
        a.Name == b.Name
        && a.Value?.Text == b.Value?.Text
        && a.Attributes.Select(x => (x.Name, x.Value.Text)).SequenceEqual(b.Attributes.Select(x => (x.Name, x.Value.Text)))
        && a.Children.Count == b.Children.Count
        && a.Children.Zip(b.Children).All(c => IsSame(c.First, c.Second));

    private static ImmutableArray<BlockTint> ReadBlockTints(ResourceData resource, Schemas.Biome content, IBlockRegistry blocks, List<WorldProblem> problems)
    {
        if (content.Tints is not { } tints)
        {
            return [];
        }

        var result = new List<BlockTint>(tints.Block.Count);
        foreach (Schemas.BlockTint tint in tints.Block.OrderBy(t => t.Block, StringComparer.Ordinal))
        {
            if (!blocks.TryGet(tint.Block, out BlockType? block))
            {
                problems.Add(new WorldProblem(resource.ObjectId, $"a tint names the block '{tint.Block}', which does not exist", resource.Source));
            }
            else if (BiomeColor.TryParse(tint.Color, out BiomeColor color))
            {
                result.Add(new BlockTint(block, color));
            }
        }

        return [.. result];
    }
}
