# Authentication

This page is the module sheet of Authentication, the game module that lets
players in with signed tokens. It describes what the module provides to other
modules and the rules it enforces. Terms are defined in [the
glossary](../../docs/explanation/glossary.md).

## Purpose

Authentication plugs into the hooks of [nNetwork](../nNetwork/README.md#authentication):
the client presents a [signed token](../../docs/explanation/glossary.md#signed-token)
that carries its [player identity](../../docs/explanation/glossary.md#player-identity),
and the server checks the signature with a [token
secret](../../docs/explanation/glossary.md#token-secret) and gives the identity
to nNetwork, or refuses the connection with a named reason. It suits local
networks, automated tests, and bots, and a game that needs accounts or a
platform service writes another module on the same hooks. The guide
[Authenticate your players](../../docs/guides/authenticate-your-players.md)
shows it in use.

## Status

`experimental`

## Level

<!-- nobara:generated:begin level -->
Game module, on the client and on the server.
<!-- nobara:generated:end -->

## Dependencies

<!-- nobara:generated:begin dependencies -->
| Module | Versions | Kind |
| --- | --- | --- |
| `nobara.network` | `^1.0` | Required |
<!-- nobara:generated:end -->

The module needs only nNetwork. It uses the cryptography of the .NET base
library (HMAC-SHA256), and no other library.

## Entry points

The module publishes no service. Each side sets its hook in nNetwork when the
module initializes:

| Side | Hook | What it does |
| --- | --- | --- |
| Server | `IPlayerAuthenticator` | Checks the token the client sent and answers with the identity it carries, or a refusal. |
| Client | `ICredentialsProvider` | Sends the token of the player. |

Each hook of nNetwork takes one module, so a distribution that loads this
module loads no other authentication module on the same side.

The types below are used to issue and check tokens outside a connection, such
as in a test, a bot, or a service of accounts:

| Type | Use |
| --- | --- |
| `TokenSecrets` | The secrets of a server: generate, load, save, and rotate them. |
| `TokenIssuer` | Issues a token for a player identity, with an optional lifetime. |
| `TokenVerifier`, `TokenCheck`, `TokenError` | Checks a token and gives the identity it carries, or the reason it is refused. |
| `AuthenticationSettings` | The names of the configuration keys and the default file names. |

<!-- nobara:generated:begin states -->
States provided: none.
<!-- nobara:generated:end -->

### Tokens

A token is text that can be copied, such as in a file or an argument. It has
three parts separated by dots:

```text
nbt1.<payload>.<signature>
```

- `nbt1` names the version of the format.
- The payload holds the identifier and the name of the player, the date the
  token was issued, and its expiry date if it has one, to the second.
- The signature is the HMAC-SHA256 of the payload, computed with a token
  secret and a fixed string that names this use of the secret.
- The payload and the signature are in base64url without padding. A token is
  at most 4,096 bytes, the size nNetwork allows for credentials.

The identifier of the identity is the key of the data the game keeps for the
player, so an issuer gives the same identifier to every token of a player. It
holds 1 to 64 characters and no control character; the name holds up to 64.
The module does not add a prefix: an issuer that mixes sources, such as
accounts and bots, chooses prefixes such as `account:` and `bot:`.

The server checks a token in this order, and refuses it with the first
reason that applies:

| Reason | When | Text sent to the client |
| --- | --- | --- |
| `Missing` | The client sent nothing. | The client sent no token. |
| `Malformed` | The text is not of this format, or its content cannot be read. | The token is malformed. |
| `SignatureInvalid` | No secret of the server signed it. | The signature of the token is invalid. |
| `Expired` | Its expiry date has passed. | The token has expired. |
| `IdentityInvalid` | It is signed, but its identity is not valid. | The token carries an invalid identity. |

The signature is checked before anything else of the token is believed, in
constant time, against every secret. The refusal reaches the client as
`RefusalReason.AuthenticationFailed` with that text, and the server logs it
with the address of the client. The server never logs a token or a secret.

A token that never expires is allowed. A token gives its holder the identity
it names until it expires and until the secret that signed it is dropped:
keep tokens as private as passwords, and give the tokens of players a
lifetime.

### Secrets

A server holds its token secrets in a file. The file has one secret per line
in hexadecimal, of 32 to 128 bytes, with the signing secret first; empty lines
and lines that start with `#` are ignored. The tool creates secrets of 32
bytes from the random number generator of the system.

Every secret of the file verifies tokens; only the first one signs the tokens
the tool issues. To replace a secret without refusing the players who already
have a token, rotate the file: a new secret goes first and the previous ones
stay. When the tokens signed with a previous secret are all expired or
replaced, rotate again without keeping it.

The file is read when the server starts. It is in the configuration folder of
the server as `authentication-secrets.txt`, or where
`authentication.secretFile` points, relative to that folder or absolute. On
Unix, the tool creates it readable by its owner only. Keep it out of the
installed game, out of version control, and out of backups that other people
read.

A server that has no secret file, or whose file is not valid, does not start:
the module throws at its initialization, and the message gives the path of the
file and the command that creates it. The message of an invalid file gives the
number of the line and never its content. An integrated server that cannot
start reports the same message to the client that created it.

### Tool

`nobara-auth` is a command-line tool, packed as a .NET tool, that runs on the
machine of the administrator:

```text
nobara-auth init [--file <path>]
nobara-auth rotate [--keep <n>] [--file <path>]
nobara-auth issue --id <id> [--name <name>] [--lifetime <n>m|h|d] [--file <path>]
```

| Command | Effect |
| --- | --- |
| `init` | Creates the secret file with one new secret; refuses to replace a file that exists. |
| `rotate` | Puts a new secret first. `--keep` is the number of current secrets that stay for verification: 1 by default, 0 to cut off every token issued so far. |
| `issue` | Prints a token on the standard output. The name is the identifier when omitted, and the token never expires when `--lifetime` is omitted. |

`--file` defaults to `config/authentication-secrets.txt` in the current
folder. The exit code is 0 on success, 1 when the command failed, and 2 when
the command line cannot be understood.

## Events

None.

## Configuration

<!-- nobara:generated:begin configuration -->
| Key | Scope | Type | Default | Values | Side |
| --- | --- | --- | --- | --- | --- |
| `authentication.secretFile` | user | string | `` |  | server |
| `authentication.token` | user | string | `` |  | client |
| `authentication.tokenFile` | user | string | `` |  | client |
<!-- nobara:generated:end -->

| Key | Effect |
| --- | --- |
| `authentication.secretFile` | The file of the secrets of a server, relative to its configuration folder or absolute. Empty means `authentication-secrets.txt`. Read at start. |
| `authentication.token` | The token a client sends. Read at each connection, so a menu may set it before connecting. Empty means the content of the token file. |
| `authentication.tokenFile` | The file that holds the token of a client, relative to its configuration folder or absolute. Empty means `authentication-token.txt`. Read at each connection. |

The debug window of nDebug shows the value of every key, so it shows
`authentication.token` in clear text when that module is loaded.

A client that finds no token logs a warning that names both ways to give one,
sends nothing, and is refused by the server. The key `authentication.token`
is saved with the other settings of the player when they are saved; a game
that does not want that keeps the token in the token file.

## Resources

None.

## Constraints

- Threads: the hooks run on the loop thread of their context, as nNetwork
  requires. `TokenSecrets`, `TokenIssuer`, and `TokenVerifier` have no state
  that changes after creation, so any thread may use them.
- Allocations: checking a token allocates a few small arrays. A server checks
  one token per connection, so nothing here is on a hot path.
- Secrets: disposing a `TokenSecrets` overwrites its bytes in memory. No
  `ToString`, exception message, or log message of the module holds a secret
  or a token.

## Known limitations

- The module does not prove the identity of the server. A token sent to a
  server that the client did not verify, with an `IServerIdentityVerifier`
  from another module, can be read by an attacker in the middle, who may use
  it until it expires. See [Identity of the
  server](../nNetwork/README.md#identity-of-the-server).
- A token cannot be revoked one by one. Give tokens a lifetime, or drop the
  secret that signed them.
- A client that hosts its own integrated server loads the module on both
  sides, so the player needs a secret file and a token even for a game alone.
  A distribution that wants solo play without them leaves the module out of
  that target.
- Permissions, bans, and lists of allowed players are not part of the module.
- The tool does not read a token back: it issues tokens and manages the file.
