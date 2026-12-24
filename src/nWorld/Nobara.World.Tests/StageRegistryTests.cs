// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.World.Tests.Support;
using F = Nobara.Formats;

namespace Nobara.World.Tests;

/// <summary>The order of the stages, and the mistakes that nWorld reports before any world.</summary>
public sealed class StageRegistryTests : IDisposable
{
    private static readonly StageOptions Writes = new() { Writes = [GenerationData.Blocks] };

    private readonly WorldHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void InsertedStagesFollowTheirPlaceThenTheirName()
    {
        Insert(stages => stages
            .InsertAfter(InsertionPoints.Ground, "example.play.b", Writes, Nothing)
            .InsertAfter(InsertionPoints.Ground, "example.play.a", Writes, Nothing)
            .InsertBefore(InsertionPoints.Ground, "example.play.c", Writes, Nothing)
            .InsertAfter("example.play.a", "example.play.after_a", Writes, Nothing)
            .InsertBefore(HillsStages.Shape, "example.play.first", Writes, Nothing));

        Assert.Equal(
            ["example.play.first", HillsStages.Shape, HillsStages.Caves, HillsStages.Surface, "example.play.c", "example.play.a", "example.play.after_a", "example.play.b", HillsStages.Trees],
            Stages());
        Assert.Equal("example.play", _harness.PlayContext.Resolve<IGeneratorRegistry>().Generators[0].Stages[0].ModuleId);
    }

    [Fact]
    public void AStageThatIsTurnedOffKeepsItsPlace()
    {
        Insert(stages => stages.InsertAfter(HillsStages.Caves, "example.play.lakes", Writes, Nothing));

        Assert.Equal([HillsStages.Shape, "example.play.lakes", HillsStages.Surface, HillsStages.Trees], Stages($"""<Stage name="{HillsStages.Caves}" enabled="false"/>"""));
    }

    [Fact]
    public void AStageOfAModuleThatIsNotThereMayStayTurnedOff()
    {
        Assert.Equal(4, Stages("""<Stage name="some.mod.ores" enabled="false"/>""").Length);
        Assert.Contains(_harness.Log.Entries, e => e.Level == LogLevel.Warning && e.ToString().Contains("some.mod.ores", StringComparison.Ordinal));
    }

    [Fact]
    public void AnInsertionWithdrawnBeforeTheStartInsertsNothing()
    {
        _harness.OnPlayInitialize = context =>
            context.Resolve<IGeneratorRegistry>().InsertStages(context, s => s.InsertAfter(InsertionPoints.Ground, "example.play.a", Writes, Nothing)).Dispose();

        Assert.Equal(4, Stages().Length);
        Assert.Throws<InvalidOperationException>(() => _harness.PlayContext.Resolve<IGeneratorRegistry>().InsertStages(_harness.PlayContext, _ => { }));
    }

    [Fact]
    public void TheMistakesAreReportedWhenTheGameLoads()
    {
        AssertProblem("which it does not have", null, """<Stage name="example.terrain.rivers" enabled="false"/>""");
        AssertProblem("which the generator does not have", s => s.InsertAfter("example.terrain.rivers", "example.play.a", Writes, Nothing));
        AssertProblem("declared twice", s => s.InsertAfter(InsertionPoints.Ground, "example.play.a", Writes, Nothing).InsertBefore(InsertionPoints.Ground, "example.play.a", Writes, Nothing));
        AssertProblem("must be named", s => s.InsertAfter(InsertionPoints.Ground, "example.terrain.a", Writes, Nothing));
        AssertProblem("writes nothing", s => s.InsertAfter(InsertionPoints.Ground, "example.play.a", new StageOptions(), Nothing));
        AssertProblem("radii", s => s.InsertAfter(InsertionPoints.Ground, "example.play.a", new StageOptions { HorizontalRadius = 5, Writes = [GenerationData.Blocks] }, Nothing));
    }

    private static IGenerationStage Nothing(StageContext context) => new ActionStage(static (in StageChunk _) => { });

    private void Insert(Action<StageInsertions> insert) => _harness.OnPlayInitialize = context => context.Resolve<IGeneratorRegistry>().InsertStages(context, insert);

    private string[] Stages(string content = "")
    {
        using Engine engine = _harness.With(GeneratedWorld.Worlds("<Band min=\"0\" max=\"31\"/>" + content)).Start();
        return [.. _harness.PlayContext.Resolve<IGeneratorRegistry>().Get(GeneratedWorld.GeneratorId).Stages.Select(s => s.Name)];
    }

    private static void AssertProblem(string message, Action<StageInsertions>? insert, string content = "")
    {
        using var harness = new WorldHarness();
        if (insert is not null) harness.OnPlayInitialize = context => context.Resolve<IGeneratorRegistry>().InsertStages(context, insert);
        EngineStopException stop = Assert.Throws<EngineStopException>(() => harness.With(GeneratedWorld.Worlds("<Band min=\"0\" max=\"31\"/>" + content)).Start());
        WorldLoadException exception = Assert.IsType<WorldLoadException>(stop.InnerException);
        Assert.Contains(exception.Problems, p => p.ObjectId == GeneratedWorld.GeneratorId && p.Message.Contains(message, StringComparison.Ordinal));
    }
}
