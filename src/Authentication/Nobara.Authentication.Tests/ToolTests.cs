// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Authentication.Tool;

namespace Nobara.Authentication.Tests;

public sealed class ToolTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "nobara-authentication-tests", Guid.NewGuid().ToString("N"));

    private string File_ => Path.Combine(_folder, "config", "secrets.txt");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void Init_creates_a_secret_file_and_refuses_to_replace_it()
    {
        (int code, string output, _) = Run("init", "--file", File_);
        Assert.Equal(0, code);
        Assert.Contains("Created the secret file", output, StringComparison.Ordinal);
        using (TokenSecrets secrets = TokenSecrets.Load(File_))
        {
            Assert.Equal(1, secrets.Count);
        }

        (int again, _, string error) = Run("init", "--file", File_);
        Assert.Equal(1, again);
        Assert.Contains("exists already", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Rotate_puts_a_new_secret_first_and_keeps_the_previous_one()
    {
        Run("init", "--file", File_);
        using TokenSecrets before = TokenSecrets.Load(File_);

        (int code, _, _) = Run("rotate", "--file", File_);

        Assert.Equal(0, code);
        using TokenSecrets after = TokenSecrets.Load(File_);
        Assert.Equal(2, after.Count);
        Assert.Equal(before.All[0], after.All[1]);
        Assert.NotEqual(before.All[0], after.All[0]);
    }

    [Fact]
    public void Rotate_can_cut_the_previous_secret_off()
    {
        Run("init", "--file", File_);
        Run("rotate", "--file", File_);

        Run("rotate", "--file", File_, "--keep", "0");

        using TokenSecrets after = TokenSecrets.Load(File_);
        Assert.Equal(1, after.Count);
    }

    [Fact]
    public void Issue_prints_a_token_the_server_accepts()
    {
        Run("init", "--file", File_);

        (int code, string output, _) = Run("issue", "--file", File_, "--id", "account:ada", "--name", "Ada", "--lifetime", "12h");

        Assert.Equal(0, code);
        using TokenSecrets secrets = TokenSecrets.Load(File_);
        TokenCheck check = new TokenVerifier(secrets).Verify(output.Trim());
        Assert.True(check.IsValid);
        Assert.Equal(new Nobara.Network.PlayerIdentity("account:ada", "Ada"), check.Identity);
        Assert.Equal(TimeSpan.FromHours(12), check.ExpiresAt - check.IssuedAt);
    }

    [Fact]
    public void Issue_names_the_player_by_the_identifier_and_never_expires_by_default()
    {
        Run("init", "--file", File_);

        (_, string output, _) = Run("issue", "--file", File_, "--id", "bot:7");

        using TokenSecrets secrets = TokenSecrets.Load(File_);
        TokenCheck check = new TokenVerifier(secrets).Verify(output);
        Assert.Equal("bot:7", check.Identity.Name);
        Assert.Null(check.ExpiresAt);
    }

    [Fact]
    public void Issue_after_a_rotation_signs_with_the_new_secret()
    {
        Run("init", "--file", File_);
        (_, string old, _) = Run("issue", "--file", File_, "--id", "bot:1");
        Run("rotate", "--file", File_, "--keep", "0");
        (_, string fresh, _) = Run("issue", "--file", File_, "--id", "bot:1");

        using TokenSecrets secrets = TokenSecrets.Load(File_);
        var verifier = new TokenVerifier(secrets);
        Assert.Equal(TokenError.SignatureInvalid, verifier.Verify(old).Error);
        Assert.True(verifier.Verify(fresh).IsValid);
    }

    [Theory]
    [InlineData("issue")]
    [InlineData("issue --id")]
    [InlineData("issue --id a --lifetime soon")]
    [InlineData("issue --id a --lifetime 0h")]
    [InlineData("issue --id a --color red")]
    [InlineData("rotate --keep many")]
    [InlineData("rotate --keep 16")]
    [InlineData("init extra")]
    [InlineData("dance")]
    [InlineData("")]
    public void A_command_line_that_cannot_be_understood_exits_with_2(string line)
    {
        Run("init", "--file", File_);

        (int code, _, string error) = Run([.. line.Split(' ', StringSplitOptions.RemoveEmptyEntries), "--file", File_]);

        // "init extra" has two --file: the last wins, and the extra word is what is refused.
        Assert.Equal(2, code);
        Assert.StartsWith("nobara-auth:", error.TrimStart(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_failure_of_the_secret_file_exits_with_1_and_a_message()
    {
        (int missing, _, string error) = Run("issue", "--file", Path.Combine(_folder, "none.txt"), "--id", "a");
        Assert.Equal(1, missing);
        Assert.Contains("none.txt", error, StringComparison.Ordinal);

        Directory.CreateDirectory(_folder);
        string bad = Path.Combine(_folder, "bad.txt");
        File.WriteAllText(bad, "hunter2-private");
        (int invalid, _, string reason) = Run("issue", "--file", bad, "--id", "a");
        Assert.Equal(1, invalid);
        Assert.DoesNotContain("hunter2-private", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Help_shows_the_usage()
    {
        (int code, string output, _) = Run("--help");

        Assert.Equal(0, code);
        Assert.Contains("Usage: nobara-auth", output, StringComparison.Ordinal);
    }

    private static (int Code, string Output, string Error) Run(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        int code = AuthenticationTool.Run(args, output, error, TimeProvider.System);
        return (code, output.ToString(), error.ToString());
    }
}
