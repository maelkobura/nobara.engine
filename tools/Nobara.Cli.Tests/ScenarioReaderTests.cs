// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Cli.Testing;
using Nobara.ResourceCompiler;

namespace Nobara.Cli.Tests;

/// <summary>The file <c>scenario.nobara</c>: what it holds and what it refuses.</summary>
public sealed class ScenarioReaderTests : IDisposable
{
    private readonly GameFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Reads_the_steps_processes_checks_and_budgets()
    {
        _folder.Write("walk/expected.txt", "# Comment\n\nfirst\n  second  \n");
        Scenario? scenario = Read("""
            <NobaraScenario format="1">
              <Description> Bots walk. </Description>
              <Requires>gpu audio</Requires>
              <Timeout>90</Timeout>
              <Build target="refused" development="true" exitCode="1"><Expect>NRC201</Expect><Forbid>Installed</Forbid></Build>
              <Run>
                <Port name="game" />
                <Process name="server" target="server-win" ready="listening" stopAfter="bots">
                  <Argument>--profile</Argument>
                  <Environment name="EXAMPLE_PROFILE" value="walk {&quot;json&quot;: 1}" />
                  <Setting key="network.port" value="{port:game}" />
                  <ExpectFile>expected.txt</ExpectFile>
                  <Budget measure="profiler.server.phase.Simulation.meanMs" max="60%" tolerance="10%" requires="timing" />
                  <Budget measure="bots.totals.bytesReceived" min="1000" max="2e6" />
                </Process>
                <Process name="bots" target="client-win" after="server" exitCode="3">
                  <Bots count="200" script="wander" address="127.0.0.1:{port:game}" />
                </Process>
              </Run>
            </NobaraScenario>
            """, out DiagnosticBag diagnostics);

        Assert.Empty(diagnostics.Items);
        Assert.NotNull(scenario);
        Assert.Equal("walk", scenario.Name);
        Assert.Equal("Bots walk.", scenario.Description);
        Assert.Equal(["gpu", "audio"], scenario.Requires);
        Assert.Equal(TimeSpan.FromSeconds(90), scenario.Timeout);

        var build = Assert.IsType<BuildStep>(scenario.Steps[0]);
        Assert.Equal(("refused", true, 1), (build.Target, build.Development, build.Checks.ExitCode));
        Assert.Equal(["Installed"], build.Checks.Forbidden);

        var run = Assert.IsType<RunStep>(scenario.Steps[1]);
        Assert.Equal(["game"], run.Ports);
        ProcessSpec server = run.Processes[0];
        Assert.Equal(("listening", "bots", (string?)null), (server.Ready, server.StopAfter, server.After));
        Assert.Equal(["--profile"], server.Arguments);
        Assert.Equal(("EXAMPLE_PROFILE", "walk {\"json\": 1}"), server.Environment[0]);
        Assert.Equal(("network.port", "{port:game}"), server.Settings[0]);
        Assert.Equal(["first", "second"], server.Checks.Expected.Select(e => e.Text));
        Assert.Equal("line 4 of expected.txt", server.Checks.Expected[1].Source);
        Assert.Equal(["ASSERT FAIL", "SCENARIO FAIL"], server.Checks.Forbidden);
        Budget tick = server.Budgets[0];
        Assert.Equal((0.6, true, 0.1), (tick.Max!.Value.Value, tick.Max.Value.OfTick, tick.Tolerance));
        Assert.Equal(20, tick.Max.Value.Resolve(30), 6);
        Assert.Equal(["timing"], tick.Requires);
        Assert.Equal((1000, 2e6), (server.Budgets[1].Min!.Value.Value, server.Budgets[1].Max!.Value.Value));

        ProcessSpec bots = run.Processes[1];
        Assert.Equal(new BotsSpec(200, "wander", "127.0.0.1:{port:game}"), bots.Bots);
        Assert.Equal(3, bots.Checks.ExitCode);
    }

    [Fact]
    public void Reports_each_problem_with_its_line()
    {
        Scenario? scenario = Read("""
            <NobaraScenario format="1">
              <Timeout>soon</Timeout>
              <Steps />
              <Run>
                <Process name="server" target="server" stopAfter="nobody" after="client" wait="1">
                  <Setting key="network.port" value="{port:game}" />
                  <Budget measure="tick" />
                  <Budget measure="tick" max="fast" tolerance="ten" />
                  <ExpectFile>missing.txt</ExpectFile>
                  <ExpectFile>../outside.txt</ExpectFile>
                  <Budget measure="tick" max="1e400" />
                </Process>
                <Process name="client" target="client" after="server" development="maybe" />
                <Process name="client" target="client" />
              </Run>
            </NobaraScenario>
            """, out DiagnosticBag diagnostics);

        Assert.Null(scenario);
        string[] messages = diagnostics.Items.Select(d => d.ToString()).ToArray();
        Assert.Contains(messages, m => m.EndsWith("(2,4): error NCLI005: <Timeout> is a number of seconds above 0, not 'soon'", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.EndsWith("(3,4): error NCLI005: <NobaraScenario> has no element <Steps>", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.EndsWith("error NCLI005: <Process> has no attribute 'wait'", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.EndsWith("error NCLI005: '{port:game}' names no <Port> of this run", StringComparison.Ordinal));
        Assert.Single(messages, m => m.EndsWith("error NCLI005: a <Budget> needs min, max, or both", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.EndsWith("error NCLI005: max is a number, or a percentage of the duration of a tick such as '60%', not 'fast'", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.EndsWith("error NCLI005: tolerance is a percentage such as '10%', not 'ten'", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.EndsWith("error NCLI005: the expected file 'missing.txt' does not exist", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.EndsWith("error NCLI005: the expected file '../outside.txt' is outside the folder of the scenario", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.EndsWith("not '1e400'", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.EndsWith("error NCLI005: stopAfter=\"nobody\" names no other process of this run", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.EndsWith("error NCLI005: process 'server' waits for itself through after=", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.EndsWith("error NCLI005: development is 'true' or 'false', not 'maybe'", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.EndsWith("error NCLI005: process 'client' is declared twice in this run", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("<Scenario format=\"1\"><Run /></Scenario>", "the root element is 'Scenario', expected 'NobaraScenario'")]
    [InlineData("<NobaraScenario><Run /></NobaraScenario>", "<NobaraScenario> needs format=\"1\"")]
    [InlineData("<NobaraScenario format=\"1\" />", "a scenario needs at least one <Build> or <Run>")]
    [InlineData("<NobaraScenario format=\"1\"><Run /></NobaraScenario>", "a <Run> needs at least one <Process>")]
    [InlineData("<NobaraScenario format=\"1\"><Run>", "the file is not well-formed XML")]
    public void Refuses_a_file_that_is_not_a_scenario(string text, string message)
    {
        Assert.Null(Read(text, out DiagnosticBag diagnostics));
        Assert.Contains(diagnostics.Items, d => d.Code == "NCLI005" && d.Message.Contains(message, StringComparison.Ordinal));
    }

    private Scenario? Read(string text, out DiagnosticBag diagnostics)
    {
        _folder.Write("walk/scenario.nobara", text);
        diagnostics = new DiagnosticBag();
        return ScenarioReader.Read(Path.Combine(_folder.Root, "walk"), diagnostics);
    }
}
