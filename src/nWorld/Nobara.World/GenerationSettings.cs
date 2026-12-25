// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using System.Security.Cryptography;
using Google.Protobuf;
using Nobara.Core.Resources;
using Nobara.World.Schemas;

namespace Nobara.World;

/// <summary>Reads the settings of a dimension into the message that a save keeps.</summary>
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
            contents[biome.Biome.ObjectId] = ByteString.CopyFrom(biome.Biome.Resource.Content.Span);
            Add(biome.Parameters.ObjectId);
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
