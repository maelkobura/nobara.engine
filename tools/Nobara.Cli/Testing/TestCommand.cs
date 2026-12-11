// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Text.RegularExpressions;
using Nobara.ResourceCompiler;

namespace Nobara.Cli.Testing;

/// <summary>
/// <c>nobara test [scenario…]</c>: runs the scenarios of
/// <c>scenarios/</c>, or those named, writes the report, and tells whether
/// every one passed.
/// </summary>
internal static class TestCommand
{
    /// <summary>The folder of the scenarios of a game.</summary>
    public const string ScenariosFolder = "scenarios";

    /// <summary>Runs the command.</summary>
    /// <param name="directory">The folder of the game.</param>
    /// <param name="patterns">The scenarios to run, by name, <c>*</c> standing for any text; every scenario when empty.</param>
    /// <param name="options">How to run them.</param>
    /// <param name="reportPath">Where to write the machine report; <c>out/test/report.json</c> when <see langword="null"/>.</param>
    /// <param name="reporter">Receives the progress and the problems.</param>
    /// <returns><see langword="true"/> when no scenario failed.</returns>
    public static bool Run(string directory, IReadOnlyList<string> patterns, TestOptions options, string? reportPath, Reporter reporter)
    {
        var diagnostics = new DiagnosticBag();
        GameFiles? files = GameFiles.Read(directory, engine: true, build: true, diagnostics);
        if (!reporter.Report(diagnostics.Items) || files is null)
        {
            return false;
        }

        string scenariosFolder = Path.Combine(files.Root, ScenariosFolder);
        List<string> folders = Directory.Exists(scenariosFolder)
            ? Directory.EnumerateDirectories(scenariosFolder).Where(f => File.Exists(Path.Combine(f, Scenario.FileName))).Order(StringComparer.OrdinalIgnoreCase).ToList()
            : [];
        if (folders.Count == 0)
        {
            reporter.Error($"no scenario in {scenariosFolder}: a scenario is a folder with a {Scenario.FileName} file.");
            return false;
        }

        var selected = new List<string>();
        foreach (string pattern in patterns)
        {
            var regex = new Regex("^" + Regex.Escape(pattern).Replace(@"\*", ".*", StringComparison.Ordinal) + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            List<string> matches = folders.Where(f => regex.IsMatch(Path.GetFileName(f))).ToList();
            if (matches.Count == 0)
            {
                reporter.Error($"no scenario matches '{pattern}'; scenarios: {string.Join(", ", folders.Select(Path.GetFileName))}");
                return false;
            }

            selected.AddRange(matches.Where(m => !selected.Contains(m)));
        }

        if (patterns.Count == 0)
        {
            selected = folders;
        }

        var scenarios = new List<Scenario>();
        foreach (string folder in selected)
        {
            var scenarioDiagnostics = new DiagnosticBag();
            Scenario? scenario = ScenarioReader.Read(folder, scenarioDiagnostics);
            reporter.Report(scenarioDiagnostics.Items);
            if (scenario is not null)
            {
                scenarios.Add(scenario);
            }
        }

        if (scenarios.Count != selected.Count)
        {
            return false;
        }

        string results = Path.Combine(files.Root, "out", "test");
        string report = reportPath is null ? Path.Combine(results, "report.json") : Path.GetFullPath(reportPath, directory);
        DateTimeOffset started = DateTimeOffset.UtcNow;
        var watch = Stopwatch.StartNew();
        var runner = new ScenarioRunner(files, options, reporter, results);
        var outcomes = new List<ScenarioResult>();
        foreach (Scenario scenario in scenarios)
        {
            reporter.Info($"== {scenario.Name}");
            ScenarioResult result = runner.Run(scenario);
            outcomes.Add(result);
            Print(result, reporter);
        }

        TestReport.Write(report, files.Project.Name, started, watch.Elapsed, outcomes);
        int passed = outcomes.Count(r => r.Outcome == TestOutcome.Passed);
        int failed = outcomes.Count(r => r.Outcome == TestOutcome.Failed);
        int skipped = outcomes.Count(r => r.Outcome == TestOutcome.Skipped);
        reporter.Info($"{passed} passed, {failed} failed, {skipped} skipped in {watch.Elapsed.TotalSeconds:0.0} s. Report: {report}");
        if (failed > 0)
        {
            reporter.Error($"scenarios failed: {string.Join(", ", outcomes.Where(r => r.Outcome == TestOutcome.Failed).Select(r => r.Name))}");
        }

        return failed == 0;
    }

    private static void Print(ScenarioResult result, Reporter reporter)
    {
        switch (result.Outcome)
        {
            case TestOutcome.Skipped:
                reporter.Info($"SKIP {result.Name}: {result.Reason}");
                break;
            case TestOutcome.Passed:
                foreach (ProcessResult process in result.Runs.SelectMany(r => r.Processes))
                {
                    if (process.Skipped.Length > 0)
                    {
                        reporter.Info($"  {process.Name} skipped: {process.Skipped}");
                    }

                    foreach (BudgetResult budget in process.Budgets)
                    {
                        string values = string.Join(", ", budget.Values.Take(3).Select(v => FormattableString.Invariant($"{v.Measure} = {v.Value:0.###}")));
                        reporter.Info($"  {process.Name}: budget {budget.Budget.Measure} {(budget.Skipped ? budget.Detail : "held")}{(values.Length > 0 ? ": " + values : string.Empty)}{(budget.Values.Count > 3 ? ", …" : string.Empty)}");
                    }
                }

                reporter.Info($"PASS {result.Name} ({result.Duration.TotalSeconds:0.0} s)");
                break;
            default:
                foreach (string failure in result.Failures)
                {
                    reporter.Info("  " + failure);
                }

                reporter.Info($"FAIL {result.Name} ({result.Duration.TotalSeconds:0.0} s); logs in {Path.Combine("out", "test", result.Name)}");
                break;
        }
    }
}
