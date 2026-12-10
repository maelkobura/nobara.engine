# Plug in an authentication module

This guide lets players into the server of a fictional farming game only
with an invitation from the cooperative: the client sends the code of its
invitation, the server checks it and tells who the farmer is, and every
farmer enters the world at the gate of the farm. The code excerpts come from
`src/nNetwork/Nobara.Network.Tests/Samples/Cooperative.cs`, which the tests
of nNetwork compile and run with a server and a client on UDP.

Prerequisites:

- a game module with a dependency on `nobara.network`, declared on both
  sides;
- the [connection handshake](../../src/nNetwork/README.md#handshake) of
  nNetwork, which calls the module at its steps.

## 1. Check the credentials on the server

An authenticator receives the name the client declares
(`network.playerName`) and its credentials, at most 4,096 bytes, and answers
with the identity of the player or a refusal. An identity is a UUID and a
name. The UUID must stay the same at each connection of the player: it is
the key of the data the game keeps for them. The identity the authenticator
gives wins over the name the client declared, so an account service shows
the real name of the account. The text of a refusal reaches the client.

```csharp
internal sealed class InvitationCheck(IReadOnlyDictionary<string, PlayerIdentity> invitations) : IPlayerAuthenticator
{
    public ValueTask<AuthenticationResult> AuthenticateAsync(NetworkConnection connection, string playerName, ReadOnlyMemory<byte> credentials, CancellationToken cancellation)
    {
        string code = Encoding.UTF8.GetString(credentials.Span);
        if (!invitations.TryGetValue(code, out PlayerIdentity farmer))
        {
            return ValueTask.FromResult(AuthenticationResult.Refuse("This invitation is unknown to the cooperative."));
        }

        // The invitation names the farmer, whatever name the client declared: its UUID keys the saved data of the farmer.
        return ValueTask.FromResult(AuthenticationResult.Accept(farmer));
    }
}
```

The method returns a `ValueTask`: an authenticator that asks an account
service awaits its answer, and the handshake waits for it, up to
`network.handshakeTimeout`. Its `await` resumes on the loop thread. The token
is canceled when the connection closes or the step times out. An exception
is charged to the module, under its error policy, and refuses the connection.

## 2. Choose where players enter

On the server, a world entry provider gives the dimension and the position of
each player, once the world session of the server is active. Without one,
players enter dimension 0 at the origin.

```csharp
internal sealed class FarmGate : IWorldEntryProvider
{
    public ValueTask<WorldEntry> GetEntryAsync(NetworkConnection connection, PlayerIdentity player, CancellationToken cancellation) =>
        ValueTask.FromResult(new WorldEntry(DimensionId.Default, new WorldPosition(0, 2, 0, new Vector3(8.5f, 1f, 8.5f))));
}
```

## 3. Send the credentials from the client

On the client, a credentials provider gives what the client sends beside its
name. It runs once the connection is encrypted.

```csharp
internal sealed class Invitation(string code) : ICredentialsProvider
{
    public ValueTask<ReadOnlyMemory<byte>> GetCredentialsAsync(NetworkConnection connection, CancellationToken cancellation) =>
        ValueTask.FromResult<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes(code));
}
```

## 4. Verify the identity of the server

> **Warning.** Encryption alone does not tell the client which server it
> talks to. Without a module that verifies the identity of servers, an
> attacker in the middle could pose as the server and read the credentials
> the client sends. nNetwork logs a warning the first time a client connects
> without one.

Each server has a persistent identity key, and proves during the handshake
that it holds it. A verifier decides whether the client trusts that key.
This one trusts the key a server shows the first time, and refuses any other
key for the same address afterwards, as SSH does:

```csharp
internal sealed class KnownServers(ICollection<string> known) : IServerIdentityVerifier
{
    public ValueTask<bool> VerifyAsync(NetworkConnection connection, ServerIdentity identity, CancellationToken cancellation)
    {
        string entry = connection.RemoteAddress + " " + identity.Fingerprint;
        if (known.Contains(entry))
        {
            return ValueTask.FromResult(true);
        }

        bool firstVisit = !known.Any(k => k.StartsWith(connection.RemoteAddress + " ", StringComparison.Ordinal));
        if (firstVisit)
        {
            known.Add(entry);
        }

        return ValueTask.FromResult(firstVisit);
    }
}
```

A real game keeps the known keys in a file of the player. Other strategies
fit the same hook: a key signed by an account service, or a list of the
official servers of the game.

## 5. Plug the hooks in

When the module initializes, set each hook on its side. Each hook takes one
module: a second one is refused.

```csharp
public static void PlugServer(ModuleContext context, IReadOnlyDictionary<string, PlayerIdentity> invitations)
{
    INetworkPlayers players = context.Resolve<INetwork>().Players;
    players.SetAuthenticator(context, new InvitationCheck(invitations));
    players.SetWorldEntryProvider(context, new FarmGate());
}
```

```csharp
public static void PlugClient(ModuleContext context, string code, ICollection<string> knownServers)
{
    INetworkPlayers players = context.Resolve<INetwork>().Players;
    players.SetCredentialsProvider(context, new Invitation(code));
    players.SetServerIdentityVerifier(context, new KnownServers(knownServers));
}
```

A client refused by the authenticator ends with
`DisconnectReason.Refused`, and `NetworkConnection.Refusal` holds
`RefusalReason.AuthenticationFailed` with the text of the refusal.

## Without an authentication module

A server with no authenticator is in offline mode: it takes the name the
client declares as the identity of the player, with a UUID derived from that
name, and logs a warning at each connection. Anyone may then take any name,
and the data of the player who had it: offline mode is for development,
tests, and local networks. See [the nNetwork module
sheet](../../src/nNetwork/README.md#authentication).
