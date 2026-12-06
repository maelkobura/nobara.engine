// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Logging;
using Nobara.Network;

namespace Nobara.Authentication;

/// <summary>Lets in the clients whose token carries a valid signature, and tells the server who they are.</summary>
internal sealed class TokenAuthenticator(TokenVerifier verifier, Logger logger) : IPlayerAuthenticator
{
    public ValueTask<AuthenticationResult> AuthenticateAsync(NetworkConnection connection, ReadOnlyMemory<byte> credentials, CancellationToken cancellation)
    {
        TokenCheck check = verifier.Verify(credentials.Span);
        if (!check.IsValid)
        {
            // Neither the token nor the secrets are logged: only who connected, and why.
            logger.Warning($"Refused {connection.RemoteAddress}: {check.Message}");
            return ValueTask.FromResult(AuthenticationResult.Refuse(check.Message));
        }

        logger.Info($"Accepted the token of '{check.Identity.Id}' from {connection.RemoteAddress}.");
        return ValueTask.FromResult(AuthenticationResult.Accept(check.Identity));
    }
}
