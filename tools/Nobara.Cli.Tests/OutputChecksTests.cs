// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Cli.Testing;

namespace Nobara.Cli.Tests;

/// <summary>What <c>nobara test</c> reads in the output and the measures of a process.</summary>
public sealed class OutputChecksTests : IDisposable
{
    private readonly GameFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Merges_both_outputs_by_time_stamp_keeping_each_entry_whole()
    {
        List<string> merged = OutputChecks.Merge(
        [
            (0, "2026-01-01 10:00:00.100 first"),
            (0, "2026-01-01 10:00:00.300 third"),
            (1, "2026-01-01 10:00:00.200 second, an error"),
            (1, "   at Example.Stack()"),
            (0, "a line without a stamp"),
        ]);

        Assert.Equal(["2026-01-01 10:00:00.100 first", "2026-01-01 10:00:00.200 second, an error", "   at Example.Stack()", "2026-01-01 10:00:00.300 third", "a line without a stamp"], merged);
    }

    [Fact]
    public void Finds_the_expected_lines_in_order_and_no_forbidden_one()
    {
        var checks = new LogChecks
        {
            ExitCode = 0,
            Expected = [new ExpectedLine("one", "a"), new ExpectedLine("two", "b"), new ExpectedLine("three", "c")],
            Forbidden = ["ASSERT FAIL"],
        };

        List<CheckResult> passed = OutputChecks.Check(checks, 0, ["x one", "y two", "z three"]);
        Assert.All(passed, c => Assert.True(c.Passed, c.Description));

        List<CheckResult> failed = OutputChecks.Check(checks, 1, ["two", "one", "ASSERT FAIL four: no"]);
        Assert.Equal("it exited with 1", failed[0].Detail);
        Assert.Contains(failed, c => c is { Passed: false, Detail: "found only before the line expected before it (b)" });
        Assert.DoesNotContain(failed, c => c.Description.EndsWith("three", StringComparison.Ordinal));
        Assert.Contains(failed, c => c is { Passed: false, Detail: "ASSERT FAIL four: no" });
        Assert.Equal("it did not exit and was killed", OutputChecks.Check(checks, null, [])[0].Detail);
    }

    [Fact]
    public void Reads_assertions_and_measures_from_lines_and_files()
    {
        List<AssertLine> asserts = OutputChecks.Asserts(["… ASSERT PASS the grid rests", "… ASSERT FAIL the bots connect: 3 of 20: late", "… ASSERT FAIL spaced : detail", "nothing"]);
        Assert.Equal([new AssertLine("the grid rests", true, ""), new AssertLine("the bots connect", false, "3 of 20: late"), new AssertLine("spaced", false, "detail")], asserts);

        _folder.Write("measurements/bots.json", """{"connected": 2, "totals": {"bytesSent": 10}, "each": [{"name": "bot-0001", "rtt": 1.5}, {"rtt": 2}], "ok": true}""");
        _folder.Write("measurements/broken.json", "{");
        var problems = new List<string>();
        SortedDictionary<string, double> measures = OutputChecks.Measures(
            ["MEASURE tick.mean 12.5 ms", "MEASURE tick.mean 13", "MEASURE the rain rests after 389 ticks", "MEASURE memory -2e3"],
            Path.Combine(_folder.Root, "measurements"),
            problems);

        Assert.Equal(
            new Dictionary<string, double> { ["bots.connected"] = 2, ["bots.each[0].rtt"] = 1.5, ["bots.each[1].rtt"] = 2, ["bots.totals.bytesSent"] = 10, ["memory"] = -2000, ["tick.mean"] = 13 },
            measures);
        Assert.Single(problems, p => p.StartsWith("broken.json cannot be read", StringComparison.Ordinal));
    }

    [Fact]
    public void Checks_budgets_with_their_tolerance_and_their_capabilities()
    {
        var measures = new Dictionary<string, double> { ["tick"] = 21, ["bots.each[0].rtt"] = 5, ["bots.each[1].rtt"] = 50 };
        Budget[] budgets =
        [
            new("tick", null, new BudgetBound(0.6, OfTick: true), 0.05, []),
            new("tick", null, new BudgetBound(0.6, OfTick: true), 0, []),
            new("bots.each[*].rtt", new BudgetBound(1, false), new BudgetBound(10, false), 0, []),
            new("tick", new BudgetBound(100, false), null, 0, ["timing"]),
            new("absent", null, new BudgetBound(1, false), 0, []),
        ];

        List<BudgetResult> results = OutputChecks.Budgets(budgets, measures, tickRate: 30, new HashSet<string> { "timing" });

        Assert.Equal([true, false, false, true, false], results.Select(r => r.Passed));
        Assert.Equal(21, results[0].Max!.Value, 6);
        Assert.Equal("out of bounds: tick = 21", results[1].Detail);
        Assert.Equal("out of bounds: bots.each[1].rtt = 50", results[2].Detail);
        Assert.True(results[3].Skipped);
        Assert.Equal("skipped: needs timing", results[3].Detail);
        Assert.Equal("the process reported no such measure", results[4].Detail);
    }
}
