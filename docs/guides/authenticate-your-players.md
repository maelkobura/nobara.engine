# Authenticate your players

This guide lets only the staff and the test bots of a fictional orchard game
into its server, with the Authentication module: the administrator creates the
secret of the server and issues a token for each player, the player gives the
token to their client, and the server tells who the player is from the token.
The code excerpts come from
`src/Authentication/Nobara.Authentication.Tests/Samples/Orchard.cs`, which the
tests of Authentication compile and run with a server and a client on UDP.

Prerequisites:

- a distribution that loads the module `nobara.authentication`, on the server
  and on the clients;
- a game module that depends on `nobara.authentication`, if it sets the token
  itself (step 3);
- the .NET tool `nobara-auth`, which the module sheet
  [describes](../../src/Authentication/README.md#tool).

## 1. Create the secret of the server

The server needs a secret to sign and check tokens. Create the secret file in
the folder of the server:

```text
nobara-auth init --file config/authentication-secrets.txt
```

The server reads that file when it starts, and does not start without it. Keep
the file private: it is not part of the game that players install, and whoever
reads it can issue tokens.

## 2. Issue a token for a player

Give each player a token that names them. The identifier is the key of the data
the game keeps for the player: it stays the same in every token of that player.

```text
nobara-auth issue --id picker:7 --name Rosa --lifetime 90d
```

The tool prints the token, which starts with `nbt1.`. Send it to the player
through a channel that only they read: whoever holds the token enters the
server as Rosa until the token expires.

A program that issues many tokens, such as a service of accounts or a test,
does it with the same secrets:

```csharp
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
```

`TokenSecrets.Load` reads the secret file. A token without a lifetime never
expires: give a lifetime to every token that a person holds.

## 3. Give the token to the client

The client sends the content of the file `authentication-token.txt` in its
configuration folder. A player pastes their token there, or the game does it.
The key `authentication.token` takes precedence when it is not empty, and
the client reads it at each connection, so a menu may set it just before
connecting:

```csharp
/// <summary>Sets the token the client sends at its next connection, such as the one a player pasted in a menu.</summary>
public static void UseToken(ModuleContext context, string token) => context.Settings.Set(AuthenticationSettings.Token, token);
```

A client without a token logs a warning that names the key and the file, and
the server refuses it with the text "The client sent no token."

## 4. Read why a client was refused

A server that refuses a token says why: the token is malformed, its signature
is not valid, it has expired, or it carries an invalid identity. The client
ends with `DisconnectReason.Refused`, and its `NetworkConnection.Refusal` holds
`RefusalReason.AuthenticationFailed` with that text. A game words it for its
players:

```csharp
/// <summary>Tells a player why the server refused them, in the words of the orchard.</summary>
public static string Explain(NetworkConnection connection) => connection.Refusal switch
{
    { Reason: RefusalReason.AuthenticationFailed } refusal => "The gate stays shut: " + refusal.Message,
    { } refusal => "The orchard refused the connection: " + refusal.Message,
    null => "The connection ended.",
};
```

The server logs each refusal with the address of the client. It never logs a
token or a secret.

## 5. Replace the secret

Replace the secret when it may have leaked, or from time to time. Rotating
puts a new secret first and keeps the previous one, so the tokens already
issued still work while you issue new ones:

```text
nobara-auth rotate --file config/authentication-secrets.txt
```

Restart the server. When every token signed with the previous secret has
expired or been replaced, rotate again without keeping it, which refuses them
all:

```text
nobara-auth rotate --keep 0 --file config/authentication-secrets.txt
```

## 6. Verify the identity of the server

> **Warning.** A token sent to a server that the client did not verify can be
> read by an attacker in the middle, who then enters other servers as the
> player until the token expires. Encryption alone does not prove which server
> the client talks to.

The Authentication module does not verify servers. A game that publishes
tokens to players adds a module that sets an `IServerIdentityVerifier`, as the
guide [Plug in an authentication module](plug-in-an-authentication-module.md#4-verify-the-identity-of-the-server)
shows, and gives its tokens a short lifetime.
