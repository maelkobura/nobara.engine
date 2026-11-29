// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Analyzers.Tests;

public sealed class ContractsAnalyzerTests
{
    private static readonly Setup Contracts = new() { ProjectKind = "Contracts" };

    private static void Verify(string markup, Setup? setup = null) =>
        AnalyzerVerifier.Verify(new ContractsAnalyzer(), "using System; using Nobara.Core;\n" + markup, setup ?? Contracts);

    [Fact]
    public void Accepts_events_the_types_of_their_fields_and_markers_of_properties()
    {
        Verify("""
            namespace Example.Mobs
            {
                public readonly record struct MobSpawned(MobKind Kind, Spot Where);

                public struct MobHit : IVeto
                {
                    public int Damage;
                    public bool Vetoed { get; set; }
                }

                public enum MobKind { Passive, Hostile }

                public readonly struct Spot : IEquatable<Spot>
                {
                    public Spot(int x) => X = x;
                    public int X { get; }
                    public bool Equals(Spot other) => X == other.X;
                    public override bool Equals(object? obj) => obj is Spot other && Equals(other);
                    public override int GetHashCode() => X;
                    public static bool operator ==(Spot left, Spot right) => left.Equals(right);
                    public static bool operator !=(Spot left, Spot right) => !left.Equals(right);
                }

                public interface IVeto { bool Vetoed { get; set; } }
            }
            """);
    }

    [Fact]
    public void Reports_classes_delegates_and_interfaces_of_services()
    {
        Verify("""
            namespace Example.Mobs
            {
                public sealed class {|NOB501:MobService|} { }
                public static class {|NOB501:MobMath|} { public static int Twice(int x) => 2 * x; }
                public record {|NOB501:MobRecord|}(int Id);
                public delegate void {|NOB501:MobCallback|}(int id);
                public interface {|NOB501:IMobs|} { void Spawn(); }
                public struct MobDied
                {
                    public int Id;
                    private sealed class {|NOB501:Helper|} { }
                }
            }
            """);
    }

    [Fact]
    public void Reports_a_module_entry()
    {
        Verify("""
            [assembly: {|NOB502:ModuleEntry(typeof(Example.Mobs.MobDied))|}]
            namespace Example.Mobs
            {
                public struct MobDied { public int Id; }
            }
            """);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Module")]
    [InlineData("Auxiliary")]
    public void Ignores_projects_that_are_not_contract_assemblies(string? kind)
    {
        Verify(
            """
            [assembly: ModuleEntry(typeof(Example.Mobs.MobService))]
            namespace Example.Mobs
            {
                public sealed class MobService { }
            }
            """,
            new Setup { ProjectKind = kind });
    }

    [Fact]
    public void Names_the_kind_of_the_refused_type()
    {
        var diagnostic = Assert.Single(AnalyzerVerifier.Run(
            new ContractsAnalyzer(),
            "namespace Example.Mobs { public interface IMobs { void Spawn(); } }",
            Contracts));

        Assert.Equal(
            "'IMobs' is an interface with members other than properties; a contract assembly declares only structs, enums, and interfaces whose members are properties",
            diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
    }
}
