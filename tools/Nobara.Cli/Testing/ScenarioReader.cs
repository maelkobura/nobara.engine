// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Nobara.ResourceCompiler;

namespace Nobara.Cli.Testing;

/// <summary>Reads and checks <c>scenario.nobara</c>.</summary>
internal sealed partial class ScenarioReader
{
    /// <summary>The time a scenario may run when it does not say.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(5);

    private static readonly string[] DefaultForbidden = ["ASSERT FAIL", "SCENARIO FAIL"];

    private readonly string _file;
    private readonly string _folder;
    private readonly DiagnosticBag _diagnostics;

    private ScenarioReader(string file, DiagnosticBag diagnostics)
    {
        _file = file;
        _folder = Path.GetDirectoryName(file)!;
        _diagnostics = diagnostics;
    }

    /// <summary>Reads the scenario of a folder.</summary>
    /// <returns>The scenario, or <see langword="null"/> when the file has errors, reported in <paramref name="diagnostics"/>.</returns>
    public static Scenario? Read(string folder, DiagnosticBag diagnostics)
    {
        string file = Path.Combine(folder, Scenario.FileName);
        string text;
        try
        {
            text = File.ReadAllText(file);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            diagnostics.Error(CliCodes.Scenario, $"{Scenario.FileName} cannot be read: {exception.Message}", new Location(file, 0, 0));
            return null;
        }

        return new ScenarioReader(file, diagnostics).Read(text);
    }

    [GeneratedRegex(@"\{port:([^{}]*)\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex Name();

    private Scenario? Read(string text)
    {
        XDocument document;
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var reader = XmlReader.Create(new StringReader(text), settings);
            document = XDocument.Load(reader, LoadOptions.SetLineInfo);
        }
        catch (XmlException exception)
        {
            _diagnostics.Error(CliCodes.Scenario, $"the file is not well-formed XML: {exception.Message}", new Location(_file, exception.LineNumber, exception.LinePosition));
            return null;
        }

        int errors = _diagnostics.ErrorCount;
        XElement root = document.Root!;
        if (root.Name.LocalName != "NobaraScenario" || root.Name.NamespaceName.Length > 0)
        {
            Error($"the root element is '{root.Name.LocalName}', expected 'NobaraScenario'", root);
            return null;
        }

        if (root.Attribute("format")?.Value.Trim() != "1")
        {
            Error("<NobaraScenario> needs format=\"1\"; this version reads format 1", root);
            return null;
        }

        Allow(root, ["format"], ["Description", "Requires", "Timeout", "Build", "Run"]);
        TimeSpan timeout = DefaultTimeout;
        if (root.Element("Timeout") is { } timeoutElement)
        {
            Allow(timeoutElement, [], []);
            if (double.TryParse(timeoutElement.Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) && seconds > 0)
            {
                timeout = TimeSpan.FromSeconds(seconds);
            }
            else
            {
                Error($"<Timeout> is a number of seconds above 0, not '{timeoutElement.Value.Trim()}'", timeoutElement);
            }
        }

        var steps = new List<ScenarioStep>();
        foreach (XElement step in root.Elements())
        {
            switch (step.Name.LocalName)
            {
                case "Build":
                    steps.Add(ReadBuild(step));
                    break;
                case "Run":
                    steps.Add(ReadRun(step));
                    break;
            }
        }

        if (steps.Count == 0)
        {
            Error("a scenario needs at least one <Build> or <Run>", root);
        }

        if (_diagnostics.ErrorCount != errors)
        {
            return null;
        }

        return new Scenario
        {
            Name = Path.GetFileName(_folder),
            Folder = _folder,
            Description = root.Element("Description")?.Value.Trim() ?? string.Empty,
            Requires = root.Elements("Requires").SelectMany(e => Words(e.Value)).ToList(),
            Timeout = timeout,
            Steps = steps,
        };
    }

    private BuildStep ReadBuild(XElement element)
    {
        Allow(element, ["target", "development", "exitCode"], ["Expect", "ExpectFile", "Forbid"]);
        return new BuildStep
        {
            Target = Attribute(element, "target") ?? string.Empty,
            Development = Boolean(element, "development"),
            Checks = ReadChecks(element, []),
            Location = At(element),
        };
    }

    private RunStep ReadRun(XElement element)
    {
        Allow(element, [], ["Port", "Process"]);
        var ports = new List<string>();
        foreach (XElement port in element.Elements("Port"))
        {
            Allow(port, ["name"], []);
            string? name = Attribute(port, "name");
            if (name is not null && ports.Contains(name, StringComparer.Ordinal))
            {
                Error($"port '{name}' is declared twice", port);
            }
            else if (name is not null)
            {
                ports.Add(name);
            }
        }

        var processes = new List<ProcessSpec>();
        foreach (XElement process in element.Elements("Process"))
        {
            ProcessSpec? spec = ReadProcess(process, ports);
            if (spec is null)
            {
                continue;
            }

            if (processes.Any(p => p.Name == spec.Name))
            {
                Error($"process '{spec.Name}' is declared twice in this run", process);
                continue;
            }

            processes.Add(spec);
        }

        foreach (ProcessSpec process in processes)
        {
            foreach ((string attribute, string? other) in new[] { ("after", process.After), ("stopAfter", process.StopAfter) })
            {
                if (other is not null && (other == process.Name || !processes.Any(p => p.Name == other)))
                {
                    _diagnostics.Error(CliCodes.Scenario, $"{attribute}=\"{other}\" names no other process of this run", process.Location);
                }
            }
        }

        // A process cannot wait for itself through others.
        foreach (ProcessSpec process in processes)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal) { process.Name };
            for (ProcessSpec? current = process; current?.After is { } after;)
            {
                if (!seen.Add(after))
                {
                    _diagnostics.Error(CliCodes.Scenario, $"process '{process.Name}' waits for itself through after=", process.Location);
                    break;
                }

                current = processes.FirstOrDefault(p => p.Name == after);
            }
        }

        if (processes.Count == 0)
        {
            Error("a <Run> needs at least one <Process>", element);
        }

        return new RunStep { Ports = ports, Processes = processes, Location = At(element) };
    }

    private ProcessSpec? ReadProcess(XElement element, List<string> ports)
    {
        Allow(
            element,
            ["name", "target", "development", "requires", "after", "ready", "stopAfter", "exitCode"],
            ["Argument", "Environment", "Setting", "Bots", "Expect", "ExpectFile", "Forbid", "Budget"]);
        string? name = Attribute(element, "name");
        string? target = Attribute(element, "target");
        if (name is not null && !Name().IsMatch(name))
        {
            Error($"'{name}' is not a process name: letters, digits, dots, dashes, and underscores", element);
        }

        var arguments = new List<string>();
        foreach (XElement argument in element.Elements("Argument"))
        {
            Allow(argument, [], []);
            arguments.Add(Substitutable(argument.Value, argument, ports));
        }

        var environment = new List<(string, string)>();
        foreach (XElement variable in element.Elements("Environment"))
        {
            Allow(variable, ["name", "value"], []);
            string? variableName = Attribute(variable, "name");
            string value = Substitutable(variable.Attribute("value")?.Value ?? string.Empty, variable, ports);
            if (variableName is not null)
            {
                environment.Add((variableName, value));
            }
        }

        var settings = new List<(string, string)>();
        foreach (XElement setting in element.Elements("Setting"))
        {
            Allow(setting, ["key", "value"], []);
            string? key = Attribute(setting, "key");
            string? value = Attribute(setting, "value", allowEmpty: true);
            if (key is not null && value is not null)
            {
                settings.Add((key, Substitutable(value, setting, ports)));
            }
        }

        BotsSpec? bots = null;
        if (element.Elements("Bots").Skip(1).FirstOrDefault() is { } second)
        {
            Error("a process hosts one <Bots>", second);
        }

        if (element.Element("Bots") is { } botsElement)
        {
            Allow(botsElement, ["count", "script", "address"], []);
            int count = Integer(botsElement, "count", 1, minimum: 1);
            string? address = Attribute(botsElement, "address");
            bots = new BotsSpec(count, botsElement.Attribute("script")?.Value ?? string.Empty, address is null ? string.Empty : Substitutable(address, botsElement, ports));
        }

        var budgets = new List<Budget>();
        foreach (XElement budget in element.Elements("Budget"))
        {
            if (ReadBudget(budget) is { } read)
            {
                budgets.Add(read);
            }
        }

        if (name is null || target is null)
        {
            return null;
        }

        return new ProcessSpec
        {
            Name = name,
            Target = target,
            Development = Boolean(element, "development"),
            Requires = Words(element.Attribute("requires")?.Value ?? string.Empty),
            After = element.Attribute("after")?.Value,
            Ready = element.Attribute("ready")?.Value is { Length: > 0 } ready ? ready : null,
            StopAfter = element.Attribute("stopAfter")?.Value,
            Arguments = arguments,
            Environment = environment,
            Settings = settings,
            Bots = bots,
            Checks = ReadChecks(element, DefaultForbidden),
            Budgets = budgets,
            Location = At(element),
        };
    }

    private Budget? ReadBudget(XElement element)
    {
        Allow(element, ["measure", "min", "max", "tolerance", "requires"], []);
        string? measure = Attribute(element, "measure");
        BudgetBound? min = Bound(element, "min");
        BudgetBound? max = Bound(element, "max");
        double tolerance = 0;
        if (element.Attribute("tolerance") is { } toleranceAttribute)
        {
            if (Percent(toleranceAttribute.Value) is { } fraction && fraction >= 0)
            {
                tolerance = fraction;
            }
            else
            {
                Error($"tolerance is a percentage such as '10%', not '{toleranceAttribute.Value}'", toleranceAttribute);
            }
        }

        if (element.Attribute("min") is null && element.Attribute("max") is null)
        {
            Error("a <Budget> needs min, max, or both", element);
            return null;
        }

        return measure is null || (min is null && max is null) ? null : new Budget(measure, min, max, tolerance, Words(element.Attribute("requires")?.Value ?? string.Empty));
    }

    private BudgetBound? Bound(XElement element, string name)
    {
        if (element.Attribute(name) is not { } attribute)
        {
            return null;
        }

        string text = attribute.Value.Trim();
        if (Percent(text) is { } fraction)
        {
            return new BudgetBound(fraction, OfTick: true);
        }

        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value))
        {
            return new BudgetBound(value, OfTick: false);
        }

        Error($"{name} is a number, or a percentage of the duration of a tick such as '60%', not '{text}'", attribute);
        return null;
    }

    private static double? Percent(string text)
    {
        text = text.Trim();
        return text.EndsWith('%') && double.TryParse(text[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value / 100 : null;
    }

    private LogChecks ReadChecks(XElement element, string[] forbidden)
    {
        var expected = new List<ExpectedLine>();
        foreach (XElement child in element.Elements())
        {
            switch (child.Name.LocalName)
            {
                case "Expect":
                    Allow(child, [], []);
                    expected.Add(new ExpectedLine(child.Value.Trim(), $"line {At(child).Line} of {Scenario.FileName}"));
                    break;
                case "ExpectFile":
                    Allow(child, [], []);
                    expected.AddRange(ReadExpectedFile(child));
                    break;
            }
        }

        foreach (XElement forbid in element.Elements("Forbid"))
        {
            Allow(forbid, [], []);
        }

        return new LogChecks
        {
            ExitCode = Integer(element, "exitCode", 0, minimum: int.MinValue),
            Expected = expected.Where(e => e.Text.Length > 0).ToList(),
            Forbidden = [.. forbidden, .. element.Elements("Forbid").Select(f => f.Value.Trim()).Where(f => f.Length > 0)],
        };
    }

    // A file of the scenario folder: one literal line per line; empty lines and lines starting with # are left out.
    private IEnumerable<ExpectedLine> ReadExpectedFile(XElement element)
    {
        string relative = element.Value.Trim();
        string path = Path.GetFullPath(Path.Combine(_folder, relative));
        if (!path.StartsWith(Path.GetFullPath(_folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            Error($"the expected file '{relative}' is outside the folder of the scenario", element);
            return [];
        }

        if (!File.Exists(path))
        {
            Error($"the expected file '{relative}' does not exist", element);
            return [];
        }

        return File.ReadAllLines(path)
            .Select((line, index) => (Text: line.Trim(), Index: index))
            .Where(l => l.Text.Length > 0 && !l.Text.StartsWith('#'))
            .Select(l => new ExpectedLine(l.Text, $"line {l.Index + 1} of {relative}"))
            .ToList();
    }

    // {port:name} is the only placeholder; other braces are text.
    private string Substitutable(string text, XElement element, List<string> ports)
    {
        foreach (Match match in Placeholder().Matches(text))
        {
            if (!ports.Contains(match.Groups[1].Value, StringComparer.Ordinal))
            {
                Error($"'{match.Value}' names no <Port> of this run", element);
            }
        }

        return text;
    }

    private void Allow(XElement element, string[] attributes, string[] children)
    {
        foreach (XAttribute attribute in element.Attributes())
        {
            if (!attribute.IsNamespaceDeclaration && Array.IndexOf(attributes, attribute.Name.LocalName) < 0)
            {
                Error($"<{element.Name.LocalName}> has no attribute '{attribute.Name.LocalName}'", attribute);
            }
        }

        foreach (XElement child in element.Elements())
        {
            if (Array.IndexOf(children, child.Name.LocalName) < 0)
            {
                Error($"<{element.Name.LocalName}> has no element <{child.Name.LocalName}>", child);
            }
        }
    }

    private string? Attribute(XElement element, string name, bool allowEmpty = false)
    {
        string? value = element.Attribute(name)?.Value;
        if (value is null || (!allowEmpty && value.Trim().Length == 0))
        {
            Error($"<{element.Name.LocalName}> needs a '{name}' attribute", element);
            return null;
        }

        return allowEmpty ? value : value.Trim();
    }

    private bool Boolean(XElement element, string name)
    {
        string? text = element.Attribute(name)?.Value.Trim();
        switch (text)
        {
            case null or "false":
                return false;
            case "true":
                return true;
            default:
                Error($"{name} is 'true' or 'false', not '{text}'", element.Attribute(name)!);
                return false;
        }
    }

    private int Integer(XElement element, string name, int defaultValue, int minimum)
    {
        if (element.Attribute(name) is not { } attribute)
        {
            return defaultValue;
        }

        if (int.TryParse(attribute.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) && value >= minimum)
        {
            return value;
        }

        Error($"{name} is a whole number{(minimum > int.MinValue ? $" of at least {minimum}" : string.Empty)}, not '{attribute.Value}'", attribute);
        return defaultValue;
    }

    private static List<string> Words(string text) =>
        text.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).ToList();

    private Location At(XObject node) => Location.Of(_file, node);

    private void Error(string message, XObject node) => _diagnostics.Error(CliCodes.Scenario, message, At(node));
}
