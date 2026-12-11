// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Xml.Linq;
using Nobara.ResourceCompiler;
using Nobara.ResourceCompiler.Manifests;

namespace Nobara.Cli.Testing;

/// <summary>How <c>nobara test</c> runs its scenarios.</summary>
internal sealed class TestOptions
{
    /// <summary>Gets the capabilities the machine lacks: scenarios, processes, and budgets that need one are skipped.</summary>
    public required ISet<string> Without { get; init; }

    /// <summary>Gets whether the targets are used as they are, never built.</summary>
    public bool NoBuild { get; init; }

    /// <summary>Gets whether every target a run uses is built once, even when up to date.</summary>
    public bool Rebuild { get; init; }

    /// <summary>Gets the time a process has to stop once asked, before it is killed.</summary>
    public TimeSpan StopTimeout { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>Runs scenarios: builds what they need, starts and stops their processes, checks the results.</summary>
internal sealed class ScenarioRunner
{
    private readonly GameFiles _root;
    private readonly TestOptions _options;
    private readonly Reporter _reporter;
    private readonly string _results;
    private readonly Dictionary<string, Resolution?> _resolutions = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _rebuilt = new(StringComparer.OrdinalIgnoreCase);

    public ScenarioRunner(GameFiles root, TestOptions options, Reporter reporter, string results)
    {
        _root = root;
        _options = options;
        _reporter = reporter;
        _results = results;
    }

    /// <summary>Runs one scenario.</summary>
    public ScenarioResult Run(Scenario scenario)
    {
        var watch = Stopwatch.StartNew();
        var result = new ScenarioResult { Name = scenario.Name, Description = scenario.Description };
        if (scenario.Requires.FirstOrDefault(_options.Without.Contains) is { } missing)
        {
            result.Outcome = TestOutcome.Skipped;
            result.Reason = $"needs {missing}";
            return result;
        }

        string folder = Path.Combine(_results, scenario.Name);
        DeleteFolder(folder);
        Directory.CreateDirectory(folder);

        GameFiles? files = scenario.IsComposition ? ReadComposition(scenario, result) : _root;
        TimeSpan remaining = scenario.Timeout;
        foreach (ScenarioStep step in files is null ? [] : scenario.Steps)
        {
            switch (step)
            {
                case BuildStep build:
                    CheckBuild(files!, build, folder, result);
                    break;
                case RunStep run:
                    remaining -= Run(files!, run, folder, remaining, result);
                    break;
            }

            if (remaining <= TimeSpan.Zero)
            {
                break;
            }
        }

        result.Duration = watch.Elapsed;
        return result;
    }

    private GameFiles? ReadComposition(Scenario scenario, ScenarioResult result)
    {
        var diagnostics = new DiagnosticBag();
        GameFiles? files = GameFiles.Read(scenario.Folder, engine: true, build: true, diagnostics);
        if (files is null)
        {
            result.Fail("the composition of the scenario cannot be read: " + string.Join(" ", diagnostics.Items.Select(d => d.ToString())));
        }

        return files;
    }

    // A build that the scenario checks: it always runs, and its output is kept.
    private void CheckBuild(GameFiles files, BuildStep step, string folder, ScenarioResult result)
    {
        _reporter.Info($"  build {step.Target}{(step.Development ? " (development)" : string.Empty)}");
        (bool built, List<string> output) = Build(files, step.Target, step.Development);
        string log = Path.Combine(folder, $"build-{step.Target}.log");
        File.WriteAllLines(log, output);
        int exitCode = built ? 0 : 1;
        List<CheckResult> checks = OutputChecks.Check(step.Checks, exitCode, output);
        result.Builds.Add(new BuildResult { Target = step.Target, Development = step.Development, Checked = true, ExitCode = exitCode, Log = log, Checks = checks });
        foreach (CheckResult check in checks.Where(c => !c.Passed))
        {
            result.Fail($"build {step.Target}: {check.Description}: {check.Detail}");
        }
    }

    // Runs the processes of a step; returns the time it took.
    private TimeSpan Run(GameFiles files, RunStep step, string folder, TimeSpan timeout, ScenarioResult result)
    {
        var run = new RunResult();
        result.Runs.Add(run);

        // Processes that need a missing capability are skipped, with those that wait for them.
        var skipped = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (ProcessSpec spec in step.Processes)
        {
            if (spec.Requires.FirstOrDefault(_options.Without.Contains) is { } missing)
            {
                skipped[spec.Name] = $"needs {missing}";
            }
        }

        for (bool changed = true; changed;)
        {
            changed = false;
            foreach (ProcessSpec spec in step.Processes.Where(p => p.After is { } after && skipped.ContainsKey(after) && !skipped.ContainsKey(p.Name)))
            {
                skipped[spec.Name] = $"waits for {spec.After}, which is skipped";
                changed = true;
            }
        }

        List<ProcessSpec> active = step.Processes.Where(p => !skipped.ContainsKey(p.Name)).ToList();
        foreach (ProcessSpec spec in step.Processes.Where(p => skipped.ContainsKey(p.Name)))
        {
            run.Processes.Add(new ProcessResult { Name = spec.Name, Target = spec.Target, Skipped = skipped[spec.Name] });
        }

        // One installed game per target: a run cannot use one target built two ways.
        if (active.GroupBy(p => p.Target, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Select(p => p.Development).Distinct().Count() > 1) is { } mixed)
        {
            result.Fail($"target '{mixed.Key}' is used both as a development build and as a release build in one run");
            return TimeSpan.Zero;
        }

        // The targets, built when they are out of date.
        var executables = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (ProcessSpec spec in active)
        {
            string? executable = Prepare(files, spec, folder, result);
            if (executable is null)
            {
                return TimeSpan.Zero;
            }

            executables[spec.Name] = executable;
        }

        Dictionary<string, int> ports = FreePorts(step.Ports);
        _reporter.Info($"  run {string.Join(", ", active.Select(p => p.Name))}");
        var watch = Stopwatch.StartNew();
        var processes = new Dictionary<string, GameProcess>(StringComparer.Ordinal);
        var stopAsked = new Dictionary<string, TimeSpan>(StringComparer.Ordinal);
        var notStarted = new Dictionary<string, string>(StringComparer.Ordinal);
        var crashesBefore = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        try
        {
            while (true)
            {
                // Start each process once the one it waits for is ready.
                foreach (ProcessSpec spec in active.Where(p => !processes.ContainsKey(p.Name) && !notStarted.ContainsKey(p.Name)))
                {
                    if (spec.After is { } after)
                    {
                        if (notStarted.ContainsKey(after))
                        {
                            notStarted[spec.Name] = $"{after} did not start";
                            continue;
                        }

                        if (!processes.TryGetValue(after, out GameProcess? awaited) || !awaited.IsReady)
                        {
                            if (awaited is { HasExited: true } && !awaited.IsReady)
                            {
                                notStarted[spec.Name] = $"{after} ended before it was ready";
                            }

                            continue;
                        }
                    }

                    string data = Path.Combine(folder, spec.Name);
                    crashesBefore[spec.Name] = CrashReports(data).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    processes[spec.Name] = Start(spec, executables[spec.Name], data, ports);
                }

                // Stop each process whose companion ended; kill it if it does not stop in time.
                foreach (ProcessSpec spec in active.Where(p => p.StopAfter is not null && processes.ContainsKey(p.Name)))
                {
                    GameProcess process = processes[spec.Name];
                    bool companionEnded = notStarted.ContainsKey(spec.StopAfter!) || (processes.TryGetValue(spec.StopAfter!, out GameProcess? companion) && companion.HasExited);
                    if (companionEnded && !process.HasExited && !stopAsked.ContainsKey(spec.Name))
                    {
                        process.RequestStop();
                        stopAsked[spec.Name] = watch.Elapsed;
                    }
                    else if (stopAsked.TryGetValue(spec.Name, out TimeSpan asked) && !process.HasExited && !process.Killed && watch.Elapsed - asked > _options.StopTimeout)
                    {
                        process.Kill();
                        result.Fail($"{spec.Name}: did not stop within {_options.StopTimeout.TotalSeconds:0} s once asked");
                    }
                }

                bool done = active.All(p => notStarted.ContainsKey(p.Name) || (processes.TryGetValue(p.Name, out GameProcess? process) && process.HasExited));
                if (done)
                {
                    break;
                }

                if (watch.Elapsed > timeout)
                {
                    run.TimedOut = true;
                    result.Fail($"the scenario did not end within {FormatSeconds(timeout)}: {string.Join(", ", processes.Where(p => !p.Value.HasExited).Select(p => p.Key))} still running");
                    foreach (GameProcess process in processes.Values)
                    {
                        process.Kill();
                    }

                    break;
                }

                Thread.Sleep(20);
            }

            foreach (ProcessSpec spec in active.Where(p => !processes.ContainsKey(p.Name) && !notStarted.ContainsKey(p.Name)))
            {
                notStarted[spec.Name] = $"{spec.After} was not ready in time";
            }

            foreach (ProcessSpec spec in active)
            {
                if (notStarted.TryGetValue(spec.Name, out string? reason))
                {
                    result.Fail($"{spec.Name}: not started: {reason}");
                    run.Processes.Add(new ProcessResult { Name = spec.Name, Target = spec.Target, Skipped = "not started: " + reason });
                    continue;
                }

                GameProcess process = processes[spec.Name];
                process.WaitForExit(TimeSpan.FromSeconds(10));
                run.Processes.Add(Collect(spec, process, Path.Combine(folder, spec.Name), folder, crashesBefore[spec.Name], files, result));
            }
        }
        finally
        {
            foreach (GameProcess process in processes.Values)
            {
                process.Dispose();
            }
        }

        return watch.Elapsed;
    }

    private static string FormatSeconds(TimeSpan time) => $"{time.TotalSeconds:0.#} s";

    // Builds the target of a process when needed, and gives its executable.
    private string? Prepare(GameFiles files, ProcessSpec spec, string folder, ScenarioResult result)
    {
        BuildTarget? target = files.Build!.Targets.FirstOrDefault(t => string.Equals(t.Name, spec.Target, StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            result.Fail($"{spec.Name}: target '{spec.Target}' is not declared in {files.Build.File}");
            return null;
        }

        Resolution? resolution = _options.NoBuild ? new Resolution { Modules = [] } : Resolve(files);
        if (resolution is null)
        {
            result.Fail($"{spec.Name}: the modules of the game cannot be resolved: run nobara build to see why");
            return null;
        }

        var builder = new TargetBuilder(files, resolution, _reporter) { Development = spec.Development };
        string executable = Path.Combine(builder.InstallDirectory(target), builder.ExecutableName(target) + ".exe");
        string key = $"{files.Root}|{target.Name}|{spec.Development}";
        bool upToDate = !_options.NoBuild && !(_options.Rebuild && !_rebuilt.Contains(key)) && builder.IsUpToDate(target);
        if (_options.NoBuild || upToDate)
        {
            if (!File.Exists(executable))
            {
                result.Fail($"{spec.Name}: {executable} does not exist: build target '{target.Name}' first");
                return null;
            }

            if (upToDate && result.Builds.All(b => b.Target != target.Name || b.Checked))
            {
                result.Builds.Add(new BuildResult { Target = target.Name, Development = spec.Development, UpToDate = true });
            }

            return executable;
        }

        _reporter.Info($"  build {target.Name}{(spec.Development ? " (development)" : string.Empty)}");
        (bool built, List<string> output) = Build(files, target.Name, spec.Development);
        string log = Path.Combine(folder, $"build-{target.Name}.log");
        File.WriteAllLines(log, output);
        result.Builds.Add(new BuildResult { Target = target.Name, Development = spec.Development, ExitCode = built ? 0 : 1, Log = log });
        if (!built)
        {
            result.Fail($"{spec.Name}: target '{target.Name}' was not built; see {log}");
            foreach (string line in output.Where(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)).Take(10))
            {
                _reporter.Info("    " + line.Trim());
            }

            return null;
        }

        _rebuilt.Add(key);
        return executable;
    }

    private Resolution? Resolve(GameFiles files)
    {
        if (!_resolutions.TryGetValue(files.Root, out Resolution? resolution))
        {
            var quiet = new Reporter(TextWriter.Null, TextWriter.Null);
            resolution = GameGenerator.Generate(files, check: false, quiet);
            _resolutions[files.Root] = resolution;
        }

        return resolution;
    }

    // Builds a target as nobara build does, its output captured.
    private (bool Built, List<string> Output) Build(GameFiles files, string target, bool development)
    {
        var writer = new StringWriter();
        var reporter = new Reporter(writer, writer);
        var diagnostics = new DiagnosticBag();
        GameFiles? fresh = GameFiles.Read(files.Root, engine: true, build: true, diagnostics);
        reporter.Report(diagnostics.Items);
        bool built = false;
        if (fresh is not null)
        {
            Resolution? resolution = GameGenerator.Generate(fresh, check: false, reporter);
            _resolutions[files.Root] = resolution;
            built = resolution is not null && new TargetBuilder(fresh, resolution, reporter) { Development = development }.Build(target);
        }

        return (built, writer.ToString().Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList());
    }

    private static GameProcess Start(ProcessSpec spec, string executable, string data, Dictionary<string, int> ports)
    {
        Directory.CreateDirectory(data);
        DeleteFolder(Path.Combine(data, "measurements"));
        WriteSettings(data, spec.Settings.Select(s => (s.Key, Substitute(s.Value, ports))));

        var environment = spec.Environment.Select(e => (e.Name, Substitute(e.Value, ports))).ToList();
        if (spec.Bots is { } bots)
        {
            environment.Add((BotsSpec.CountVariable, bots.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            environment.Add((BotsSpec.ScriptVariable, bots.Script));
            environment.Add((BotsSpec.AddressVariable, Substitute(bots.Address, ports)));
        }

        string[] arguments = ["--data", data, "--test", .. spec.Arguments.Select(a => Substitute(a, ports))];
        return GameProcess.Start(spec, executable, arguments, environment);
    }

    // The settings of the player, in the data folder of the process: kept from an earlier run of the scenario, these keys replaced.
    private static void WriteSettings(string data, IEnumerable<(string Key, string Value)> settings)
    {
        List<(string Key, string Value)> list = settings.ToList();
        if (list.Count == 0)
        {
            return;
        }

        string path = Path.Combine(data, "config", "settings.xml");
        XElement root = File.Exists(path) ? XDocument.Load(path).Root! : new XElement("Settings");
        foreach ((string key, string value) in list)
        {
            root.Elements("Setting").Where(s => (string?)s.Attribute("key") == key).Remove();
            root.Add(new XElement("Setting", new XAttribute("key", key), new XAttribute("value", value)));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        new XDocument(root).Save(path);
    }

    private ProcessResult Collect(ProcessSpec spec, GameProcess process, string data, string folder, HashSet<string> crashesBefore, GameFiles files, ScenarioResult result)
    {
        List<string> output = process.Output();
        string log = Path.Combine(folder, spec.Name + ".log");
        File.WriteAllLines(log, output);
        var processResult = new ProcessResult
        {
            Name = spec.Name,
            Target = spec.Target,
            ExitCode = process.ExitCode,
            Killed = process.Killed,
            Duration = process.Duration,
            Log = log,
            Data = data,
        };
        processResult.CrashReports.AddRange(CrashReports(data).Where(r => !crashesBefore.Contains(r)));
        processResult.Checks.AddRange(OutputChecks.Check(spec.Checks, process.ExitCode, output));
        processResult.Asserts.AddRange(OutputChecks.Asserts(output));
        var problems = new List<string>();
        processResult.Measures = OutputChecks.Measures(output, Path.Combine(data, "measurements"), problems);
        processResult.Budgets.AddRange(OutputChecks.Budgets(spec.Budgets, processResult.Measures, files.Engine?.TickRate ?? 30, _options.Without));

        foreach (CheckResult check in processResult.Checks.Where(c => !c.Passed))
        {
            string crash = check.Description.StartsWith("exit code", StringComparison.Ordinal) && processResult.CrashReports.Count > 0
                ? $"; crash report: {processResult.CrashReports[0]}"
                : string.Empty;
            result.Fail($"{spec.Name}: {check.Description}: {check.Detail}{crash}");
        }

        foreach (BudgetResult budget in processResult.Budgets.Where(b => !b.Passed))
        {
            result.Fail($"{spec.Name}: budget {budget.Budget.Measure}{Bounds(budget)}: {budget.Detail}");
        }

        foreach (string problem in problems)
        {
            result.Fail($"{spec.Name}: {problem}");
        }

        return processResult;
    }

    private static string Bounds(BudgetResult budget) =>
        (budget.Min, budget.Max) switch
        {
            ({ } min, { } max) => FormattableString.Invariant($" within {min:0.###} and {max:0.###}"),
            ({ } min, null) => FormattableString.Invariant($" at least {min:0.###}"),
            (null, { } max) => FormattableString.Invariant($" at most {max:0.###}"),
            _ => string.Empty,
        };

    private static IEnumerable<string> CrashReports(string data)
    {
        string logs = Path.Combine(data, "logs");
        return Directory.Exists(logs) ? Directory.EnumerateFiles(logs, "crash-*.txt").Order(StringComparer.Ordinal).ToList() : [];
    }

    private static string Substitute(string text, Dictionary<string, int> ports)
    {
        foreach ((string name, int port) in ports)
        {
            text = text.Replace("{port:" + name + "}", port.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        return text;
    }

    // Ports that no program uses now, over UDP and TCP on the loopback; all held until each is chosen, so they differ.
    private static Dictionary<string, int> FreePorts(IReadOnlyList<string> names)
    {
        var ports = new Dictionary<string, int>(StringComparer.Ordinal);
        var held = new List<Socket>();
        try
        {
            foreach (string name in names)
            {
                for (int attempt = 0; attempt < 20; attempt++)
                {
                    var udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                    udp.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                    int port = ((IPEndPoint)udp.LocalEndPoint!).Port;
                    held.Add(udp);
                    var tcp = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                    try
                    {
                        tcp.Bind(new IPEndPoint(IPAddress.Loopback, port));
                        held.Add(tcp);
                        ports[name] = port;
                        break;
                    }
                    catch (SocketException)
                    {
                        tcp.Dispose();
                    }
                }
            }
        }
        finally
        {
            foreach (Socket socket in held)
            {
                socket.Dispose();
            }
        }

        return ports;
    }

    private static void DeleteFolder(string folder)
    {
        for (int attempt = 0; Directory.Exists(folder); attempt++)
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException) && attempt < 10)
            {
                // A process that just ended may still hold a file for a moment.
                Thread.Sleep(100);
            }
        }
    }
}
