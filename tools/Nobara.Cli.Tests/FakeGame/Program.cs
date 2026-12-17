// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

// A stand-in for a game started by nobara test. It reads --data <folder>
// and --test, then, in order, as its environment variables say:
//   FAKE_LINES       lines to log, separated by '|'; a line starting with ! goes to the error output
//   FAKE_FLOOD       logs that many lines of a thousand characters, more than a pipe holds, then 'flood written'
//   FAKE_SETTINGS    logs the settings file of its data folder
//   FAKE_MEASURES    writes measurements/<name>.json: name=json;name=json
//   FAKE_CRASH_REPORT writes logs/crash-<n>.txt
//   FAKE_WAIT        'input' waits for the standard input to close; a number waits that many milliseconds
//   FAKE_CRASH       throws an exception that nothing catches
//   FAKE_EXIT        the exit code, 0 by default
using System.Globalization;

string? data = null;
int index = Array.IndexOf(args, "--data");
if (index >= 0)
{
    data = args[index + 1];
}

Log($"started with {string.Join(' ', args.Where(a => a != data))}");
foreach (string variable in new[] { "NOBARA_BOT_COUNT", "NOBARA_BOT_SCRIPT", "NOBARA_BOT_ADDRESS", "FAKE_ROLE" })
{
    if (Environment.GetEnvironmentVariable(variable) is { } value)
    {
        Log($"{variable}={value}");
    }
}

foreach (string line in (Environment.GetEnvironmentVariable("FAKE_LINES") ?? string.Empty).Split('|', StringSplitOptions.RemoveEmptyEntries))
{
    if (line.StartsWith('!'))
    {
        Log(line[1..], error: true);
    }
    else
    {
        Log(line);
    }
}

if (Environment.GetEnvironmentVariable("FAKE_FLOOD") is { } flood)
{
    string filler = new('x', 1000);
    for (int i = int.Parse(flood, CultureInfo.InvariantCulture); i > 0; i--)
    {
        Log(filler);
    }

    Log("flood written");
}

if (Environment.GetEnvironmentVariable("FAKE_SETTINGS") is not null && data is not null)
{
    string settings = Path.Combine(data, "config", "settings.xml");
    Log("settings: " + (File.Exists(settings) ? File.ReadAllText(settings).ReplaceLineEndings(" ") : "none"));
}

if (Environment.GetEnvironmentVariable("FAKE_MEASURES") is { } measures && data is not null)
{
    Directory.CreateDirectory(Path.Combine(data, "measurements"));
    foreach (string measure in measures.Split(';', StringSplitOptions.RemoveEmptyEntries))
    {
        int equals = measure.IndexOf('=');
        File.WriteAllText(Path.Combine(data, "measurements", measure[..equals] + ".json"), measure[(equals + 1)..]);
    }
}

if (Environment.GetEnvironmentVariable("FAKE_CRASH_REPORT") is not null && data is not null)
{
    Directory.CreateDirectory(Path.Combine(data, "logs"));
    File.WriteAllText(Path.Combine(data, "logs", $"crash-{DateTime.UtcNow.Ticks}-server.txt"), "a crash");
}

switch (Environment.GetEnvironmentVariable("FAKE_WAIT"))
{
    case "input":
        while (Console.In.ReadLine() is not null)
        {
        }

        Log("standard input closed: stopping");
        break;
    case { } milliseconds:
        Thread.Sleep(int.Parse(milliseconds, CultureInfo.InvariantCulture));
        break;
}

if (Environment.GetEnvironmentVariable("FAKE_CRASH") is not null)
{
    throw new InvalidOperationException("the fake game crashes");
}

return int.Parse(Environment.GetEnvironmentVariable("FAKE_EXIT") ?? "0", CultureInfo.InvariantCulture);

static void Log(string message, bool error = false)
{
    string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff ", CultureInfo.InvariantCulture) + message;
    (error ? Console.Error : Console.Out).WriteLine(line);
}
