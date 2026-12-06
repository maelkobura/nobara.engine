// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text;
using Nobara.Network;

namespace Nobara.Authentication;

/// <summary>Checks tokens against the secrets of a server.</summary>
public sealed class TokenVerifier
{
    private readonly TokenSecrets _secrets;
    private readonly TimeProvider _time;

    /// <summary>Creates a verifier.</summary>
    /// <param name="secrets">The secrets; a token signed with any of them is accepted.</param>
    /// <param name="time">The clock that tells whether a token expired; the system clock when <see langword="null"/>.</param>
    public TokenVerifier(TokenSecrets secrets, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        _secrets = secrets;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Checks a token.</summary>
    /// <param name="token">The token, as UTF-8 text.</param>
    /// <returns>The identity of the token, or why it is refused.</returns>
    /// <remarks>
    /// The signature is checked first, in constant time and against every
    /// secret, before anything else of the token is believed. A token that
    /// expired is refused with <see cref="TokenError.Expired"/> only when
    /// its signature is valid.
    /// </remarks>
    public TokenCheck Verify(ReadOnlySpan<byte> token)
    {
        if (token.IsEmpty)
        {
            return TokenCheck.Refused(TokenError.Missing);
        }

        if (!TokenFormat.TrySplit(token, out byte[] payload, out byte[] mac))
        {
            return TokenCheck.Refused(TokenError.Malformed);
        }

        // Every secret is tried, so that the time taken does not tell which one signed.
        bool signed = false;
        foreach (byte[] secret in _secrets.All)
        {
            signed |= TokenFormat.IsSignedBy(secret, payload, mac);
        }

        if (!signed)
        {
            return TokenCheck.Refused(TokenError.SignatureInvalid);
        }

        if (!TokenFormat.TryRead(payload, out PlayerIdentity identity, out DateTimeOffset issuedAt, out DateTimeOffset? expiresAt))
        {
            return TokenCheck.Refused(TokenError.Malformed);
        }

        if (expiresAt is { } end && _time.GetUtcNow() >= end)
        {
            return TokenCheck.RefusedAt(TokenError.Expired, issuedAt, expiresAt);
        }

        if (!TokenFormat.IsAcceptable(identity))
        {
            return TokenCheck.RefusedAt(TokenError.IdentityInvalid, issuedAt, expiresAt);
        }

        return TokenCheck.Valid(identity, issuedAt, expiresAt);
    }

    /// <summary>Checks a token.</summary>
    /// <param name="token">The token text; surrounding white space is ignored.</param>
    /// <returns>The identity of the token, or why it is refused.</returns>
    public TokenCheck Verify(string? token)
    {
        string trimmed = token?.Trim() ?? string.Empty;
        return trimmed.Length > TokenFormat.MaxTokenSize ? TokenCheck.Refused(TokenError.Malformed) : Verify(Encoding.UTF8.GetBytes(trimmed));
    }
}
