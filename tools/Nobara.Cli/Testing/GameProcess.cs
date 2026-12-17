// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;

namespace Nobara.Cli.Testing;

/// <summary>
/// A process of a run: an executable of a built game started with its own
/// data folder, its output collected, stopped by closing its standard input.
/// </summary>
internal sealed class GameProcess : IDisposable
{
    private readonly Process _process;
    private readonly List<(int Stream, string Line)> _lines = [];
    private readonly Lock _gate = new();
    private readonly string? _ready;
    private readonly Stopwatch _watch = Stopwatch.StartNew();
    private readonly List<Thread> _readers = [];
    private bool _isReady;
    private bool _stopRequested;

    private GameProcess(ProcessSpec spec, Process process)
    {
        Spec = spec;
        _process = process;
        _ready = spec.Ready;
        _isReady = spec.Ready is null;
    }

    public ProcessSpec Spec { get; }

    /// <summary>Gets whether the process wrote its ready line, or has none.</summary>
    public bool IsReady
    {
        get
        {
            lock (_gate)
            {
                return _isReady;
            }
        }
    }

    public bool HasExited => _process.HasExited;

    /// <summary>Gets the exit code, or <see langword="null"/> when the process was killed or still runs.</summary>
    public int? ExitCode { get; private set; }

    /// <summary>Gets whether the run killed the process.</summary>
    public bool Killed { get; private set; }

    /// <summary>Gets how long the process ran.</summary>
    public TimeSpan Duration { get; private set; }

    /// <summary>Starts an executable.</summary>
    /// <param name="spec">The process of the scenario.</param>
    /// <param name="executable">The executable of the built target.</param>
    /// <param name="arguments">The arguments: the options of the test, then those of the scenario.</param>
    /// <param name="environment">The variables to set.</param>
    /// <returns>The running process.</returns>
    public static GameProcess Start(ProcessSpec spec, string executable, IEnumerable<string> arguments, IEnumerable<(string Name, string Value)> environment)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        foreach ((string name, string value) in environment)
        {
            start.Environment[name] = value;
        }

        var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        var game = new GameProcess(spec, process);
        process.Start();
        game.Read(0, process.StandardOutput, spec.Name);
        game.Read(1, process.StandardError, spec.Name);
        return game;
    }

    /// <summary>
    /// Reads a stream of the process on a thread of its own. A game writes its
    /// log on its loop thread, and blocks when the pipe is full: the readers
    /// must not wait for the thread pool, which several processes reading at
    /// once can starve for seconds on a machine with few cores.
    /// </summary>
    private void Read(int stream, StreamReader reader, string name)
    {
        var thread = new Thread(() =>
        {
            while (reader.ReadLine() is { } line)
            {
                Add(stream, line);
            }
        })
        {
            IsBackground = true,
            Name = $"{name} {(stream == 0 ? "output" : "error")}",
        };
        _readers.Add(thread);
        thread.Start();
    }

    /// <summary>Asks the process to stop: closing its standard input stops the engine cleanly.</summary>
    public void RequestStop()
    {
        if (_stopRequested)
        {
            return;
        }

        _stopRequested = true;
        try
        {
            _process.StandardInput.Close();
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            // It ended already.
        }
    }

    /// <summary>Kills the process and its children.</summary>
    public void Kill()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                Killed = true;
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // It ended meanwhile.
        }
    }

    /// <summary>Waits for the process to end and for its output to be read.</summary>
    /// <param name="timeout">The longest wait.</param>
    /// <returns><see langword="true"/> when it ended.</returns>
    public bool WaitForExit(TimeSpan timeout)
    {
        if (!_process.WaitForExit(timeout))
        {
            return false;
        }

        // The pipes close with the process; the readers end once they read what is left.
        foreach (Thread reader in _readers)
        {
            reader.Join(TimeSpan.FromSeconds(10));
        }
        Duration = _watch.Elapsed;
        ExitCode = Killed ? null : _process.ExitCode;
        return true;
    }

    /// <summary>Gets the output, both streams merged in the order of their time stamps.</summary>
    public List<string> Output()
    {
        lock (_gate)
        {
            return OutputChecks.Merge(_lines);
        }
    }

    public void Dispose()
    {
        Kill();
        _process.Dispose();
    }

    private void Add(int stream, string line)
    {
        lock (_gate)
        {
            _lines.Add((stream, line));
            if (!_isReady && line.Contains(_ready!, StringComparison.Ordinal))
            {
                _isReady = true;
            }
        }
    }
}
