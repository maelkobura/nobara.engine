// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Game;
using Nobara.ResourceCompiler.Nof;
using Nobara.World.Tests.Support;

namespace Nobara.World.Tests;

public sealed class SettingsFingerprintTests
{
    [Fact]
    public void TheFingerprintDependsOnTheContentAndNotOnTheOrderOfTheModules()
    {
        CompiledModule worlds = GeneratedWorld.Worlds("<Band min=\"-64\" max=\"95\"/>");
        CompiledModule cold = Biome("example.cold", "Tundra", 4);
        CompiledModule hot = Biome("example.hot", "Desert", 9);
        string expected = Fingerprint(null, cold, hot);
        Assert.Equal(expected, Fingerprint(null, hot, cold));
        Assert.Equal(expected, Fingerprint(w => w.WorldSeed = new GenerationSeed(3), cold, hot));
        Assert.NotEqual(expected, Fingerprint(null, cold));
        Assert.NotEqual(expected, Fingerprint(null, cold, Biome("example.hot", "Desert", 10)));
        Assert.NotEqual(expected, Fingerprint(w => w.Options = new DimensionGeneratorOptions { MaxY = 63 }, cold, hot));

        string Fingerprint(Action<GeneratedWorld>? configure, params CompiledModule[] mods)
        {
            using var world = new GeneratedWorld(w =>
            {
                w.Mods.AddRange(mods);
                configure?.Invoke(w);
            });
            return Current(world).Fingerprint;
        }

        CompiledModule Biome(string module, string name, int height) => WorldHarness.Module(module, $"""
            <Nobara version="1.0.0" namespace="{(module == "example.hot" ? "Example/Hot" : "Example/Cold")}">
            <Biome><Name>{name}</Name><Content></Content></Biome>
            <HillsBiome><Name>{name}</Name><Content><Biome>biome:{module}.{name.ToLowerInvariant()}</Biome><Generator>{GeneratedWorld.GeneratorId}</Generator><Height>{height}</Height></Content></HillsBiome>
            </Nobara>
            """, worlds);
    }

    private static DimensionGeneration Current(GeneratedWorld world)
    {
        Assert.True(world.Generation.TryGet(DimensionId.Default, out DimensionGeneration? generation));
        return generation;
    }
}
