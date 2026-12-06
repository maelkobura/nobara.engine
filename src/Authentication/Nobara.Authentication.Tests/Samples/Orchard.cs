// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Network;

namespace Nobara.Authentication.Tests.Samples;

/// <summary>
/// The tokens of a fictional orchard game, as the guide "Authenticate your
/// players" shows them: the staff of the orchard gets tokens that last a
/// season, and test bots get tokens that last an hour.
/// </summary>
internal static class Orchard
{
    // <region issue>
    /// <summary>Issues the token of a picker for the season, from the secrets of the server.</summary>
    public static string IssuePickerToken(TokenSecrets secrets, string pickerId, string pickerName)
    {
        var issuer = new TokenIssuer(secrets);
        return issuer.Issue(new PlayerIdentity("picker:" + pickerId, pickerName), TimeSpan.FromDays(90));
    }

    /// <summary>Issues the token of a test bot, which expires in an hour.</summary>
    public static string IssueBotToken(TokenSecrets secrets, int number)
    {
        var issuer = new TokenIssuer(secrets);
        return issuer.Issue(new PlayerIdentity("bot:" + number, "Bot " + number), TimeSpan.FromHours(1));
    }

    // </region>

    // <region client>
    /// <summary>Sets the token the client sends at its next connection, such as the one a player pasted in a menu.</summary>
    public static void UseToken(ModuleContext context, string token) => context.Settings.Set(AuthenticationSettings.Token, token);

    // </region>

    // <region refusal>
    /// <summary>Tells a player why the server refused them, in the words of the orchard.</summary>
    public static string Explain(NetworkConnection connection) => connection.Refusal switch
    {
        { Reason: RefusalReason.AuthenticationFailed } refusal => "The gate stays shut: " + refusal.Message,
        { } refusal => "The orchard refused the connection: " + refusal.Message,
        null => "The connection ended.",
    };

    // </region>

    // <region check>
    /// <summary>Checks a token the way a server does, for a tool that lists who a token lets in.</summary>
    public static string WhoIs(TokenSecrets secrets, string token)
    {
        TokenCheck check = new TokenVerifier(secrets).Verify(token);
        return check.IsValid ? check.Identity.Name + " until " + (check.ExpiresAt?.ToString("u") ?? "forever") : check.Message;
    }

    // </region>
}
