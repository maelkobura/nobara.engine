// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Network;

namespace Nobara.NobAuth.Tests;

/// <summary>A clock that tells the date a test gives it.</summary>
internal sealed class FakeTime(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset _now = now;

    public static FakeTime Default { get; } = new(new DateTimeOffset(2030, 1, 1, 12, 0, 0, TimeSpan.Zero));

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan time) => _now += time;
}

public sealed class TokenTests
{
    private static readonly PlayerIdentity Ada = new("account:ada", "Ada");

    private static TokenSecrets Secrets(params byte[] seeds) => new(seeds.Select(s => Enumerable.Repeat(s, TokenSecrets.MinimumSize).ToArray()));

    [Fact]
    public void A_valid_token_gives_the_identity_it_carries()
    {
        var time = new FakeTime(DateTimeOffset.FromUnixTimeSeconds(1_900_000_000));
        using TokenSecrets secrets = Secrets(1);
        string token = new TokenIssuer(secrets, time).Issue(Ada, TimeSpan.FromHours(2));

        TokenCheck check = new TokenVerifier(secrets, time).Verify(token);

        Assert.True(check.IsValid);
        Assert.Equal(Ada, check.Identity);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_900_000_000), check.IssuedAt);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_900_007_200), check.ExpiresAt);
        Assert.Equal(string.Empty, check.Message);
        Assert.StartsWith("nbt1.", token, StringComparison.Ordinal);
        Assert.All(token, c => Assert.True(char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'));
    }

    [Fact]
    public void A_token_without_a_lifetime_never_expires()
    {
        var time = new FakeTime(FakeTime.Default.GetUtcNow());
        using TokenSecrets secrets = Secrets(1);
        string token = new TokenIssuer(secrets, time).Issue(Ada);
        time.Advance(TimeSpan.FromDays(365 * 50));

        TokenCheck check = new TokenVerifier(secrets, time).Verify(token);

        Assert.True(check.IsValid);
        Assert.Null(check.ExpiresAt);
    }

    [Fact]
    public void An_expired_token_is_refused_by_name()
    {
        var time = new FakeTime(FakeTime.Default.GetUtcNow());
        using TokenSecrets secrets = Secrets(1);
        string token = new TokenIssuer(secrets, time).Issue(Ada, TimeSpan.FromMinutes(10));
        var verifier = new TokenVerifier(secrets, time);

        time.Advance(TimeSpan.FromMinutes(9));
        Assert.True(verifier.Verify(token).IsValid);

        time.Advance(TimeSpan.FromMinutes(1));
        TokenCheck check = verifier.Verify(token);
        Assert.Equal(TokenError.Expired, check.Error);
        Assert.Equal("The token has expired.", check.Message);
    }

    [Fact]
    public void An_altered_signature_or_payload_is_refused()
    {
        using TokenSecrets secrets = Secrets(1);
        string token = new TokenIssuer(secrets, FakeTime.Default).Issue(Ada);
        var verifier = new TokenVerifier(secrets, FakeTime.Default);
        int dot = token.LastIndexOf('.');

        // The last character of the signature, then a character of the payload. The last character
        // of a 32-byte signature carries two zero padding bits: A and E both keep it decodable.
        string signature = token[..^1] + (token[^1] == 'A' ? 'E' : 'A');
        string payload = token[..(dot - 3)] + (token[dot - 3] == 'A' ? 'B' : 'A') + token[(dot - 2)..];

        Assert.Equal(TokenError.SignatureInvalid, verifier.Verify(signature).Error);
        Assert.Equal(TokenError.SignatureInvalid, verifier.Verify(payload).Error);
    }

    [Fact]
    public void A_token_signed_with_another_secret_is_refused()
    {
        using TokenSecrets mine = Secrets(1);
        using TokenSecrets theirs = Secrets(2);
        string token = new TokenIssuer(theirs, FakeTime.Default).Issue(Ada);

        Assert.Equal(TokenError.SignatureInvalid, new TokenVerifier(mine, FakeTime.Default).Verify(token).Error);
    }

    [Fact]
    public void After_a_rotation_the_previous_secret_still_verifies_and_the_new_one_signs()
    {
        using TokenSecrets before = Secrets(1);
        string old = new TokenIssuer(before, FakeTime.Default).Issue(Ada);
        using TokenSecrets after = before.Rotate();
        string fresh = new TokenIssuer(after, FakeTime.Default).Issue(Ada);
        var verifier = new TokenVerifier(after, FakeTime.Default);

        Assert.Equal(2, after.Count);
        Assert.True(verifier.Verify(old).IsValid);
        Assert.True(verifier.Verify(fresh).IsValid);

        // The previous secret does not verify the new tokens: the server that kept only it refuses them.
        Assert.Equal(TokenError.SignatureInvalid, new TokenVerifier(before, FakeTime.Default).Verify(fresh).Error);
    }

    [Fact]
    public void Dropping_the_previous_secret_cuts_off_its_tokens()
    {
        using TokenSecrets before = Secrets(1);
        string old = new TokenIssuer(before, FakeTime.Default).Issue(Ada);
        using TokenSecrets after = before.Rotate(previousToKeep: 0);

        Assert.Equal(1, after.Count);
        Assert.Equal(TokenError.SignatureInvalid, new TokenVerifier(after, FakeTime.Default).Verify(old).Error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void No_token_is_refused_as_missing(string token)
    {
        using TokenSecrets secrets = Secrets(1);

        Assert.Equal(TokenError.Missing, new TokenVerifier(secrets).Verify(token).Error);
        Assert.Equal(TokenError.Missing, new TokenVerifier(secrets).Verify(ReadOnlySpan<byte>.Empty).Error);
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("nbt2.AAAA.AAAA")]
    [InlineData("nbt1.")]
    [InlineData("nbt1.AAAA")]
    [InlineData("nbt1..AAAA")]
    [InlineData("nbt1.AAAA.AAAA.AAAA")]
    [InlineData("nbt1.!!!!.????")]
    [InlineData("nbt1.AAAA.AAAA")]
    public void A_text_that_is_not_a_token_is_malformed(string token)
    {
        using TokenSecrets secrets = Secrets(1);

        Assert.Equal(TokenError.Malformed, new TokenVerifier(secrets).Verify(token).Error);
    }

    [Fact]
    public void A_token_longer_than_the_credentials_allow_is_malformed()
    {
        using TokenSecrets secrets = Secrets(1);

        Assert.Equal(TokenError.Malformed, new TokenVerifier(secrets).Verify("nbt1." + new string('A', 5000) + ".AAAA").Error);
    }

    [Fact]
    public void A_signed_payload_that_cannot_be_read_is_malformed()
    {
        using TokenSecrets secrets = Secrets(1);
        string unreadable = Sign(secrets, [1, 2, 3]);

        Assert.Equal(TokenError.Malformed, new TokenVerifier(secrets).Verify(unreadable).Error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a\u0007b")]
    [InlineData("0123456789012345678901234567890123456789012345678901234567890123456789")]
    public void A_signed_token_with_an_invalid_identity_is_refused_by_name(string id)
    {
        using TokenSecrets secrets = Secrets(1);
        string token = TokenFormat.Write(new PlayerIdentity(id, "Name"), FakeTime.Default.GetUtcNow(), null, secrets.Signing);

        TokenCheck check = new TokenVerifier(secrets, FakeTime.Default).Verify(token);

        Assert.Equal(TokenError.IdentityInvalid, check.Error);
        Assert.Equal("The token carries an invalid identity.", check.Message);
    }

    [Fact]
    public void An_expired_token_with_a_bad_signature_is_a_bad_signature()
    {
        using TokenSecrets mine = Secrets(1);
        using TokenSecrets theirs = Secrets(2);
        var time = new FakeTime(FakeTime.Default.GetUtcNow());
        string token = new TokenIssuer(theirs, time).Issue(Ada, TimeSpan.FromMinutes(1));
        time.Advance(TimeSpan.FromHours(1));

        // Nothing of a token is believed before its signature is.
        Assert.Equal(TokenError.SignatureInvalid, new TokenVerifier(mine, time).Verify(token).Error);
    }

    [Fact]
    public void Issuing_refuses_an_identity_that_a_server_would_refuse()
    {
        using TokenSecrets secrets = Secrets(1);
        var issuer = new TokenIssuer(secrets, FakeTime.Default);

        Assert.Throws<ArgumentException>(() => issuer.Issue(new PlayerIdentity("", "Name")));
        Assert.Throws<ArgumentException>(() => issuer.Issue(new PlayerIdentity("a\nb", "Name")));
        Assert.Throws<ArgumentException>(() => issuer.Issue(new PlayerIdentity(new string('x', 65), "Name")));
        Assert.Throws<ArgumentException>(() => issuer.Issue(Ada, TimeSpan.Zero));
    }

    [Fact]
    public void Non_ASCII_identities_survive_the_round_trip()
    {
        using TokenSecrets secrets = Secrets(1);
        var player = new PlayerIdentity("compte:é世界", "Zoë");
        string token = new TokenIssuer(secrets, FakeTime.Default).Issue(player);

        Assert.Equal(player, new TokenVerifier(secrets, FakeTime.Default).Verify(token).Identity);
    }

    [Fact]
    public void A_token_is_checked_the_same_from_text_and_from_bytes()
    {
        using TokenSecrets secrets = Secrets(1);
        string token = new TokenIssuer(secrets, FakeTime.Default).Issue(Ada);
        var verifier = new TokenVerifier(secrets, FakeTime.Default);

        Assert.Equal(verifier.Verify(token).Identity, verifier.Verify(System.Text.Encoding.UTF8.GetBytes(token)).Identity);
        Assert.True(verifier.Verify("  " + token + "\n").IsValid);
    }

    /// <summary>Signs an arbitrary payload the way an issuer does, to reach what a signature does not vouch for.</summary>
    private static string Sign(TokenSecrets secrets, byte[] payload)
    {
        using var hmac = System.Security.Cryptography.IncrementalHash.CreateHMAC(System.Security.Cryptography.HashAlgorithmName.SHA256, secrets.Signing);
        hmac.AppendData("nobara.nobauth.token/1\0"u8);
        hmac.AppendData(payload);
        return "nbt1." + System.Buffers.Text.Base64Url.EncodeToString(payload) + "." + System.Buffers.Text.Base64Url.EncodeToString(hmac.GetHashAndReset());
    }
}
