// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nobara.Cli.Testing;

/// <summary>A check of a run and whether it held.</summary>
/// <param name="Description">What was checked, such as <c>exit code 0</c>.</param>
/// <param name="Passed">Whether it held.</param>
/// <param name="Detail">Why it did not, or an empty string.</param>
internal sealed record CheckResult(string Description, bool Passed, string Detail = "");

/// <summary>A line <c>ASSERT PASS|FAIL</c> that a process logged.</summary>
internal sealed record AssertLine(string Name, bool Passed, string Detail);

/// <summary>A budget, the values it checked, and whether they held.</summary>
internal sealed record BudgetResult(Budget Budget, IReadOnlyList<(string Measure, double Value)> Values, double? Min, double? Max, bool Passed, bool Skipped, string Detail);

/// <summary>Checks the output and the measures of a build or a process.</summary>
internal static partial class OutputChecks
{
    [GeneratedRegex(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3} ", RegexOptions.CultureInvariant)]
    private static partial Regex Timestamp();

    [GeneratedRegex(@"\bMEASURE ([A-Za-z0-9_.:\[\]-]+) (-?[0-9]+(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?)(?:\s|$)", RegexOptions.CultureInvariant)]
    private static partial Regex MeasureLine();

    [GeneratedRegex(@"\bASSERT (PASS|FAIL) (.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex AssertLineRegex();

    /// <summary>
    /// Merges the standard output and the error output of a process. The
    /// engine writes errors to one and the rest to the other, each entry
    /// starting with a time stamp: the entries are ordered by time stamp,
    /// then by arrival, and a line without one, such as a stack trace, stays
    /// with the entry before it.
    /// </summary>
    public static List<string> Merge(IReadOnlyList<(int Stream, string Line)> lines)
    {
        var entries = new List<(string Time, int Order, List<string> Lines)>();
        var current = new Dictionary<int, List<string>>();
        foreach ((int stream, string line) in lines)
        {
            if (Timestamp().IsMatch(line) || !current.TryGetValue(stream, out List<string>? entry))
            {
                entry = [];
                current[stream] = entry;
                string time = Timestamp().IsMatch(line) ? line[..23] : entries.Count > 0 ? entries[^1].Time : string.Empty;
                entries.Add((time, entries.Count, entry));
            }

            entry.Add(line);
        }

        return entries.OrderBy(e => e.Time, StringComparer.Ordinal).ThenBy(e => e.Order).SelectMany(e => e.Lines).ToList();
    }

    /// <summary>Checks the exit code and the lines of an output.</summary>
    public static List<CheckResult> Check(LogChecks checks, int? exitCode, IReadOnlyList<string> output)
    {
        var results = new List<CheckResult>
        {
            exitCode == checks.ExitCode
                ? new CheckResult($"exit code {checks.ExitCode}", true)
                : new CheckResult($"exit code {checks.ExitCode}", false, exitCode is null ? "it did not exit and was killed" : $"it exited with {exitCode}"),
        };

        int index = 0;
        foreach (ExpectedLine expected in checks.Expected)
        {
            int found = -1;
            for (int i = index; i < output.Count; i++)
            {
                if (output[i].Contains(expected.Text, StringComparison.Ordinal))
                {
                    found = i;
                    break;
                }
            }

            if (found < 0)
            {
                bool earlier = output.Take(index).Any(l => l.Contains(expected.Text, StringComparison.Ordinal));
                results.Add(new CheckResult($"expected, in order: {expected.Text}", false, earlier ? $"found only before the line expected before it ({expected.Source})" : $"not found ({expected.Source})"));

                // The lines after a missing one are not checked: they would all fail for the same reason.
                break;
            }

            results.Add(new CheckResult($"expected, in order: {expected.Text}", true));
            index = found + 1;
        }

        foreach (string forbidden in checks.Forbidden)
        {
            string? line = output.FirstOrDefault(l => l.Contains(forbidden, StringComparison.Ordinal));
            results.Add(line is null ? new CheckResult($"no line holds: {forbidden}", true) : new CheckResult($"no line holds: {forbidden}", false, line.Trim()));
        }

        return results;
    }

    /// <summary>Reads the lines <c>ASSERT PASS &lt;name&gt;</c> and <c>ASSERT FAIL &lt;name&gt;: &lt;detail&gt;</c>.</summary>
    public static List<AssertLine> Asserts(IEnumerable<string> output)
    {
        var asserts = new List<AssertLine>();
        foreach (string line in output)
        {
            Match match = AssertLineRegex().Match(line);
            if (!match.Success)
            {
                continue;
            }

            bool passed = match.Groups[1].Value == "PASS";
            string rest = match.Groups[2].Value.Trim();
            int colon = passed ? -1 : rest.IndexOf(": ", StringComparison.Ordinal);
            asserts.Add(colon < 0 ? new AssertLine(rest, passed, string.Empty) : new AssertLine(rest[..colon].TrimEnd(), passed, rest[(colon + 2)..].Trim()));
        }

        return asserts;
    }

    /// <summary>
    /// Collects the measures of a process: the lines <c>MEASURE &lt;name&gt; &lt;value&gt;</c>
    /// of its output, the last one of a name winning, and the numbers of the
    /// JSON files of its <c>measurements/</c> folder, named after the file and
    /// their path, such as <c>profiler.server.phase.Simulation.meanMs</c>.
    /// </summary>
    public static SortedDictionary<string, double> Measures(IEnumerable<string> output, string measurementFolder, List<string> problems)
    {
        var measures = new SortedDictionary<string, double>(StringComparer.Ordinal);
        if (Directory.Exists(measurementFolder))
        {
            foreach (string file in Directory.EnumerateFiles(measurementFolder, "*.json").Order(StringComparer.Ordinal))
            {
                try
                {
                    using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(file));
                    Flatten(document.RootElement, Path.GetFileNameWithoutExtension(file), measures);
                }
                catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
                {
                    problems.Add($"{Path.GetFileName(file)} cannot be read: {exception.Message}");
                }
            }
        }

        foreach (string line in output)
        {
            Match match = MeasureLine().Match(line);
            if (match.Success)
            {
                measures[match.Groups[1].Value] = double.Parse(match.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture);
            }
        }

        return measures;
    }

    /// <summary>Checks the budgets of a process against its measures.</summary>
    /// <param name="budgets">The budgets.</param>
    /// <param name="measures">The measures of the process.</param>
    /// <param name="tickRate">The tick rate of the game, for bounds given as a fraction of a tick.</param>
    /// <param name="without">The capabilities the machine lacks.</param>
    public static List<BudgetResult> Budgets(IEnumerable<Budget> budgets, IReadOnlyDictionary<string, double> measures, int tickRate, ISet<string> without)
    {
        var results = new List<BudgetResult>();
        foreach (Budget budget in budgets)
        {
            double? min = budget.Min?.Resolve(tickRate) * (1 - budget.Tolerance);
            double? max = budget.Max?.Resolve(tickRate) * (1 + budget.Tolerance);
            Regex pattern = new("^" + Regex.Escape(budget.Measure).Replace(@"\*", "[^.]*", StringComparison.Ordinal) + "$", RegexOptions.CultureInvariant);
            List<(string, double)> values = measures.Where(m => pattern.IsMatch(m.Key)).Select(m => (m.Key, m.Value)).ToList();
            if (budget.Requires.FirstOrDefault(without.Contains) is { } missing)
            {
                results.Add(new BudgetResult(budget, values, min, max, Passed: true, Skipped: true, $"skipped: needs {missing}"));
                continue;
            }

            if (values.Count == 0)
            {
                results.Add(new BudgetResult(budget, values, min, max, Passed: false, Skipped: false, "the process reported no such measure"));
                continue;
            }

            List<string> outside = values
                .Where(v => (min is { } low && v.Item2 < low) || (max is { } high && v.Item2 > high))
                .Select(v => string.Create(CultureInfo.InvariantCulture, $"{v.Item1} = {v.Item2:0.###}"))
                .ToList();
            results.Add(new BudgetResult(budget, values, min, max, outside.Count == 0, Skipped: false, outside.Count == 0 ? string.Empty : "out of bounds: " + string.Join(", ", outside.Take(5)) + (outside.Count > 5 ? $", and {outside.Count - 5} more" : string.Empty)));
        }

        return results;
    }

    private static void Flatten(JsonElement element, string name, SortedDictionary<string, double> measures)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    Flatten(property.Value, name + "." + property.Name, measures);
                }

                break;
            case JsonValueKind.Array:
                int index = 0;
                foreach (JsonElement item in element.EnumerateArray())
                {
                    Flatten(item, string.Create(CultureInfo.InvariantCulture, $"{name}[{index++}]"), measures);
                }

                break;
            case JsonValueKind.Number:
                measures[name] = element.GetDouble();
                break;
        }
    }
}
