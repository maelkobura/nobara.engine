// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Microsoft.CodeAnalysis;

namespace Nobara.Network.Generators.Tests;

public sealed class GeneratorDiagnosticTests
{
    private const string Usings = """
        using System.Numerics;
        using Nobara.Core.Mathematics;
        using Nobara.Network;

        namespace Sample.Farm;

        """;

    [Theory]
    [InlineData("[NetSerializable] public struct Silo { public int Grain; }", "NOB601", "Silo")]
    [InlineData("[NetSerializable] public partial struct Silo<T> { public int Grain; }", "NOB601", "Silo")]
    [InlineData("[NetSerializable] public ref partial struct Silo { public int Grain; }", "NOB601", "Silo")]
    [InlineData("public class Farm { [NetSerializable] public partial struct Silo { public int Grain; } }", "NOB601", "Silo")]
    [InlineData("public partial class Farm<T> { [NetSerializable] public partial struct Silo { public int Grain; } }", "NOB601", "Silo")]
    [InlineData("[NetSerializable] public partial struct Silo { public decimal Price; }", "NOB602", "Price")]
    [InlineData("[NetSerializable] public partial struct Silo { public Vector4 Color; }", "NOB602", "Color")]
    [InlineData("[NetSerializable] public partial struct Silo { public char Letter; }", "NOB602", "Letter")]
    [InlineData("public struct Plain { public int A; } [NetSerializable] public partial struct Silo { public Plain Inner; }", "NOB602", "Inner")]
    [InlineData("[NetSerializable] public partial struct Silo { [NetQuantize(1f, 0f, 0.1f)] public float Level; }", "NOB603", "Level")]
    [InlineData("[NetSerializable] public partial struct Silo { [NetQuantize(0f, 1f, 0f)] public float Level; }", "NOB603", "Level")]
    [InlineData("[NetSerializable] public partial struct Silo { [NetQuantize(0f, float.PositiveInfinity, 0.1f)] public float Level; }", "NOB603", "Level")]
    [InlineData("[NetSerializable] public partial struct Silo { [NetQuantize(-1e9f, 1e9f, 1e-9f)] public float Level; }", "NOB603", "Level")]
    [InlineData("[NetSerializable] public partial struct Silo { [NetQuantize(0.1f)] public Vector3 Wind; }", "NOB603", "Wind")]
    [InlineData("[NetSerializable] public partial struct Silo { [NetQuantize(0f, 32f, 0.1f)] public WorldPosition Door; }", "NOB603", "Door")]
    [InlineData("[NetSerializable] public partial struct Silo { [NetBits(0)] public byte Count; }", "NOB603", "Count")]
    [InlineData("[NetSerializable] public partial struct Silo { [NetBits(9)] public byte Count; }", "NOB603", "Count")]
    [InlineData("[NetSerializable] public partial struct Silo { [NetBits(21)] public Quaternion Roof; }", "NOB603", "Roof")]
    [InlineData("[NetSerializable] public partial struct Silo { [NetRange(5, 1)] public int Count; }", "NOB603", "Count")]
    [InlineData("[NetSerializable] public partial struct Silo { [NetRange(0, 300)] public byte Count; }", "NOB603", "Count")]
    [InlineData("[NetSerializable] public partial struct Silo { [NetBits(4)] public int Count; }", "NOB604", "Count")]
    [InlineData("[NetSerializable] public partial struct Silo { [NetQuantize(0f, 1f, 0.1f)] public int Count; }", "NOB604", "Count")]
    [InlineData("[NetSerializable] public partial struct Silo { [NetVarInt] public float Level; }", "NOB604", "Level")]
    [InlineData("[NetSerializable] public partial struct Silo { [NetRange(0, 1)] public bool Open; }", "NOB604", "Open")]
    [InlineData("[NetSerializable] public partial struct Silo { [NetRange(0, 1)] public System.DayOfWeek Day; }", "NOB604", "Day")]
    [InlineData("[NetSerializable] public partial struct Silo { [NetBits(4)] public double Mass; }", "NOB604", "Mass")]
    [InlineData("[NetSerializable] public partial struct Silo { [NetBits(4), NetVarInt] public uint Count; }", "NOB604", "Count")]
    [InlineData("[NetSerializable] public partial struct Silo { public readonly int Grain; public Silo(int g) { Grain = g; } }", "NOB606", "Grain")]
    [InlineData("[NetSerializable] public partial struct Silo { public int Grain { get; set; } }", "NOB606", "Grain")]
    [InlineData("[NetSerializable] public partial struct Silo(int grain) { public int Twice => grain * 2; }", "NOB606", "Silo")]
    public void Reports_a_struct_that_cannot_be_serialized(string declaration, string id, string excerpt)
    {
        string source = Usings + declaration;
        GeneratorHarness.Result result = GeneratorHarness.Run(source);

        Diagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(id, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(excerpt, source.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length));
        Assert.Empty(result.Generated);
    }

    [Fact]
    public void Reports_a_struct_that_holds_a_reference()
    {
        string source = Usings + "[NetSerializable] public partial struct Silo { public string Name; }";
        GeneratorHarness.Result result = GeneratorHarness.Run(source);

        Assert.Equal(["NOB602", "NOB605"], result.Diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal));
        Assert.Empty(result.Generated);
    }

    [Fact]
    public void Reports_a_reference_even_in_an_ignored_field()
    {
        string source = Usings + "[NetSerializable] public partial struct Silo { public int Grain; [NetIgnore] public object Tag; }";
        GeneratorHarness.Result result = GeneratorHarness.Run(source);

        Assert.Equal("NOB605", Assert.Single(result.Diagnostics).Id);
    }

    [Theory]
    [InlineData("[NetSerializable] public partial struct Silo { [NetIgnore] public readonly int Cached; public int Grain; }")]
    [InlineData("[NetSerializable] public partial struct Silo { public const int Max = 3; public static int Count; public int Grain; }")]
    [InlineData("[NetSerializable] public partial record struct Silo { public int Grain; }")]
    [InlineData("[NetSerializable] public partial struct Bin { public byte Level; } [NetSerializable] public partial struct Silo { public Bin Left; public Bin Right; }")]
    [InlineData("public enum Empty { } [NetSerializable] public partial struct Silo { public Empty Nothing; }")]
    [InlineData("public enum Huge : ulong { Small = 1, Big = ulong.MaxValue } [NetSerializable] public partial struct Silo { public Huge Size; }")]
    [InlineData("[System.Flags] public enum Signs { None = 0, Minus = -1 } [NetSerializable] public partial struct Silo { public Signs Sign; }")]
    [InlineData("[NetSerializable] public partial struct Silo { [NetRange(long.MinValue, long.MaxValue)] public long Any; [NetBits(64)] public ulong All; }")]
    [InlineData("[NetSerializable] public partial struct Silo { }")]
    public void Generates_code_that_compiles(string declaration)
    {
        GeneratorHarness.Result result = GeneratorHarness.Run(Usings + declaration);

        Assert.Empty(result.Diagnostics);
        Assert.NotEmpty(result.Generated);
        Assert.Empty(result.CompilationProblems);
    }
}
