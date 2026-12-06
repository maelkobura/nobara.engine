// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using Nobara.Network;

namespace Nobara.Authentication.Tool;

/// <summary>The commands of <c>nobara-auth</c>.</summary>
internal static class AuthenticationTool
{
    private const string DefaultFile = "config/" + AuthenticationSettings.DefaultSecretFile;

    private const string Usage = """
        Usage: nobara-auth <command> [options]

        Commands:
          init                     Create a secret file with one new secret.
          rotate [--keep <n>]      Put a new secret first in the file. The <n> secrets that
                                   signed until now still verify (1 by default, 0 to cut them off).
          issue --id <id>          Print a token for a player.
                [--name <name>]    The name shown to other players (the identifier by default).
                [--lifetime <d>]   How long the token stays valid, such as 30m, 12h, or 90d;
                                   a token with no lifetime never expires.

        Options:
          --file <path>            The secret file (config/authentication-secrets.txt by default).
          -h, --help               Show this text.

        Keep the secret file and the tokens private: whoever holds a token is the player it names.
        """;

    /// <summary>Runs a command.</summary>
    /// <returns>0 on success, 1 when the command failed, 2 when the command line cannot be understood.</returns>
    public static int Run(string[] args, TextWriter output, TextWriter error, TimeProvider time)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            (args.Length == 0 ? error : output).WriteLine(Usage);
            return args.Length == 0 ? 2 : 0;
        }

        if (!TryParse(args.Skip(1).ToArray(), out Dictionary<string, string> options, out List<string> positional, out string? problem))
        {
            error.WriteLine($"nobara-auth: {problem}");
            return 2;
        }

        string file = options.GetValueOrDefault("file", DefaultFile);
        try
        {
            return args[0] switch
            {
                "init" => Init(file, options, positional, output, error),
                "rotate" => Rotate(file, options, positional, output, error),
                "issue" => Issue(file, options, positional, output, error, time),
                _ => Fail(error, $"unknown command '{args[0]}'", 2),
            };
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            // The messages of these exceptions never hold a secret or a token.
            error.WriteLine($"nobara-auth: {e.Message}");
            return 1;
        }
    }

    private static int Init(string file, Dictionary<string, string> options, List<string> positional, TextWriter output, TextWriter error)
    {
        if (!Accepts(options, positional, error, "file"))
        {
            return 2;
        }

        if (File.Exists(file))
        {
            return Fail(error, $"the secret file '{file}' exists already; use 'rotate' to replace its secret", 1);
        }

        using TokenSecrets secrets = TokenSecrets.Generate();
        secrets.Save(file, overwrite: false);
        output.WriteLine($"Created the secret file '{Path.GetFullPath(file)}'. Keep it private, and out of the game you ship.");
        return 0;
    }

    private static int Rotate(string file, Dictionary<string, string> options, List<string> positional, TextWriter output, TextWriter error)
    {
        if (!Accepts(options, positional, error, "file", "keep"))
        {
            return 2;
        }

        int keep = 1;
        if (options.TryGetValue("keep", out string? keepText) && (!int.TryParse(keepText, NumberStyles.None, CultureInfo.InvariantCulture, out keep) || keep > 15))
        {
            return Fail(error, "--keep takes a number from 0 to 15", 2);
        }

        using TokenSecrets current = TokenSecrets.Load(file);
        using TokenSecrets next = current.Rotate(keep);
        next.Save(file, overwrite: true);
        output.WriteLine($"The file '{Path.GetFullPath(file)}' holds {next.Count} secret(s): a new one signs, and {Math.Min(keep, current.Count)} previous one(s) still verify. Restart the server to use them.");
        return 0;
    }

    private static int Issue(string file, Dictionary<string, string> options, List<string> positional, TextWriter output, TextWriter error, TimeProvider time)
    {
        if (!Accepts(options, positional, error, "file", "id", "name", "lifetime"))
        {
            return 2;
        }

        if (!options.TryGetValue("id", out string? id))
        {
            return Fail(error, "'issue' needs --id", 2);
        }

        TimeSpan? lifetime = null;
        if (options.TryGetValue("lifetime", out string? lifetimeText))
        {
            if (!TryParseLifetime(lifetimeText, out TimeSpan span))
            {
                return Fail(error, "--lifetime takes a number and a unit: m, h, or d, such as 12h", 2);
            }

            lifetime = span;
        }

        using TokenSecrets secrets = TokenSecrets.Load(file);
        var identity = new PlayerIdentity(id, options.GetValueOrDefault("name", id));
        output.WriteLine(new TokenIssuer(secrets, time).Issue(identity, lifetime));
        return 0;
    }

    private static bool TryParseLifetime(string text, out TimeSpan span)
    {
        span = default;
        if (text.Length < 2 || !int.TryParse(text.AsSpan(..^1), NumberStyles.None, CultureInfo.InvariantCulture, out int count) || count <= 0 || count > 36500)
        {
            return false;
        }

        switch (text[^1])
        {
            case 'm':
                span = TimeSpan.FromMinutes(count);
                return true;
            case 'h':
                span = TimeSpan.FromHours(count);
                return true;
            case 'd':
                span = TimeSpan.FromDays(count);
                return true;
            default:
                return false;
        }
    }

    private static bool TryParse(string[] args, out Dictionary<string, string> options, out List<string> positional, out string? problem)
    {
        options = [];
        positional = [];
        problem = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] is "-h")
            {
                problem = "run 'nobara-auth --help' for the usage";
                return false;
            }

            if (!args[i].StartsWith("--", StringComparison.Ordinal))
            {
                positional.Add(args[i]);
                continue;
            }

            if (args[i] is "-h" or "--help")
            {
                problem = "run 'nobara-auth --help' for the usage";
                return false;
            }

            if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                problem = $"{args[i]} needs a value";
                return false;
            }

            options[args[i][2..]] = args[++i];
        }

        return true;
    }

    private static bool Accepts(Dictionary<string, string> options, List<string> positional, TextWriter error, params string[] allowed)
    {
        foreach (string name in options.Keys)
        {
            if (!allowed.Contains(name))
            {
                error.WriteLine($"nobara-auth: this command does not take --{name}");
                return false;
            }
        }

        if (positional.Count != 0)
        {
            error.WriteLine($"nobara-auth: unexpected '{positional[0]}'");
            return false;
        }

        return true;
    }

    private static int Fail(TextWriter error, string message, int code)
    {
        error.WriteLine($"nobara-auth: {message}");
        return code;
    }
}
