// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Resources;
using Nobara.World.Build;
using HillsBiomeContent = Nobara.World.Tests.Schemas.HillsBiome;

namespace Nobara.World.Tests.Support;

/// <summary>What the generator of the tests reads for a biome.</summary>
internal sealed class HillsBiome : IBiomeParameters
{
    public HillsBiome(ResourceData resource)
    {
        HillsBiomeContent content = HillsBiomeContent.Parser.ParseFrom(resource.Content.Span);
        ObjectId = resource.ObjectId;
        BiomeId = content.Biome;
        GeneratorId = content.Generator;
        Height = content.Height;
        Target = BiomeTarget.Read(resource, content.Target);
        Relief = [.. content.Relief.Select(r => NoiseSettings.Read(resource, r.Noise))];
    }

    public string ObjectId { get; }

    public string BiomeId { get; }

    public string GeneratorId { get; }

    public BiomeTarget Target { get; }

    public int Height { get; }

    public IReadOnlyList<NoiseSettings> Relief { get; }
}

/// <summary>The settings that the generator of the tests adds.</summary>
internal sealed class HillsSettings : IGeneratorSettings
{
    public HillsSettings(ResourceData resource)
    {
        Schemas.HillsSettings content = Schemas.HillsSettings.Parser.ParseFrom(resource.Content.Span);
        ObjectId = resource.ObjectId;
        GeneratorId = content.Generator;
        Steepness = content.Steepness;
    }

    public string ObjectId { get; }

    public string GeneratorId { get; }

    public double Steepness { get; }
}

/// <summary>The resource plugin of the parameters of a biome of the tests.</summary>
internal sealed class HillsBiomePlugin() : BiomeParametersPlugin<HillsBiomeContent>(HillsBiomeContent.Parser)
{
    protected override BiomeParametersContent Read(HillsBiomeContent content) => new(content.Biome, content.Generator, content.Target);
}
