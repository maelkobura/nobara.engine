// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.ResourceCompiler;

namespace Nobara.Cli.Testing;

/// <summary>A scenario: the file <c>scenarios/&lt;name&gt;/scenario.nobara</c> of a game.</summary>
internal sealed class Scenario
{
    /// <summary>The name of the file of a scenario.</summary>
    public const string FileName = "scenario.nobara";

    /// <summary>Gets the name of the scenario: the name of its folder.</summary>
    public required string Name { get; init; }

    /// <summary>Gets the folder of the scenario.</summary>
    public required string Folder { get; init; }

    /// <summary>Gets what the scenario proves, for the reader of the report.</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>Gets the capabilities the scenario needs, such as <c>gpu</c>: without one of them, it is skipped.</summary>
    public required IReadOnlyList<string> Requires { get; init; }

    /// <summary>Gets the most time that the runs of the scenario may take together; builds are not counted.</summary>
    public required TimeSpan Timeout { get; init; }

    /// <summary>Gets the steps, in order.</summary>
    public required IReadOnlyList<ScenarioStep> Steps { get; init; }

    /// <summary>Gets whether the scenario folder holds a game of its own, a dedicated composition.</summary>
    public bool IsComposition => File.Exists(Path.Combine(Folder, GameFiles.ProjectFile));
}

/// <summary>A step of a scenario: a build or a run.</summary>
internal abstract class ScenarioStep
{
    /// <summary>Gets where the step is declared.</summary>
    public required Location Location { get; init; }
}

/// <summary>A build of a target whose result and output are checked, such as a composition that must be refused.</summary>
internal sealed class BuildStep : ScenarioStep
{
    public required string Target { get; init; }

    public bool Development { get; init; }

    public required LogChecks Checks { get; init; }
}

/// <summary>Processes started together, and the free ports they share.</summary>
internal sealed class RunStep : ScenarioStep
{
    public required IReadOnlyList<string> Ports { get; init; }

    public required IReadOnlyList<ProcessSpec> Processes { get; init; }
}

/// <summary>A process of a run: an executable of a built target, how to start it, and what to check.</summary>
internal sealed class ProcessSpec
{
    public required string Name { get; init; }

    public required string Target { get; init; }

    public bool Development { get; init; }

    public required IReadOnlyList<string> Requires { get; init; }

    /// <summary>Gets the process that must be ready before this one starts.</summary>
    public string? After { get; init; }

    /// <summary>Gets the text of the line that tells the process is ready; absent, it is ready once started.</summary>
    public string? Ready { get; init; }

    /// <summary>Gets the process whose end asks this one to stop.</summary>
    public string? StopAfter { get; init; }

    public required IReadOnlyList<string> Arguments { get; init; }

    public required IReadOnlyList<(string Name, string Value)> Environment { get; init; }

    public required IReadOnlyList<(string Key, string Value)> Settings { get; init; }

    public BotsSpec? Bots { get; init; }

    public required LogChecks Checks { get; init; }

    public required IReadOnlyList<Budget> Budgets { get; init; }

    public required Location Location { get; init; }
}

/// <summary>The bots that a process hosts, given to it by environment variables.</summary>
internal sealed record BotsSpec(int Count, string Script, string Address)
{
    public const string CountVariable = "NOBARA_BOT_COUNT";
    public const string ScriptVariable = "NOBARA_BOT_SCRIPT";
    public const string AddressVariable = "NOBARA_BOT_ADDRESS";
}

/// <summary>What the output of a build or a process must hold.</summary>
internal sealed class LogChecks
{
    /// <summary>Gets the expected exit code.</summary>
    public int ExitCode { get; init; }

    /// <summary>Gets the lines to find in the output, in order: literal text found in a line.</summary>
    public required IReadOnlyList<ExpectedLine> Expected { get; init; }

    /// <summary>Gets the texts that no line may hold.</summary>
    public required IReadOnlyList<string> Forbidden { get; init; }
}

/// <summary>A line to find, with the file or the element it comes from.</summary>
internal sealed record ExpectedLine(string Text, string Source);

/// <summary>A bound on a measure.</summary>
/// <param name="Measure">The name of the measure; <c>*</c> stands for any part of a name.</param>
/// <param name="Min">The lowest value allowed.</param>
/// <param name="Max">The highest value allowed.</param>
/// <param name="Tolerance">The fraction by which a value may pass the bound.</param>
/// <param name="Requires">The capabilities the check needs; without one of them, it is skipped.</param>
internal sealed record Budget(string Measure, BudgetBound? Min, BudgetBound? Max, double Tolerance, IReadOnlyList<string> Requires);

/// <summary>A bound: a value, or a fraction of the duration of a tick, in milliseconds.</summary>
/// <param name="Value">The value, or the fraction of the tick.</param>
/// <param name="OfTick">Whether the value is a fraction of the duration of a tick.</param>
internal readonly record struct BudgetBound(double Value, bool OfTick)
{
    /// <summary>Gets the bound for a tick rate.</summary>
    public double Resolve(int tickRate) => OfTick ? Value * 1000.0 / tickRate : Value;

    public override string ToString() => OfTick ? $"{Value * 100:0.##}% of a tick" : Value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
}
