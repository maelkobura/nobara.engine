// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Heightmap.Tests.Support;
using Nobara.ResourceCompiler.Nof;

namespace Nobara.Heightmap.Tests;

/// <summary>
/// The world of <c>Samples/worlds.nof</c>, with the features of
/// <c>Samples/features.nof</c>, has the bits written in
/// <c>fingerprints.txt</c>, on every machine. A change of a fingerprint is a
/// change of every world generated afterward: explain it in the pull request.
/// The lines that start with <c>ruins</c> are those of the world that has the
/// structures of <c>Samples/ruins.nof</c> too.
/// </summary>
public sealed class ReferenceFingerprintTests
{
    // A billion blocks from the origin.
    private const int Far = 31_250_000;

    private static readonly (int X, int Z)[] Places = [(-1, -1), (Far, Far), (-Far, Far), (Far, -Far), (-Far, -Far)];

    [Theory]
    [InlineData(1)]
    [InlineData(20260101)]
    [InlineData(ulong.MaxValue)]
    public void TheWorldIsTheOneOfReference(ulong seed)
    {
        string[] expected = [.. File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "fingerprints.txt")).Where(l => l.StartsWith($"{seed} ", StringComparison.Ordinal))];
        using var world = Start(seed);

        string[] actual = [.. Places.Select(p => $"{seed} {p.X} {p.Z} {world.LoadArea(p.X, p.Z, 2).Fingerprint()}")];

        Assert.True(expected.SequenceEqual(actual), "The fingerprints are now:" + Environment.NewLine + string.Join(Environment.NewLine, actual));
    }

    [Fact]
    public void NeitherTheWorkersNorTheOrderChangeTheWorld()
    {
        using var one = Start(workers: 1, hasRuins: true);
        using var many = Start(workers: 6, hasRuins: true);

        Assert.Equal(one.LoadArea(0, 0, 3).Fingerprint(), many.LoadArea(0, 0, 3, reverse: true).Fingerprint());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(20260101)]
    public void TheWorldWithRuinsIsTheOneOfReference(ulong seed)
    {
        string[] expected = [.. File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "fingerprints.txt")).Where(l => l.StartsWith($"ruins {seed} ", StringComparison.Ordinal))];
        using var world = Start(seed, hasRuins: true);

        string[] actual = [.. Places.Select(p => $"ruins {seed} {p.X} {p.Z} {world.LoadArea(p.X, p.Z, 2).Fingerprint()}")];

        Assert.True(expected.SequenceEqual(actual), "The fingerprints are now:" + Environment.NewLine + string.Join(Environment.NewLine, actual));
    }

    private static HeightmapWorld Start(ulong seed = 20260101, int? workers = null, bool hasRuins = false)
    {
        CompiledModule worlds = HeightmapWorld.Worlds();
        CompiledModule[] content = [worlds, HeightmapWorld.Features(worlds)];
        return new HeightmapWorld(seed, workers, content: hasRuins ? [.. content, HeightmapWorld.Ruins(worlds)] : content);
    }
}
