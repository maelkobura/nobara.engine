// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Network;

namespace Nobara.Authentication;

/// <summary>Issues tokens that a server holding the same secrets accepts.</summary>
/// <remarks>
/// A token is text that can be copied: it starts with <c>nbt1.</c> and holds
/// the identity of a player, the date it was issued, an optional expiry date,
/// and an HMAC-SHA256 signature. Anyone who holds a token is the player it
/// names until it expires: keep tokens as private as passwords.
/// </remarks>
public sealed class TokenIssuer
{
    private readonly TokenSecrets _secrets;
    private readonly TimeProvider _time;

    /// <summary>Creates an issuer.</summary>
    /// <param name="secrets">The secrets; the first one signs.</param>
    /// <param name="time">The clock that dates the tokens; the system clock when <see langword="null"/>.</param>
    public TokenIssuer(TokenSecrets secrets, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        _secrets = secrets;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Issues a token dated now.</summary>
    /// <param name="identity">Who the token lets in; its identifier is the key of the data the game keeps for the player, and stays the same from one token to the next.</param>
    /// <param name="lifetime">How long the token stays valid, or <see langword="null"/> for a token that never expires.</param>
    /// <returns>The token.</returns>
    /// <exception cref="ArgumentException">The identity is not valid, or the lifetime is not positive.</exception>
    public string Issue(PlayerIdentity identity, TimeSpan? lifetime = null)
    {
        DateTimeOffset now = _time.GetUtcNow();
        if (lifetime is { } span && span <= TimeSpan.Zero)
        {
            throw new ArgumentException("A lifetime must be positive.", nameof(lifetime));
        }

        return Issue(identity, now, lifetime is { } l ? now + l : null);
    }

    /// <summary>Issues a token with the dates given. The dates are kept to the second.</summary>
    /// <param name="identity">Who the token lets in.</param>
    /// <param name="issuedAt">When the token was issued.</param>
    /// <param name="expiresAt">When it expires, or <see langword="null"/> for a token that never expires.</param>
    /// <returns>The token.</returns>
    /// <exception cref="ArgumentException">The identity is not valid, or a date is out of the supported range.</exception>
    public string Issue(PlayerIdentity identity, DateTimeOffset issuedAt, DateTimeOffset? expiresAt)
    {
        if (!TokenFormat.IsAcceptable(identity))
        {
            throw new ArgumentException($"An identity needs an identifier of 1 to {PlayerIdentity.MaxLength} characters and a name of up to {PlayerIdentity.MaxLength} characters, with no control character.", nameof(identity));
        }

        if (issuedAt.ToUnixTimeSeconds() < 1 || expiresAt is { } e && e.ToUnixTimeSeconds() < 1)
        {
            throw new ArgumentException("The dates of a token are after 1970.");
        }

        return TokenFormat.Write(identity, issuedAt, expiresAt, _secrets.Signing);
    }
}
