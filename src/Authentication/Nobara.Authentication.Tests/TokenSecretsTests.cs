// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Authentication.Tests;

public sealed class TokenSecretsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "nobara-authentication-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void Secrets_survive_a_save_and_a_load()
    {
        string path = Path.Combine(_folder, "nested", "secrets.txt");
        using TokenSecrets saved = TokenSecrets.Generate().Rotate(previousToKeep: 1);

        saved.Save(path, overwrite: false);
        using TokenSecrets loaded = TokenSecrets.Load(path);

        Assert.Equal(2, loaded.Count);
        Assert.Equal(saved.All[0], loaded.All[0]);
        Assert.Equal(saved.All[1], loaded.All[1]);
    }

    [Fact]
    public void Saving_does_not_replace_a_file_unless_asked()
    {
        string path = Path.Combine(_folder, "secrets.txt");
        using TokenSecrets first = TokenSecrets.Generate();
        using TokenSecrets second = TokenSecrets.Generate();
        first.Save(path, overwrite: false);

        Assert.Throws<IOException>(() => second.Save(path, overwrite: false));
        using (TokenSecrets kept = TokenSecrets.Load(path))
        {
            Assert.Equal(first.All[0], kept.All[0]);
        }

        second.Save(path, overwrite: true);
        using TokenSecrets replaced = TokenSecrets.Load(path);
        Assert.Equal(second.All[0], replaced.All[0]);
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void A_secret_file_is_readable_only_by_its_owner_on_unix()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string path = Path.Combine(_folder, "secrets.txt");
        using TokenSecrets secrets = TokenSecrets.Generate();
        secrets.Save(path, overwrite: false);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
    }

    [Fact]
    public void Comments_and_empty_lines_are_ignored()
    {
        string path = Write("# the first one signs\n\n  " + new string('a', 64) + "  \n# the old one\n" + new string('B', 64) + "\n");

        using TokenSecrets secrets = TokenSecrets.Load(path);

        Assert.Equal(2, secrets.Count);
        Assert.Equal(Enumerable.Repeat((byte)0xaa, 32), secrets.All[0]);
        Assert.Equal(Enumerable.Repeat((byte)0xbb, 32), secrets.All[1]);
    }

    [Fact]
    public void A_missing_file_is_reported_as_missing()
    {
        Assert.Throws<FileNotFoundException>(() => TokenSecrets.Load(Path.Combine(_folder, "nothing.txt")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("# only a comment\n")]
    public void A_file_without_a_secret_is_refused(string content)
    {
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => TokenSecrets.Load(Write(content)));

        Assert.Contains("between one and sixteen", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_line_that_is_not_a_secret_is_named_by_its_number_and_never_quoted()
    {
        const string Sentinel = "correct-horse-battery-staple";
        string path = Write(new string('a', 64) + "\n" + Sentinel + "\n");

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => TokenSecrets.Load(path));

        Assert.Contains("Line 2", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Sentinel, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('a', 64), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_secret_that_is_too_short_is_refused_without_quoting_it()
    {
        string weak = "abcdef0123456789";
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => TokenSecrets.Load(Write(weak + "\n")));

        Assert.Contains("32", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(weak, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_set_of_secrets_is_checked_and_does_not_show_its_content()
    {
        Assert.Throws<ArgumentException>(() => new TokenSecrets([]));
        Assert.Throws<ArgumentException>(() => new TokenSecrets([new byte[8]]));
        Assert.Throws<ArgumentException>(() => new TokenSecrets(Enumerable.Range(0, 17).Select(_ => new byte[32])));
        using var secrets = new TokenSecrets([Enumerable.Repeat((byte)0x5a, 32).ToArray()]);

        Assert.Equal("1 secret(s)", secrets.ToString());
    }

    [Fact]
    public void Disposing_overwrites_the_secrets_in_memory()
    {
        var secrets = new TokenSecrets([Enumerable.Repeat((byte)0x5a, 32).ToArray()]);
        byte[] held = secrets.All[0];

        secrets.Dispose();

        Assert.All(held, b => Assert.Equal(0, b));
    }

    private string Write(string content)
    {
        Directory.CreateDirectory(_folder);
        string path = Path.Combine(_folder, Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(path, content);
        return path;
    }
}
