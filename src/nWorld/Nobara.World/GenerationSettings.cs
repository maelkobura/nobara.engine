// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using System.Security.Cryptography;
using Google.Protobuf;
using Google.Protobuf.Collections;
using Nobara.Core;
using Nobara.Core.Resources;
using Nobara.Game;
using Nobara.World.Schemas;

namespace Nobara.World;

/// <summary>
/// The settings of a dimension are not those that its world was generated
/// with: the game changed, or a module that adds or changes a biome came or
/// went. The chunks that the save holds stay as they are, and the new ones
/// follow the new settings: there may be seams between them.
/// </summary>
/// <remarks>nWorld shows nothing and stops nothing: a game may warn the player.</remarks>
public sealed class GenerationSettingsChange
{
    internal GenerationSettingsChange(DimensionId dimension, string oldFingerprint, string newFingerprint, ImmutableArray<string> resources, ImmutableArray<string> stages) =>
        (Dimension, OldFingerprint, NewFingerprint, Resources, Stages) = (dimension, oldFingerprint, newFingerprint, resources, stages);

    /// <summary>Gets the dimension.</summary>
    public DimensionId Dimension { get; }

    /// <summary>Gets the fingerprint of the settings that the save records.</summary>
    public string OldFingerprint { get; }

    /// <summary>Gets the fingerprint of the settings of this session (<see cref="DimensionGeneration.Fingerprint"/>).</summary>
    public string NewFingerprint { get; }

    /// <summary>
    /// Gets the object identifiers of the resources that were added, removed,
    /// or changed, sorted. Empty when only the band of the dimension, its
    /// stages, or their order changed.
    /// </summary>
    public ImmutableArray<string> Resources { get; }

    /// <summary>Gets the names of the generation stages that were added or removed, sorted. Empty when only their order changed.</summary>
    public ImmutableArray<string> Stages { get; }
}

/// <summary>A handler that <see cref="IWorldGeneration.SubscribeSettingsChanged"/> registered. Dispose it to stop it.</summary>
public sealed class GenerationSettingsSubscription : IDisposable
{
    internal GenerationSettingsSubscription(ModuleContext module, Action<GenerationSettingsChange> handler) => (Module, Handler) = (module, handler);

    /// <summary>Gets whether the handler is still called.</summary>
    public bool IsActive { get; private set; } = true;

    internal ModuleContext Module { get; }

    internal Action<GenerationSettingsChange> Handler { get; }

    /// <summary>Stops the handler. A second call does nothing.</summary>
    public void Dispose() => IsActive = false;
}

/// <summary>Reads the settings of a dimension into the message that a save keeps, and compares two of them.</summary>
/// <remarks>Everything is sorted by identifier: the order in which the modules load changes nothing.</remarks>
internal static class SettingsRecords
{
    /// <summary>Copies the resources of a generator, while they are those that it was built from.</summary>
    /// <param name="generator">The generator.</param>
    /// <param name="find">Finds a resource of the module of its type.</param>
    public static ImmutableArray<GenerationResource> Collect(Generator generator, Func<string, ResourceData?> find)
    {
        var contents = new SortedDictionary<string, ByteString>(StringComparer.Ordinal) { [generator.ObjectId] = Sorted(generator.Resource) };
        if (generator.Settings is { } settings) Add(settings.ObjectId);
        foreach (GeneratorBiome biome in generator.Biomes)
        {
            contents[biome.Biome.ObjectId] = WithoutColors(biome.Biome.Resource);
            Add(biome.Parameters.ObjectId);
        }

        foreach (Feature feature in generator.PlacedFeatures)
        {
            contents[feature.ObjectId] = Sorted(feature.Content);
            if (feature.Settings is { } added) contents[added.ObjectId] = feature.Module?.Resources.Find(added.ObjectId) is { } resource ? ByteString.CopyFrom(resource.Content.Span) : ByteString.Empty;

            // A module that adds a member to a tag changes where the feature grows, and not the feature.
            foreach ((string id, ImmutableArray<string> members) in feature.Tags) contents[id] = ByteString.CopyFromUtf8(string.Join('\n', members));
        }

        foreach (Structure structure in generator.PlacedStructures)
        {
            // A template decides the blocks as much as the resource that names it.
            contents[structure.ObjectId] = ByteString.CopyFrom([.. Sorted(structure.Content).Span, .. TemplatesOf(structure)]);
            foreach ((string id, ImmutableArray<string> members) in structure.Tags) contents[id] = ByteString.CopyFromUtf8(string.Join('\n', members));
        }

        return [.. contents.Select(c => new GenerationResource { Id = c.Key, Content = c.Value })];

        void Add(string id) => contents[id] = find(id) is { } resource ? ByteString.CopyFrom(resource.Content.Span) : ByteString.Empty;
    }

    /// <summary>Makes the record of a dimension.</summary>
    /// <param name="worldSeed">The seed of the world.</param>
    /// <param name="generation">The dimension.</param>
    /// <param name="stages">The names of its stages, in order.</param>
    public static GenerationRecord Create(GenerationSeed worldSeed, DimensionGeneration generation, IEnumerable<string> stages)
    {
        var settings = new GenerationSettings { Generator = generation.Generator.ObjectId, MinY = generation.MinY, MaxY = generation.MaxY };
        settings.Stages.Add(stages);
        settings.Resources.Add(generation.Generator.Resources);
        return new GenerationRecord
        {
            WorldSeed = worldSeed.Value,
            Settings = settings,
            Fingerprint = ByteString.CopyFrom(SHA256.HashData(settings.ToByteArray())),
        };
    }

    /// <summary>Gives a fingerprint as text.</summary>
    public static string FingerprintOf(GenerationRecord record) => Convert.ToHexStringLower(record.Fingerprint.Span);

    /// <summary>Compares the settings of a save with those of the session.</summary>
    /// <returns>What differs, or <see langword="null"/> when they are the same.</returns>
    public static GenerationSettingsChange? Compare(DimensionId dimension, GenerationRecord saved, GenerationRecord current)
    {
        if (saved.Fingerprint.Equals(current.Fingerprint)) return null;
        GenerationSettings old = saved.Settings, now = current.Settings;
        ImmutableArray<string> resources =
        [
            .. old.Resources.Except(now.Resources).Concat(now.Resources.Except(old.Resources))
                .Select(r => r.Id)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),
        ];
        ImmutableArray<string> stages =
        [
            .. old.Stages.Except(now.Stages, StringComparer.Ordinal).Concat(now.Stages.Except(old.Stages, StringComparer.Ordinal))
                .Order(StringComparer.Ordinal),
        ];
        return new GenerationSettingsChange(dimension, FingerprintOf(saved), FingerprintOf(current), resources, stages);
    }

    private static byte[] TemplatesOf(Structure structure) => System.Text.Encoding.UTF8.GetBytes(string.Concat(structure.Pieces
        .SelectMany(p => p.Variants)
        .Select(v => $"{v.Template.File}\n{v.Template.Hash}\n")
        .Distinct(StringComparer.Ordinal)
        .Order(StringComparer.Ordinal)));

    // The colors of a biome decide how its blocks look, and none of them.
    private static ByteString WithoutColors(ResourceData biome)
    {
        Schemas.Biome content = Schemas.Biome.Parser.ParseFrom(biome.Content.Span);
        content.Tints = null;
        return content.ToByteString();
    }

    // The order of the pieces decides their draws: only the places are sorted.
    private static ByteString Sorted(Schemas.Structure content)
    {
        content = content.Clone();
        Sort(content.Biome);
        Sort(content.BiomeTag);
        Sort(content.Generator);
        return content.ToByteString();
    }

    private static void Sort(RepeatedField<string> values) => Replace(values, [.. values.Order(StringComparer.Ordinal)]);

    private static void Replace<T>(RepeatedField<T> values, T[] sorted)
    {
        values.Clear();
        values.Add(sorted);
    }

    // Two modules may each add a biome or a block to a feature.
    private static ByteString Sorted(Schemas.Feature content)
    {
        content = content.Clone();
        Sort(content.Biome);
        Sort(content.BiomeTag);
        Sort(content.Generator);
        SortBlocks(content.Placement.Support);
        SortBlocks(content.Placement.Replace);
        return content.ToByteString();

        static void SortBlocks(RepeatedField<FeatureBlocks> values) =>
            Replace(values, [.. values.OrderBy(v => v.Block, StringComparer.Ordinal).ThenBy(v => v.Tag, StringComparer.Ordinal)]);
    }

    // Two modules may each add an axis or turn off a stage: their overrides apply in the order in which the modules load.
    private static ByteString Sorted(ResourceData resource)
    {
        Schemas.Generator content = Schemas.Generator.Parser.ParseFrom(resource.Content.Span);
        Stage[] stages = [.. content.Stage.OrderBy(s => s.Name, StringComparer.Ordinal)];
        content.Stage.Clear();
        content.Stage.Add(stages);
        if (content.Selector is { } selector)
        {
            SelectorAxis[] axes = [.. selector.Axis.OrderBy(a => a.Name, StringComparer.Ordinal)];
            selector.Axis.Clear();
            selector.Axis.Add(axes);
        }

        return content.ToByteString();
    }
}
