// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Analyzers.Tests;

public sealed class DeterministicSourcesAnalyzerTests
{
    private const string Usings = "using System; using System.Collections.Generic; using System.Diagnostics; using System.Runtime.CompilerServices;\n";
    private const string Mark = "[assembly: Nobara.Core.DeterministicGeneration]\n";

    private static void Verify(string markup) => AnalyzerVerifier.Verify(new DeterministicSourcesAnalyzer(), Usings + Mark + markup);

    [Fact]
    public void Reports_random_numbers_identifiers_clocks_and_the_environment()
    {
        Verify("""
            public static class Ore
            {
                public static void Place(Random random)
                {
                    _ = {|NOB703:new Random(42)|};
                    _ = {|NOB703:random.Next(3)|};
                    _ = {|NOB703:{|NOB703:Random.Shared|}.NextDouble()|};
                    _ = {|NOB703:Guid.NewGuid()|};
                    _ = {|NOB703:Guid.CreateVersion7()|};
                    _ = {|NOB703:DateTime.Now|};
                    _ = {|NOB703:DateTime.UtcNow|};
                    _ = {|NOB703:DateTimeOffset.UtcNow|};
                    _ = {|NOB703:Stopwatch.GetTimestamp()|};
                    _ = {|NOB703:Stopwatch.StartNew()|};
                    _ = {|NOB703:Environment.TickCount64|};
                    _ = {|NOB703:Environment.ProcessorCount|};
                    _ = {|NOB703:Environment.GetEnvironmentVariable("ORE")|};
                    Func<Guid> create = {|NOB703:Guid.NewGuid|};
                }
            }
            """);
    }

    [Fact]
    public void Reports_hash_codes()
    {
        Verify("""
            public static class Ore
            {
                public static int Of(string name, object item, int x)
                {
                    int hash = {|NOB703:name.GetHashCode()|} + {|NOB703:item.GetHashCode()|} + {|NOB703:RuntimeHelpers.GetHashCode(item)|};
                    hash += {|NOB703:HashCode.Combine(x, 2)|};
                    hash += {|NOB703:StringComparer.Ordinal.GetHashCode(name)|};
                    return hash + {|NOB703:EqualityComparer<string>.Default.GetHashCode(name)|};
                }
            }
            """);
    }

    [Fact]
    public void Accepts_hash_codes_in_GetHashCode_but_not_the_calls_to_it()
    {
        Verify("""
            public readonly struct Vein : IEquatable<Vein>
            {
                public readonly string Name;
                public readonly int X;
                public bool Equals(Vein other) => X == other.X && Name == other.Name;
                public override bool Equals(object? obj) => obj is Vein other && Equals(other);
                public override int GetHashCode() => HashCode.Combine(Name.GetHashCode(), X);
                public int Seed() => {|NOB703:GetHashCode()|};
            }

            public sealed class ByName : IEqualityComparer<Vein>
            {
                public bool Equals(Vein a, Vein b) => a.Name == b.Name;
                public int GetHashCode(Vein vein) => vein.Name.GetHashCode();
            }
            """);
    }

    [Fact]
    public void Accepts_values_that_depend_only_on_their_arguments()
    {
        Verify("""
            public static class Ore
            {
                public static readonly DateTime Epoch = new(2020, 1, 1);
                public static readonly Guid Id = new("6f9619ff-8b86-d011-b42d-00c04fc964ff");
                public static ulong Of(ulong seed, long x) => (seed ^ (ulong)x) * 0x9E3779B97F4A7C15UL;
                public static ulong GetHashCode(ulong seed) => Of(seed, 1);
                public static ulong Both(ulong seed) => GetHashCode(seed) + (ulong)nameof(Random.Shared).Length;
            }
            """);
    }

    [Fact]
    public void Ignores_assemblies_that_are_not_marked()
    {
        AnalyzerVerifier.Verify(new DeterministicSourcesAnalyzer(), Usings + "public static class Ore { public static int Of(string name) => Random.Shared.Next() + name.GetHashCode(); }");
    }
}
