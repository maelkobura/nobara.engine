// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;

namespace Nobara.Network;

/// <summary>Where a player enters the world: a dimension and a position in it.</summary>
/// <param name="Dimension">The dimension.</param>
/// <param name="Position">The position, exact at any distance from the origin.</param>
public readonly record struct WorldEntry(DimensionId Dimension, WorldPosition Position);

/// <summary>
/// A player who entered the world through a connection: on a server, one per
/// client that finished its handshake; on a client, the local player.
/// </summary>
public sealed class NetworkPlayer
{
    internal NetworkPlayer(PlayerIdentity identity, NetworkConnection connection, WorldEntry entry)
    {
        Identity = identity;
        Connection = connection;
        Entry = entry;
    }

    /// <summary>Gets who the player is, as the server authenticated them.</summary>
    public PlayerIdentity Identity { get; }

    /// <summary>Gets the connection of the player; it stays readable once closed.</summary>
    public NetworkConnection Connection { get; }

    /// <summary>Gets where the player entered the world.</summary>
    public WorldEntry Entry { get; }

    /// <inheritdoc/>
    public override string ToString() => $"player {Identity} ({Connection})";
}

/// <summary>Why one side refused a connection during the handshake. Each value is stable, on the wire too: a game may show its own text for it.</summary>
public enum RefusalReason
{
    /// <summary>The two sides speak different versions of the handshake.</summary>
    ProtocolMismatch = 0,

    /// <summary>One side encrypts and the other does not: their distributions set <c>network.encryption</c> differently.</summary>
    EncryptionMismatch = 1,

    /// <summary>The client did not accept the identity of the server, or the server could not prove it.</summary>
    ServerIdentityRejected = 2,

    /// <summary>The authentication module of the server refused the player; the message is its own.</summary>
    AuthenticationFailed = 3,

    /// <summary>A module that runs on both sides is on one side only; the subject names it.</summary>
    ModuleMissing = 4,

    /// <summary>A module has different versions on the two sides; the subject names it.</summary>
    ModuleVersionMismatch = 5,

    /// <summary>The resources of a module differ; the subject names the module, and the resource when it is known.</summary>
    ContentMismatch = 6,

    /// <summary>A session index table of the server does not match the one of the client; the subject names the table.</summary>
    TableMismatch = 7,

    /// <summary>A step of the handshake took longer than <c>network.handshakeTimeout</c>; the subject names the step.</summary>
    Timeout = 8,

    /// <summary>A message of the handshake could not be read.</summary>
    Malformed = 9,

    /// <summary>A module that takes part in the handshake failed: an exception, or an invalid answer.</summary>
    HookFailed = 10,
}

/// <summary>A refusal of a connection: its reason, what it concerns, and a text for logs and screens.</summary>
public sealed class ConnectionRefusal
{
    internal ConnectionRefusal(RefusalReason reason, string subject, string message, bool byPeer)
    {
        Reason = reason;
        Subject = subject;
        Message = message;
        ByPeer = byPeer;
    }

    /// <summary>Gets why the connection was refused.</summary>
    public RefusalReason Reason { get; }

    /// <summary>Gets what the refusal concerns, such as a module, a resource, a table, or a step; empty when nothing in particular.</summary>
    public string Subject { get; }

    /// <summary>Gets a text that explains the refusal, in English, for logs.</summary>
    public string Message { get; }

    /// <summary>Gets whether the other side refused; <see langword="false"/> when this side did.</summary>
    public bool ByPeer { get; }

    /// <inheritdoc/>
    public override string ToString() => Subject.Length > 0 ? $"{Reason} ({Subject}): {Message}" : $"{Reason}: {Message}";
}

/// <summary>The identity key of a server, as a client sees it during the handshake.</summary>
public sealed class ServerIdentity
{
    internal ServerIdentity(byte[] publicKey, string fingerprint)
    {
        PublicKey = publicKey;
        Fingerprint = fingerprint;
    }

    /// <summary>Gets the public key of the server: an ECDSA P-256 key, in the SubjectPublicKeyInfo DER format.</summary>
    public ReadOnlyMemory<byte> PublicKey { get; }

    /// <summary>Gets the SHA-256 of <see cref="PublicKey"/>, in lowercase hexadecimal, to show or to compare.</summary>
    public string Fingerprint { get; }

    /// <inheritdoc/>
    public override string ToString() => Fingerprint;
}

/// <summary>What an authentication module answers: an identity, or a refusal.</summary>
public readonly struct AuthenticationResult
{
    private AuthenticationResult(bool accepted, PlayerIdentity identity, string message)
    {
        IsAccepted = accepted;
        Identity = identity;
        Message = message;
    }

    /// <summary>Gets whether the player is accepted.</summary>
    public bool IsAccepted { get; }

    /// <summary>Gets who the player is, when accepted.</summary>
    public PlayerIdentity Identity { get; }

    /// <summary>Gets why the player is refused, when refused; it is sent to the client.</summary>
    public string Message { get; }

    /// <summary>Accepts the player.</summary>
    /// <param name="identity">Who the player is: a UUID and a name, which win over the name the client declared.</param>
    /// <returns>The answer.</returns>
    public static AuthenticationResult Accept(PlayerIdentity identity) => new(true, identity, string.Empty);

    /// <summary>Refuses the player.</summary>
    /// <param name="message">Why, sent to the client, such as <c>The token expired.</c>.</param>
    /// <returns>The answer.</returns>
    public static AuthenticationResult Refuse(string message) => new(false, default, message ?? string.Empty);
}

/// <summary>
/// Checks the credentials of a client on a server, and tells who the player
/// is. Implemented by an authentication module.
/// </summary>
public interface IPlayerAuthenticator
{
    /// <summary>Checks credentials. Called on the loop thread; an <see langword="await"/> resumes on it.</summary>
    /// <param name="connection">The connection of the client, in the handshake.</param>
    /// <param name="playerName">The name the client declared (<c>network.playerName</c>), at most 256 bytes in UTF-8, not checked: the identity the module returns may have another name.</param>
    /// <param name="credentials">What the client sent, at most <see cref="INetworkPlayers.MaxCredentialsSize"/> bytes, valid until the task completes.</param>
    /// <param name="cancellation">Canceled when the connection closes or the step times out.</param>
    /// <returns>The identity of the player, or a refusal.</returns>
    ValueTask<AuthenticationResult> AuthenticateAsync(NetworkConnection connection, string playerName, ReadOnlyMemory<byte> credentials, CancellationToken cancellation);
}

/// <summary>Tells where a player enters the world, on a server. Implemented by a game module.</summary>
public interface IWorldEntryProvider
{
    /// <summary>Chooses where a player enters. Called on the loop thread, once the world session of the server is active.</summary>
    /// <param name="connection">The connection of the client, in the handshake.</param>
    /// <param name="player">Who the player is.</param>
    /// <param name="cancellation">Canceled when the connection closes or the step times out.</param>
    /// <returns>The dimension and the position.</returns>
    ValueTask<WorldEntry> GetEntryAsync(NetworkConnection connection, PlayerIdentity player, CancellationToken cancellation);
}

/// <summary>What a module answers once it prepared the entry of a player (<see cref="IPlayerEntryStep"/>).</summary>
public readonly struct PlayerEntryPreparation
{
    private PlayerEntryPreparation(WorldEntry? entry, string? refusal) => (Entry, Refusal) = (entry, refusal);

    /// <summary>Gets the answer of a module that is ready, and does not know where the player enters.</summary>
    public static PlayerEntryPreparation Ready => default;

    /// <summary>Gets where the player enters, or <see langword="null"/> when the module does not know.</summary>
    public WorldEntry? Entry { get; }

    /// <summary>Gets why the player cannot enter, or <see langword="null"/> when they can.</summary>
    public string? Refusal { get; }

    /// <summary>The module is ready, and knows where the player enters, such as where they left.</summary>
    /// <param name="entry">The dimension and the position.</param>
    /// <returns>The answer.</returns>
    public static PlayerEntryPreparation At(WorldEntry entry) => new(entry, null);

    /// <summary>The player cannot enter, such as when their data cannot be read.</summary>
    /// <param name="message">Why, sent to the client.</param>
    /// <returns>The answer.</returns>
    public static PlayerEntryPreparation Refuse(string message) => new(null, message ?? string.Empty);
}

/// <summary>
/// Prepares the entry of a player into the world, on a server: a module that
/// keeps data of players, such as a save, reads them here, so that they are
/// ready when the connection becomes <see cref="ConnectionState.Connected"/>.
/// </summary>
public interface IPlayerEntryStep
{
    /// <summary>
    /// Prepares the entry of a player. Called on the loop thread, once the
    /// world session of the server is active and before
    /// <see cref="IWorldEntryProvider"/> is asked; an <see langword="await"/>
    /// resumes on the loop thread. The player may never enter: the connection
    /// may close in the meantime. They may also be in the world already,
    /// through a connection that this one replaces.
    /// </summary>
    /// <param name="connection">The connection of the client, in the handshake.</param>
    /// <param name="player">Who the player is.</param>
    /// <param name="cancellation">Canceled when the connection closes or the step times out.</param>
    /// <returns>Whether the player may enter, and where when the module knows.</returns>
    ValueTask<PlayerEntryPreparation> PrepareAsync(NetworkConnection connection, PlayerIdentity player, CancellationToken cancellation);
}

/// <summary>Gives the credentials a client sends to the server. Implemented by an authentication module.</summary>
public interface ICredentialsProvider
{
    /// <summary>Gets the credentials. Called on the loop thread, once the connection is encrypted.</summary>
    /// <param name="connection">The connection to the server: its address, and <see cref="NetworkConnection.ServerIdentity"/>.</param>
    /// <param name="cancellation">Canceled when the connection closes or the step times out.</param>
    /// <returns>At most <see cref="INetworkPlayers.MaxCredentialsSize"/> bytes, such as a session ticket; the client sends <c>network.playerName</c> beside them.</returns>
    ValueTask<ReadOnlyMemory<byte>> GetCredentialsAsync(NetworkConnection connection, CancellationToken cancellation);
}

/// <summary>
/// Decides whether a client trusts the identity of a server, against an
/// attacker in the middle. Implemented by a module of the game: trust on first
/// use, keys signed by an account service, a list of known servers.
/// </summary>
public interface IServerIdentityVerifier
{
    /// <summary>Accepts or refuses the key of a server. Called on the loop thread, once the server proved that it holds the key.</summary>
    /// <param name="connection">The connection to the server.</param>
    /// <param name="identity">The key of the server.</param>
    /// <param name="cancellation">Canceled when the connection closes or the step times out.</param>
    /// <returns><see langword="true"/> to go on; <see langword="false"/> refuses the connection.</returns>
    ValueTask<bool> VerifyAsync(NetworkConnection connection, ServerIdentity identity, CancellationToken cancellation);
}

/// <summary>
/// The players of a context, and the modules that take part in the
/// handshake. Each hook has at most one module; without one, nNetwork has a
/// default, documented on each method.
/// </summary>
public interface INetworkPlayers
{
    /// <summary>The largest credentials, in bytes.</summary>
    const int MaxCredentialsSize = 4096;

    /// <summary>Gets the players who entered the world: on a server, one per connected client; on a client, the local player once connected.</summary>
    IReadOnlyList<NetworkPlayer> Players { get; }

    /// <summary>Finds a player in the world by the UUID of their identity.</summary>
    /// <param name="uuid">The UUID.</param>
    /// <returns>The player, or <see langword="null"/>.</returns>
    NetworkPlayer? Find(Guid uuid);

    /// <summary>
    /// Sets the module that authenticates players, on a server. Without one,
    /// the server is in offline mode: it takes the name the client declares
    /// (<c>network.playerName</c>), derives a UUID from it, and logs a warning
    /// at each connection, since anyone may take any name and the data of its
    /// player. Offline mode is for development, tests, and local networks.
    /// </summary>
    /// <param name="module">The module; an exception of the authenticator is charged to it, and refuses the connection.</param>
    /// <param name="authenticator">The authenticator.</param>
    /// <returns>The registration; dispose it to remove the authenticator.</returns>
    /// <exception cref="InvalidOperationException">The context is not a server, or another module authenticates already.</exception>
    NetworkSubscription SetAuthenticator(ModuleContext module, IPlayerAuthenticator authenticator);

    /// <summary>
    /// Adds a module that prepares the entry of players, on a server. Several
    /// modules may: they run one after another, in the order in which they
    /// were added, and the first one that knows where the player enters
    /// decides it. <see cref="IWorldEntryProvider"/> is asked only when none does.
    /// </summary>
    /// <param name="module">The module; an exception of the step is charged to it, and refuses the connection.</param>
    /// <param name="step">The step.</param>
    /// <returns>The registration; dispose it to remove the step.</returns>
    /// <exception cref="InvalidOperationException">The context is not a server.</exception>
    NetworkSubscription AddEntryStep(ModuleContext module, IPlayerEntryStep step);

    /// <summary>Sets the module that chooses where players enter the world, on a server, when no entry step knows it (<see cref="AddEntryStep"/>). Without one, they enter dimension 0 at the origin.</summary>
    /// <param name="module">The module.</param>
    /// <param name="provider">The provider.</param>
    /// <returns>The registration; dispose it to remove the provider.</returns>
    /// <exception cref="InvalidOperationException">The context is not a server, or another module provides already.</exception>
    NetworkSubscription SetWorldEntryProvider(ModuleContext module, IWorldEntryProvider provider);

    /// <summary>
    /// Gets the identity of the world this server hosts, as set by
    /// <see cref="SetWorldId"/>; <see cref="Guid.Empty"/> when no module set
    /// one, and always on a client, which reads it per connection from
    /// <see cref="NetworkConnection.WorldId"/>.
    /// </summary>
    Guid WorldId { get; }

    /// <summary>
    /// Sets the identity of the world this server hosts, on a server. The
    /// server sends it to each client as it enters the world, so that a client
    /// can tell worlds apart, for example to keep a cache of its own for each
    /// world. It is set by a module that keeps worlds, such as a save module.
    /// Without one, clients receive <see cref="Guid.Empty"/>. A client that
    /// entered the world keeps the value it received.
    /// </summary>
    /// <param name="module">The module.</param>
    /// <param name="worldId">The identity of the world; not <see cref="Guid.Empty"/>.</param>
    /// <returns>The registration; dispose it to remove the identity, so that the clients that enter afterwards receive <see cref="Guid.Empty"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="worldId"/> is <see cref="Guid.Empty"/>.</exception>
    /// <exception cref="InvalidOperationException">The context is not a server, or another module set the identity already.</exception>
    NetworkSubscription SetWorldId(ModuleContext module, Guid worldId);

    /// <summary>Sets the module that gives the credentials of the client. Without one, the client sends none; it always sends <c>network.playerName</c>.</summary>
    /// <param name="module">The module.</param>
    /// <param name="provider">The provider.</param>
    /// <returns>The registration; dispose it to remove the provider.</returns>
    /// <exception cref="InvalidOperationException">The context is not a client, or another module provides already.</exception>
    NetworkSubscription SetCredentialsProvider(ModuleContext module, ICredentialsProvider provider);

    /// <summary>
    /// Sets the module that verifies the identity of servers, on a client.
    /// Without one, the connection is encrypted, but nothing proves that the
    /// server is the one the player meant to join: an attacker in the middle
    /// could read the credentials. A warning is logged once per context, and
    /// the fingerprint of each unverified server at the information level.
    /// </summary>
    /// <param name="module">The module.</param>
    /// <param name="verifier">The verifier.</param>
    /// <returns>The registration; dispose it to remove the verifier.</returns>
    /// <exception cref="InvalidOperationException">The context is not a client, or another module verifies already.</exception>
    NetworkSubscription SetServerIdentityVerifier(ModuleContext module, IServerIdentityVerifier verifier);
}
