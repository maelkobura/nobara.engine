// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Nobara.Cli;

/// <summary>
/// Records what a target was built from, so that <c>nobara test</c> builds it
/// again only when one of its inputs changed.
/// </summary>
/// <remarks>
/// The inputs are the files of the game, its scenarios and outputs aside; the
/// folders of the modules built from projects outside the game, by module
/// folder in a clone of the engine; the core and the hot reload library of
/// that clone; the kind of build; and the tool itself. A file counts by its
/// path, size, and time of last change.
/// </remarks>
internal static class BuildStamp
{
    private const string FileName = "inputs.stamp";

    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", "out", "scenarios", ".git", ".vs", ".idea", "node_modules", "TestResults",
    };

    /// <summary>Gets whether a target was built from the inputs it has now, for this kind of build.</summary>
    public static bool IsUpToDate(GameFiles files, Resolution resolution, string target, bool development)
    {
        string path = StampPath(files, target);
        return File.Exists(path) && File.ReadAllText(path) == Compute(files, resolution, development);
    }

    /// <summary>Records the inputs of a target that was just built.</summary>
    public static void Record(GameFiles files, Resolution resolution, string target, bool development)
    {
        string path = StampPath(files, target);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, Compute(files, resolution, development));
    }

    /// <summary>Forgets the inputs of a target, before it is built again.</summary>
    public static void Clear(GameFiles files, string target)
    {
        string path = StampPath(files, target);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private static string StampPath(GameFiles files, string target) => Path.Combine(files.Generated, "targets", target, FileName);

    private static string Compute(GameFiles files, Resolution resolution, bool development)
    {
        var folders = new SortedSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(files.Root) };
        foreach (ResolvedModule module in resolution.Modules)
        {
            if (module.Folder is { } folder)
            {
                folders.Add(ModuleFolder(Path.GetFullPath(folder), resolution.EngineRoot));
            }
        }

        if (resolution.EngineRoot is { } engine)
        {
            folders.Add(Path.Combine(engine, "src", "Core"));
            folders.Add(Path.Combine(engine, "tools", "Nobara.HotReload"));
        }

        // A folder inside another one is already counted.
        List<string> roots = folders.Where(f => !folders.Any(o => o != f && f.StartsWith(o + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))).ToList();

        var text = new StringBuilder();
        foreach (string root in roots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (string file in Enumerate(root).Order(StringComparer.OrdinalIgnoreCase))
            {
                var info = new FileInfo(file);
                text.Append(CultureInfo.InvariantCulture, $"{file}|{info.Length}|{info.LastWriteTimeUtc.Ticks}\n");
            }
        }

        string tool = typeof(BuildStamp).Assembly.Location;
        long toolTime = tool.Length > 0 && File.Exists(tool) ? File.GetLastWriteTimeUtc(tool).Ticks : 0;
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
        return $"development={development}\ntool={GameGenerator.EngineVersion}|{toolTime}\nfiles={hash}\n";
    }

    // In a clone of the engine, a module project sits in the folder of its
    // module, next to its contracts and generators: the whole folder counts.
    private static string ModuleFolder(string folder, string? engineRoot)
    {
        if (engineRoot is null)
        {
            return folder;
        }

        string sources = Path.Combine(engineRoot, "src") + Path.DirectorySeparatorChar;
        if (!folder.StartsWith(sources, StringComparison.OrdinalIgnoreCase))
        {
            return folder;
        }

        string first = folder[sources.Length..].Split(Path.DirectorySeparatorChar)[0];
        return Path.Combine(engineRoot, "src", first);
    }

    private static IEnumerable<string> Enumerate(string folder)
    {
        foreach (string file in Directory.EnumerateFiles(folder))
        {
            yield return file;
        }

        foreach (string child in Directory.EnumerateDirectories(folder))
        {
            if (SkippedFolders.Contains(Path.GetFileName(child)))
            {
                continue;
            }

            foreach (string file in Enumerate(child))
            {
                yield return file;
            }
        }
    }
}
