// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Network;

namespace Nobara.Authentication;

/// <summary>Why a token is refused.</summary>
public enum TokenError
{
    /// <summary>The token is valid; no error.</summary>
    None = 0,

    /// <summary>The client sent no token.</summary>
    Missing = 1,

    /// <summary>The text is not a token of this format, or its content cannot be read.</summary>
    Malformed = 2,

    /// <summary>The signature does not match any secret of the server: the token was altered, or signed with another secret.</summary>
    SignatureInvalid = 3,

    /// <summary>The token is signed, but its expiry date has passed.</summary>
    Expired = 4,

    /// <summary>The token is signed, but the identity it carries is not valid: an empty or too long identifier, or a control character.</summary>
    IdentityInvalid = 5,
}

/// <summary>The result of checking a token: the identity it carries, or why it is refused.</summary>
public readonly struct TokenCheck
{
    private TokenCheck(TokenError error, PlayerIdentity identity, DateTimeOffset issuedAt, DateTimeOffset? expiresAt)
    {
        Error = error;
        Identity = identity;
        IssuedAt = issuedAt;
        ExpiresAt = expiresAt;
    }

    /// <summary>Gets whether the token is valid: signed, not expired, and carrying a valid identity.</summary>
    public bool IsValid => Error == TokenError.None;

    /// <summary>Gets why the token is refused, or <see cref="TokenError.None"/>.</summary>
    public TokenError Error { get; }

    /// <summary>Gets the identity the token carries, when it is valid.</summary>
    public PlayerIdentity Identity { get; }

    /// <summary>Gets when the token was issued, when it is valid or expired.</summary>
    public DateTimeOffset IssuedAt { get; }

    /// <summary>Gets when the token expires, when it is valid or expired; <see langword="null"/> when it never expires.</summary>
    public DateTimeOffset? ExpiresAt { get; }

    /// <summary>Gets a sentence that says why the token is refused, safe to send to the client; empty when valid.</summary>
    public string Message => Error switch
    {
        TokenError.None => string.Empty,
        TokenError.Missing => "The client sent no token.",
        TokenError.Malformed => "The token is malformed.",
        TokenError.SignatureInvalid => "The signature of the token is invalid.",
        TokenError.Expired => "The token has expired.",
        _ => "The token carries an invalid identity.",
    };

    internal static TokenCheck Valid(PlayerIdentity identity, DateTimeOffset issuedAt, DateTimeOffset? expiresAt) => new(TokenError.None, identity, issuedAt, expiresAt);

    internal static TokenCheck Refused(TokenError error) => new(error, default, default, null);

    internal static TokenCheck RefusedAt(TokenError error, DateTimeOffset issuedAt, DateTimeOffset? expiresAt) => new(error, default, issuedAt, expiresAt);

    /// <inheritdoc/>
    public override string ToString() => IsValid ? $"valid, '{Identity.Id}'" : $"refused: {Error}";
}
