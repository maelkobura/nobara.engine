// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;

namespace Nobara.Cli.Tests;

/// <summary>
/// <c>nobara test</c> on a game whose executables are a stand-in that does
/// what its environment says: the orchestration, the checks, the budgets,
/// the report, and the exit codes, without building a game.
/// </summary>
public sealed class TestCommandTests : IDisposable
{
    private readonly GameFolder _game = new();

    public TestCommandTests()
    {
        _game.Project("""<Local path="src/Example.Mobs" />""").Engine("""<Loop tickRate="20"><Phase name="Simulation" fixed="true" /></Loop>""").Build();
        _game.Module("src/Example.Mobs", "Example.Mobs");
        InstallFake(_game, "client", "Example Game.exe");
        InstallFake(_game, "server", "Example GameServer.exe");
    }

    public void Dispose() => _game.Dispose();

    [Fact]
    public void Runs_a_server_and_a_bot_host_then_stops_the_server_and_passes()
    {
        Scenario("walk", """
            <Description>Twenty bots walk around a server.</Description>
            <Run>
              <Port name="game" />
              <Process name="server" target="server" ready="listening" stopAfter="bots">
                <Environment name="FAKE_LINES" value="listening|ASSERT PASS the server listens" />
                <Environment name="FAKE_WAIT" value="input" />
                <Environment name="FAKE_SETTINGS" value="1" />
                <Setting key="network.port" value="{port:game}" />
                <Expect>ASSERT PASS the server listens</Expect>
                <Expect>standard input closed: stopping</Expect>
              </Process>
              <Process name="bots" target="client" after="server">
                <Argument>--profile</Argument>
                <Bots count="20" script="wander" address="127.0.0.1:{port:game}" />
                <Environment name="FAKE_LINES" value="ASSERT PASS the bots connect|SCENARIO PASS walk" />
                <ExpectFile>expected-bots.txt</ExpectFile>
              </Process>
            </Run>
            """);
        _game.Write("scenarios/walk/expected-bots.txt", "# The lines of the bot host.\nNOBARA_BOT_COUNT=20\n\nNOBARA_BOT_SCRIPT=wander\nASSERT PASS the bots connect\n");

        CliResult result = Test("walk");

        Assert.True(result.ExitCode == 0, result.ToString());
        Assert.Contains("PASS walk", result.Output, StringComparison.Ordinal);
        string server = _game.Read("out/test/walk/server.log");
        string bots = _game.Read("out/test/walk/bots.log");
        Assert.Contains("--data", server, StringComparison.Ordinal);
        Assert.Contains("--test", server, StringComparison.Ordinal);
        Assert.Contains("--profile", bots, StringComparison.Ordinal);

        // The port of the server is free, written in its settings, and given to the bots.
        string port = System.Text.RegularExpressions.Regex.Match(server, "key=\"network.port\" value=\"(\\d+)\"").Groups[1].Value;
        Assert.NotEmpty(port);
        Assert.Contains($"NOBARA_BOT_ADDRESS=127.0.0.1:{port}", bots, StringComparison.Ordinal);

        // The bots started once the server was ready.
        Assert.True(Time(bots, "started") >= Time(server, "listening"));

        using JsonDocument report = JsonDocument.Parse(_game.Read("out/test/report.json"));
        JsonElement scenario = Assert.Single(report.RootElement.GetProperty("results").EnumerateArray());
        Assert.Equal(1, report.RootElement.GetProperty("format").GetInt32());
        Assert.Equal("scenario", scenario.GetProperty("kind").GetString());
        Assert.Equal("passed", scenario.GetProperty("outcome").GetString());
        Assert.Equal("Twenty bots walk around a server.", scenario.GetProperty("description").GetString());
        JsonElement[] processes = scenario.GetProperty("runs")[0].GetProperty("processes").EnumerateArray().ToArray();
        Assert.Equal(["server", "bots"], processes.Select(p => p.GetProperty("name").GetString()));
        Assert.All(processes, p => Assert.Equal(0, p.GetProperty("exitCode").GetInt32()));
        Assert.Equal("the server listens", processes[0].GetProperty("asserts")[0].GetProperty("name").GetString());
    }

    [Fact]
    public void Fails_on_a_failed_assertion_and_on_a_missing_line()
    {
        Scenario("asserts", """
            <Run>
              <Process name="server" target="server">
                <Environment name="FAKE_LINES" value="ASSERT PASS one|!ASSERT FAIL two: it was 3|three" />
                <Expect>three</Expect>
                <Expect>ASSERT PASS one</Expect>
              </Process>
            </Run>
            """);

        CliResult result = Test("asserts");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("FAIL asserts", result.Output, StringComparison.Ordinal);
        Assert.Contains("server: no line holds: ASSERT FAIL: ", result.Output, StringComparison.Ordinal);
        Assert.Contains("ASSERT FAIL two: it was 3", result.Output, StringComparison.Ordinal);
        Assert.Contains("server: expected, in order: ASSERT PASS one: found only before the line expected before it", result.Output, StringComparison.Ordinal);
        Assert.Contains("scenarios failed: asserts", result.Errors, StringComparison.Ordinal);

        using JsonDocument report = JsonDocument.Parse(_game.Read("out/test/report.json"));
        JsonElement asserts = report.RootElement.GetProperty("results")[0].GetProperty("runs")[0].GetProperty("processes")[0].GetProperty("asserts");
        JsonElement two = asserts.EnumerateArray().Single(a => a.GetProperty("name").GetString() == "two");
        Assert.False(two.GetProperty("passed").GetBoolean());
        Assert.Equal("it was 3", two.GetProperty("detail").GetString());
    }

    [Fact]
    public void Checks_budgets_on_measures_of_files_and_of_lines()
    {
        Scenario("budget", """
            <Run>
              <Process name="server" target="server">
                <Environment name="FAKE_LINES" value="MEASURE voxel.memoryMiB 180 MiB|MEASURE ignored text" />
                <Environment name="FAKE_MEASURES" value="profiler={&quot;server&quot;:{&quot;phase&quot;:{&quot;Simulation&quot;:{&quot;meanMs&quot;:31.5}}}};bots={&quot;each&quot;:[{&quot;bytes&quot;:900},{&quot;bytes&quot;:1200}]}" />
                <Budget measure="voxel.memoryMiB" max="200" />
                <Budget measure="profiler.server.phase.Simulation.meanMs" max="60%" tolerance="5%" />
                <Budget measure="bots.each[*].bytes" max="1000" />
                <Budget measure="bots.each[*].bytes" min="2000" requires="timing" />
                <Budget measure="network.absent" max="1" />
              </Process>
            </Run>
            """);

        CliResult result = Test("budget", "--without", "timing");

        Assert.Equal(1, result.ExitCode);

        // 60% of a tick at 20 ticks per second is 30 ms, 31.5 with the tolerance.
        Assert.DoesNotContain("Simulation.meanMs", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("voxel.memoryMiB", result.Output, StringComparison.Ordinal);
        Assert.Contains("server: budget bots.each[*].bytes at most 1000: out of bounds: bots.each[1].bytes = 1200", result.Output, StringComparison.Ordinal);
        Assert.Contains("server: budget network.absent at most 1: the process reported no such measure", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("at least 2000", result.Output, StringComparison.Ordinal);

        using JsonDocument report = JsonDocument.Parse(_game.Read("out/test/report.json"));
        JsonElement process = report.RootElement.GetProperty("results")[0].GetProperty("runs")[0].GetProperty("processes")[0];
        Assert.Equal(180, process.GetProperty("measures").GetProperty("voxel.memoryMiB").GetDouble());
        Assert.Equal(31.5, process.GetProperty("measures").GetProperty("profiler.server.phase.Simulation.meanMs").GetDouble());
        Assert.Equal(["passed", "passed", "failed", "skipped", "failed"], process.GetProperty("budgets").EnumerateArray().Select(b => b.GetProperty("outcome").GetString()));
    }

    [Fact]
    public void Kills_every_process_and_fails_when_the_scenario_runs_too_long()
    {
        Scenario("slow", """
            <Timeout>2</Timeout>
            <Run>
              <Process name="server" target="server" ready="never written">
                <Environment name="FAKE_WAIT" value="60000" />
              </Process>
              <Process name="client" target="client" after="server" />
            </Run>
            """);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        CliResult result = Test("slow");

        Assert.Equal(1, result.ExitCode);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), watch.Elapsed.ToString());
        Assert.Contains("the scenario did not end within 2 s: server still running", result.Output, StringComparison.Ordinal);
        Assert.Contains("client: not started: server was not ready in time", result.Output, StringComparison.Ordinal);
        Assert.Contains("server: exit code 0: it did not exit and was killed", result.Output, StringComparison.Ordinal);
        Assert.Empty(System.Diagnostics.Process.GetProcessesByName("Example GameServer"));
    }

    [Fact]
    public void Fails_when_a_process_crashes_and_names_its_crash_report()
    {
        Scenario("crash", """
            <Run>
              <Process name="server" target="server">
                <Environment name="FAKE_CRASH_REPORT" value="1" />
                <Environment name="FAKE_CRASH" value="1" />
              </Process>
            </Run>
            """);

        CliResult result = Test("crash");

        Assert.Equal(1, result.ExitCode);
        Assert.Matches(@"server: exit code 0: it exited with -?\d+; crash report: .*crash-\d+-server\.txt", result.Output);
        string log = _game.Read("out/test/crash/server.log");
        Assert.Contains("the fake game crashes", log, StringComparison.Ordinal);
    }

    [Fact]
    public void Skips_what_needs_a_missing_capability()
    {
        Scenario("window", """
            <Requires>gpu</Requires>
            <Run><Process name="client" target="client" /></Run>
            """);
        Scenario("headless", """
            <Run>
              <Process name="server" target="server" />
              <Process name="client" target="client" requires="gpu" />
              <Process name="viewer" target="client" after="client" />
            </Run>
            """);

        CliResult result = Test("--without", "gpu,audio");

        Assert.True(result.ExitCode == 0, result.ToString());
        Assert.Contains("SKIP window: needs gpu", result.Output, StringComparison.Ordinal);
        Assert.Contains("client skipped: needs gpu", result.Output, StringComparison.Ordinal);
        Assert.Contains("viewer skipped: waits for client, which is skipped", result.Output, StringComparison.Ordinal);
        Assert.Contains("1 passed, 0 failed, 1 skipped", result.Output, StringComparison.Ordinal);
        Assert.False(_game.Exists("out/test/headless/client.log"));
    }

    [Fact]
    public void Runs_the_scenarios_named_by_patterns()
    {
        foreach (string name in new[] { "01-boot", "02-loop", "10-world" })
        {
            Scenario(name, """<Run><Process name="server" target="server" /></Run>""");
        }

        CliResult result = Test("0*", "10-world", "01-*");

        Assert.True(result.ExitCode == 0, result.ToString());
        Assert.Equal(["01-boot", "02-loop", "10-world"], result.Output.Split('\n').Where(l => l.StartsWith("PASS ", StringComparison.Ordinal)).Select(l => l[5..l.IndexOf(' ', 5)]));

        CliResult unknown = Test("99-*");
        Assert.Equal(1, unknown.ExitCode);
        Assert.Contains("no scenario matches '99-*'; scenarios: 01-boot, 02-loop, 10-world", unknown.Errors, StringComparison.Ordinal);
    }

    [Fact]
    public void Stops_before_running_anything_when_a_scenario_file_has_problems()
    {
        Scenario("good", """<Run><Process name="server" target="server" /></Run>""");
        Scenario("broken", """<Run><Process name="server" target="server" wait="1" /></Run>""");

        CliResult result = Test();

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("error NCLI005: <Process> has no attribute 'wait'", result.Errors, StringComparison.Ordinal);
        Assert.False(_game.Exists("out/test/report.json"));
    }

    [Fact]
    public void Checks_a_build_that_must_be_refused()
    {
        _game.Write("scenarios/cycle/project.nobara", """<NobaraProject format="1"><Id>example.cycle</Id><Name>Cycle</Name><Version>0.1.0</Version><Modules><Local path="A" /><Local path="B" /></Modules></NobaraProject>""");
        _game.Write("scenarios/cycle/engine.nobara", """<NobaraEngine format="1" />""");
        _game.Write("scenarios/cycle/build.nobara", """<NobaraBuild format="1"><Target name="server"><Platform>win-x64</Platform><Side>server</Side></Target></NobaraBuild>""");
        _game.Module("scenarios/cycle/A", "Example.A", """<Dependencies><Module id="Example.B" version="^1.0" /></Dependencies>""");
        _game.Module("scenarios/cycle/B", "Example.B", """<Dependencies><Module id="Example.A" version="^1.0" /></Dependencies>""");
        Scenario("cycle", """
            <Build target="server" exitCode="1">
              <Expect>NRC204</Expect>
              <Forbid>Installed </Forbid>
            </Build>
            """);

        CliResult result = Test("cycle");

        Assert.True(result.ExitCode == 0, result.ToString() + _game.Read("out/test/cycle/build-server.log"));
        Assert.Contains("NRC204", _game.Read("out/test/cycle/build-server.log"), StringComparison.Ordinal);
    }

    [Fact]
    public void Refuses_options_of_another_command()
    {
        Assert.Equal(2, Test("--no-build", "--rebuild").ExitCode);
        Assert.Equal(2, _game.Run("build", "--without", "gpu").ExitCode);
        Assert.Equal(2, _game.Run("test", "--report").ExitCode);
    }

    private CliResult Test(params string[] args) => _game.Run(["test", "--no-build", .. args]);

    private void Scenario(string name, string body) =>
        _game.Write($"scenarios/{name}/scenario.nobara", $"<NobaraScenario format=\"1\">\n{body}\n</NobaraScenario>\n");

    private static DateTime Time(string log, string text)
    {
        string line = log.Split('\n').First(l => l.Contains(text, StringComparison.Ordinal));
        return DateTime.ParseExact(line[..23], "yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Installs the stand-in as the executable of a target: its launcher finds FakeGame.dll next to it.</summary>
    internal static void InstallFake(GameFolder game, string target, string executable)
    {
        string source = Path.Combine(EngineFeed.Repository, "tools", "Nobara.Cli.Tests", "FakeGame", "bin", EngineFeed.BuildConfiguration, "net10.0");
        string folder = Path.Combine(game.Root, "out", target);
        Directory.CreateDirectory(folder);
        foreach (string file in new[] { "FakeGame.dll", "FakeGame.runtimeconfig.json", "FakeGame.deps.json" })
        {
            File.Copy(Path.Combine(source, file), Path.Combine(folder, file));
        }

        File.Copy(Path.Combine(source, "FakeGame.exe"), Path.Combine(folder, executable));
    }
}
