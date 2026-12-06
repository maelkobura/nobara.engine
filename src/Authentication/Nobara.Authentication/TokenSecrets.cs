// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Security.Cryptography;
using System.Text;

namespace Nobara.Authentication;

/// <summary>
/// The secrets a server signs and verifies tokens with. The first secret
/// signs the tokens the server issues; every secret, the first included,
/// verifies the tokens it receives, so that a secret can be replaced without
/// refusing the tokens signed with the previous one.
/// </summary>
/// <remarks>
/// A secret file holds one secret per line, in hexadecimal, the signing one
/// first; empty lines and lines that start with <c>#</c> are ignored. Nothing
/// of a secret appears in <see cref="ToString"/>, in an exception message, or
/// in a log: only the number of secrets and, for a file, its line numbers.
/// </remarks>
public sealed class TokenSecrets : IDisposable
{
    /// <summary>The size of a generated secret, and the smallest accepted one, in bytes.</summary>
    public const int MinimumSize = 32;

    /// <summary>The largest accepted secret, in bytes.</summary>
    public const int MaximumSize = 128;

    private readonly byte[][] _secrets;

    /// <summary>Creates the secrets from their bytes, the signing one first. The bytes are copied.</summary>
    /// <param name="secrets">One to sixteen secrets, each of <see cref="MinimumSize"/> to <see cref="MaximumSize"/> bytes.</param>
    /// <exception cref="ArgumentException">There is no secret, more than sixteen, or one has an unsupported size.</exception>
    public TokenSecrets(IEnumerable<byte[]> secrets)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        _secrets = [.. secrets.Select(s => (byte[])s.Clone())];
        if (_secrets.Length is 0 or > 16)
        {
            throw new ArgumentException("A server holds between one and sixteen secrets.", nameof(secrets));
        }

        if (_secrets.Any(s => s.Length is < MinimumSize or > MaximumSize))
        {
            throw new ArgumentException($"A secret holds between {MinimumSize} and {MaximumSize} bytes.", nameof(secrets));
        }
    }

    /// <summary>Gets the number of secrets.</summary>
    public int Count => _secrets.Length;

    internal ReadOnlySpan<byte> Signing => _secrets[0];

    internal IReadOnlyList<byte[]> All => _secrets;

    /// <summary>Generates one new random secret of <see cref="MinimumSize"/> bytes.</summary>
    /// <returns>The secrets: one.</returns>
    public static TokenSecrets Generate() => new([RandomNumberGenerator.GetBytes(MinimumSize)]);

    /// <summary>Reads a secret file.</summary>
    /// <param name="path">The file.</param>
    /// <returns>The secrets of the file.</returns>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="InvalidDataException">The file cannot be read, or a line is not a valid secret. The message never holds the content of a line.</exception>
    public static TokenSecrets Load(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        string[] lines;
        try
        {
            lines = File.ReadAllLines(path);
        }
        catch (FileNotFoundException)
        {
            throw;
        }
        catch (DirectoryNotFoundException e)
        {
            throw new FileNotFoundException($"The secret file '{path}' does not exist.", path, e);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"The secret file '{path}' cannot be read.", e);
        }

        var secrets = new List<byte[]>();
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            byte[] secret;
            try
            {
                secret = Convert.FromHexString(line);
            }
            catch (FormatException)
            {
                throw new InvalidDataException($"Line {i + 1} of the secret file '{path}' is not a secret: it must be hexadecimal.");
            }

            if (secret.Length is < MinimumSize or > MaximumSize)
            {
                throw new InvalidDataException($"Line {i + 1} of the secret file '{path}' is not a secret: it must hold {MinimumSize} to {MaximumSize} bytes ({MinimumSize * 2} to {MaximumSize * 2} hexadecimal digits).");
            }

            secrets.Add(secret);
        }

        if (secrets.Count is 0 or > 16)
        {
            throw new InvalidDataException($"The secret file '{path}' must hold between one and sixteen secrets, and holds {secrets.Count}.");
        }

        return new TokenSecrets(secrets);
    }

    /// <summary>Writes the secrets to a file, readable only by its owner on Unix. A crash never leaves a half-written file.</summary>
    /// <param name="path">The file.</param>
    /// <param name="overwrite">Whether to replace a file that exists; when <see langword="false"/>, an existing file is an error.</param>
    /// <exception cref="IOException">The file exists and <paramref name="overwrite"/> is <see langword="false"/>.</exception>
    public void Save(string path, bool overwrite)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var text = new StringBuilder("# Secrets of the authentication module, one per line, the signing one first. Keep this file private.\n");
        foreach (byte[] secret in _secrets)
        {
            text.Append(Convert.ToHexStringLower(secret)).Append('\n');
        }

        string temporary = fullPath + ".tmp";
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            // Owner-only from creation, so the secrets are never readable by others, even briefly.
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        try
        {
            using (var writer = new StreamWriter(temporary, options))
            {
                writer.Write(text.ToString());
            }

            if (!OperatingSystem.IsWindows())
            {
                // FileMode.Create keeps the mode of a leftover temporary file: set it in every case.
                File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            File.Move(temporary, fullPath, overwrite);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    /// <summary>Makes the set that follows this one when the secret is replaced: a new secret signs, and the first secrets of this set still verify.</summary>
    /// <param name="previousToKeep">How many of the current secrets to keep for verification, from the signing one; at most fifteen.</param>
    /// <returns>The new set; this one is unchanged.</returns>
    public TokenSecrets Rotate(int previousToKeep = 1)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(previousToKeep);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(previousToKeep, 15);
        return new TokenSecrets(new[] { RandomNumberGenerator.GetBytes(MinimumSize) }.Concat(_secrets.Take(previousToKeep)));
    }

    /// <summary>Overwrites the secrets in memory with zeros.</summary>
    public void Dispose()
    {
        foreach (byte[] secret in _secrets)
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }

    /// <inheritdoc/>
    public override string ToString() => $"{_secrets.Length} secret(s)";
}
