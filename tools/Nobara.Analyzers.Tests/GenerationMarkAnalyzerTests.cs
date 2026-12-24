// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Analyzers.Tests;

public sealed class GenerationMarkAnalyzerTests
{
    private const string Mark = "[assembly: Nobara.Core.DeterministicGeneration]\n";

    private static readonly Setup WithTerrain = new()
    {
        Libraries =
        [
            ("Example.Terrain", """
                [assembly: Nobara.Core.DeterministicGeneration]
                namespace Nobara.Core
                {
                    internal sealed class DeterministicGenerationAttribute : System.Attribute { }
                }

                namespace Example.Terrain
                {
                    [Nobara.Core.DeterministicGeneration] public interface IStep { void Run(); }
                    [Nobara.Core.DeterministicGeneration] public abstract class Carver { }
                    public interface ILateStep : IStep { }
                    public interface IObserver { }
                }
                """),
        ],
    };

    private const string Steps = """
        using Example.Terrain;
        public sealed class {|NOB705:OreStep|} : IStep { public void Run() { } }
        public struct {|NOB705:LateStep|} : ILateStep { public void Run() { } }
        public abstract class {|NOB705:Caves|} : Carver { }
        public sealed class {|NOB705:WideCaves|} : Caves { }
        public interface IMyStep : IStep { }
        [Nobara.Core.DeterministicGeneration] public abstract class {|NOB705:Erosion|} { }
        public sealed class Counter : IObserver { }
        """;

    [Fact]
    public void Reports_contracts_of_another_assembly_implemented_without_the_mark()
    {
        AnalyzerVerifier.Verify(new GenerationMarkAnalyzer(), Steps, WithTerrain);
    }

    [Fact]
    public void Accepts_them_in_a_marked_assembly()
    {
        string steps = Steps.Replace("{|NOB705:", string.Empty, StringComparison.Ordinal).Replace("|}", string.Empty, StringComparison.Ordinal);
        AnalyzerVerifier.Verify(new GenerationMarkAnalyzer(), steps.Replace("using Example.Terrain;", "using Example.Terrain;\n" + Mark, StringComparison.Ordinal), WithTerrain);
    }
}
